// UvTransferTriedImports.cs — which models show a UV2 that no file holds: put on them for one import ("Try UV2 on the
// Model"), gone with the next import of the file, whoever makes it. Kept as long as the import itself, through a script
// reload and a restart of the editor, in the project's user settings: never in a file others get.
using System;
using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal sealed class UvTransferTriedImports : AssetPostprocessor
    {
        const string Key = "MeshLab.TriedUv2";
        // The imports of a try itself.
        static bool trying;
        // The models' GUIDs: a file moved in the project is not imported again.
        static HashSet<string> tried;

        static HashSet<string> Tried => tried ??= new HashSet<string>(
            (EditorUserSettings.GetConfigValue(Key) ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        /// <summary>The model file at <paramref name="path"/> shows a UV2 tried on it, saved nowhere.</summary>
        internal static bool Holds(string path) => Tried.Count > 0 && !string.IsNullOrEmpty(path) && Tried.Contains(AssetDatabase.AssetPathToGUID(path));

        /// <summary>Runs <paramref name="put"/>, the import that puts the UV2 on the models at <paramref name="paths"/>.</summary>
        internal static void Try(IEnumerable<string> paths, Action put)
        {
            foreach (string path in paths) Tried.Add(AssetDatabase.AssetPathToGUID(path));
            Keep();
            trying = true;
            try { put(); }
            finally { trying = false; }
        }

        internal static void Forget(IEnumerable<string> paths)
        {
            // Asked after every import of the project: most have no model tried.
            if (Tried.Count == 0) return;
            bool changed = false;
            foreach (string path in paths) changed |= Tried.Remove(AssetDatabase.AssetPathToGUID(path));
            if (changed) Keep();
        }

        static void Keep() => EditorUserSettings.SetConfigValue(Key, string.Join("|", Tried));

        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (!trying) Forget(importedAssets);
        }
    }
}
