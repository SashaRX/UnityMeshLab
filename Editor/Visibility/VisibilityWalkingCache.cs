// VisibilityWalkingCache.cs — where the player walks, kept once read: the Visibility tab takes it again when it comes back,
// when a setting goes back to a value read before, and after a script reload or an editor restart, instead of reading the
// scenes again (a read builds NavMeshes and casts wall rays: seconds to minutes on a large level).
//
// Kept in memory by the settings the walking depends on (VisibilityWalking.Key) and, for saved scenes, under Library/ by
// the open scenes as they stand (their paths, saved files, baked NavMesh folders and which unsaved changes they hold) and
// the same settings. A change to the objects of the open scenes that touches where the player walks (ObjectChangeEvents,
// watched here always, also with the window closed; VisibilityWalkingChanges says which do: a collider, a NavMesh, a
// renderer reaching past the region built over, not a working mesh swapped in or a light), a scene opened, closed or
// created drops what was kept for the scenes as they were: the walking is read again only when something it is read from
// has changed, and the read then makes again only the tests near what changed (VisibilityWalkingMemo). A save keeps it: the scene's content is the same, under its new
// file. The files are read and written on a worker.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal static class VisibilityWalkingCache
    {
        // The most files kept: the oldest go first. As many walkings in memory, and no more than MostVertices together (a
        // triangle's three and their indices are 48 bytes: 128 MB): the ones longest not asked for go first, the last one
        // read always stays.
        internal const int MaxFiles = 12;
        const long MostVertices = 8L << 20;
        const int Magic = 0x4B4C5756; // "VWLK"
        // 4: parkour climbs onto a raised floor of the unwalkable part (VisibilityScene.UnwalkableClimb).
        const int Version = 4;

        static readonly Dictionary<string, VisibilityWalking> Memory = new Dictionary<string, VisibilityWalking>();
        // The keys of what Memory holds, the last asked for at the end.
        static readonly List<string> Order = new List<string>();
        static string folder;
        // Files of the scenes as they stand may be on disk (a put, a save, or since the editor started): a change looks for
        // them once, not on every edit.
        static bool filesMayHold = true;

        /// <summary>
        /// The renderers the Visibility tab turned on or off itself, with what of them bears on the view: such a change is no
        /// change to the scenes the walking is read from (VisibilityWalkingChanges.Touch, VisibilitySceneChanges). Set by the tab.
        /// </summary>
        internal static Dictionary<int, string> OwnToggles;

        // Every file read, write and delete in one line, in the order asked: a forget or a drop takes effect before a load
        // asked after it, and a write asked before a delete never comes back after it.
        static readonly object ChainGate = new object();
        static Task chain = Task.CompletedTask;

        /// <summary>
        /// Counts what kept walkings became of no use (a change, a scene opened or closed, a forget): a load started under
        /// an older count gives back what the scenes no longer are, and is not taken.
        /// </summary>
        internal static int Generation { get; private set; }

        /// <summary>Kept walkings are dropped (a change in the open scenes, a scene opened or closed): a count, for tests.</summary>
        internal static int Drops { get; private set; }

        /// <summary>Under Library/: editor data, not assets.</summary>
        internal static string Folder => folder ?? (folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/VisibilityWalking")));

        [InitializeOnLoadMethod]
        static void Watch()
        {
            _ = Folder;
            ObjectChangeEvents.changesPublished -= Changed;
            ObjectChangeEvents.changesPublished += Changed;
            EditorSceneManager.sceneOpened -= Opened;
            EditorSceneManager.sceneOpened += Opened;
            EditorSceneManager.sceneClosed -= Closed;
            EditorSceneManager.sceneClosed += Closed;
            EditorSceneManager.newSceneCreated -= Created;
            EditorSceneManager.newSceneCreated += Created;
            EditorSceneManager.sceneSaved -= Saved;
            EditorSceneManager.sceneSaved += Saved;
        }

        static void Changed(ref ObjectChangeEventStream stream)
        {
            if (stream.length == 0) return;
            // A mesh edited in memory is read again whatever its dirty count says: a save resets the count, and
            // SaveAssetIfDirty tells no AssetModificationProcessor (AssetSaves) and needs no import. Its read is only marked
            // out of date, so Touch here or in the tab still knows the walls were read from it.
            VisibilityWalkingChanges.ForgetEditedMeshes(ref stream);
            if (Memory.Count > 0 && VisibilityWalkingChanges.Touch(ref stream, OwnToggles, Memory.Values))
            {
                // What is on disk was kept for the scenes as they stood: with unsaved changes it would be taken back after a
                // reload, so it goes too.
                Drop(forgetFiles: true);
                return;
            }
            // Files of other settings may be on disk, their regions not known here: they go when the change may touch them
            // (what is in memory stands, and is written again at the next save).
            if (!filesMayHold || !othersMayHold || !VisibilityWalkingChanges.Touch(ref stream, OwnToggles, null)) return;
            if (Memory.Count == 0)
            {
                Drop(forgetFiles: true);
                return;
            }
            DiskDrops++;
            string stamp = ScenesStamp();
            if (stamp != null) DeleteStamp(stamp, new HashSet<string>(Memory.Keys.Select(key => FileOf(stamp, key)), StringComparer.Ordinal));
            // The memory's own files stay (filesMayHold: a later change that touches them deletes them); files of other
            // settings come back only with other scenes, or when one goes out of memory (Keep).
            othersMayHold = false;
        }

        // Files of settings not in memory may be on disk for the scenes as they stand.
        static bool othersMayHold = true;

        // Counts the files of other settings dropped while memory stood: a load started before is not taken.
        static int DiskDrops;

        static void Opened(Scene scene, OpenSceneMode mode)
        {
            // The changes it held unsaved, if any, were discarded.
            SessionState.EraseString(EditsKey + scene.path);
            if (mode == OpenSceneMode.Single) VisibilityWalls.ForgetMeshes();
            Drop(forgetFiles: false);
        }

        // One of several scenes: the collider meshes read for the others are still theirs.
        static void Closed(Scene scene) => Drop(forgetFiles: false);

        static void Created(Scene scene, NewSceneSetup setup, NewSceneMode mode)
        {
            if (mode == NewSceneMode.Single) VisibilityWalls.ForgetMeshes();
            Drop(forgetFiles: false);
        }

        // A save changes no object: what is kept in memory is kept on disk again under the scenes as they now stand.
        static void Saved(Scene scene)
        {
            // A save sets the dirty counts of what it wrote back to zero: a mesh read before is read again.
            VisibilityWalls.ForgetMeshes();
            if (Memory.Count == 0) return;
            VisibilityWalkingChanges.Saved(scene, Memory.Values);
            string stamp = ScenesStamp();
            if (stamp == null) return;
            foreach (var walking in Memory.Values.ToList())
                Write(stamp, walking);
        }

        // Drops the walkings kept; forgetFiles: also the files of the scenes as they stand now (the files of other scene
        // sets stay: their stamps differ).
        static void Drop(bool forgetFiles)
        {
            // Other scenes now (opened, closed): their own files may be on disk.
            if (!forgetFiles) filesMayHold = othersMayHold = true;
            bool files = forgetFiles && filesMayHold;
            Generation++;
            if (Memory.Count == 0 && !files) return;
            Drops++;
            if (files)
            {
                filesMayHold = false;
                // Every file of these scenes as they stand, for any settings: found by the stamp's hash.
                string stamp = ScenesStamp();
                if (stamp != null) DeleteStamp(stamp);
                ForgetEdits();
            }
            ForgetAll();
        }

        static void ForgetAll()
        {
            Memory.Clear();
            Order.Clear();
        }

        // Into memory, the walkings past its limits out of it.
        static void Keep(VisibilityWalking walking)
        {
            Memory[walking.key] = walking;
            Used(walking.key);
            long vertices = Memory.Values.Sum(kept => (long)kept.vertices.Length);
            while (Order.Count > 1 && (Order.Count > MaxFiles || vertices > MostVertices))
            {
                string oldest = Order[0];
                vertices -= Memory[oldest].vertices.Length;
                Order.RemoveAt(0);
                Memory.Remove(oldest);
                // Its file may be there still, and no change is held against its region any more.
                othersMayHold = true;
            }
        }

        // The key was asked for: it goes out of memory last.
        static void Used(string key)
        {
            Order.Remove(key);
            Order.Add(key);
        }

        /// <summary>The walking kept for these settings' key, in memory (main thread); null: none.</summary>
        internal static VisibilityWalking Find(string key)
        {
            RulesChanged();
            if (key == null || !Memory.TryGetValue(key, out var walking)) return null;
            Used(key);
            return walking;
        }

        /// <summary>A walking is kept in memory for these settings' key: only looked at, so that drawing can ask (main thread).</summary>
        internal static bool Holds(string key) => key != null && Memory.ContainsKey(key);

        /// <summary>
        /// The walking kept on disk for the open scenes as they stand and these settings' key, read on a worker; null when
        /// none is kept (or the scenes are unsaved). Started on the main thread.
        /// </summary>
        internal static Task<VisibilityWalking> Load(string key)
        {
            string stamp = ScenesStamp();
            if (stamp == null || key == null) return null;
            string path = FileOf(stamp, key);
            int drops = DiskDrops;
            return InLine(() =>
            {
                if (!File.Exists(path)) return null;
                try
                {
                    var read = ReadFile(path, stamp, key);
                    if (read != null) read.diskDrops = drops;
                    return read;
                }
                catch (Exception error)
                {
                    UvtLog.Warn($"Visibility: the places kept in {path} could not be read ({error.Message}); they are read from the scenes again.");
                    return null;
                }
            });
        }

        /// <summary>
        /// Takes a walking a load gave back into memory (main thread), unless what is kept became of no use since the load
        /// started (generation: Generation then): false then, and the walking is read from the scenes.
        /// </summary>
        internal static bool Adopt(VisibilityWalking walking, int generation)
        {
            if (walking?.key == null || generation != Generation || walking.fromDisk && walking.diskDrops != DiskDrops) return false;
            VisibilityWalkingChanges.Opened(walking);
            Keep(walking);
            VisibilityWalkingChanges.Read();
            return true;
        }

        /// <summary>Keeps a walking just read (main thread): in memory, and on disk on a worker when the scenes are saved.</summary>
        internal static void Put(VisibilityWalking walking)
        {
            if (walking?.key == null) return;
            Keep(walking);
            VisibilityWalkingChanges.Read();
            string stamp = ScenesStamp();
            if (stamp != null) Write(stamp, walking);
        }

        /// <summary>Forgets the walking kept for these settings' key (Read again), in memory and on disk.</summary>
        internal static void Forget(string key)
        {
            if (key == null) return;
            Generation++;
            Memory.Remove(key);
            Order.Remove(key);
            string stamp = ScenesStamp();
            if (stamp != null) Delete(FileOf(stamp, key));
        }

        // The unsaved changes of a scene, told from others by a mark of their own, kept through a reload of the scripts and
        // no longer than the editor runs: that the scene is changed, and its file's time, are the same again when these are
        // discarded and others made. A scene opened again starts anew, and so do all open ones at a change that drops the
        // walkings: a file kept while other scenes were open beside them is not found by the stamp of the scenes now.
        const string EditsKey = "MeshLab.VisibilityWalking.Edits.";

        static string EditsOf(string path)
        {
            string mark = SessionState.GetString(EditsKey + path, "");
            if (mark.Length > 0) return mark;
            mark = Guid.NewGuid().ToString("N");
            SessionState.SetString(EditsKey + path, mark);
            return mark;
        }

        static void ForgetEdits()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++) SessionState.EraseString(EditsKey + SceneManager.GetSceneAt(i).path);
        }

        /// <summary>
        /// The open scenes as they stand (main thread): each loaded scene's path, its saved file's time, its baked NavMesh
        /// folder's time and whether it holds unsaved changes, and which. Null when a loaded scene was never saved: such a
        /// walking is kept in memory only.
        /// </summary>
        internal static string ScenesStamp()
        {
            var parts = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                if (string.IsNullOrEmpty(scene.path)) return null;
                string file = Path.GetFullPath(scene.path);
                // A bake writes its NavMesh into the folder named after the scene, beside it.
                string baked = Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileNameWithoutExtension(file));
                parts.Add(string.Join(",", scene.path, scene.isDirty ? "dirty " + EditsOf(scene.path) : "saved", Time(file), FolderTime(baked)));
            }
            if (parts.Count == 0) return null;
            // The assets the scenes' colliders are made of (meshes, terrain data, prefabs) change outside the scenes: any
            // import of such an asset counts, and a walking kept before it is not taken.
            parts.Add("assets," + AssetChanges.ToString(CultureInfo.InvariantCulture));
            // What stops the player is read through the layer collision matrix and the project's scene rules (player layer,
            // glass, containers): a change of either in Project Settings changes where the player walks with no scene saved.
            parts.Add(RulesStamp());
            return string.Join(";", parts);
        }

        // What stops the player, as it stands (main thread): the layer collision matrix and the project's scene rules.
        internal static string RulesStamp() =>
            "physics," + LayerCollisions() + ";rules," + Hash(JsonUtility.ToJson(ProbeSceneRules.Project));

        // The rules what memory holds was read under; null: not looked at yet.
        static string rulesStamp;
        static double rulesLookedAt = double.NegativeInfinity;

        /// <summary>
        /// Whether what stops the player changed in Project Settings since the last look (main thread): what is kept in memory
        /// is dropped then (the files on disk are kept under the rules in their stamp). Looked at most once a second unless
        /// now; the first look only notes the rules.
        /// </summary>
        internal static bool RulesChanged(bool now = false)
        {
            double time = EditorApplication.timeSinceStartup;
            if (!now && rulesStamp != null && time - rulesLookedAt < 1) return false;
            rulesLookedAt = time;
            string current = RulesStamp();
            if (rulesStamp == null) { rulesStamp = current; return false; }
            if (current == rulesStamp) return false;
            rulesStamp = current;
            Drop(forgetFiles: false);
            return true;
        }

        // The layer collision matrix as hex, a bit per pair of layers (the lower half, as it is symmetric).
        static string LayerCollisions()
        {
            var bits = new StringBuilder(136);
            int nibble = 0, count = 0;
            for (int a = 0; a < 32; a++)
            for (int b = 0; b <= a; b++)
            {
                nibble = nibble << 1 | (Physics.GetIgnoreLayerCollision(a, b) ? 1 : 0);
                if (++count == 4) { bits.Append("0123456789abcdef"[nibble]); nibble = 0; count = 0; }
            }
            if (count > 0) bits.Append("0123456789abcdef"[nibble]);
            return bits.ToString();
        }

        // Asset kinds a collider can be made of, or placed by: an import of one may change where the player walks in a scene
        // whose file did not change.
        static readonly HashSet<string> ColliderAssetKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".fbx", ".obj", ".blend", ".dae", ".3ds", ".max", ".ma", ".mb", ".asset", ".prefab", ".mesh",
        };

        static long assetChanges = -1;

        /// <summary>How many times an asset a collider can be made of was imported, moved or deleted, kept in Library/.</summary>
        internal static long AssetChanges
        {
            get
            {
                if (assetChanges < 0)
                {
                    assetChanges = 0;
                    try
                    {
                        string path = Path.Combine(Folder, "asset-changes.txt");
                        if (File.Exists(path)) long.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out assetChanges);
                    }
                    catch (IOException) { assetChanges = 0; }
                }
                return assetChanges;
            }
        }

        // An asset saved without an import (a mesh in a .asset written by SaveAssets) sets its dirty count back to zero as a
        // scene save does: the mesh reads kept by dirty count are read again. Nothing else is dropped: a save changes no mesh.
        sealed class AssetSaves : UnityEditor.AssetModificationProcessor
        {
            static string[] OnWillSaveAssets(string[] paths)
            {
                if (paths != null && paths.Any(p => !string.IsNullOrEmpty(p) && !p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)))
                    VisibilityWalls.ForgetMeshes();
                return paths;
            }
        }

        /// <summary>Counts an import, move or deletion among these paths of an asset a collider can be made of.</summary>
        internal static bool CountAssetChanges(IEnumerable<string> paths)
        {
            if (!paths.Any(p => !string.IsNullOrEmpty(p) && ColliderAssetKinds.Contains(Path.GetExtension(p)))) return false;
            long now = AssetChanges + 1;
            assetChanges = now;
            VisibilityWalls.ForgetMeshes();
            Generation++;
            ForgetAll();
            string path = Path.Combine(Folder, "asset-changes.txt");
            string folderNow = Folder;
            InLine(() =>
            {
                try
                {
                    Directory.CreateDirectory(folderNow);
                    WholeFile.WriteAllText(path, now.ToString(CultureInfo.InvariantCulture));
                }
                catch (Exception error) { UvtLog.Warn($"Visibility: the asset change count could not be kept in {path} ({error.Message})."); }
            });
            return true;
        }


        static string Time(string file) =>
            File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks.ToString(CultureInfo.InvariantCulture) : "-";

        static string FolderTime(string directory)
        {
            if (!Directory.Exists(directory)) return "-";
            long latest = Directory.GetLastWriteTimeUtc(directory).Ticks;
            foreach (var file in Directory.GetFiles(directory, "*.asset"))
                latest = Math.Max(latest, File.GetLastWriteTimeUtc(file).Ticks);
            return latest.ToString(CultureInfo.InvariantCulture);
        }

        static string Hash(string text)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++) hex.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }

        // A file per scene set and settings: the scene set's hash first, so the scenes' files are found without the settings.
        internal static string FileOf(string stamp, string key) => Path.Combine(Folder, Hash(stamp) + "-" + Hash(key) + ".walk");

        // Every file of these scenes as they stand, but those kept (full paths).
        static void DeleteStamp(string stamp, HashSet<string> keep = null)
        {
            string folderNow = Folder;
            string prefix = Hash(stamp) + "-";
            InLine(() =>
            {
                if (!Directory.Exists(folderNow)) return;
                foreach (var file in Directory.GetFiles(folderNow, prefix + "*.walk"))
                    if (keep == null || !keep.Contains(Path.GetFullPath(file)))
                        TryDelete(file);
            });
        }

        static void Delete(string path) => InLine(() => TryDelete(path));

        // Runs work after every file work asked before it, on a worker.
        static Task InLine(Action work) => InLine<bool>(() => { work(); return true; });

        static Task<T> InLine<T>(Func<T> work)
        {
            lock (ChainGate)
            {
                var next = chain.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                // The line goes on after a failure: each work reports its own.
                chain = next.ContinueWith(_ => { }, TaskScheduler.Default);
                return next;
            }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { /* in use or gone: the next save or drop takes it */ }
            catch (UnauthorizedAccessException) { /* read-only: left */ }
        }

        static void Write(string stamp, VisibilityWalking kept)
        {
            // What is written is the walking as it stands now: a later rename of its regions (a Save As) is not written
            // under this stamp. The geometry is never changed once read, and is shared.
            var walking = new VisibilityWalking { key = kept.key, vertices = kept.vertices, indices = kept.indices };
            walking.notes.AddRange(kept.notes);
            walking.regions.AddRange(kept.regions);
            filesMayHold = true;
            string path = FileOf(stamp, walking.key);
            string folderNow = Folder;
            InLine(() =>
            {
                try
                {
                    Directory.CreateDirectory(folderNow);
                    WholeFile.Write(path, temporary =>
                    {
                        using (var stream = File.Create(temporary))
                        using (var writer = new BinaryWriter(stream, Encoding.UTF8))
                            WriteTo(writer, stamp, walking);
                    });
                    Trim(folderNow);
                }
                catch (Exception error)
                {
                    UvtLog.Warn($"Visibility: the places could not be kept in {path} ({error.Message}); they are read again next time.");
                }
            });
        }

        static void Trim(string folderNow)
        {
            var files = new DirectoryInfo(folderNow).GetFiles("*.walk");
            if (files.Length <= MaxFiles) return;
            foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxFiles))
                TryDelete(old.FullName);
        }

        internal static void WriteTo(BinaryWriter writer, string stamp, VisibilityWalking walking)
        {
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(stamp);
            writer.Write(walking.key);
            writer.Write(walking.notes.Count);
            foreach (var note in walking.notes) writer.Write(note ?? "");
            writer.Write(walking.regions.Count);
            foreach (var region in walking.regions)
            {
                writer.Write(region.scene ?? "");
                var center = region.bounds.center;
                var size = region.bounds.size;
                writer.Write(center.x); writer.Write(center.y); writer.Write(center.z);
                writer.Write(size.x); writer.Write(size.y); writer.Write(size.z);
            }
            writer.Write(walking.vertices.Length);
            foreach (var v in walking.vertices)
            {
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
            }
            writer.Write(walking.indices.Length);
            foreach (int i in walking.indices) writer.Write(i);
        }

        // Null when the file is of another version, other scenes or other settings (a hash that met another).
        internal static VisibilityWalking ReadFrom(BinaryReader reader, string stamp, string key)
        {
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version) return null;
            if (reader.ReadString() != stamp || reader.ReadString() != key) return null;
            var walking = new VisibilityWalking { key = key, fromDisk = true };
            int notes = reader.ReadInt32();
            for (int i = 0; i < notes; i++) walking.notes.Add(reader.ReadString());
            int regions = reader.ReadInt32();
            if (regions < 0) return null;
            for (int i = 0; i < regions; i++)
            {
                string scene = reader.ReadString();
                var center = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var size = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                walking.regions.Add(new VisibilityWalking.Region { scene = scene, bounds = new Bounds(center, size) });
            }
            int vertices = reader.ReadInt32();
            if (vertices < 0) return null;
            walking.vertices = new Vector3[vertices];
            for (int i = 0; i < vertices; i++)
                walking.vertices[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            int indices = reader.ReadInt32();
            if (indices < 0 || indices % 3 != 0) return null;
            walking.indices = new int[indices];
            for (int i = 0; i < indices; i++)
            {
                int index = reader.ReadInt32();
                if (index < 0 || index >= vertices) return null;
                walking.indices[i] = index;
            }
            return walking;
        }

        static VisibilityWalking ReadFile(string path, string stamp, string key)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream, Encoding.UTF8))
                return ReadFrom(reader, stamp, key);
        }
    }

    // Tells the walking cache and the results of every import (no importer is changed: this is the all-assets callback, not
    // a model's).
    internal sealed class VisibilityWalkingAssetWatch : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            VisibilityWalkingCache.CountAssetChanges(importedAssets.Concat(deletedAssets).Concat(movedAssets).Concat(movedFromAssetPaths));
            VisibilityKeptResult.AssetsChanged(importedAssets, deletedAssets);
        }
    }
}
