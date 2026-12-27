// SessionIds.cs — the numbers Mesh Lab knows objects and scenes by within one editor session. Caches, pivot and probe
// drafts and the records of the commands hold them as int. Up to Unity 6.3 the number is Unity's own instance id or
// scene handle. Unity 6.4 names an object by a 64-bit EntityId and a scene by a SceneHandle, and later versions refuse
// every call that takes or gives an int: there an object or a scene gets the next free number when it is first asked for.
// The numbers last as long as Unity's own: over a reload of the scripts (SessionState), until the editor is closed. Each
// session counts from a random one, so a number an earlier session left in a file (the record of a preview) is nobody's.

using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_6000_4_OR_NEWER
using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.Collections;
using Object = UnityEngine.Object;
#endif

namespace SashaRX.MeshLab
{
    internal static class SessionIds
    {
#if UNITY_6000_4_OR_NEWER
        static readonly Table Objects = new Table("SashaRX.UnityMeshLab.SessionIds.Objects");
        static readonly Table Scenes = new Table("SashaRX.UnityMeshLab.SessionIds.Scenes");

        // On load also because the tables read SessionState, which only the main thread may do.
        [InitializeOnLoadMethod]
        static void KeepOverReloads() => AssemblyReloadEvents.beforeAssemblyReload += () =>
        {
            Objects.Keep();
            Scenes.Keep();
        };

        static int Number(EntityId id) => Objects.Number(EntityId.ToULong(id));

        /// <summary>The number of an object, also of one that is destroyed.</summary>
        internal static int SessionId(this Object of) => Number(of.GetEntityId());
        internal static int SessionId(this Scene of) => Scenes.Number(of.handle.GetRawData());
        internal static int SessionId(this ChangeGameObjectOrComponentPropertiesEventArgs of) => Number(of.entityId);
        internal static int SessionId(this ChangeGameObjectStructureEventArgs of) => Number(of.entityId);
        internal static int SessionId(this ChangeGameObjectStructureHierarchyEventArgs of) => Number(of.entityId);
        internal static int SessionId(this CreateGameObjectHierarchyEventArgs of) => Number(of.entityId);
        internal static int SessionId(this DestroyGameObjectHierarchyEventArgs of) => Number(of.entityId);
        internal static int SessionId(this ChangeAssetObjectPropertiesEventArgs of) => Number(of.entityId);
        internal static int SessionId(this ChangeGameObjectParentEventArgs of) => Number(of.entityId);

        /// <summary>The number of the object a property refers to: 0 for none, not 0 for one that is missing.</summary>
        internal static int ReferenceId(this SerializedProperty of) => Number(of.objectReferenceEntityIdValue);

        /// <summary>Unity's own id of a number: none for 0 and for a number never given.</summary>
        internal static EntityId UnityId(int number) => EntityId.FromULong(Objects.Id(number));

        /// <summary>The object of a number: null where there is no id, and for an object that is gone.</summary>
        internal static Object ToObject(int number) => EditorUtility.EntityIdToObject(UnityId(number));

        internal static int PreviousParentId(this ChangeGameObjectParentEventArgs of) => Number(of.previousParentEntityId);
        internal static Updated UpdatedIds(this UpdatePrefabInstancesEventArgs of) => new Updated(of.entityIds);

        /// <summary>The numbers of the prefab instances of one change, read one at a time: a change can name thousands.</summary>
        internal readonly struct Updated
        {
            readonly NativeArray<EntityId>.ReadOnly ids;
            internal Updated(NativeArray<EntityId>.ReadOnly ids) => this.ids = ids;
            internal int Length => ids.Length;
            internal int this[int at] => Number(ids[at]);
        }

        /// <summary>Unity's 64-bit ids by the number they were given; 0 is no id.</summary>
        internal sealed class Table
        {
            readonly string key;
            /// <summary>The number of the first id.</summary>
            readonly int first;
            readonly List<ulong> ids = new List<ulong>();
            readonly Dictionary<ulong, int> numbers = new Dictionary<ulong, int>();
            bool kept;

            /// <summary>The table as it was last kept in this editor session under <paramref name="key"/>.</summary>
            internal Table(string key)
            {
                this.key = key;
                first = SessionState.GetInt(FirstKey, 0);
                if (first == 0) first = 1 + (Guid.NewGuid().GetHashCode() & 0x3FFFFFFF);
                byte[] whole = Convert.FromBase64String(SessionState.GetString(key, ""));
                for (int at = 0; at < whole.Length; at += sizeof(ulong)) Add(BitConverter.ToUInt64(whole, at));
                for (int at = 0, late = Late; at < late; at++) Add(ulong.Parse(SessionState.GetString(LateKey(at), "0"), CultureInfo.InvariantCulture));
            }

            internal int Number(ulong id)
            {
                if (id == 0) return 0;
                if (numbers.TryGetValue(id, out int number)) return number;
                number = Add(id);
                if (kept) KeepLate(id);
                return number;
            }

            internal ulong Id(int number) => number >= first && number - first < ids.Count ? ids[number - first] : 0;

            /// <summary>Stores the table for the next reload of the scripts, and from then on each id that is still numbered.</summary>
            internal void Keep()
            {
                var whole = new byte[ids.Count * sizeof(ulong)];
                Buffer.BlockCopy(ids.ToArray(), 0, whole, 0, whole.Length);
                SessionState.SetString(key, Convert.ToBase64String(whole));
                SessionState.SetInt(FirstKey, first);
                for (int at = Late - 1; at >= 0; at--) SessionState.EraseString(LateKey(at));
                Late = 0;
                kept = true;
            }

            // Windows and other handlers ask for numbers after the table was kept, thousands where a tab lets go of a whole
            // level: each id is stored by itself, never the table again.
            void KeepLate(ulong id)
            {
                int at = Late;
                SessionState.SetString(LateKey(at), id.ToString(CultureInfo.InvariantCulture));
                Late = at + 1;
            }

            /// <summary>How many ids are stored by themselves, after those of the whole table.</summary>
            int Late
            {
                get => SessionState.GetInt(key + ".Late", 0);
                set => SessionState.SetInt(key + ".Late", value);
            }

            string LateKey(int at) => key + ".Late." + at.ToString(CultureInfo.InvariantCulture);
            string FirstKey => key + ".First";

            int Add(ulong id)
            {
                ids.Add(id);
                return numbers[id] = first + ids.Count - 1;
            }
        }
#else
        internal static int SessionId(this Object of) => of.GetInstanceID();
        internal static int SessionId(this Scene of) => of.handle;
        internal static int SessionId(this ChangeGameObjectOrComponentPropertiesEventArgs of) => of.instanceId;
        internal static int SessionId(this ChangeGameObjectStructureEventArgs of) => of.instanceId;
        internal static int SessionId(this ChangeGameObjectStructureHierarchyEventArgs of) => of.instanceId;
        internal static int SessionId(this CreateGameObjectHierarchyEventArgs of) => of.instanceId;
        internal static int SessionId(this DestroyGameObjectHierarchyEventArgs of) => of.instanceId;
        internal static int SessionId(this ChangeAssetObjectPropertiesEventArgs of) => of.instanceId;
        internal static int SessionId(this ChangeGameObjectParentEventArgs of) => of.instanceId;

        internal static int ReferenceId(this SerializedProperty of) => of.objectReferenceInstanceIDValue;
        internal static int UnityId(int number) => number;
        internal static Object ToObject(int number) => EditorUtility.InstanceIDToObject(number);
        internal static int PreviousParentId(this ChangeGameObjectParentEventArgs of) => of.previousParentInstanceId;
        internal static Unity.Collections.NativeArray<int>.ReadOnly UpdatedIds(this UpdatePrefabInstancesEventArgs of) => of.instanceIds;
#endif
    }
}
