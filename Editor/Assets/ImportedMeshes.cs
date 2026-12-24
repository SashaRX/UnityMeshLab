// ImportedMeshes.cs — the meshes of imported files, found again after an import by what named them before it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// An import may recreate a model's meshes: a reference held from before it is then to a mesh that is gone. Its file,
    /// local id and name find the one that took its place. Each file is loaded once for all its questions, so keep one of
    /// these for a pass over many meshes, and no longer: after another import it answers with what is gone.
    /// </summary>
    internal sealed class ImportedMeshes
    {
        sealed class File
        {
            internal readonly Dictionary<long, Mesh> byId = new Dictionary<long, Mesh>();
            // Null for a name several meshes of the file share: it tells none of them.
            internal readonly Dictionary<string, Mesh> byName = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        }

        readonly Dictionary<string, File> files = new Dictionary<string, File>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The mesh sub-asset of <paramref name="assetPath"/> with <paramref name="localId"/> (0 for one not known), else the
        /// one of that <paramref name="name"/> when the file has exactly one, else null. Importers can regenerate the ids of a
        /// model's meshes; the name then settles it when it is unique in the file.
        /// </summary>
        internal Mesh Find(string assetPath, long localId, string name)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            if (!files.TryGetValue(assetPath, out var file))
            {
                file = Read(assetPath);
                files.Add(assetPath, file);
            }
            if (localId != 0 && file.byId.TryGetValue(localId, out var mesh)) return mesh;
            return name != null && file.byName.TryGetValue(name, out mesh) ? mesh : null;
        }

        static File Read(string assetPath)
        {
            var file = new File();
            foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<Mesh>())
            {
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string _, out long id) && !file.byId.ContainsKey(id)) file.byId.Add(id, mesh);
                file.byName[mesh.name] = file.byName.ContainsKey(mesh.name) ? null : mesh;
            }
            return file;
        }
    }
}
