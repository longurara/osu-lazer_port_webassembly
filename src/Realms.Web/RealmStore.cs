using System;
using Realms.Exceptions;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Realms
{
    /// <summary>
    /// The in-memory database behind every <see cref="Realm"/> opened with the same path.
    /// </summary>
    internal sealed class RealmStore
    {
        private static readonly Dictionary<string, RealmStore> stores = new Dictionary<string, RealmStore>();

        public static RealmStore Get(RealmConfigurationBase config)
        {
            lock (stores)
            {
                if (!stores.TryGetValue(config.DatabasePath, out var store))
                {
                    stores[config.DatabasePath] = store = new RealmStore(config);
                    RealmPersistence.Load(store);
                }

                return store;
            }
        }

        public static bool Delete(RealmConfigurationBase config)
        {
            lock (stores)
            {
                RealmPersistence.Delete(config.DatabasePath);
                return stores.Remove(config.DatabasePath);
            }
        }

        public readonly RealmConfigurationBase Config;

        /// <summary>A canonical instance returned by <see cref="RealmObjectBase.Realm"/>.</summary>
        public readonly Realm Owner;

        public readonly object SyncRoot = new object();

        private readonly Dictionary<Type, List<RealmObjectBase>> tables = new Dictionary<Type, List<RealmObjectBase>>();
        private readonly Dictionary<Type, Dictionary<object, RealmObjectBase>> primaryKeys = new Dictionary<Type, Dictionary<object, RealmObjectBase>>();

        private readonly List<ISubscription> subscriptions = new List<ISubscription>();

        public int Version { get; private set; }

        public ulong SchemaVersion { get; set; }

        private RealmStore(RealmConfigurationBase config)
        {
            Config = config;
            SchemaVersion = config.SchemaVersion;
            Owner = new Realm(this, config);
        }

        public IEnumerable<Type> Types => tables.Keys;

        public List<RealmObjectBase> Table(Type type)
        {
            if (!tables.TryGetValue(type, out var table))
                tables[type] = table = new List<RealmObjectBase>();
            return table;
        }

        /// <summary>A point-in-time copy of all live objects of <typeparamref name="T"/>, safe to enumerate while writing.</summary>
        public List<T> Snapshot<T>()
        {
            lock (SyncRoot)
            {
                var result = new List<T>();

                foreach (var (type, table) in tables)
                {
                    if (!typeof(T).IsAssignableFrom(type))
                        continue;

                    foreach (var o in table)
                        result.Add((T)(object)o);
                }

                return result;
            }
        }

        public RealmObjectBase? Find(Type type, object? key)
        {
            if (key == null)
                return null;

            lock (SyncRoot)
                return primaryKeys.TryGetValue(type, out var map) && map.TryGetValue(key, out var o) ? o : null;
        }

        #region Writes

        public bool InTransaction { get; private set; }

        private readonly HashSet<Type> touchedTypes = new HashSet<Type>();
        private readonly HashSet<RealmObjectBase> touchedObjects = new HashSet<RealmObjectBase>(ReferenceEqualityComparer.Instance);

        public void BeginWrite()
        {
            Monitor.Enter(SyncRoot);

            if (InTransaction)
            {
                Monitor.Exit(SyncRoot);
                throw new RealmInvalidTransactionException("The Realm is already in a write transaction");
            }

            InTransaction = true;
        }

        public void EndWrite(bool commit)
        {
            try
            {
                if (!InTransaction)
                    return;

                // Rollback isn't supported (objects are mutated in place); changes made so far are kept either way.
                sweep();
                Version++;
                InTransaction = false;

                notify();
                RealmPersistence.ScheduleSave(this);
            }
            finally
            {
                touchedTypes.Clear();
                touchedObjects.Clear();
                Monitor.Exit(SyncRoot);
            }
        }

        public void EnsureInTransaction()
        {
            if (!InTransaction)
                throw new RealmInvalidTransactionException("Cannot modify managed objects outside of a write transaction.");
        }

        public T Add<T>(T obj, bool update)
            where T : IRealmObjectBase
        {
            EnsureInTransaction();

            var o = (RealmObjectBase)(object)obj;

            if (o.Store == this)
            {
                touch(o);
                return obj;
            }

            if (o.Store != null)
                throw new RealmObjectManagedByAnotherRealmException("Object is already managed by another Realm.");

            var model = TypeModel.For(o.GetType());

            if (model.PrimaryKey != null)
            {
                object? key = model.PrimaryKey.GetValue(o);
                var existing = key == null ? null : Find(o.GetType(), key);

                if (existing != null)
                {
                    if (!update)
                        throw new RealmDuplicatePrimaryKeyValueException($"An object of type {o.GetType().Name} with primary key {key} already exists.");

                    copyInto(o, existing);
                    touch(existing);
                    manageGraph(existing);
                    return (T)(object)existing;
                }
            }

            manage(o);
            manageGraph(o);
            return obj;
        }

        public void Remove(RealmObjectBase o)
        {
            EnsureInTransaction();

            if (o.Store != this || o.Deleted)
                throw new RealmInvalidObjectException("Attempted to remove an object that is not managed by this Realm or has already been removed.");

            unmanage(o);
        }

        public void RemoveAll(Type type)
        {
            EnsureInTransaction();

            foreach (var (t, table) in tables.ToArray())
            {
                if (!type.IsAssignableFrom(t))
                    continue;

                foreach (var o in table.ToArray())
                    unmanage(o);
            }
        }

        public void RemoveAll()
        {
            EnsureInTransaction();

            foreach (var table in tables.Values.ToArray())
            {
                foreach (var o in table.ToArray())
                    unmanage(o);
            }
        }

        /// <summary>Marks an object as changed in the current transaction, for change notifications.</summary>
        public void Touch(RealmObjectBase o) => touch(o);

        private void touch(RealmObjectBase o)
        {
            touchedTypes.Add(o.GetType());
            touchedObjects.Add(o);
        }

        private void manage(RealmObjectBase o)
        {
            o.Store = this;
            o.Deleted = false;

            Table(o.GetType()).Add(o);

            var model = TypeModel.For(o.GetType());

            if (model.PrimaryKey != null)
            {
                object? key = model.PrimaryKey.GetValue(o);

                if (key != null)
                {
                    if (!primaryKeys.TryGetValue(o.GetType(), out var map))
                        primaryKeys[o.GetType()] = map = new Dictionary<object, RealmObjectBase>();
                    map[key] = o;
                }
            }

            touch(o);
            o.NotifyManaged();
        }

        private void unmanage(RealmObjectBase o)
        {
            if (o.Deleted)
                return;

            o.Deleted = true;
            touch(o);

            Table(o.GetType()).Remove(o);

            var model = TypeModel.For(o.GetType());

            if (model.PrimaryKey != null && primaryKeys.TryGetValue(o.GetType(), out var map))
            {
                object? key = model.PrimaryKey.GetValue(o);
                if (key != null && map.TryGetValue(key, out var current) && ReferenceEquals(current, o))
                    map.Remove(key);
            }

            // Embedded objects are owned by their parent and go with it.
            foreach (var child in children(o).Where(c => c is IEmbeddedObject).ToArray())
                unmanage(child);
        }

        /// <summary>Manages every unmanaged object reachable from <paramref name="root"/> (mirrors Realm adding the object graph).</summary>
        private void manageGraph(RealmObjectBase root)
        {
            var stack = new Stack<RealmObjectBase>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var o = stack.Pop();

                foreach (var child in children(o))
                {
                    if (child.Store == this && !child.Deleted)
                        continue;

                    if (child.Store != null && child.Store != this)
                        continue;

                    // A detached copy of an existing object (same primary key) is linked by identity in the real SDK.
                    var model = TypeModel.For(child.GetType());

                    if (model.PrimaryKey != null && Find(child.GetType(), model.PrimaryKey.GetValue(child)) is RealmObjectBase existing && !ReferenceEquals(existing, child))
                    {
                        replaceReference(o, child, existing);
                        continue;
                    }

                    manage(child);
                    stack.Push(child);
                }
            }
        }

        private static IEnumerable<RealmObjectBase> children(RealmObjectBase o)
        {
            var model = TypeModel.For(o.GetType());

            foreach (var link in model.Links)
            {
                if (link.GetValue(o) is RealmObjectBase child)
                    yield return child;
            }

            foreach (var listProp in model.ObjectLists)
            {
                if (listProp.GetValue(o) is IList list)
                {
                    foreach (var item in list.Cast<object?>().ToArray())
                    {
                        if (item is RealmObjectBase child)
                            yield return child;
                    }
                }
            }
        }

        private static void replaceReference(RealmObjectBase owner, RealmObjectBase from, RealmObjectBase to)
        {
            var model = TypeModel.For(owner.GetType());

            foreach (var link in model.Links)
            {
                if (ReferenceEquals(link.GetValue(owner), from) && link.CanWrite)
                    link.SetValue(owner, to);
            }

            foreach (var listProp in model.ObjectLists)
            {
                if (listProp.GetValue(owner) is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (ReferenceEquals(list[i], from))
                            list[i] = to;
                    }
                }
            }
        }

        /// <summary>
        /// Runs at commit: manages objects newly linked from managed ones, and clears links to deleted objects.
        /// </summary>
        private void sweep()
        {
            foreach (var table in tables.Values.ToArray())
            {
                foreach (var o in table.ToArray())
                {
                    if (o.Deleted)
                        continue;

                    manageGraph(o);

                    var model = TypeModel.For(o.GetType());

                    foreach (var link in model.Links)
                    {
                        if (link.GetValue(o) is RealmObjectBase { Deleted: true } && link.CanWrite)
                        {
                            link.SetValue(o, null);
                            touch(o);
                        }
                    }

                    foreach (var listProp in model.ObjectLists)
                    {
                        if (listProp.GetValue(o) is IList list)
                        {
                            for (int i = list.Count - 1; i >= 0; i--)
                            {
                                if (list[i] is RealmObjectBase { Deleted: true })
                                {
                                    list.RemoveAt(i);
                                    touch(o);
                                }
                            }
                        }
                    }
                }
            }

            // Re-index primary keys (keys may have been assigned after the object was added).
            primaryKeys.Clear();

            foreach (var (type, table) in tables)
            {
                var pk = TypeModel.For(type).PrimaryKey;
                if (pk == null)
                    continue;

                var map = primaryKeys[type] = new Dictionary<object, RealmObjectBase>();

                foreach (var o in table)
                {
                    object? key = pk.GetValue(o);
                    if (key != null)
                        map[key] = o;
                }
            }
        }

        private static void copyInto(RealmObjectBase from, RealmObjectBase to)
        {
            foreach (var prop in TypeModel.For(from.GetType()).Persisted)
            {
                if (prop.CanWrite)
                {
                    prop.SetValue(to, prop.GetValue(from));
                }
                else if (prop.GetValue(from) is IList source && prop.GetValue(to) is IList target)
                {
                    target.Clear();
                    foreach (object? item in source)
                        target.Add(item);
                }
            }
        }

        #endregion

        #region Backlinks

        public IQueryable<T> Backlinks<T>(RealmObjectBase target, string linkProperty)
            where T : IRealmObjectBase
        {
            var results = new List<T>();

            foreach (var source in Snapshot<T>())
            {
                if (linksTo(source!, linkProperty, target))
                    results.Add(source);
            }

            return results.AsQueryable();
        }

        public int CountBacklinks(RealmObjectBase target)
        {
            int count = 0;

            lock (SyncRoot)
            {
                foreach (var table in tables.Values)
                {
                    foreach (var o in table)
                    {
                        foreach (var child in children(o))
                        {
                            if (ReferenceEquals(child, target))
                                count++;
                        }
                    }
                }
            }

            return count;
        }

        public IRealmObjectBase? FindParent(RealmObjectBase embedded)
        {
            lock (SyncRoot)
            {
                foreach (var table in tables.Values)
                {
                    foreach (var o in table)
                    {
                        if (children(o).Any(c => ReferenceEquals(c, embedded)))
                            return o;
                    }
                }
            }

            return null;
        }

        private static bool linksTo(object source, string linkProperty, RealmObjectBase target)
        {
            var prop = source.GetType().GetProperty(linkProperty);

            switch (prop?.GetValue(source))
            {
                case RealmObjectBase single:
                    return ReferenceEquals(single, target);

                case IEnumerable many:
                    foreach (object? item in many)
                    {
                        if (ReferenceEquals(item, target))
                            return true;
                    }

                    return false;

                default:
                    return false;
            }
        }

        #endregion

        #region Notifications

        public interface ISubscription
        {
            /// <summary>Re-evaluates the query and delivers changes, if any.</summary>
            void Deliver(IReadOnlyCollection<Type> touchedTypes, IReadOnlySet<RealmObjectBase> touchedObjects);
        }

        public IDisposable Subscribe(ISubscription subscription)
        {
            lock (SyncRoot)
                subscriptions.Add(subscription);

            return new Unsubscriber(this, subscription);
        }

        private void notify()
        {
            if (subscriptions.Count == 0)
                return;

            var types = touchedTypes.ToArray();
            var objects = new HashSet<RealmObjectBase>(touchedObjects, ReferenceEqualityComparer.Instance);

            foreach (var s in subscriptions.ToArray())
                s.Deliver(types, objects);
        }

        private sealed class Unsubscriber : IDisposable
        {
            private readonly RealmStore store;
            private ISubscription? subscription;

            public Unsubscriber(RealmStore store, ISubscription subscription)
            {
                this.store = store;
                this.subscription = subscription;
            }

            public void Dispose()
            {
                if (subscription == null)
                    return;

                lock (store.SyncRoot)
                    store.subscriptions.Remove(subscription);

                subscription = null;
            }
        }

        #endregion

        /// <summary>Restores objects loaded by <see cref="RealmPersistence"/> without going through a transaction.</summary>
        internal void RestoreLoaded(IEnumerable<RealmObjectBase> objects)
        {
            foreach (var o in objects)
            {
                if (o.Store == null)
                    manage(o);
            }

            touchedTypes.Clear();
            touchedObjects.Clear();
            sweep();
            touchedTypes.Clear();
            touchedObjects.Clear();
        }
    }

    internal sealed class ReferenceEqualityComparer : IEqualityComparer<RealmObjectBase>
    {
        public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();

        public bool Equals(RealmObjectBase? x, RealmObjectBase? y) => ReferenceEquals(x, y);

        public int GetHashCode(RealmObjectBase obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
