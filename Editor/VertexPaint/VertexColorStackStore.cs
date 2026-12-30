// VertexColorStackStore.cs — the layer stack and the variants of a model's vertex colours, kept between sessions.
// A file per model under Library/: the user's own work on the model, never an asset. The model's sidecar is not
// used for it: a sidecar written for a stack would count as UV2 Transfer's settings for the model, would be
// imported with every edit of a colour, and would stand in version control beside a file the stack did not change.
//
// The colours the meshes had before are the large part, every vertex several times over: the tab has them written and read
// on a worker (SaveColoursLater, LoadColoursAhead). A read of a file whose write is not over is made after it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>A variant as it is kept: the name its files end with and its stack.</summary>
    [Serializable]
    internal sealed class VertexColorKeptVariant
    {
        public string suffix = "";
        public Color color = Color.white;
        public VertexColorStack stack = new VertexColorStack();
    }

    /// <summary>What is kept of one model.</summary>
    [Serializable]
    internal sealed class VertexColorKeptStack
    {
        public int version = 1;
        // The model's name, for whoever opens the file; nothing is read by it.
        public string model = "";
        public VertexColorStack stack = new VertexColorStack();
        public List<VertexColorKeptVariant> variants = new List<VertexColorKeptVariant>();
    }

    internal static class VertexColorStackStore
    {
        internal static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/VertexColourStacks"));

        /// <summary>
        /// The name a model is kept under: its FBX's GUID, else that of the prefab or model <paramref name="root"/> is an
        /// instance of, else the object itself in its scene. Null for an object not saved in its scene yet: what is made of
        /// it stays in the window.
        /// </summary>
        internal static string KeyOf(GameObject root, string fbxPath)
        {
            string guid = GuidOf(fbxPath);
            if (guid != null) return guid;
            if (root == null) return null;
            if (PrefabUtility.IsAnyPrefabInstanceRoot(root))
            {
                guid = GuidOf(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root));
                if (guid != null) return guid;
            }
            var id = GlobalObjectId.GetGlobalObjectIdSlow(root);
            return id.identifierType == 0 || id.assetGUID.Empty() || id.targetObjectId == 0 ? null : Hash128.Compute(id.ToString()).ToString();
        }

        /// <summary>
        /// The object stands in its scene's file, so its GlobalObjectId lasts: one made since the last save has no id there yet,
        /// and one of a prefab put into the scene since then names no prefab instance.
        /// </summary>
        internal static bool IsSaved(UnityEngine.Object target)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(target);
            return id.identifierType != 0 && !id.assetGUID.Empty() && id.targetObjectId != 0 &&
                   (id.targetPrefabId != 0 || PrefabUtility.GetCorrespondingObjectFromSource(target) == null);
        }

        static string GuidOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string guid = AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? null : guid;
        }

        internal static string PathFor(string folder, string key) => Path.Combine(folder, key + ".json");

        /// <summary>What is kept under <paramref name="key"/>; null when nothing is, or it could not be read (said in the Console).</summary>
        internal static VertexColorKeptStack Load(string folder, string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            string path = PathFor(folder, key);
            try
            {
                if (!File.Exists(path)) return null;
                var kept = JsonUtility.FromJson<VertexColorKeptStack>(File.ReadAllText(path));
                if (kept?.stack?.layers == null) throw new InvalidDataException("no stack in it");
                kept.stack.layers.RemoveAll(layer => layer == null);
                kept.variants ??= new List<VertexColorKeptVariant>();
                kept.variants.RemoveAll(variant => variant?.stack?.layers == null);
                return kept;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                                          error is ArgumentException || error is InvalidDataException)
            {
                SetAside(path, error);
                return null;
            }
        }

        // ── The colours the meshes had before the stack was written into them, in a file beside the stack ──

        internal static string ColoursPathFor(string folder, string key) => Path.Combine(folder, key + ".colours");

        // The last write asked for of each file, until it has ended. Each is made once, by the thread that comes first: its
        // worker, or whoever needs the file before that one began. Another one there meanwhile waits for its end.
        static readonly Dictionary<string, Lazy<bool>> coloursToWrite = new Dictionary<string, Lazy<bool>>(StringComparer.Ordinal);
        // Held while such a file is read or written.
        static readonly object coloursFile = new object();

        /// <summary><see cref="LoadColours"/> begun on a worker.</summary>
        internal static ColoursAhead LoadColoursAhead(string folder, string key) => new ColoursAhead(() => LoadColours(folder, key));

        /// <summary>The colours from before being read on a worker.</summary>
        internal sealed class ColoursAhead
        {
            readonly Lazy<VertexColorsBefore> colours;
            readonly Task reading;

            internal ColoursAhead(Func<VertexColorsBefore> read)
            {
                colours = new Lazy<VertexColorsBefore>(read);
                reading = Task.Run(() => colours.Value);
            }

            /// <summary>They are in, or could not be read: asked for now, they take no time.</summary>
            internal bool Ended => reading.IsCompleted;

            /// <summary>The colours. Asked for before the read has ended, they are read here or waited for, whichever is left.</summary>
            internal VertexColorsBefore Colours => colours.Value;
        }

        /// <summary>The colours from before kept under <paramref name="key"/>; empty when none are, or the file could not be read (said in the Console).</summary>
        internal static VertexColorsBefore LoadColours(string folder, string key)
        {
            if (string.IsNullOrEmpty(key)) return new VertexColorsBefore();
            string path = ColoursPathFor(folder, key);
            Lazy<bool> write;
            lock (coloursToWrite) coloursToWrite.TryGetValue(path, out write);
            if (write != null) _ = write.Value;
            lock (coloursFile) return ReadColours(path);
        }

        static VertexColorsBefore ReadColours(string path)
        {
            try
            {
                if (!File.Exists(path)) return new VertexColorsBefore();
                using var from = new BinaryReader(File.OpenRead(path));
                return VertexColorsBefore.Read(from);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                                          error is ArgumentException || error is InvalidDataException || error is FormatException)
            {
                UvtLog.Warn($"[Vertex Colors] The colours the meshes had before their layers could not be read from {path} ({error.Message}): " +
                            "the stack starts from the colours they carry now.");
                return new VertexColorsBefore();
            }
        }

        /// <summary>Writes them, whole, for the meshes a later session can tell again. False when it could not be (said in the Console).</summary>
        internal static bool SaveColours(string folder, string key, VertexColorsBefore before, Func<string, bool> lasting)
        {
            if (string.IsNullOrEmpty(key) || before == null || before.IsEmpty) return false;
            try
            {
                WholeFile.Write(ColoursPathFor(folder, key), temporary =>
                {
                    using var to = new BinaryWriter(File.Create(temporary));
                    before.Write(to, lasting);
                });
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn("[Vertex Colors] The colours the meshes had before their layers could not be kept: " + error.Message +
                            " After a restart of Unity the stack would be laid over its own result.");
                return false;
            }
        }

        /// <summary>
        /// <see cref="SaveColours"/> on a worker, of the record as it is now. A write of the same file that did not begin yet is
        /// left out: this one has all of it. What is written on a worker is lost with it, so <see cref="FinishColours"/> is
        /// called before the scripts are loaded again and before Unity quits.
        /// </summary>
        internal static void SaveColoursLater(string folder, string key, VertexColorsBefore before, Func<string, bool> lasting)
        {
            if (string.IsNullOrEmpty(key) || before == null || before.IsEmpty) return;
            var record = before.Copy();
            string path = ColoursPathFor(folder, key);
            Lazy<bool> write = null;
            write = new Lazy<bool>(() =>
            {
                lock (coloursFile)
                    try { return IsLastWrite(path, write) && SaveColours(folder, key, record, lasting); }
                    finally { WriteEnded(path, write); }
            });
            lock (coloursToWrite) coloursToWrite[path] = write;
            Task.Run(() => write.Value);
        }

        static bool IsLastWrite(string path, Lazy<bool> write)
        {
            lock (coloursToWrite) return coloursToWrite.TryGetValue(path, out var last) && last == write;
        }

        static void WriteEnded(string path, Lazy<bool> write)
        {
            lock (coloursToWrite)
                if (IsLastWrite(path, write)) coloursToWrite.Remove(path);
        }

        [InitializeOnLoadMethod]
        static void FinishColoursInTime()
        {
            AssemblyReloadEvents.beforeAssemblyReload += FinishColours;
            EditorApplication.quitting += FinishColours;
        }

        /// <summary>Ends every write of colours asked for: one not begun is made here, one under way is waited for.</summary>
        internal static void FinishColours()
        {
            Lazy<bool>[] left;
            lock (coloursToWrite) left = coloursToWrite.Values.ToArray();
            foreach (var write in left) _ = write.Value;
        }

        // A file that cannot be read is kept beside the one the next edit writes.
        static void SetAside(string path, Exception error)
        {
            string aside = path + ".unread";
            if (File.Exists(aside)) aside += "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Move(path, aside);
                UvtLog.Warn($"[Vertex Colors] The model's kept layers could not be read ({error.Message}): they are in {aside}.");
            }
            catch (Exception move) when (move is IOException || move is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Vertex Colors] The model's kept layers in {path} could not be read: {error.Message}");
            }
        }

        /// <summary>Writes what a model keeps, whole. False when it could not be written (said in the Console).</summary>
        internal static bool Save(string folder, string key, VertexColorKeptStack kept)
        {
            if (string.IsNullOrEmpty(key) || kept == null) return false;
            try
            {
                WholeFile.WriteAllText(PathFor(folder, key), JsonUtility.ToJson(kept, true));
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn("[Vertex Colors] The model's layers could not be kept: " + error.Message);
                return false;
            }
        }
    }
}
