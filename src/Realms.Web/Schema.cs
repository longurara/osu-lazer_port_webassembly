using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Realms.Schema
{
    public enum PropertyType
    {
        Int,
        Bool,
        String,
        Data,
        Date,
        Float,
        Double,
        Object,
        Guid,
        Other,
    }

    public sealed class Property
    {
        public string Name { get; }
        public PropertyType Type { get; }
        internal PropertyInfo Info { get; }

        internal Property(PropertyInfo info)
        {
            Info = info;
            Name = info.Name;
            Type = PropertyType.Other;
        }
    }

    public sealed class ObjectSchema : IEnumerable<Property>
    {
        private static readonly ConcurrentDictionary<Type, ObjectSchema> cache = new ConcurrentDictionary<Type, ObjectSchema>();

        public string Name { get; }

        internal Type Type { get; }

        private readonly Dictionary<string, Property> properties;

        private ObjectSchema(Type type)
        {
            Type = type;
            Name = type.GetCustomAttribute<MapToAttribute>()?.Mapping ?? type.Name;
            properties = TypeModel.For(type).Persisted.ToDictionary(p => p.Name, p => new Property(p));
        }

        public static ObjectSchema For(Type type) => cache.GetOrAdd(type, t => new ObjectSchema(t));

        public bool TryFindProperty(string name, out Property property) => properties.TryGetValue(name, out property!);

        public int Count => properties.Count;

        public IEnumerator<Property> GetEnumerator() => properties.Values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class RealmSchema : IEnumerable<ObjectSchema>
    {
        private readonly Dictionary<string, ObjectSchema> schemas;

        internal RealmSchema(IEnumerable<Type> types)
        {
            schemas = types.Select(ObjectSchema.For).GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First());
        }

        public bool TryFindObjectSchema(string name, out ObjectSchema schema) => schemas.TryGetValue(name, out schema!);

        public ObjectSchema? Find(string name) => schemas.GetValueOrDefault(name);

        public int Count => schemas.Count;

        public IEnumerator<ObjectSchema> GetEnumerator() => schemas.Values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

namespace Realms
{
    /// <summary>
    /// Cached reflection data about a stored type: which properties persist, which are links/lists, and the primary key.
    /// </summary>
    internal sealed class TypeModel
    {
        private static readonly ConcurrentDictionary<Type, TypeModel> cache = new ConcurrentDictionary<Type, TypeModel>();

        public static TypeModel For(Type type) => cache.GetOrAdd(type, t => new TypeModel(t));

        public readonly Type Type;
        public readonly PropertyInfo? PrimaryKey;

        /// <summary>Persisted properties (settable, or get-only collections).</summary>
        public readonly PropertyInfo[] Persisted;

        /// <summary>Single-object link properties.</summary>
        public readonly PropertyInfo[] Links;

        /// <summary>List properties whose element type is a stored object.</summary>
        public readonly PropertyInfo[] ObjectLists;

        public readonly bool IsEmbedded;

        private TypeModel(Type type)
        {
            Type = type;
            IsEmbedded = typeof(IEmbeddedObject).IsAssignableFrom(type);

            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                            .Where(p => p.GetIndexParameters().Length == 0)
                            .Where(p => p.GetCustomAttribute<IgnoredAttribute>() == null)
                            .Where(p => p.GetCustomAttribute<BacklinkAttribute>() == null)
                            .Where(p => p.DeclaringType != typeof(RealmObjectBase) && p.DeclaringType != typeof(EmbeddedObject))
                            .Where(p => p.CanWrite || IsList(p.PropertyType))
                            .ToArray();

            Persisted = props;
            PrimaryKey = props.FirstOrDefault(p => p.GetCustomAttribute<PrimaryKeyAttribute>() != null);
            Links = props.Where(p => IsStoredType(p.PropertyType)).ToArray();
            ObjectLists = props.Where(p => IsList(p.PropertyType) && IsStoredType(ListElementType(p.PropertyType)!)).ToArray();
        }

        public static bool IsStoredType(Type t) => typeof(RealmObjectBase).IsAssignableFrom(t);

        public static bool IsList(Type t) => ListElementType(t) != null;

        public static Type? ListElementType(Type t)
        {
            if (t == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(t))
                return null;

            var iface = t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IList<>)
                ? t
                : t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>));

            return iface?.GetGenericArguments()[0];
        }
    }
}
