// FbxImportCache.cs — what a temporary import of an unchanged FBX read, kept for the next save of that file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The results of the temporary imports a save makes of its source FBX (the tagged copy, the lightmap UV baseline),
    /// keyed by the file's bytes, its import settings (the .meta) and what was imported. A second save from the same
    /// file (a variant, Save As, a save again after one refused) reads them here instead of importing again. Kept in
    /// memory for the editor session, the last few only; a value given out must not be changed by its taker.
    /// </summary>
    internal static class FbxImportCache
    {
        internal const int Capacity = 4;

        static readonly LinkedList<(string key, object value)> entries = new LinkedList<(string key, object value)>();

        /// <summary>Tests: off, every import is made.</summary>
        internal static bool Enabled { get; set; } = true;

        internal static int Count => entries.Count;

        internal static void Clear() => entries.Clear();

        /// <summary>
        /// The key of <paramref name="kind"/> imported from the file at <paramref name="assetPath"/> as it is now,
        /// or null when it cannot be read (nothing is cached then).
        /// </summary>
        internal static string Key(string assetPath, string kind)
        {
            if (!Enabled || string.IsNullOrEmpty(assetPath)) return null;
            try
            {
                string full = Path.GetFullPath(assetPath);
                using var sha = SHA256.Create();
                byte[] digest = FileDigest(full);
                sha.TransformBlock(digest, 0, digest.Length, null, 0);
                string meta = full + ".meta";
                byte[] settings = File.Exists(meta) ? File.ReadAllBytes(meta) : Array.Empty<byte>();
                sha.TransformBlock(settings, 0, settings.Length, null, 0);
                byte[] what = System.Text.Encoding.UTF8.GetBytes(kind ?? "");
                sha.TransformFinalBlock(what, 0, what.Length);
                return Convert.ToBase64String(sha.Hash);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // The digest of a file's bytes, kept by its size and time: one save asks it for several imports, and the
        // file is read once while it stands. Any thread.
        static readonly object digestGate = new object();
        static readonly Dictionary<string, (long length, long written, byte[] digest)> digests =
            new Dictionary<string, (long, long, byte[])>(StringComparer.OrdinalIgnoreCase);

        static byte[] FileDigest(string full)
        {
            var info = new FileInfo(full);
            long length = info.Length, written = info.LastWriteTimeUtc.Ticks;
            lock (digestGate)
                if (digests.TryGetValue(full, out var known) && known.length == length && known.written == written)
                    return known.digest;
            byte[] digest;
            using (var file = File.OpenRead(full)) digest = Hash(file);
            lock (digestGate)
            {
                if (digests.Count >= 64) digests.Clear();
                digests[full] = (length, written, digest);
            }
            return digest;
        }

        static byte[] Hash(Stream stream)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(stream);
        }

        internal static bool TryGet<T>(string key, out T value) where T : class
        {
            value = null;
            if (key == null) return false;
            for (var node = entries.First; node != null; node = node.Next)
            {
                if (node.Value.key != key) continue;
                value = node.Value.value as T;
                if (value == null) return false;
                entries.Remove(node);
                entries.AddFirst(node);
                return true;
            }
            return false;
        }

        internal static void Put(string key, object value)
        {
            if (key == null || value == null) return;
            for (var node = entries.First; node != null; node = node.Next)
                if (node.Value.key == key) { entries.Remove(node); break; }
            entries.AddFirst((key, value));
            while (entries.Count > Capacity) entries.RemoveLast();
        }
    }
}
