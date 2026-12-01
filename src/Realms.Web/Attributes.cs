using System;

namespace Realms
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class PrimaryKeyAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class IgnoredAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class IndexedAttribute : Attribute
    {
        public IndexedAttribute()
        {
        }

        public IndexedAttribute(IndexType type)
        {
        }
    }

    public enum IndexType
    {
        None,
        General,
        FullText,
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class RequiredAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
    public sealed class MapToAttribute : Attribute
    {
        public string Mapping { get; }

        public MapToAttribute(string mapping)
        {
            Mapping = mapping;
        }
    }

    /// <summary>
    /// Marks a get-only <c>IQueryable&lt;T&gt;</c> property as the inverse of a link property on <c>T</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class BacklinkAttribute : Attribute
    {
        public string Property { get; }

        public BacklinkAttribute(string property)
        {
            Property = property;
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ExplicitAttribute : Attribute
    {
    }
}
