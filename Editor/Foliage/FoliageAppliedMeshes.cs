// FoliageAppliedMeshes.cs — which mesh of the model stands behind a copy that Apply to Scene put on an object.
// Read as the plant's own mesh, such a copy would pass its new normals for the old ones, and it is in no file
// a save could write into.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The model's mesh behind each copy Apply to Scene made. Kept through Undo and Redo and a domain reload,
    /// until a scene load or an editor restart.
    /// </summary>
    sealed class FoliageAppliedMeshes : ScriptableSingleton<FoliageAppliedMeshes>
    {
        /// <summary>Links kept before those whose meshes are gone are looked for and dropped.</summary>
        const int Capacity = 1024;

        [Serializable]
        sealed class Link
        {
            public Mesh applied, source;
            /// <summary>The copy as Apply made it: edited since, it is a mesh of its own, and an Undo of the edit makes it the copy again.</summary>
            public string content;
        }

        [SerializeField] List<Link> links = new List<Link>();
        [NonSerialized] Dictionary<int, Link> byCopy;
        [NonSerialized] int sweepAt;

        /// <summary>Records that <paramref name="applied"/> is a copy of the model's <paramref name="source"/> with new normals.</summary>
        internal static void Remember(Mesh applied, Mesh source)
        {
            if (!applied || !source) return;
            var kept = instance;
            if (kept.links.Count >= Math.Max(Capacity, kept.sweepAt))
            {
                kept.links.RemoveAll(link => !link.applied || !link.source);
                // The living ones stay however many they are; the next look waits until there are twice as many.
                kept.sweepAt = kept.links.Count * 2;
                kept.byCopy = null;
            }
            var made = new Link { applied = applied, source = source, content = FoliageTargetSnapshot.ContentFingerprint(applied).ToString() };
            kept.links.Add(made);
            kept.ByCopy()[applied.SessionId()] = made;
        }

        /// <summary>
        /// Main thread: the model's mesh behind <paramref name="shown"/> when that is a copy Apply to Scene made and
        /// nobody edited since; any other mesh is itself. <paramref name="contents"/>: the fingerprints of a check of many renderers.
        /// </summary>
        internal static Mesh ModelOf(Mesh shown, FoliageTargetSnapshot.MeshContents contents = null)
        {
            var kept = instance;
            if (kept.links.Count == 0 || !shown || EditorUtility.IsPersistent(shown)) return shown;
            if (!kept.ByCopy().TryGetValue(shown.SessionId(), out var link) || !link.source) return shown;
            return link.content == (contents ?? new FoliageTargetSnapshot.MeshContents()).Of(shown).ToString() ? link.source : shown;
        }

        Dictionary<int, Link> ByCopy()
        {
            if (byCopy != null) return byCopy;
            byCopy = new Dictionary<int, Link>();
            foreach (var link in links)
                if (!ReferenceEquals(link.applied, null)) byCopy[link.applied.SessionId()] = link;
            return byCopy;
        }
    }
}
