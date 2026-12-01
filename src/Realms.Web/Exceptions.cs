using System;

namespace Realms.Exceptions
{
    public class RealmException : Exception
    {
        public RealmException(string message)
            : base(message)
        {
        }
    }

    public class RealmInvalidTransactionException : RealmException
    {
        public RealmInvalidTransactionException(string message)
            : base(message)
        {
        }
    }

    public class RealmInvalidObjectException : RealmException
    {
        public RealmInvalidObjectException(string message)
            : base(message)
        {
        }
    }

    public class RealmDuplicatePrimaryKeyValueException : RealmException
    {
        public RealmDuplicatePrimaryKeyValueException(string message)
            : base(message)
        {
        }
    }

    public class RealmObjectManagedByAnotherRealmException : RealmException
    {
        public RealmObjectManagedByAnotherRealmException(string message)
            : base(message)
        {
        }
    }

    public class RealmFileAccessErrorException : RealmException
    {
        public RealmFileAccessErrorException(string message)
            : base(message)
        {
        }
    }

    public class RealmMigrationNeededException : RealmException
    {
        public RealmMigrationNeededException(string message)
            : base(message)
        {
        }
    }
}
