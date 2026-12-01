using System;
using Realms.Exceptions;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Realms.Schema;

namespace Realms
{
    public abstract class RealmConfigurationBase
    {
        public string DatabasePath { get; }

        public ulong SchemaVersion { get; set; }

        public bool IsReadOnly { get; set; }

        public bool IsDynamic { get; set; }

        public string? FallbackPipePath { get; set; }

        public byte[]? EncryptionKey { get; set; }

        public Type[]? Schema { get; set; }

        protected RealmConfigurationBase(string path)
        {
            DatabasePath = path;
        }
    }

    public delegate void MigrationCallbackDelegate(Migration migration, ulong oldSchemaVersion);

    public delegate bool ShouldCompactDelegate(ulong totalBytes, ulong bytesUsed);

    public class RealmConfiguration : RealmConfigurationBase
    {
        public static RealmConfiguration DefaultConfiguration { get; set; } = new RealmConfiguration("default.realm");

        public MigrationCallbackDelegate? MigrationCallback { get; set; }

        public ShouldCompactDelegate? ShouldCompactOnLaunch { get; set; }

        public bool ShouldDeleteIfMigrationNeeded { get; set; }

        public RealmConfiguration(string? optionalPath = null)
            : base(optionalPath ?? "default.realm")
        {
        }
    }

    public sealed class Migration
    {
        public Realm OldRealm { get; }
        public Realm NewRealm { get; }

        internal Migration(Realm oldRealm, Realm newRealm)
        {
            OldRealm = oldRealm;
            NewRealm = newRealm;
        }

        public void RemoveType(string typeName)
        {
        }

        public void RenameProperty(string typeName, string oldPropertyName, string newPropertyName)
        {
        }
    }

    public sealed class Transaction : IDisposable
    {
        private readonly RealmStore store;
        private bool finished;

        internal Transaction(RealmStore store)
        {
            this.store = store;
            store.BeginWrite();
        }

        public TransactionState State => finished ? TransactionState.Committed : TransactionState.Running;

        public void Commit()
        {
            if (finished)
                return;

            finished = true;
            store.EndWrite(true);
        }

        public Task CommitAsync()
        {
            Commit();
            return Task.CompletedTask;
        }

        public void Rollback()
        {
            if (finished)
                return;

            finished = true;
            store.EndWrite(false);
        }

        public void Dispose()
        {
            if (!finished)
                Rollback();
        }
    }

    public enum TransactionState
    {
        Running,
        Committed,
        RolledBack,
    }

    /// <summary>
    /// A view of an in-memory <see cref="RealmStore"/>. All instances opened with the same path share data.
    /// </summary>
    public sealed class Realm : IDisposable
    {
        internal readonly RealmStore Store;

        public RealmConfigurationBase Config { get; }

        public bool IsClosed { get; private set; }

        public bool IsFrozen => false;

        public bool IsInTransaction => Store.InTransaction;

        public SynchronizationContext? SyncContext { get; }

        public RealmSchema Schema => new RealmSchema(Store.Types);

        public DynamicRealmApi DynamicApi => new DynamicRealmApi(this);

        internal Realm(RealmStore store, RealmConfigurationBase config)
        {
            Store = store;
            Config = config;
            SyncContext = SynchronizationContext.Current;
        }

        public static Realm GetInstance(RealmConfigurationBase? config = null)
        {
            config ??= RealmConfiguration.DefaultConfiguration;
            var store = RealmStore.Get(config);

            if (store.SchemaVersion < config.SchemaVersion)
                store.SchemaVersion = config.SchemaVersion;

            return new Realm(store, config);
        }

        public static Realm GetInstance(string path) => GetInstance(new RealmConfiguration(path));

        public static Task<Realm> GetInstanceAsync(RealmConfigurationBase? config = null, CancellationToken cancellationToken = default)
            => Task.FromResult(GetInstance(config));

        public static bool Compact(RealmConfigurationBase? config = null) => true;

        public static void DeleteRealm(RealmConfigurationBase configuration) => RealmStore.Delete(configuration);

        public Realm Freeze() => this;

        public bool Refresh() => true;

        public Task<bool> RefreshAsync() => Task.FromResult(true);

        public bool IsSameInstance(Realm other) => ReferenceEquals(Store, other.Store);

        #region Reads

        public IQueryable<T> All<T>()
            where T : IRealmObject
            => new RealmResults<T>(this);

        public T? Find<T>(string? primaryKey)
            where T : IRealmObject
            => (T?)(object?)Store.Find(typeof(T), primaryKey);

        public T? Find<T>(long? primaryKey)
            where T : IRealmObject
            => (T?)(object?)Store.Find(typeof(T), primaryKey);

        public T? Find<T>(Guid? primaryKey)
            where T : IRealmObject
            => (T?)(object?)Store.Find(typeof(T), primaryKey);

        public T? Find<T>(int? primaryKey)
            where T : IRealmObject
            => (T?)(object?)Store.Find(typeof(T), primaryKey);

        public T? ResolveReference<T>(T reference)
            where T : IRealmObjectBase
            => reference;

        #endregion

        #region Writes

        public Transaction BeginWrite() => new Transaction(Store);

        public Task<Transaction> BeginWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(BeginWrite());

        public void Write(Action action)
        {
            using var transaction = BeginWrite();
            action();
            transaction.Commit();
        }

        public T Write<T>(Func<T> function)
        {
            using var transaction = BeginWrite();
            T result = function();
            transaction.Commit();
            return result;
        }

        public Task WriteAsync(Action action, CancellationToken cancellationToken = default)
        {
            Write(action);
            return Task.CompletedTask;
        }

        public Task<T> WriteAsync<T>(Func<T> function, CancellationToken cancellationToken = default) => Task.FromResult(Write(function));

        public T Add<T>(T obj, bool update = false)
            where T : IRealmObject
            => Store.Add(obj, update);

        public void Add<T>(IEnumerable<T> objects, bool update = false)
            where T : IRealmObject
        {
            foreach (var o in objects)
                Store.Add(o, update);
        }

        public void Remove(IRealmObjectBase obj) => Store.Remove((RealmObjectBase)obj);

        public void RemoveRange<T>(IQueryable<T> range)
            where T : IRealmObjectBase
        {
            foreach (var o in range.ToArray())
                Store.Remove((RealmObjectBase)(object)o!);
        }

        public void RemoveAll<T>()
            where T : IRealmObject
            => Store.RemoveAll(typeof(T));

        public void RemoveAll() => Store.RemoveAll();

        #endregion

        public void Dispose()
        {
            IsClosed = true;
        }

        public override bool Equals(object? obj) => obj is Realm other && ReferenceEquals(other.Store, Store);

        public override int GetHashCode() => Store.GetHashCode();
    }

    /// <summary>Dynamic access by schema name (used only by migrations, which never run on the web).</summary>
    public readonly struct DynamicRealmApi
    {
        private readonly Realm realm;

        internal DynamicRealmApi(Realm realm)
        {
            this.realm = realm;
        }

        public IQueryable<dynamic> All(string className)
        {
            var type = realm.Store.Types.FirstOrDefault(t => Schema.ObjectSchema.For(t).Name == className);
            if (type == null)
                return Enumerable.Empty<dynamic>().AsQueryable();

            return realm.Store.Table(type).Cast<dynamic>().ToArray().AsQueryable();
        }
    }
}
