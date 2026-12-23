#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Fbx;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Turns extracted embedded media into durable external references before a save.</summary>
    internal static class FbxExternalMedia
    {
        // Existing path components are canonicalized from directory entries, so
        // exact keys preserve distinct files on any case-sensitive directory.
        static readonly StringComparer PathComparer = StringComparer.Ordinal;
        // Externalization must not turn an FBX attachment into a Unity script,
        // plugin or importer configuration. This gates importer dispatch by file
        // extension; it does not claim to validate native image/video decoders.
        static readonly HashSet<string> PassiveMediaExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".bmp", ".dds", ".exr", ".gif", ".hdr", ".iff", ".jpeg", ".jpg", ".ktx", ".ktx2",
            ".pic", ".pict", ".png", ".psb", ".psd", ".tga", ".tif", ".tiff", ".webp",
            ".avi", ".mov", ".mp4", ".mpeg", ".mpg", ".ogv", ".webm"
        };

        /// <summary>A map the FBX SDK took out of the document's file, and where it stands in the folder of maps beside the saved one.</summary>
        internal readonly struct EmbeddedMap
        {
            internal readonly string file, folder, output;

            internal EmbeddedMap(string file, string folder, string output)
            {
                this.file = file;
                this.folder = folder;
                this.output = output;
            }
        }

        /// <summary>
        /// The maps inside the document's file with the place of each beside <paramref name="targetPath"/>; reads only, on any
        /// thread. An edit that wrote the document out and read it back (a seam, a Weld, smoothing) had its maps taken out
        /// again, into a folder of its own, and the document names those: the copies of one map share its place.
        /// </summary>
        internal static List<EmbeddedMap> EmbeddedMaps(string scratch, string targetPath)
        {
            string target = Path.GetFullPath(targetPath);
            string destination = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + ".fbm");
            var maps = new List<EmbeddedMap>();
            foreach (string file in Directory.GetDirectories(scratch, "*.fbm").SelectMany(media => Directory.GetFiles(media, "*", SearchOption.AllDirectories)))
            {
                if (!PassiveMediaExtensions.Contains(Path.GetExtension(file)))
                    throw new IOException("Unsupported embedded FBX media extension: " + Path.GetExtension(file));
                // Content-addressed subfolders avoid overwriting authored external maps,
                // including an earlier export of a different map with the same filename.
                // A 128-bit prefix bounds path overhead; reuse still verifies the full hash.
                string hash = Hash(file);
                string output = MediaOutputPath(destination, hash, Path.GetFileName(file));
                if (File.Exists(output) && Hash(output) != hash) throw new IOException("An external FBX media file has changed: " + output);
                maps.Add(new EmbeddedMap(file, destination, output));
            }
            return maps;
        }

        /// <summary>Puts <paramref name="map"/> beside the saved file unless it is there; what is made goes into the lists, for a rollback.</summary>
        internal static void Externalize(EmbeddedMap map, List<string> created, List<string> createdFolders)
        {
            if (File.Exists(map.output)) return;
            CreateFolder(map.folder, createdFolders);
            CreateFolder(Path.GetDirectoryName(map.output), createdFolders);
            using (var input = File.OpenRead(map.file))
            using (var saved = new FileStream(map.output, FileMode.CreateNew, FileAccess.Write))
            {
                created.Add(map.output);
                input.CopyTo(saved);
            }
        }

        /// <summary>The document's scene with the paths of its maps set to where <see cref="Externalize"/> put them.</summary>
        internal static FbxScene Prepare(FbxSourceDocument document, string scratch, string targetPath, IReadOnlyList<EmbeddedMap> maps, List<string> referenced)
        {
            // Made after the maps were put beside the file: it does not see what is made on disk later.
            var lookup = new PathLookup();
            var paths = new Dictionary<string, string>(PathComparer);
            foreach (var map in maps)
            {
                string output = lookup.Canonical(map.output);
                if (!referenced.Contains(output, PathComparer)) referenced.Add(output);
                paths[lookup.Canonical(map.file)] = output;
            }
            return RewriteAndImport(document, scratch, Path.GetFullPath(targetPath), paths, false, referenced, lookup);
        }

        internal static FbxScene ResolveExternal(FbxSourceDocument document, string scratch, string target, bool requireMedia, List<string> referenced)
        {
            // Documents without media need no filename staging. Preserve their
            // untouched layer values exactly, including binary double precision.
            if (document.MediaReferences.Count == 0) return document.Scene;
            return RewriteAndImport(document, scratch, Path.GetFullPath(target), new Dictionary<string, string>(PathComparer), requireMedia, referenced, new PathLookup());
        }

        static string MediaOutputPath(string destination, string hash, string filename)
        {
            string output = Path.Combine(destination, hash.Substring(0, 32), filename);
            if (Path.DirectorySeparatorChar != '\\' || output.Length < 250) return output;
            // Legacy Windows SDK/filesystem paths must fit as a whole, not just
            // the hash component. Flatten long names while keeping their extension.
            string extension = Path.GetExtension(filename);
            int budget = 249 - destination.Length - 1 - extension.Length;
            if (budget < 16) throw new IOException("The FBX output directory is too long to store external media: " + destination);
            return Path.Combine(destination, hash.Substring(0, Math.Min(32, budget)) + extension);
        }

        static void Stage(FbxSourceDocument document, string staged)
        {
            var io = document.Manager.GetIOSettings();
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, false);
            document.ExportScene(document.Scene, staged, new FbxWriteSettings(true, false).WriterFormat(document.Manager), io);
        }

        static FbxScene RewriteAndImport(FbxSourceDocument document, string scratch, string target, IReadOnlyDictionary<string, string> extractedPaths, bool requireMedia, List<string> referenced, PathLookup lookup)
        {
            string staged = Path.Combine(scratch, "external.fbx");
            Stage(document, staged);
            string rewritten = Path.Combine(scratch, "media-paths.fbx");
            var originalPaths = SourcePaths(document.MediaReferences, document.SourceDirectory, lookup);
            var mediaPaths = FbxUvSetNames.ReadMediaReferences(staged)
                .Select(reference => ResolveBinaryPaths(reference, scratch, document.SourceDirectory, extractedPaths, originalPaths, requireMedia, lookup)).ToArray();
            // Authored external maps can exist on disk without an AssetDatabase
            // entry. Import them before the model, without taking deletion ownership.
            referenced.AddRange(mediaPaths.SelectMany(paths => paths.Values).Where(MediaExists).Distinct(PathComparer)
                .Where(file => !referenced.Contains(file, PathComparer)));
            using (var reader = File.OpenRead(staged))
            using (var writer = File.Create(rewritten))
                RewriteBinary(reader, writer, mediaPaths, scratch, target, lookup);
            var scene = FbxScene.Create(document.Manager, "MeshLabExternalMedia");
            using var importer = FbxImporter.Create(document.Manager, "MeshLabExternalMediaImport");
            if (!importer.Initialize(rewritten, -1, document.Manager.GetIOSettings()) || !importer.Import(scene))
            {
                scene.Destroy();
                throw new IOException("FBX SDK cannot read the external-media document.");
            }
            return scene;
        }

        internal static IReadOnlyDictionary<string, string> ResolveBinaryPaths((string filename, string relative) reference, string scratch, string source,
            IReadOnlyDictionary<string, string> extracted, IReadOnlyDictionary<string, string> original, bool requireMedia, PathLookup lookup)
        {
            var names = new[] { reference.filename, reference.relative }.Where(name => !string.IsNullOrEmpty(name)).ToArray();
            var mapped = names.Select(name => extracted.TryGetValue(lookup.Media(name, scratch), out string path) ? path : name).ToList();
            var resolved = ResolveBlockPaths(mapped, scratch, source, original, requireMedia, lookup);
            string output = resolved.Values.FirstOrDefault();
            var paths = new Dictionary<string, string>(PathComparer);
            if (output != null) foreach (string name in names) paths[lookup.Media(name, scratch)] = output;
            return paths;
        }

        // Only media string properties change. Copy all other property payloads,
        // including compressed geometry arrays, with a bounded buffer. Recompute
        // absolute node offsets because filename strings can change length.
        internal static void RewriteBinary(Stream input, Stream output, IReadOnlyList<IReadOnlyDictionary<string, string>> mediaPaths, string scratch, string target, PathLookup lookup)
            => new BinaryMediaRewrite(input, output, mediaPaths, scratch, target, lookup).Run();

        sealed class BinaryMediaRewrite
        {
            readonly BinaryReader reader;
            readonly BinaryWriter writer;
            readonly IReadOnlyList<IReadOnlyDictionary<string, string>> mediaPaths;
            readonly string scratch, target;
            readonly PathLookup lookup;
            readonly byte[] buffer = new byte[4096];
            bool wide;
            int mediaIndex;

            internal BinaryMediaRewrite(Stream input, Stream output, IReadOnlyList<IReadOnlyDictionary<string, string>> mediaPaths, string scratch, string target, PathLookup lookup)
            {
                reader = new BinaryReader(input, Encoding.UTF8, true);
                writer = new BinaryWriter(output, Encoding.UTF8, true);
                this.mediaPaths = mediaPaths; this.scratch = scratch; this.target = target; this.lookup = lookup;
            }

            internal void Run()
            {
                byte[] header = reader.ReadBytes(27);
                if (header.Length != 27 || Encoding.ASCII.GetString(header, 0, 18) != "Kaydara FBX Binary")
                    throw new IOException("The SDK media stage is not a Binary FBX.");
                wide = BitConverter.ToUInt32(header, 23) >= 7500;
                writer.Write(header);
                while (reader.BaseStream.Position < reader.BaseStream.Length)
                    if (!Node(reader.BaseStream.Length, null, null, 0)) break;
                Copy(reader.BaseStream.Length - reader.BaseStream.Position);
                if (mediaIndex != mediaPaths.Count) throw new IOException("FBX media record count changed during filename rewriting.");
                writer.Flush();
            }

            bool Node(long parentEnd, string parent, IReadOnlyDictionary<string, string> paths, int depth)
            {
                if (depth > 256) throw new IOException("FBX record nesting is too deep.");
                int headerSize = wide ? 25 : 13;
                long start = writer.BaseStream.Position;
                if (parentEnd - reader.BaseStream.Position < headerSize) { Copy(parentEnd - reader.BaseStream.Position); return false; }
                long end = Offset(), count = Offset(), length = Offset();
                byte nameLength = reader.ReadByte();
                if (end == 0) { writer.Write(new byte[headerSize]); return false; }
                long properties = reader.BaseStream.Position + nameLength;
                if (end > parentEnd || count < 0 || length < 0 || properties > end || length > end - properties)
                    throw new IOException("Invalid Binary FBX node bounds.");
                byte[] nameBytes = reader.ReadBytes(nameLength);
                string name = Encoding.ASCII.GetString(nameBytes);
                if (parent == "Objects" && (name == "Texture" || name == "Video"))
                {
                    if (mediaIndex >= mediaPaths.Count) throw new IOException("Unexpected FBX media record.");
                    paths = mediaPaths[mediaIndex++];
                }
                writer.Write(new byte[headerSize - 1]); writer.Write(nameLength); writer.Write(nameBytes);
                long outputProperties = writer.BaseStream.Position;
                Properties(properties + length, count, name, parent, paths);
                long propertyLength = writer.BaseStream.Position - outputProperties;
                while (reader.BaseStream.Position < end)
                    if (!Node(end, name, paths, depth + 1)) break;
                Copy(end - reader.BaseStream.Position);
                long outputEnd = writer.BaseStream.Position;
                writer.BaseStream.Position = start;
                WriteOffset(outputEnd); WriteOffset(count); WriteOffset(propertyLength);
                writer.BaseStream.Position = outputEnd;
                return true;
            }

            void Properties(long end, long count, string name, string parent, IReadOnlyDictionary<string, string> paths)
            {
                long start = reader.BaseStream.Position;
                int index = -1;
                bool relative = false;
                if (paths != null && (parent == "Texture" || parent == "Video"))
                {
                    if (name == "FileName" || name == "Filename") index = 0;
                    if (name == "RelativeFilename") { index = 0; relative = true; }
                }
                if (paths != null && parent == "Properties70" && name == "P")
                {
                    string property = String(end);
                    if (property == "Path" || property == "RelPath") { index = 4; relative = property == "RelPath"; }
                    reader.BaseStream.Position = start;
                }
                if (index < 0 || count <= index) { Copy(end - start); return; }
                long valueStart = start;
                string value = null;
                for (int i = 0; i <= index; i++)
                {
                    valueStart = reader.BaseStream.Position;
                    value = String(end);
                    if (value == null) { reader.BaseStream.Position = start; Copy(end - start); return; }
                }
                long tail = reader.BaseStream.Position;
                string replaced = value;
                if (paths.TryGetValue(lookup.Media(value, scratch), out string output))
                    replaced = MediaFilename(output, relative, target);
                reader.BaseStream.Position = start; Copy(valueStart - start);
                byte[] encoded = Encoding.UTF8.GetBytes(replaced);
                writer.Write((byte)'S'); writer.Write(encoded.Length); writer.Write(encoded);
                reader.BaseStream.Position = tail; Copy(end - tail);
            }

            string String(long end)
            {
                if (end - reader.BaseStream.Position < 5 || reader.ReadByte() != 'S') return null;
                uint length = reader.ReadUInt32();
                if (length > end - reader.BaseStream.Position || length > 65536) throw new IOException("Invalid FBX media string length.");
                return Encoding.UTF8.GetString(reader.ReadBytes((int)length));
            }

            long Offset() => wide ? reader.ReadInt64() : reader.ReadUInt32();
            void WriteOffset(long value)
            {
                if (wide) writer.Write(value);
                else if (value <= uint.MaxValue) writer.Write((uint)value);
                else throw new IOException("Rewritten FBX exceeds its 32-bit record offset limit.");
            }

            void Copy(long count)
            {
                if (count < 0) throw new IOException("Invalid FBX copy bounds.");
                while (count > 0)
                {
                    int read = reader.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
                    if (read == 0) throw new EndOfStreamException("Incomplete Binary FBX record.");
                    writer.Write(buffer, 0, read); count -= read;
                }
            }
        }

        // SDK ASCII texture/video objects contain paired absolute and relative
        // filename records. Resolve each object independently to avoid mixing maps
        // with identical basenames in different source folders.
        internal static Dictionary<string, string> SourcePaths(IReadOnlyList<(string filename, string relative)> references, string source, PathLookup lookup)
        {
            var paths = new Dictionary<string, string>(PathComparer);
            var ambiguous = new HashSet<string>(PathComparer);
            foreach (var reference in references)
            {
                string absolute = string.IsNullOrEmpty(reference.filename) ? null : lookup.Media(reference.filename, source);
                string relative = string.IsNullOrEmpty(reference.relative) ? null : lookup.Media(reference.relative, source);
                string resolved;
                if (MediaExists(absolute)) resolved = absolute;
                else if (MediaExists(relative)) resolved = relative;
                else if (!string.IsNullOrEmpty(reference.filename) && IsForeignAbsolute(reference.filename)) resolved = reference.filename;
                else if (!string.IsNullOrEmpty(reference.relative) && IsForeignAbsolute(reference.relative)) resolved = reference.relative;
                else resolved = relative ?? absolute;
                if (resolved == null) continue;
                // A missing source-relative map still has an authored location.
                // Keep it so restoring that map also restores save-as variants.
                string key = absolute ?? relative;
                if (paths.TryGetValue(key, out string previous) && !PathComparer.Equals(previous, resolved)) ambiguous.Add(key);
                else paths[key] = resolved;
            }
            foreach (string key in ambiguous) paths.Remove(key);
            return paths;
        }

        static Dictionary<string, string> ResolveBlockPaths(List<string> names, string scratch, string source,
            IReadOnlyDictionary<string, string> originalPaths, bool requireMedia, PathLookup lookup)
        {
            var paths = new Dictionary<string, string>(PathComparer);
            var mapped = names.Select(name => originalPaths.TryGetValue(lookup.Media(name, source), out string path) ? path : null).Where(path => path != null).ToArray();
            string resolved = names.Select(name => lookup.Media(name, scratch)).FirstOrDefault(MediaExists)
                ?? mapped.FirstOrDefault(MediaExists)
                ?? names.Where(name => !IsForeignAbsolute(name) && !Path.IsPathRooted(name.Replace('\\', Path.DirectorySeparatorChar)))
                    .Select(name => lookup.Media(name, source)).FirstOrDefault(MediaExists)
                ?? mapped.FirstOrDefault();
            if (requireMedia && names.Count > 0 && !MediaExists(resolved))
                throw new IOException("Cannot embed missing FBX media: " + names[0]);
            if (resolved == null)
            {
                return paths;
            }
            foreach (string name in names) paths[lookup.Media(name, scratch)] = resolved;
            return paths;
        }

        /// <summary>
        /// File names as their directories hold them, for one run of lookups: a directory is listed once and a path looked up
        /// once, however many records name it (a scratch file's way leads through the system's temp folder, which may hold
        /// thousands of entries). What is made on disk after a lookup is not seen, so one is made for a run and never kept.
        /// </summary>
        internal sealed class PathLookup
        {
            readonly Dictionary<string, string> known = new Dictionary<string, string>(PathComparer);
            readonly Dictionary<string, HashSet<string>> listed = new Dictionary<string, HashSet<string>>(PathComparer);

            /// <summary>The full path of a name of the FBX, one relative to <paramref name="directory"/> or an absolute one.</summary>
            internal string Media(string name, string directory)
            {
                // FBX metadata may come from another host. Foreign roots are stable
                // lookup keys, never paths relative to this source or scratch folder.
                if (IsForeignAbsolute(name)) return name.Replace('\\', '/');
                string stored = name.Replace('\\', Path.DirectorySeparatorChar);
                return Canonical(Path.IsPathRooted(stored) ? stored : Path.Combine(directory, stored));
            }

            /// <summary><paramref name="path"/> in full, each part of it that exists spelled as its directory has it.</summary>
            internal string Canonical(string path)
            {
                string full = Path.GetFullPath(path), root = Path.GetPathRoot(full);
                string current = root.Length == 3 && root[1] == ':' ? root.ToUpperInvariant() : root;
                foreach (string component in full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string candidate = Path.Combine(current, component);
                    if (!known.TryGetValue(candidate, out string entry)) known[candidate] = entry = Entry(current, component, candidate);
                    current = entry;
                }
                return current;
            }

            string Entry(string directory, string component, string candidate)
            {
                if (!Directory.Exists(directory) || (!File.Exists(candidate) && !Directory.Exists(candidate))) return candidate;
                if (!listed.TryGetValue(directory, out var names))
                    listed[directory] = names = new HashSet<string>(Directory.GetFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)), PathComparer);
                // Prefer the exact entry even if another entry differs only in case.
                if (names.Contains(component)) return candidate;
                string[] aliases = names.Where(name => string.Equals(name, component, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (aliases.Length > 1) throw new IOException("Ambiguous FBX media path: " + candidate);
                return aliases.Length == 1 ? Path.Combine(directory, aliases[0]) : candidate;
            }
        }

        static bool IsForeignAbsolute(string name)
        {
            string portable = name.Replace('\\', '/');
            bool windowsRoot = portable.StartsWith("//", StringComparison.Ordinal)
                || (portable.Length >= 3 && (portable[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && portable[1] == ':' && portable[2] == '/');
            return Path.DirectorySeparatorChar == '/' ? windowsRoot
                : portable.StartsWith("/", StringComparison.Ordinal) && !windowsRoot;
        }

        static bool MediaExists(string path)
        {
            return path != null && !IsForeignAbsolute(path) && File.Exists(path);
        }

        static string MediaFilename(string output, bool relative, string target)
        {
            // A foreign reference with no available local companion must remain
            // authored metadata. GetRelativePath cannot represent its other root.
            if (IsForeignAbsolute(output)) return output;
            return (relative ? Path.GetRelativePath(Path.GetDirectoryName(target), output) : output).Replace('\\', '/');
        }

        internal static void DeleteCreated(string file)
        {
            string relative = AssetPath(file);
            if (relative != null)
            {
                if (UnityEditor.AssetDatabase.DeleteAsset(relative)) return;
                if (!File.Exists(file) && !Directory.Exists(file)) return;
                // SDK-created files/folders may not be registered yet. Import the
                // owned resource before retrying Unity's GUID-aware deletion.
                UnityEditor.AssetDatabase.ImportAsset(relative, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                if (!UnityEditor.AssetDatabase.DeleteAsset(relative) && (File.Exists(file) || Directory.Exists(file)))
                    throw new IOException("Cannot remove the failed export's new media resource: " + file);
            }
            else if (Directory.Exists(file)) Directory.Delete(file);
            else File.Delete(file);
        }

        internal static void ImportMedia(IEnumerable<string> files)
        {
            var folders = new AssetFolders();
            var assets = files.Select(folders.AssetPath).Where(path => path != null).Distinct().ToArray();
            if (assets.Length == 0) return;
            UnityEditor.AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string asset in assets)
                    UnityEditor.AssetDatabase.ImportAsset(asset, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
            }
            finally { UnityEditor.AssetDatabase.StopAssetEditing(); }
        }

        internal static string AssetPath(string file) => new AssetFolders().AssetPath(file);

        // The folders the project's assets lie in and the asset path of each, read once for the files of one run; the
        // packages only when a file lies in neither Assets nor Packages.
        sealed class AssetFolders
        {
            readonly PathLookup lookup = new PathLookup();
            readonly List<(string folder, string asset)> folders = new List<(string, string)>();
            bool packagesRead;

            internal string AssetPath(string file)
            {
                string full = lookup.Canonical(file);
                if (folders.Count == 0)
                {
                    Add(UnityEngine.Application.dataPath, "Assets");
                    Add(Path.Combine(UnityEngine.Application.dataPath, "../Packages"), "Packages");
                }
                string asset = Under(full);
                if (asset != null || packagesRead) return asset;
                packagesRead = true;
                foreach (var package in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()) Add(package.resolvedPath, package.assetPath);
                return Under(full);
            }

            void Add(string folder, string asset) => folders.Add((lookup.Canonical(folder) + Path.DirectorySeparatorChar, asset));

            string Under(string full)
            {
                foreach (var (folder, asset) in folders)
                    if (full.StartsWith(folder, StringComparison.Ordinal)) return asset + "/" + full.Substring(folder.Length).Replace('\\', '/');
                return null;
            }
        }

        static void CreateFolder(string path, List<string> created)
        {
            if (Directory.Exists(path)) return;
            Directory.CreateDirectory(path);
            created.Add(path);
        }

        static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream).Select(value => value.ToString("x2")));
        }
    }
}
#endif
