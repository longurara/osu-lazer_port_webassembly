using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Realms.Schema;

namespace Realms
{
    public interface IRealmObjectBase
    {
        Realm? Realm { get; }
        bool IsManaged { get; }
        bool IsValid { get; }
        bool IsFrozen { get; }
        ObjectSchema? ObjectSchema { get; }
        DynamicObjectApi DynamicApi { get; }
    }

    public interface IRealmObject : IRealmObjectBase
    {
    }

    public interface IEmbeddedObject : IRealmObjectBase
    {
    }

    public interface IAsymmetricObject : IRealmObjectBase
    {
    }

    /// <summary>
    /// Base for all stored objects. Unlike the real SDK, properties are plain CLR properties: managed objects
    /// live in the in-memory <see cref="RealmStore"/> and are mutated directly (inside write transactions).
    /// </summary>
    public abstract class RealmObjectBase : IRealmObjectBase, INotifyPropertyChanged
    {
        internal RealmStore? Store;
        internal bool Deleted;

        [Ignored]
        public Realm? Realm => Store?.Owner;

        [Ignored]
        public bool IsManaged => Store != null;

        [Ignored]
        public bool IsValid => !Deleted;

        [Ignored]
        public bool IsFrozen => false;

        [Ignored]
        public ObjectSchema? ObjectSchema => ObjectSchema.For(GetType());

        [Ignored]
        public DynamicObjectApi DynamicApi => new DynamicObjectApi(this);

        [Ignored]
        public int BacklinksCount => Store?.CountBacklinks(this) ?? 0;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        protected virtual void OnManaged()
        {
        }

        internal void NotifyManaged() => OnManaged();

        /// <summary>
        /// Resolves a <see cref="BacklinkAttribute"/> property: all objects of <typeparamref name="T"/> whose
        /// <paramref name="linkProperty"/> points at this object.
        /// </summary>
        protected IQueryable<T> GetBacklinks<T>(string linkProperty)
            where T : IRealmObjectBase
        {
            if (Store == null)
                return Enumerable.Empty<T>().AsQueryable();

            return Store.Backlinks<T>(this, linkProperty);
        }

        /// <summary>Public form of <see cref="GetBacklinks{T}"/> for model code compiled against this shim.</summary>
        public IQueryable<T> Backlinks<T>(string linkProperty)
            where T : IRealmObjectBase => GetBacklinks<T>(linkProperty);

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
    }

    public class RealmObject : RealmObjectBase, IRealmObject
    {
    }

    public class EmbeddedObject : RealmObjectBase, IEmbeddedObject
    {
        [Ignored]
        public IRealmObjectBase? Parent => Store?.FindParent(this);
    }

    public class AsymmetricObject : RealmObjectBase, IAsymmetricObject
    {
    }

    /// <summary>
    /// Minimal stand-in for the dynamic API (only used by osu! migrations, which never run on the web).
    /// </summary>
    public readonly struct DynamicObjectApi
    {
        private readonly RealmObjectBase obj;

        internal DynamicObjectApi(RealmObjectBase obj)
        {
            this.obj = obj;
        }

        public T Get<T>(string propertyName)
        {
            var prop = obj.GetType().GetProperty(propertyName) ?? throw new MissingMemberException(obj.GetType().Name, propertyName);
            return (T)prop.GetValue(obj)!;
        }

        public void Set<T>(string propertyName, T value)
        {
            var prop = obj.GetType().GetProperty(propertyName) ?? throw new MissingMemberException(obj.GetType().Name, propertyName);
            prop.SetValue(obj, value);
        }
    }
}
