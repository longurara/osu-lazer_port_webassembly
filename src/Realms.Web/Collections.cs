using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using Realms.Schema;

namespace Realms
{
    public delegate void NotificationCallbackDelegate<in T>(IRealmCollection<T> sender, ChangeSet? changes);

    public interface IRealmCollection<out T> : IReadOnlyList<T>, INotifyCollectionChanged, INotifyPropertyChanged
    {
        bool IsValid { get; }
        Realm Realm { get; }
        bool IsFrozen { get; }
        ObjectSchema? ObjectSchema { get; }
        IDisposable SubscribeForNotifications(NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null);
        IRealmCollection<T> Freeze();
    }

    public sealed class KeyPathsCollection
    {
    }

    public class ChangeSet
    {
        public int[] InsertedIndices { get; }
        public int[] ModifiedIndices { get; }
        public int[] NewModifiedIndices { get; }
        public int[] DeletedIndices { get; }
        public Move[] Moves { get; } = Array.Empty<Move>();
        public bool IsCleared { get; }

        internal ChangeSet(int[] inserted, int[] modified, int[] newModified, int[] deleted, bool cleared)
        {
            InsertedIndices = inserted;
            ModifiedIndices = modified;
            NewModifiedIndices = newModified;
            DeletedIndices = deleted;
            IsCleared = cleared;
        }

        public readonly struct Move
        {
            public int From { get; }
            public int To { get; }

            internal Move(int from, int to)
            {
                From = from;
                To = to;
            }
        }
    }

    /// <summary>
    /// A live query over a <see cref="RealmStore"/>. LINQ operators compose expressions which are evaluated
    /// against a snapshot of the store's tables each time the results are enumerated.
    /// </summary>
    internal sealed class RealmResults<T> : IRealmCollection<T>, IOrderedQueryable<T>
    {
        private readonly Realm realm;

        public Expression Expression { get; }

        public IQueryProvider Provider { get; }

        public Type ElementType => typeof(T);

        /// <summary>Creates the root query for all objects of <typeparamref name="T"/>.</summary>
        public RealmResults(Realm realm)
        {
            this.realm = realm;
            Provider = new RealmQueryProvider(realm);
            Expression = Expression.Constant(this);
        }

        public RealmResults(Realm realm, Expression expression)
        {
            this.realm = realm;
            Provider = new RealmQueryProvider(realm);
            Expression = expression;
        }

        internal bool IsRoot => Expression is ConstantExpression c && ReferenceEquals(c.Value, this);

        private List<T>? cached;
        private int cachedVersion = -1;

        /// <summary>
        /// Evaluates the query. Results are cached until the next commit, so indexed access/Count in loops stays cheap.
        /// Callers must not mutate the returned list.
        /// </summary>
        internal List<T> Evaluate()
        {
            var store = realm.Store;

            // Inside a write transaction, objects may be added/removed without a version bump yet: always re-evaluate.
            if (!store.InTransaction && cached != null && cachedVersion == store.Version)
                return cached;

            List<T> result;

            if (IsRoot)
                result = store.Snapshot<T>();
            else
            {
                var rewritten = RealmQueryProvider.Rewrite(realm, Expression);
                result = new EnumerableQuery<T>(rewritten).ToList();
            }

            if (!store.InTransaction)
            {
                cached = result;
                cachedVersion = store.Version;
            }

            return result;
        }

        public IEnumerator<T> GetEnumerator() => Evaluate().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public int Count => Evaluate().Count;

        public T this[int index] => Evaluate()[index];

        public bool IsValid => !realm.IsClosed;

        public Realm Realm => realm;

        public bool IsFrozen => false;

        public ObjectSchema? ObjectSchema => ObjectSchema.For(typeof(T));

        public IRealmCollection<T> Freeze() => new FrozenCollection<T>(realm, Evaluate());

        public IDisposable SubscribeForNotifications(NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null)
            => Subscription<T>.Create(realm, this, Evaluate, callback);

#pragma warning disable CS0067
        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067
    }

    internal sealed class RealmQueryProvider : IQueryProvider
    {
        private readonly Realm realm;

        public RealmQueryProvider(Realm realm)
        {
            this.realm = realm;
        }

        public IQueryable CreateQuery(Expression expression)
        {
            var elementType = expression.Type.GetGenericArguments().FirstOrDefault()
                              ?? throw new ArgumentException("Unsupported query expression.", nameof(expression));

            return (IQueryable)Activator.CreateInstance(typeof(RealmResults<>).MakeGenericType(elementType), realm, expression)!;
        }

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new RealmResults<TElement>(realm, expression);

        public object? Execute(Expression expression) => executeCore(expression);

        public TResult Execute<TResult>(Expression expression) => (TResult)executeCore(expression)!;

        private object? executeCore(Expression expression)
        {
            var rewritten = Rewrite(realm, expression);
            var lambda = Expression.Lambda(rewritten);
            return lambda.Compile(preferInterpretation: true).DynamicInvoke();
        }

        /// <summary>Replaces root <see cref="RealmResults{T}"/> constants with in-memory snapshots.</summary>
        public static Expression Rewrite(Realm realm, Expression expression) => new RootRewriter().Visit(expression);

        private sealed class RootRewriter : ExpressionVisitor
        {
            protected override Expression VisitConstant(ConstantExpression node)
            {
                if (node.Value != null && node.Type.IsGenericType && node.Type.GetGenericTypeDefinition() == typeof(RealmResults<>))
                {
                    var elementType = node.Type.GetGenericArguments()[0];
                    var method = typeof(RootRewriter).GetMethod(nameof(snapshot), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                                                     .MakeGenericMethod(elementType);
                    return Expression.Constant(method.Invoke(null, new[] { node.Value }), typeof(IQueryable<>).MakeGenericType(elementType));
                }

                return base.VisitConstant(node);
            }

            private static IQueryable<TElement> snapshot<TElement>(RealmResults<TElement> results) => results.Evaluate().AsQueryable();
        }
    }

    /// <summary>
    /// Delivers <see cref="ChangeSet"/>s to a callback after each commit, by diffing re-evaluated results.
    /// </summary>
    internal sealed class Subscription<T> : RealmStore.ISubscription
    {
        private readonly IRealmCollection<T> sender;
        private readonly Func<List<T>> evaluate;
        private readonly NotificationCallbackDelegate<T> callback;
        private readonly SynchronizationContext? context;

        private List<T> last = new List<T>();
        private bool disposed;

        private Subscription(IRealmCollection<T> sender, Func<List<T>> evaluate, NotificationCallbackDelegate<T> callback)
        {
            this.sender = sender;
            this.evaluate = evaluate;
            this.callback = callback;
            context = SynchronizationContext.Current;
        }

        public static IDisposable Create(Realm realm, IRealmCollection<T> sender, Func<List<T>> evaluate, NotificationCallbackDelegate<T> callback)
        {
            var subscription = new Subscription<T>(sender, evaluate, callback);
            var registration = realm.Store.Subscribe(subscription);

            // The real SDK always delivers an initial (null changes) notification asynchronously.
            subscription.post(() =>
            {
                subscription.last = subscription.evaluate();
                subscription.callback(subscription.sender, null);
            });

            return new DisposeAction(() =>
            {
                subscription.disposed = true;
                registration.Dispose();
            });
        }

        public void Deliver(IReadOnlyCollection<Type> touchedTypes, IReadOnlySet<RealmObjectBase> touchedObjects)
        {
            if (touchedTypes.Count == 0)
                return;

            post(() =>
            {
                var previous = last;
                var current = evaluate();

                var previousIndex = indexOf(previous);
                var currentIndex = indexOf(current);

                var deleted = new List<int>();
                var inserted = new List<int>();
                var modified = new List<int>();
                var newModified = new List<int>();

                for (int i = 0; i < previous.Count; i++)
                {
                    if (!currentIndex.ContainsKey(previous[i]!))
                        deleted.Add(i);
                }

                for (int i = 0; i < current.Count; i++)
                {
                    if (!previousIndex.TryGetValue(current[i]!, out int oldIndex))
                    {
                        inserted.Add(i);
                        continue;
                    }

                    if (current[i] is RealmObjectBase o && touchedObjects.Contains(o))
                    {
                        modified.Add(oldIndex);
                        newModified.Add(i);
                    }
                }

                last = current;

                if (deleted.Count == 0 && inserted.Count == 0 && modified.Count == 0)
                    return;

                callback(sender, new ChangeSet(inserted.ToArray(), modified.ToArray(), newModified.ToArray(), deleted.ToArray(), current.Count == 0 && previous.Count > 0));
            });
        }

        private static Dictionary<object, int> indexOf(List<T> items)
        {
            var map = new Dictionary<object, int>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            for (int i = 0; i < items.Count; i++)
                map.TryAdd(items[i]!, i);
            return map;
        }

        private void post(Action action)
        {
            if (context != null)
            {
                context.Post(_ =>
                {
                    if (!disposed)
                        action();
                }, null);
            }
            else if (!disposed)
            {
                action();
            }
        }
    }

    internal sealed class FrozenCollection<T> : IRealmCollection<T>
    {
        private readonly List<T> items;

        public FrozenCollection(Realm realm, List<T> items)
        {
            Realm = realm;
            this.items = items;
        }

        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public int Count => items.Count;
        public T this[int index] => items[index];
        public bool IsValid => true;
        public Realm Realm { get; }
        public bool IsFrozen => true;
        public ObjectSchema? ObjectSchema => ObjectSchema.For(typeof(T));
        public IDisposable SubscribeForNotifications(NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null) => new DisposeAction(() => { });
        public IRealmCollection<T> Freeze() => this;

#pragma warning disable CS0067
        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067
    }

    /// <summary>
    /// Wraps a list property of a managed object so it can be observed like a query.
    /// </summary>
    internal sealed class ListCollection<T> : IRealmCollection<T>
    {
        private readonly IList<T> list;

        public ListCollection(Realm realm, IList<T> list)
        {
            Realm = realm;
            this.list = list;
        }

        private List<T> snapshot() => list.ToList();

        public IEnumerator<T> GetEnumerator() => snapshot().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public int Count => list.Count;
        public T this[int index] => list[index];
        public bool IsValid => true;
        public Realm Realm { get; }
        public bool IsFrozen => false;
        public ObjectSchema? ObjectSchema => ObjectSchema.For(typeof(T));
        public IDisposable SubscribeForNotifications(NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null)
            => Subscription<T>.Create(Realm, this, snapshot, callback);
        public IRealmCollection<T> Freeze() => new FrozenCollection<T>(Realm, snapshot());

#pragma warning disable CS0067
        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067
    }

    internal sealed class DisposeAction : IDisposable
    {
        private Action? action;

        public DisposeAction(Action action)
        {
            this.action = action;
        }

        public void Dispose()
        {
            action?.Invoke();
            action = null;
        }
    }

    /// <summary>
    /// An argument to a string query (<see cref="CollectionExtensions.Filter{T}(IQueryable{T}, string, QueryArgument[])"/>).
    /// </summary>
    public readonly struct QueryArgument
    {
        public object? Value { get; }

        private QueryArgument(object? value)
        {
            Value = value;
        }

        public static implicit operator QueryArgument(string? v) => new QueryArgument(v);
        public static implicit operator QueryArgument(int v) => new QueryArgument(v);
        public static implicit operator QueryArgument(int? v) => new QueryArgument(v);
        public static implicit operator QueryArgument(long v) => new QueryArgument(v);
        public static implicit operator QueryArgument(long? v) => new QueryArgument(v);
        public static implicit operator QueryArgument(double v) => new QueryArgument(v);
        public static implicit operator QueryArgument(float v) => new QueryArgument(v);
        public static implicit operator QueryArgument(bool v) => new QueryArgument(v);
        public static implicit operator QueryArgument(Guid v) => new QueryArgument(v);
        public static implicit operator QueryArgument(Guid? v) => new QueryArgument(v);
        public static implicit operator QueryArgument(DateTimeOffset v) => new QueryArgument(v);
        public static implicit operator QueryArgument(DateTimeOffset? v) => new QueryArgument(v);
        public static implicit operator QueryArgument(RealmObjectBase? v) => new QueryArgument(v);
    }

    public static class CollectionExtensions
    {
        public static IRealmCollection<T> AsRealmCollection<T>(this IQueryable<T> query)
            => query as IRealmCollection<T> ?? throw new ArgumentException("Query must originate from Realm.All<T>()", nameof(query));

        public static IRealmCollection<T> AsRealmCollection<T>(this IList<T> list)
            where T : IRealmObjectBase
            => new ListCollection<T>(ownerRealm(list), list);

        public static IQueryable<T> AsRealmQueryable<T>(this IList<T> list)
            where T : IRealmObjectBase
            => list.ToList().AsQueryable();

        public static IDisposable SubscribeForNotifications<T>(this IQueryable<T> results, NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null)
            => results.AsRealmCollection().SubscribeForNotifications(callback, keyPaths);

        public static IDisposable SubscribeForNotifications<T>(this IList<T> results, NotificationCallbackDelegate<T> callback, KeyPathsCollection? keyPaths = null)
            where T : IRealmObjectBase
            => results.AsRealmCollection().SubscribeForNotifications(callback, keyPaths);

        public static IQueryable<T> Filter<T>(this IQueryable<T> query, string predicate, params QueryArgument[] arguments)
        {
            var filter = Rql.Compile<T>(predicate, arguments.Select(a => a.Value).ToArray());
            return query.Where(filter);
        }

        public static IQueryable<T> Filter<T>(this IList<T> list, string predicate, params QueryArgument[] arguments)
            where T : IRealmObjectBase
            => list.AsQueryable().Filter(predicate, arguments);

        public static IOrderedQueryable<T> OrderBy<T>(this IQueryable<T> query, string sort)
            => throw new NotSupportedException("String sort descriptors are not supported by the web Realm shim.");

        private static Realm ownerRealm<T>(IList<T> list)
        {
            foreach (var item in list)
            {
                if (item is RealmObjectBase { Realm: { } realm })
                    return realm;
            }

            throw new InvalidOperationException("Cannot observe a list that is not owned by a managed object.");
        }
    }
}
