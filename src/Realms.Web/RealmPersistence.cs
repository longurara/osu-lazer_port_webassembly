using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Realms
{
    /// <summary>
    /// Saves a store to <c>{DatabasePath}.json</c> (on the browser this sits on IDBFS, so it persists to IndexedDB) and loads it back.
    /// The whole object graph is written with reference preservation; only persisted properties (see <see cref="TypeModel"/>) are included.
    /// </summary>
    internal static class RealmPersistence
    {
        private const int format_version = 1;

        private static readonly TimeSpan save_delay = TimeSpan.FromSeconds(2);

        private static readonly Dictionary<RealmStore, Timer> pending = new Dictionary<RealmStore, Timer>();

        private static string fileFor(string databasePath) => databasePath + ".json";

        private static JsonSerializerSettings settings => new JsonSerializerSettings
        {
            ContractResolver = new PersistedPropertiesResolver(),
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            ReferenceLoopHandling = ReferenceLoopHandling.Serialize,
            TypeNameHandling = TypeNameHandling.Objects,
            ConstructorHandling = ConstructorHandling.AllowNonPublicDefaultConstructor,
            ObjectCreationHandling = ObjectCreationHandling.Reuse,
            SerializationBinder = new StoredTypesBinder(),
        };

        public static void Load(RealmStore store)
        {
            string file = fileFor(store.Config.DatabasePath);

            if (!File.Exists(file))
                return;

            try
            {
                var data = JsonConvert.DeserializeObject<StoreData>(File.ReadAllText(file), settings);

                if (data == null || data.FormatVersion != format_version || data.SchemaVersion != store.Config.SchemaVersion)
                {
                    Console.WriteLine($"[realm-web] Discarding {file}: format {data?.FormatVersion}/schema {data?.SchemaVersion}, expected {format_version}/{store.Config.SchemaVersion}.");
                    return;
                }

                store.RestoreLoaded(data.Objects.Where(o => o != null));
                Console.WriteLine($"[realm-web] Loaded {data.Objects.Count} objects from {file}.");
            }
            catch (Exception e)
            {
                Console.WriteLine($"[realm-web] Failed to load {file}, starting empty: {e}");
            }
        }

        public static void ScheduleSave(RealmStore store)
        {
            lock (pending)
            {
                if (pending.TryGetValue(store, out var existing))
                {
                    existing.Change(save_delay, Timeout.InfiniteTimeSpan);
                    return;
                }

                pending[store] = new Timer(_ => save(store), null, save_delay, Timeout.InfiniteTimeSpan);
            }
        }

        public static void Delete(string path)
        {
            string file = fileFor(path);

            if (File.Exists(file))
                File.Delete(file);
        }

        private static void save(RealmStore store)
        {
            lock (pending)
            {
                if (pending.Remove(store, out var timer))
                    timer.Dispose();
            }

            string file = fileFor(store.Config.DatabasePath);

            try
            {
                StoreData data;

                lock (store.SyncRoot)
                {
                    // Embedded objects are saved through their owners; everything else is a root.
                    var roots = store.Types
                                     .Where(t => !TypeModel.For(t).IsEmbedded)
                                     .SelectMany(t => store.Table(t))
                                     .ToList();

                    data = new StoreData
                    {
                        FormatVersion = format_version,
                        SchemaVersion = store.Config.SchemaVersion,
                        Objects = roots,
                    };
                }

                string json = JsonConvert.SerializeObject(data, settings);

                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string temp = file + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, file, true);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[realm-web] Failed to save {file}: {e}");
            }
        }

        private sealed class StoreData
        {
            public int FormatVersion { get; set; }
            public ulong SchemaVersion { get; set; }
            public List<RealmObjectBase> Objects { get; set; } = new List<RealmObjectBase>();
        }

        /// <summary>
        /// Serializes exactly the persisted properties of stored types (ignoring [JsonIgnore] etc. meant for other uses),
        /// including non-public setters.
        /// </summary>
        private sealed class PersistedPropertiesResolver : DefaultContractResolver
        {
            protected override IList<JsonProperty> CreateProperties(Type type, MemberSerialization memberSerialization)
            {
                if (!TypeModel.IsStoredType(type))
                    return base.CreateProperties(type, memberSerialization);

                var result = new List<JsonProperty>();

                foreach (var info in TypeModel.For(type).Persisted)
                {
                    var property = new JsonProperty
                    {
                        PropertyName = info.Name,
                        UnderlyingName = info.Name,
                        PropertyType = info.PropertyType,
                        DeclaringType = info.DeclaringType,
                        ValueProvider = new ReflectionValueProvider(info),
                        Readable = true,
                        Writable = info.GetSetMethod(true) != null,
                        Ignored = false,
                    };

                    // Get-only lists are filled in place.
                    if (!property.Writable && TypeModel.IsList(info.PropertyType))
                        property.ObjectCreationHandling = ObjectCreationHandling.Reuse;

                    result.Add(property);
                }

                return result;
            }

            protected override JsonObjectContract CreateObjectContract(Type objectType)
            {
                var contract = base.CreateObjectContract(objectType);

                if (TypeModel.IsStoredType(objectType))
                {
                    // Bypass any [JsonConstructor]/parameterised constructors meant for API models.
                    var ctor = objectType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);

                    if (ctor != null)
                    {
                        contract.OverrideCreator = null;
                        contract.DefaultCreator = () => ctor.Invoke(null);
                        contract.DefaultCreatorNonPublic = !ctor.IsPublic;
                    }
                }

                return contract;
            }
        }

        /// <summary>Only allows stored types (and BCL collections) to be named in "$type", for safety.</summary>
        private sealed class StoredTypesBinder : DefaultSerializationBinder
        {
            public override Type BindToType(string? assemblyName, string typeName)
            {
                var type = base.BindToType(assemblyName, typeName);

                if (!TypeModel.IsStoredType(type) && type.Assembly != typeof(object).Assembly && type != typeof(StoreData))
                    throw new JsonSerializationException($"Type {typeName} is not allowed in a Realm store file.");

                return type;
            }
        }
    }
}
