// MeshInstances.cs — Renderers showing copies of one FBX mesh.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Copies of one FBX mesh. Unity imports a mesh that several nodes instance once per
    /// node, every copy under the mesh's name, while the file keeps one mesh: all copies
    /// can take only one edit. The pipeline processes one copy and gives its result to the others.
    /// </summary>
    internal static class MeshInstances
    {
        /// <summary>
        /// The included entries that copy another, each with the entry it copies: a mesh of the
        /// same asset, under the same name, with the same baseline content. The copied entry is
        /// in the source LOD when one of them is, else in the lowest LOD; entry order breaks ties.
        /// </summary>
        internal static Dictionary<MeshEntry, MeshEntry> Copies(IEnumerable<MeshEntry> entries, int sourceLod)
            => Copies(entries, sourceLod, AssetDatabase.GetAssetPath);

        internal static Dictionary<MeshEntry, MeshEntry> Copies(IEnumerable<MeshEntry> entries, int sourceLod, Func<Mesh, string> assetPath)
        {
            var copies = new Dictionary<MeshEntry, MeshEntry>();
            var named = entries.Where(e => e != null && e.include && e.fbxMesh != null && e.Baseline != null)
                .GroupBy(e => (path: assetPath(e.fbxMesh), name: e.fbxMesh.name))
                .Where(g => !string.IsNullOrEmpty(g.Key.path) && g.Skip(1).Any());
            foreach (var group in named)
            {
                var first = new Dictionary<string, MeshEntry>(StringComparer.Ordinal);
                foreach (var e in group.OrderBy(e => e.lodIndex == sourceLod ? -1 : e.lodIndex))
                {
                    string content = Content(e.Baseline);
                    if (content == null) continue;
                    if (first.TryGetValue(content, out var copied)) copies[e] = copied;
                    else first[content] = e;
                }
            }
            return copies;
        }

        /// <summary>
        /// The entries a save takes (<see cref="MeshEntry.TakenBySave"/>), without the copies of a mesh that are not ticked
        /// and hold an older UV2 of it: the file keeps one mesh for all of them, and the UV2 made last goes into it. One with
        /// an edit of another channel stays, for the save to refuse.
        /// </summary>
        internal static List<MeshEntry> SaveTakes(IEnumerable<MeshEntry> entries)
        {
            var taken = entries.Where(e => e != null && e.TakenBySave).ToList();
            var made = MadeByMesh(taken);
            taken.RemoveAll(e => !e.include && GivesWay(e, made));
            return taken;
        }

        /// <summary>
        /// The ticked entries of <paramref name="saved"/> with an older UV2 than another copy of their mesh, as after a tick
        /// taken off for a run and put back. Their object is still saved (its materials), its UV2 is not. One with faces
        /// edited in the scene is none of them: a save takes those with its own result, or refuses.
        /// </summary>
        internal static HashSet<MeshEntry> WithOlderUv2(IReadOnlyCollection<MeshEntry> saved)
        {
            var made = MadeByMesh(saved.Where(e => e.sceneEditMesh == null));
            return new HashSet<MeshEntry>(saved.Where(e => e.include && e.HasNewUv2 && e.sceneEditMesh == null && GivesWay(e, made)));
        }

        /// <summary>
        /// The entries of <paramref name="saved"/> with no new UV2 or an older one whose mesh has a newer one from another
        /// entry: a sidecar keeps one UV2 for a mesh of the file, and theirs would take its place in it.
        /// </summary>
        internal static HashSet<MeshEntry> WithoutPlaceInSidecar(IEnumerable<MeshEntry> saved)
        {
            var named = saved.Where(e => e != null && e.fbxMesh != null).ToList();
            var made = MadeByMesh(named);
            return new HashSet<MeshEntry>(named.Where(e => made[InFile(e)].Any(other => IsNewer(other, e))));
        }

        // The entries with a new UV2, by the mesh of the file they show.
        static ILookup<(string file, string name), MeshEntry> MadeByMesh(IEnumerable<MeshEntry> entries) =>
            entries.Where(e => e.HasNewUv2 && e.fbxMesh != null).ToLookup(InFile);

        // A copy holds a newer UV2, and the entry nothing else that would be left out with its own.
        static bool GivesWay(MeshEntry e, ILookup<(string file, string name), MeshEntry> made) =>
            e.fbxMesh != null && (e.writtenChannels & ~FbxExportIntent.UV1) == FbxExportIntent.None
            && made[InFile(e)].Any(other => IsNewer(other, e) && SameContent(other.fbxMesh, e.fbxMesh));

        // No new UV2 is the oldest: one only tried on the model was made before any that is not saved yet. Of one run's
        // results the ticked entry's counts, since a stage run on its own afterwards takes the ticked ones alone.
        static bool IsNewer(MeshEntry made, MeshEntry than) => !than.HasNewUv2 || made.uv2Run > than.uv2Run
            || (made.uv2Run == than.uv2Run && made.include && !than.include);

        // The mesh as its file knows it; a part of a split that is not saved yet is of the file its node came from.
        static (string file, string name) InFile(MeshEntry e)
        {
            string file = AssetDatabase.GetAssetPath(e.fbxMesh);
            return (string.IsNullOrEmpty(file) ? MeshSplitRecords.FileOf(e.fbxMesh) ?? "" : file, e.fbxMesh.name);
        }

        /// <summary>True when both meshes store the same content (<see cref="MeshAccess.Fingerprint"/>), false when either cannot be read.</summary>
        internal static bool SameContent(Mesh a, Mesh b)
        {
            string content = Content(a);
            return content != null && content == Content(b);
        }

        static string Content(Mesh mesh)
        {
            var fingerprint = MeshAccess.Fingerprint(mesh);
            return fingerprint == null ? null : Convert.ToBase64String(fingerprint);
        }
    }
}
