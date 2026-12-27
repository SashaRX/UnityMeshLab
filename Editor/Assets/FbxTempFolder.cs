// FbxTempFolder.cs — the project folder of the copies a save imports and deletes.
//
// A copy has to stand in the project to be imported, and deleting it is a refresh of the asset database, as making its
// folder is. While a save holds the folder, neither is done on its own: a copy that was read waits, and goes in the
// pass of the next import (another copy's, or the written file's own). What still waits goes with the last hold.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal static class FbxTempFolder
    {
        internal const string Folder = "Assets/__MeshLabTemp";
        const string MetaSuffix = ".meta";

        static int holds;
        // Copies already read, still in the project.
        static readonly HashSet<string> spent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether <paramref name="assetPath"/> is the folder or a copy in it.</summary>
        internal static bool Contains(string assetPath)
            => !string.IsNullOrEmpty(assetPath) && (assetPath == Folder || assetPath.StartsWith(Folder + "/", StringComparison.Ordinal));

        /// <summary>A path for a new copy; <paramref name="kind"/> says what it is for.</summary>
        internal static string NewPath(string kind) => $"{Folder}/{kind}_{Guid.NewGuid():N}.fbx";

        /// <summary>The folder on disk, for a copy to be written into. The database hears of it with the copy's import.</summary>
        internal static void MakeOnDisk() => Directory.CreateDirectory(Path.GetFullPath(Folder));

        /// <summary>Keeps the folder, and the copies already read, until disposed: a save imports several one after another.</summary>
        internal static IDisposable Hold()
        {
            // Claim the hold before deleting assets, since their callbacks may start a nested save.
            if (++holds == 1)
            {
                try { SweepInterruptedSave(); }
                catch { holds--; throw; }
            }
            return new Held();
        }

        static void SweepInterruptedSave()
        {
            string full = Path.GetFullPath(Folder);
            if (!Directory.Exists(full)) return;
            OnDisk(() =>
            {
                foreach (string file in Directory.EnumerateFiles(full))
                {
                    string name = CopyName(file);
                    if (IsCopy(name)) spent.Add(Folder + "/" + name);
                }
            });
            DeleteSpent();
        }

        static string CopyName(string file)
        {
            string name = Path.GetFileName(file);
            return name.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase)
                ? name.Substring(0, name.Length - MetaSuffix.Length) : name;
        }

        // A crashed editor can leave a copy or just its meta. An unrelated asset is never ours to remove.
        static bool IsCopy(string name)
        {
            if (!name.EndsWith(".fbx", StringComparison.Ordinal)) return false;
            string stem = Path.GetFileNameWithoutExtension(name);
            int cut = stem.LastIndexOf('_');
            return cut > 0 && (stem.Substring(0, cut) is "corner_tags" or "uv1_baseline" or "edited_copy" or "trial")
                && Guid.TryParseExact(stem.Substring(cut + 1), "N", out _);
        }

        sealed class Held : IDisposable
        {
            bool released;
            public void Dispose()
            {
                if (released) return;
                released = true;
                Release();
            }

            static void Release()
            {
                holds--;
                if (holds == 0) DeleteSpent();
            }
        }

        /// <summary>The copy at <paramref name="assetPath"/> was read (or never imported): it goes with the next pass, or now when no save holds the folder.</summary>
        internal static void Drop(string assetPath)
        {
            spent.Add(assetPath);
            if (holds == 0) DeleteSpent();
        }

        /// <summary>
        /// Deletes the copies already read, and the folder with the last of them. Inside a pass of the asset database
        /// (<see cref="ModelImportPass.Run"/>) it costs no refresh of its own.
        /// </summary>
        internal static void DeleteSpent()
        {
            if (HoldsOnlySpent()) DeleteFolder();
            else foreach (string path in spent.ToArray()) Delete(path);
            // One that could not be deleted is tried again with the next import.
            spent.RemoveWhere(path => !File.Exists(Path.GetFullPath(path)) && !File.Exists(Path.GetFullPath(path + MetaSuffix)));
        }

        // Nothing in the folder but copies already read and their .meta files; true for an empty one or none.
        static bool HoldsOnlySpent()
        {
            string full = Path.GetFullPath(Folder);
            if (!Directory.Exists(full)) return true;
            // A folder that cannot be read is taken as one that holds more: no import waits for it.
            bool only = false;
            OnDisk(() => only = Directory.EnumerateFileSystemEntries(full).All(file =>
            {
                if (Directory.Exists(file)) return false;
                return spent.Contains(Folder + "/" + CopyName(file));
            }));
            return only;
        }

        // Not known to the database when no copy was ever imported: a plain folder.
        static void DeleteFolder()
        {
            if (AssetDatabase.IsValidFolder(Folder) && AssetDatabase.DeleteAsset(Folder)) return;
            string full = Path.GetFullPath(Folder);
            OnDisk(() =>
            {
                if (Directory.Exists(full)) Directory.Delete(full, true);
                File.Delete(full + MetaSuffix);
            });
        }

        // A copy that failed before its import is a plain file the database does not know.
        static void Delete(string assetPath)
        {
            if (AssetDatabase.DeleteAsset(assetPath)) return;
            OnDisk(() =>
            {
                File.Delete(Path.GetFullPath(assetPath));
                File.Delete(Path.GetFullPath(assetPath + MetaSuffix));
            });
        }

        // A copy another program holds open stays, and never stops the import it was to go with; the next save removes it (Hold).
        static void OnDisk(Action work)
        {
            try { work(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[FBX Export] The temporary copies in '{Folder}' could not be cleared: {ex.Message}");
            }
        }
    }
}
