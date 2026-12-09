// LodSourceReductions.cs — which reduced source level (LOD Gen's "Reduce LOD0") stands for which
// full mesh, so the next generation makes its levels from the full mesh again instead of from
// the reduced one, and a generation with the reduction off puts the full mesh back.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The full mesh behind each reduced source level. Kept as long as the scene edit it records
    /// (<see cref="SceneEditRegistry"/>): through a domain reload, until a scene load or an editor restart.
    /// </summary>
    sealed class LodSourceReductions : ScriptableSingleton<LodSourceReductions>
    {
        /// <summary>Links kept before those whose meshes are gone are dropped.</summary>
        const int Capacity = 256;

        [Serializable]
        sealed class Link
        {
            public Mesh reduced, full;
            /// <summary>The reduced mesh as it was made (<see cref="LodSourceCache.Stamp"/>): edited since, it is a source of its own.</summary>
            public string stamp;
        }

        [SerializeField] List<Link> links = new List<Link>();

        /// <summary>Records that <paramref name="reduced"/> was made from <paramref name="full"/>.</summary>
        internal static void Remember(Mesh reduced, Mesh full)
        {
            if (reduced == null || full == null) return;
            var all = instance.links;
            // A reduction of a reduction stands for the first full mesh.
            full = FullOf(full) ?? full;
            all.RemoveAll(link => link.reduced == reduced);
            if (all.Count >= Capacity) all.RemoveAll(link => !link.reduced || !link.full);
            all.Add(new Link { reduced = reduced, full = full, stamp = LodSourceCache.Stamp(reduced) });
        }

        /// <summary>
        /// Main thread: the full mesh <paramref name="mesh"/> was reduced from; null when it is no reduction, that mesh
        /// is gone, or the reduction was edited since it was made (Cleanup on it): then it is the source as it stands,
        /// and the link goes so the edit is never replaced by a reduction of the older full mesh.
        /// </summary>
        internal static Mesh FullOf(Mesh mesh)
        {
            if (mesh == null) return null;
            var link = instance.links.Find(candidate => candidate.reduced == mesh);
            if (link == null || !link.full) return null;
            if (link.stamp != LodSourceCache.Stamp(mesh))
            {
                instance.links.Remove(link);
                return null;
            }
            return link.full;
        }
    }
}
