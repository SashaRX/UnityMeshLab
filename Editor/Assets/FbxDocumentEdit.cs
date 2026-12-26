// FbxDocumentEdit.cs — edits an FBX file in place through the FBX SDK: load the
// document, change one layer element of one mesh, save it with the project export
// policy and the source version. Only polygons with new internal value seams are
// split; their layers are remapped through a binary scratch document. Control points,
// materials, nodes, properties and unaffected polygons are preserved.
//
// No UnityEngine types: the Unity side (which corner gets which value) is
// FbxCornerMatch and FbxExport.WriteChannels.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Fbx;

namespace SashaRX.MeshLab
{
    /// <summary>An FBX file loaded into an SDK scene without rebuilding its geometry.</summary>
    internal sealed class FbxSourceDocument : IDisposable
    {
        // FBX SDK writer versions by the file version they write (FbxImporter.GetFileVersion).
        static readonly (int major, int minor, string writer)[] WriterVersions =
        {
            (7, 7, "FBX202000"), (7, 5, "FBX201800"), (7, 4, "FBX201400"),
            (7, 3, "FBX201300"), (7, 2, "FBX201200"), (7, 1, "FBX201100"),
        };

        readonly string scratch;
        internal readonly string SourceDirectory;
        public readonly FbxManager Manager;
        public FbxScene Scene { get; private set; }
        public readonly bool Binary;
        public readonly int Major, Minor;
        public readonly bool EmbedsMedia;
        /// <summary>Unique meshes in node order; the index is the mesh's ordinal.</summary>
        public readonly List<FbxMesh> Meshes = new List<FbxMesh>();

        // A worker may still be at the document when its owner disposes it: it is released by whichever ends last.
        readonly object gate = new object();
        bool working, disposed;

        FbxSourceDocument(string path)
        {
            SourceDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
            // The importer extracts embedded media next to the file it reads; reading a
            // copy in a scratch folder keeps the project clean. The writer embeds the
            // media again or copies it to durable external files per project settings.
            scratch = Path.Combine(Path.GetTempPath(), "meshlab-fbx-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                string input = Path.Combine(scratch, "input.fbx");
                File.Copy(path, input);
                // The copy of a read-only file is read-only too, and Windows would not delete it with the folder.
                File.SetAttributes(input, FileAttributes.Normal);
                Binary = IsBinary(input);

                Manager = FbxManager.Create();
                var io = FbxIOSettings.Create(Manager, Globals.IOSROOT);
                Manager.SetIOSettings(io);
                Scene = FbxScene.Create(Manager, "MeshLabDocument");
                using (var importer = FbxImporter.Create(Manager, "MeshLabImport"))
                {
                    if (!importer.Initialize(input, -1, io))
                        throw new IOException($"FBX SDK cannot open '{path}'.");
                    importer.GetFileVersion(out Major, out Minor, out _);
                    if (!importer.Import(Scene))
                        throw new IOException($"FBX SDK cannot read '{path}'.");
                }
                string media = Path.Combine(scratch, "input.fbm");
                EmbedsMedia = Directory.Exists(media) && Directory.GetFileSystemEntries(media).Length > 0;
                CollectMeshes(Scene.GetRootNode(), Meshes);
            }
            catch
            {
                // No document is returned, so Dispose never runs: release what was made here.
                Manager?.Destroy();
                DeleteScratch();
                throw;
            }
        }

        Dictionary<string, List<string>> uvSetNames;
        Dictionary<string, bool> smoothing;
        List<(string filename, string relative)> mediaReferences;

        internal IReadOnlyList<(string filename, string relative)> MediaReferences
            => mediaReferences ??= FbxUvSetNames.ReadMediaReferences(Path.Combine(scratch, "input.fbx"));

        void ReadLayers()
        {
            if (uvSetNames == null) (uvSetNames, smoothing) = FbxUvSetNames.ReadLayers(Path.Combine(scratch, "input.fbx"));
        }

        /// <summary>The file's UV set names of the mesh named <paramref name="meshName"/>, in element order; null when unknown.</summary>
        public List<string> UvSetNames(string meshName)
        {
            ReadLayers();
            return uvSetNames.TryGetValue(meshName, out var names) ? names : null;
        }

        /// <summary>Whether the mesh named <paramref name="meshName"/> has smoothing groups in the file; null when unknown.</summary>
        public bool? HasSmoothing(string meshName)
        {
            ReadLayers();
            return smoothing.TryGetValue(meshName, out bool has) ? has : (bool?)null;
        }

        public static FbxSourceDocument Load(string path)
        {
            try { return new FbxSourceDocument(path); }
            catch (DllNotFoundException ex) { throw new InvalidOperationException("The library of the FBX SDK (package com.autodesk.fbx) did not load. Restart Unity. If that does not help, close Unity, delete the project's folder Library/PackageCache and open the project again: Unity then installs the packages anew.", ex); }
        }

        /// <summary>Writes the document with project export settings and the source's file version.</summary>
        public void Save(string path)
            => SaveWithSettings(path, FbxWriteSettings.FromProject(), false);

        internal void Save(string path, FbxWriteSettings settings)
            => SaveWithSettings(path, settings, false);

        internal void SaveAtomic(string path, MediaOwnership ownership = null)
            => UiJob.RunToEnd(SaveSteps(path, FbxWriteSettings.FromProject(), true, null, null, ownership, false));

        /// <summary>
        /// <see cref="SaveAtomic"/> in the steps of a job (<paramref name="sliced"/>): what only reads the document and the FBX
        /// SDK's export are on a worker, and so are the copies of the maps taken out of the file; their import and the swap of
        /// the file are on the main thread, the swap in the last step. A save that stops before it leaves the file on disk as it
        /// was, no temporary file beside it and none of the maps made for it. The progress yielded goes from 0 to 1.
        /// </summary>
        internal IEnumerator<float> SaveAtomicSteps(string path, MediaOwnership ownership, bool sliced)
            => SaveSteps(path, FbxWriteSettings.FromProject(), true, null, null, ownership, sliced);

        /// <summary>
        /// Called on the main thread in the step of an atomic save that puts the new file in place, right before it does:
        /// what must still hold then (the file is as it was read) is looked at here. An exception leaves the file as it is.
        /// </summary>
        internal Action BeforeReplace { private get; set; }

        /// <summary>
        /// The steps between the new file written out and <see cref="BeforeReplace"/>, on the main thread: what that look asks
        /// brought up to date a few ms a step. Their end, the look and the replacement are one step.
        /// </summary>
        internal Func<IEnumerator<float>> BeforeReplaceSteps { private get; set; }

        /// <summary>
        /// <see cref="Save(string, FbxWriteSettings)"/> in the steps of a job, for a file only this save uses (one still to be
        /// swapped in): stopped while it is written, the file goes.
        /// </summary>
        internal IEnumerator<float> SaveSteps(string path, FbxWriteSettings settings, bool sliced)
            => SaveSteps(path, settings, false, null, null, null, sliced);

        // A caller discarding a successfully committed variant must remove only
        // the resources that save created, never reused or authored external maps.
        internal sealed class MediaOwnership
        {
            internal readonly List<string> files = new List<string>();
            internal readonly List<string> folders = new List<string>();
            internal List<Exception> Rollback() => RollbackMedia(files, folders);
        }

        // Corner-tag copies are import probes, not user exports: retain the source's
        // container and media so the probe's imported data keeps the same context.
        // importMedia, when given, takes the media files the copy references instead of importing them now: a save on a
        // worker hands them to the main thread, since an import (and the package list it reads) is Unity's main thread's.
        internal void SaveForImport(string path, Action<IEnumerable<string>> importMedia = null)
            => SaveWithSettings(path, new FbxWriteSettings(Binary, EmbedsMedia), false, importMedia, requireMedia: false);

        void SaveWithSettings(string path, FbxWriteSettings settings, bool atomic, Action<IEnumerable<string>> importMedia = null, bool? requireMedia = null)
            => UiJob.RunToEnd(SaveSteps(path, settings, atomic, importMedia, requireMedia, null, false));

        IEnumerator<float> SaveSteps(string path, FbxWriteSettings settings, bool atomic, Action<IEnumerable<string>> importMedia, bool? requireMedia,
            MediaOwnership ownership, bool sliced)
        {
            var made = new MediaOwnership();
            bool committed = false, failed = false;
            void Committed()
            {
                committed = true;
                ownership?.files.AddRange(made.files);
                ownership?.folders.AddRange(made.folders);
            }
            using var steps = WriteOutSteps(path, settings, new SaveCalls(atomic, importMedia ?? FbxExternalMedia.ImportMedia, Committed),
                requireMedia ?? settings.EmbedTextures, made, sliced);
            try
            {
                while (true)
                {
                    bool more;
                    try { more = steps.MoveNext(); }
                    // A post-rename error must not delete files referenced by the new FBX.
                    catch (Exception original) when (!committed)
                    {
                        failed = true;
                        var cleanup = made.Rollback();
                        if (cleanup.Count > 0)
                        {
                            cleanup.Insert(0, original);
                            throw new AggregateException(original.Message + " Media rollback was incomplete.", cleanup);
                        }
                        throw;
                    }
                    if (!more) yield break;
                    yield return steps.Current;
                }
            }
            finally
            {
                // Stopped before the file was replaced: what was made for it goes, as when the save fails.
                if (!committed && !failed)
                {
                    steps.Dispose();
                    foreach (var error in made.Rollback())
                        UvtLog.Warn($"[FBX Export] A map made for the stopped save of '{path}' could not be removed: {error.Message}");
                }
            }
        }

        // What a save does besides the document's own work: the swap or a plain write, the import of the maps, the note that the file is written.
        readonly struct SaveCalls
        {
            internal readonly bool atomic;
            internal readonly Action<IEnumerable<string>> importMedia;
            internal readonly Action committed;

            internal SaveCalls(bool atomic, Action<IEnumerable<string>> importMedia, Action committed)
            {
                this.atomic = atomic;
                this.importMedia = importMedia;
                this.committed = committed;
            }
        }

        IEnumerator<float> WriteOutSteps(string path, FbxWriteSettings settings, SaveCalls calls, bool requireMedia, MediaOwnership made, bool sliced)
        {
            string file = Path.GetFileName(path);
            while (sliced && FbxExport.StillWritten(path))
            {
                UiJob.RestOfFrame();
                yield return 0f;
            }
            int format = settings.WriterFormat(Manager);
            var referencedMedia = new List<string>();
            FbxScene prepared = null;
            try
            {
                List<FbxExternalMedia.EmbeddedMap> maps = null;
                if (EmbedsMedia && !settings.EmbedTextures)
                {
                    using (var read = Work("Reading the maps inside " + file, () => maps = FbxExternalMedia.EmbeddedMaps(scratch, path), 0f, sliced))
                        while (read.MoveNext()) yield return read.Current;
                    using (var takenOut = TakeOutSteps(maps, path, made, sliced))
                        while (takenOut.MoveNext()) yield return takenOut.Current;
                }
                // The wrapper cannot downcast an imported FbxObject to FbxFileTexture.
                // Use a temporary SDK Binary document to relocate only media filenames,
                // then let the SDK write the selected output container. Geometry stays
                // in SDK scenes throughout; the temporary format is never a user output.
                void PrepareMedia() => prepared = maps != null
                    ? FbxExternalMedia.Prepare(this, scratch, path, maps, referencedMedia)
                    : FbxExternalMedia.ResolveExternal(this, scratch, path, requireMedia, referencedMedia);
                using (var stage = Work("Setting the map paths of " + file, PrepareMedia, 0.1f, sliced))
                    while (stage.MoveNext()) yield return stage.Current;
                // Drain the media import batch before writing the FBX. A texture
                // postprocessor failure then leaves the old document untouched,
                // and newly externalized assets remain eligible for rollback.
                calls.importMedia(referencedMedia);
                if (sliced) yield return 0.4f;
                void Export(string output)
                {
                    var io = Manager.GetIOSettings();
                    io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, settings.EmbedTextures);
                    ExportScene(prepared, output, format, io);
                }
                IEnumerator<float> ExportSteps(string output)
                {
                    string full = Path.GetFullPath(output);
                    using (var writing = Work("Writing " + file, stopped => FbxExport.WriteTemporary(full, Export, stopped), 0.5f, sliced))
                        while (writing.MoveNext()) yield return writing.Current;
                    if (!calls.atomic) yield break;
                    if (BeforeReplaceSteps != null)
                        using (var last = BeforeReplaceSteps())
                            while (last.MoveNext()) yield return 0.9f;
                    BeforeReplace?.Invoke();
                }
                using (var write = calls.atomic ? FbxExport.ReplaceAtomicallySteps(path, ExportSteps, calls.committed) : ExportSteps(path))
                    while (write.MoveNext()) yield return write.Current;
                if (!calls.atomic) calls.committed();
            }
            finally
            {
                // A worker still at it (the steps were stopped) leaves it to the document's release.
                if (prepared != null && prepared != Scene && !AtWork()) prepared.Destroy();
            }
        }

        // The maps put beside the saved file, each unless it is there. One may be a layered picture or a video of hundreds of
        // megabytes: a worker copies it to a temporary file, and the main thread only moves that to its place.
        IEnumerator<float> TakeOutSteps(List<FbxExternalMedia.EmbeddedMap> maps, string path, MediaOwnership made, bool sliced)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            foreach (var map in maps)
            {
                if (File.Exists(map.output)) continue;
                // A name of its own: the worker of a stopped save may still be at its copy of the same map.
                string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + FbxExport.TemporaryExtension);
                try
                {
                    using (var copy = Work("Taking the maps out of " + Path.GetFileName(path),
                               stopped => FbxExport.WriteTemporary(temporary, to => File.Copy(map.file, to), stopped), 0.1f, sliced))
                        while (copy.MoveNext()) yield return copy.Current;
                    FbxExternalMedia.PutInPlace(map, temporary, made.files, made.folders);
                }
                finally { FbxExport.DropLeftover(temporary); }
            }
        }

        static List<Exception> RollbackMedia(List<string> files, List<string> folders)
        {
            var errors = new List<Exception>();
            foreach (string file in files)
            {
                try { FbxExternalMedia.DeleteCreated(file); }
                catch (Exception error) { errors.Add(error); }
            }
            for (int i = folders.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (Directory.Exists(folders[i]) && Directory.GetFileSystemEntries(folders[i]).Length == 0)
                        FbxExternalMedia.DeleteCreated(folders[i]);
                }
                catch (Exception error) { errors.Add(error); }
            }
            return errors;
        }

        internal void ExportScene(FbxScene scene, string path, int format, FbxIOSettings io)
        {
            using var exporter = FbxExporter.Create(Manager, "MeshLabExport");
            if (!exporter.Initialize(path, format, io))
                throw new IOException($"FBX SDK cannot write '{path}'.");
            if (!exporter.SetFileExportVersion(WriterVersion(Major, Minor)))
                throw new IOException($"FBX SDK cannot write version {Major}.{Minor}.");
            if (!exporter.Export(scene))
                throw new IOException($"FBX SDK failed to write '{path}'.");
            var output = new FileInfo(path);
            if (!output.Exists || output.Length == 0) throw new IOException($"FBX SDK produced no file at '{path}'.");
        }

        /// <summary>Splits only polygons with new internal seams, retaining the entire source document.</summary>
        public void SplitPolygons(IReadOnlyDictionary<int, FbxPolygonSplit> plans)
            => EditTopology(plans, FbxPolygonSplitFile.Apply);

        // The meshes are told by identity, not by name: a file whose geometries share a name
        // (3ds Max often leaves them all unnamed) must not split the points of the others.
        internal int PreserveSmallUvSeams(ICollection<FbxMesh> meshes, int uvSet)
        {
            var plans = new Dictionary<int, FbxUvPointSplit>();
            for (int ordinal = 0; ordinal < Meshes.Count; ++ordinal) {
                var mesh = Meshes[ordinal];
                if (!meshes.Contains(mesh)) continue;
                var plan = SmallUvSeamPlan(mesh, uvSet);
                if (plan != null) plans.Add(ordinal, plan);
            }
            if (plans.Count == 0) return 0;
            EditTopology(plans, FbxPolygonSplitFile.ApplyUvPoints);
            return plans.Values.Sum(p => p.sources.Length - p.sources.Distinct().Count());
        }

        /// <summary>
        /// Makes each plan's geometry cleanup (<see cref="FbxGeometryCleanup"/>) in the mesh of its
        /// ordinal in <see cref="Meshes"/>, on the file's own records. The scene is replaced: mesh
        /// wrappers taken before the call no longer belong to it.
        /// </summary>
        internal void Clean(IReadOnlyDictionary<int, FbxCleanupPlan> plans)
        {
            if (plans.Count > 0) EditTopology(plans, FbxPolygonSplitFile.ApplyCleanup);
        }

        /// <summary>
        /// Gives each of <paramref name="meshes"/> that has normals but no smoothing an edge
        /// smoothing layer following those normals (see <see cref="FbxPolygonSplitFile.ApplyNormalSmoothing"/>).
        /// The scene is replaced: mesh wrappers taken before the call no longer belong to it.
        /// Returns how many meshes were offered.
        /// </summary>
        internal int SmoothFromNormals(ICollection<FbxMesh> meshes)
        {
            var plans = new Dictionary<int, bool>();
            for (int ordinal = 0; ordinal < Meshes.Count; ++ordinal)
                if (meshes.Contains(Meshes[ordinal])) plans.Add(ordinal, true);
            if (plans.Count == 0) return 0;
            EditTopology(plans, FbxPolygonSplitFile.ApplyNormalSmoothing);
            return plans.Count;
        }

        /// <summary>
        /// Joins the coincident control points of each mesh of <paramref name="ordinals"/> that share a
        /// corner with the same values (see <see cref="FbxPolygonSplitFile.ApplyPointJoins"/>):
        /// a Weld made in Unity, kept in the file. The meshes are named by their ordinal in
        /// <see cref="Meshes"/>: the scene is replaced, so mesh wrappers taken before the call no
        /// longer belong to it. <paramref name="fileUnitsPerUnityUnit"/> gives, by ordinal, how many of
        /// the file's units one Unity unit of the import is: the Weld's reach is measured in Unity's.
        /// Returns the points joined in each mesh, by ordinal.
        /// </summary>
        internal Dictionary<int, int> JoinWeldedPoints(IEnumerable<int> ordinals, bool mergeEdges,
            IReadOnlyDictionary<int, double> fileUnitsPerUnityUnit = null)
        {
            var plans = ordinals.Where(o => o >= 0 && o < Meshes.Count).Distinct().ToDictionary(o => o, o => o);
            var joined = new Dictionary<int, int>();
            if (plans.Count == 0) return joined;
            EditTopology(plans, (path, named) => {
                var perMesh = new Dictionary<string, int>();
                var units = new Dictionary<string, double>();
                if (fileUnitsPerUnityUnit != null)
                    foreach (var mesh in named)
                        if (fileUnitsPerUnityUnit.TryGetValue(mesh.Value, out double scale)) units[mesh.Key] = scale;
                FbxPolygonSplitFile.ApplyPointJoins(path, named.Keys, mergeEdges, perMesh, units);
                foreach (var mesh in perMesh) joined[named[mesh.Key]] = mesh.Value;
            });
            return joined;
        }

        static FbxUvPointSplit SmallUvSeamPlan(FbxMesh mesh, int uvSet)
        {
            var sets = FbxLayerChannels.UvElements(mesh);
            if (sets.Count <= uvSet) return null;
            var topology = new FbxLayerChannels.Topology(mesh);
            var uv = FbxLayerChannels.ReadUv(sets[uvSet], topology);
            int primarySet = uvSet == 0 && sets.Count > 1 ? 1 : 0;
            var primary = FbxLayerChannels.ReadUv(sets[primarySet], topology);
            // As Unity reads them: values that differ in a double's digits alone are one, not a seam.
            (double, double, double, double) Signature(int c) => ((float)primary[c*2], (float)primary[c*2+1], (float)uv[c*2], (float)uv[c*2+1]);
            // A corner of a polygon Unity's import discards has no vertex there: a point made
            // for it alone comes back as an unused vertex and a weld candidate after every save.
            var discarded = DiscardedCorners(mesh, topology);
            var groups = PointUvGroups(topology.cornerControlPoint, Signature, discarded);
            // Unity can merge nearby UV values even with weld/compression off.
            // Distinct control-point identities preserve coordinates and seams.
            var split = groups.Where(g => HasNearbyUvSeam(g.Value)).Select(g => g.Key).ToHashSet();
            return split.Count == 0 ? null : SplitUvPointIdentities(mesh.GetControlPointsCount(), topology.cornerControlPoint, split, Signature, discarded);
        }

        // The corners of the polygons that cross themselves (MeshValidation.SelfIntersects).
        static bool[] DiscardedCorners(FbxMesh mesh, FbxLayerChannels.Topology topology)
        {
            var discarded = new bool[topology.CornerCount];
            var corners = new List<(double, double, double)>();
            for (int c = 0; c < discarded.Length;)
            {
                int size = topology.polygonSizes[topology.cornerPolygon[c]];
                if (size >= 5)
                {
                    corners.Clear();
                    for (int k = 0; k < size; ++k)
                    {
                        var p = mesh.GetControlPointAt(topology.cornerControlPoint[c + k]);
                        corners.Add((p.X, p.Y, p.Z));
                    }
                    if (MeshValidation.SelfIntersects(corners))
                        for (int k = 0; k < size; ++k) discarded[c + k] = true;
                }
                c += Math.Max(1, size);
            }
            return discarded;
        }

        internal static Dictionary<int, HashSet<(double,double,double,double)>> PointUvGroups(int[] corners,
            Func<int,(double,double,double,double)> signature, bool[] discarded = null)
        {
            var groups = new Dictionary<int, HashSet<(double,double,double,double)>>();
            for (int c = 0; c < corners.Length; ++c) {
                if (discarded != null && discarded[c]) continue;
                int point = corners[c];
                if (!groups.TryGetValue(point, out var values)) {
                    values = new HashSet<(double,double,double,double)>(); groups.Add(point, values);
                }
                values.Add(signature(c));
            }
            return groups;
        }

        // Unity's import merged UV values closer than about 1e-3 apart (6000.2, welding and
        // compression off, the same at every atlas size); values within twice that get points
        // of their own. Each such point is an open edge in a DCC, so farther seams keep theirs.
        const double NearbyUvSeam = 2e-3;

        static bool HasNearbyUvSeam(HashSet<(double,double,double,double)> values)
        {
            bool Nearby(double au, double av, double bu, double bv)
                => (au - bu) * (au - bu) + (av - bv) * (av - bv) <= NearbyUvSeam * NearbyUvSeam;
            return values.Any(a => values.Any(b => a != b && Nearby(a.Item1,a.Item2,b.Item1,b.Item2)
                && Nearby(a.Item3,a.Item4,b.Item3,b.Item4)));
        }

        // A discarded corner takes no point of its own: it stays on the point it had.
        internal static FbxUvPointSplit SplitUvPointIdentities(int oldCount, int[] original, HashSet<int> split,
            Func<int,(double,double,double,double)> signature, bool[] discarded = null)
        {
            var sources = Enumerable.Range(0, oldCount).ToList(); var corners = (int[])original.Clone();
            var first = new HashSet<int>(); var assigned = new Dictionary<(int,(double,double,double,double)),int>();
            for (int c = 0; c < corners.Length; ++c) {
                int point = corners[c]; if (!split.Contains(point) || (discarded != null && discarded[c])) continue;
                var key = (point, signature(c));
                if (!assigned.TryGetValue(key, out int next)) {
                    next = first.Add(point) ? point : sources.Count;
                    if (next == sources.Count) sources.Add(point);
                    assigned.Add(key, next);
                }
                corners[c] = next;
            }
            return new FbxUvPointSplit { sources = sources.ToArray(), corners = corners };
        }

        internal void RefreshMeshes()
        {
            Meshes.Clear(); CollectMeshes(Scene.GetRootNode(), Meshes);
        }

        void EditTopology<T>(IReadOnlyDictionary<int,T> plans, Action<string,IReadOnlyDictionary<string,T>> edit)
        {
            string path = Path.Combine(scratch, "split.fbx");
            // This wrapper has no object IDs. Carry mesh ordinals through scratch
            // export as unique identities and restore authored names before publish.
            var identities = SaveSplitScratch(path);
            edit(path, plans.ToDictionary(p => identities[p.Key].identity, p => p.Value));
            var replacement = FbxScene.Create(Manager, "MeshLabSplitDocument");
            try
            {
                using var importer = FbxImporter.Create(Manager, "MeshLabSplitImport");
                if (!importer.Initialize(path, -1, Manager.GetIOSettings()) || !importer.Import(replacement))
                    throw new IOException("FBX SDK cannot read the local seam split.");
                RestoreSplitNames(replacement, identities);
            }
            catch { replacement.Destroy(); throw; }
            Scene.Destroy();
            Scene = replacement;
            RefreshMeshes();
        }

        (string identity, string name)[] SaveSplitScratch(string path)
        {
            string prefix = "MeshLabSplit_" + Guid.NewGuid().ToString("N") + "_";
            var identities = Meshes.Select((mesh, i) => (identity: prefix + i, name: mesh.GetName())).ToArray();
            try
            {
                for (int i = 0; i < Meshes.Count; ++i) Meshes[i].SetName(identities[i].identity);
                // A scratch file in the document's own folder, read back at once: the project's media are not imported
                // for it (that is the AssetDatabase, main thread only, and the edit may run on a worker). The real save imports them.
                SaveWithSettings(path, new FbxWriteSettings(true, EmbedsMedia), false, importMedia: _ => { }, requireMedia: false);
            }
            finally { for (int i = 0; i < Meshes.Count; ++i) Meshes[i].SetName(identities[i].name); }
            return identities;
        }

        static void RestoreSplitNames(FbxScene replacement, (string identity, string name)[] identities)
        {
            var meshes = new List<FbxMesh>(); CollectMeshes(replacement.GetRootNode(), meshes);
            var names = identities.ToDictionary(i => i.identity, i => i.name);
            if (meshes.Count != names.Count) throw new IOException("FBX split changed the source mesh identities.");
            foreach (var mesh in meshes)
            {
                string key = mesh.GetName();
                if (!names.Remove(key, out string name)) throw new IOException("FBX split lost a source mesh identity.");
                mesh.SetName(name);
            }
        }

        /// <summary>The writer for the file version, or the oldest one newer than it.</summary>
        internal static string WriterVersion(int major, int minor)
        {
            string best = WriterVersions[WriterVersions.Length - 1].writer;
            foreach (var (ma, mi, writer) in WriterVersions)
                if (ma > major || (ma == major && mi >= minor)) best = writer;
            return best;
        }

        static bool IsBinary(string path)
        {
            var head = new byte[18];
            using (var stream = File.OpenRead(path))
                if (stream.Read(head, 0, head.Length) != head.Length) return false;
            return System.Text.Encoding.ASCII.GetString(head) == "Kaydara FBX Binary";
        }

        static void CollectMeshes(FbxNode node, List<FbxMesh> meshes)
        {
            if (node == null) return;
            var mesh = node.GetMesh();
            if (mesh != null && !meshes.Contains(mesh)) meshes.Add(mesh);
            for (int i = 0; i < node.GetChildCount(); i++) CollectMeshes(node.GetChild(i), meshes);
        }

        /// <summary>
        /// Work on the document with no Unity object in it, in the steps of a job: on a worker when <paramref name="sliced"/>
        /// (<see cref="UiJob.Wait"/>), the editor drawing meanwhile, else in the call that drains the steps. A job that stops
        /// before the work ends disposes the document as ever: the work goes on with it, and releases it at its end.
        /// </summary>
        internal IEnumerator<float> Work(string phase, Action work, float progress, bool sliced)
            => Work(phase, _ => work(), progress, sliced);

        /// <summary>As <see cref="Work(string, Action, float, bool)"/>, the work told when its job has stopped meanwhile.</summary>
        IEnumerator<float> Work(string phase, Action<CancellationToken> work, float progress, bool sliced)
        {
            if (!sliced)
            {
                work(CancellationToken.None);
                yield break;
            }
            using var wait = UiJob.Wait(phase, stopped => Working(work, stopped), _ => { }, progress);
            while (wait.MoveNext()) yield return wait.Current;
        }

        // False when the job stopped before the work began: what it works on may be gone.
        bool Working(Action<CancellationToken> work, CancellationToken stopped)
        {
            lock (gate)
            {
                if (disposed || stopped.IsCancellationRequested) return false;
                working = true;
            }
            try { work(stopped); }
            finally
            {
                bool last;
                lock (gate)
                {
                    working = false;
                    last = disposed;
                }
                if (last) Release();
            }
            return true;
        }

        bool AtWork()
        {
            lock (gate) return working;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                if (working) return;
            }
            Release();
        }

        void Release()
        {
            Manager.Destroy();
            DeleteScratch();
        }

        void DeleteScratch()
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // A leftover temp folder is harmless, and what the document was read for is done.
                UvtLog.Verbose($"[FBX Export] The scratch folder '{scratch}' is left behind: {error.Message}");
            }
        }
    }

    /// <summary>Per-corner access to an FBX mesh's UV sets and vertex colours.</summary>
    internal static class FbxLayerChannels
    {
        internal const int MaxUnityUvChannels = 8;

        internal static readonly FbxLayerElement.EType[] UvTypes =
        {
            FbxLayerElement.EType.eTextureDiffuse, FbxLayerElement.EType.eTextureDiffuseFactor,
            FbxLayerElement.EType.eTextureEmissive, FbxLayerElement.EType.eTextureEmissiveFactor,
            FbxLayerElement.EType.eTextureAmbient, FbxLayerElement.EType.eTextureAmbientFactor,
            FbxLayerElement.EType.eTextureSpecular, FbxLayerElement.EType.eTextureSpecularFactor,
            FbxLayerElement.EType.eTextureShininess, FbxLayerElement.EType.eTextureNormalMap,
            FbxLayerElement.EType.eTextureBump, FbxLayerElement.EType.eTextureTransparency,
            FbxLayerElement.EType.eTextureTransparencyFactor, FbxLayerElement.EType.eTextureReflection,
            FbxLayerElement.EType.eTextureReflectionFactor, FbxLayerElement.EType.eTextureDisplacement,
            FbxLayerElement.EType.eTextureDisplacementVector,
        };

        /// <summary>The mesh's polygon structure: corner count per polygon and control point per corner.</summary>
        internal readonly struct Topology
        {
            public readonly int[] polygonSizes, cornerPolygon, cornerControlPoint;
            public readonly int controlPointCount;
            public int CornerCount => cornerControlPoint.Length;

            public Topology(FbxMesh mesh)
            {
                int polygons = mesh.GetPolygonCount();
                polygonSizes = new int[polygons];
                int corners = 0;
                for (int p = 0; p < polygons; p++)
                {
                    polygonSizes[p] = mesh.GetPolygonSize(p);
                    corners += polygonSizes[p];
                }
                cornerPolygon = new int[corners];
                cornerControlPoint = new int[corners];
                for (int p = 0, c = 0; p < polygons; p++)
                    for (int k = 0; k < polygonSizes[p]; k++, c++)
                    {
                        cornerPolygon[c] = p;
                        cornerControlPoint[c] = mesh.GetPolygonVertex(p, k);
                    }
                controlPointCount = mesh.GetControlPointsCount();
            }
        }

        /// <summary>UV sets in the order Unity's importer numbers them (layer, then texture type).</summary>
        internal static List<FbxLayerElementUV> UvElements(FbxMesh mesh)
        {
            var list = new List<FbxLayerElementUV>();
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer == null) continue;
                foreach (var type in UvTypes)
                {
                    var uv = layer.GetUVs(type);
                    if (uv != null) list.Add(uv);
                }
            }
            return list;
        }

        /// <summary>
        /// The colour set Unity imports: layer 0's, or null. Unity reads vertex colours from
        /// layer 0 only (Documentation~/Dev/Fbx/FBX.md §3); a set on another
        /// layer is invisible to it and is left alone.
        /// </summary>
        internal static FbxLayerElementVertexColor ColorElement(FbxMesh mesh)
            => mesh.GetLayerCount() > 0 ? mesh.GetLayer(0)?.GetVertexColors() : null;

        /// <summary>
        /// Adds a UV set holding a two-digit corner index and mesh ordinal so a Unity import
        /// of the file tells which FBX corner every vertex came from; returns the Unity UV
        /// channel the tag lands in. Only for the throwaway tagged copy.
        /// </summary>
        internal static int AddCornerTag(FbxMesh mesh, int ordinal)
        {
            var topology = new Topology(mesh);
            if (topology.CornerCount >= 1 << 24)
                throw new InvalidOperationException($"Mesh '{mesh.GetName()}' has too many corners to tag exactly.");
            if (ordinal < 0 || ordinal >= CornerTagRadix)
                throw new InvalidOperationException("The FBX has too many meshes to tag exactly.");
            var existing = UvElements(mesh);
            FbxLayerElementUV tag;
            int channel;
            if (existing.Count < MaxUnityUvChannels)
            {
                channel = existing.Count;
                tag = FbxLayerElementUV.Create(mesh, "MeshLabCornerTag");
                LayerAfterLastUv(mesh).SetUVs(tag, FbxLayerElement.EType.eTextureDiffuse);
            }
            else
            {
                // All eight channels are taken; the copy sacrifices the last one.
                channel = MaxUnityUvChannels - 1;
                tag = existing[channel];
            }
            tag.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
            tag.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
            var direct = tag.GetDirectArray();
            direct.SetCount(topology.CornerCount);
            for (int c = 0; c < topology.CornerCount; c++)
                direct.SetAt(c, new FbxVector2(c % CornerTagRadix, -(ordinal * CornerTagRadix + c / CornerTagRadix + 1)));
            tag.GetIndexArray().SetCount(0);
            return channel;
        }

        // Split the 24-bit corner ID so neither component spans millions of values.
        // Compression quantizes each component's range; the ordinal is a constant offset.
        internal const int CornerTagRadix = 4096;

        /// <summary>Per-corner values (2 per corner) of a UV set.</summary>
        internal static double[] ReadUv(FbxLayerElementUV element, in Topology topology)
        {
            var direct = element.GetDirectArray();
            var slots = DirectSlots(element, element.GetIndexArray(), direct.GetCount(), topology);
            var values = new double[slots.Length * 2];
            for (int c = 0; c < slots.Length; c++)
            {
                if (slots[c] == NoValue) { values[c * 2] = values[c * 2 + 1] = double.NaN; continue; }
                var v = direct.GetAt(slots[c]);
                values[c * 2] = v.X; values[c * 2 + 1] = v.Y;
            }
            return values;
        }

        /// <summary>Per-corner values (4 per corner) of a colour set.</summary>
        internal static double[] ReadColor(FbxLayerElementVertexColor element, in Topology topology)
        {
            var direct = element.GetDirectArray();
            var slots = DirectSlots(element, element.GetIndexArray(), direct.GetCount(), topology);
            var values = new double[slots.Length * 4];
            for (int c = 0; c < slots.Length; c++)
            {
                if (slots[c] == NoValue) { Array.Fill(values, double.NaN, c * 4, 4); continue; }
                var v = direct.GetAt(slots[c]);
                values[c * 4] = v.mRed; values[c * 4 + 1] = v.mGreen; values[c * 4 + 2] = v.mBlue; values[c * 4 + 3] = v.mAlpha;
            }
            return values;
        }

        /// <summary>
        /// Writes the changed corners of UV set <paramref name="channel"/> (Unity numbering).
        /// Unchanged corners keep their exact stored values. The set is created when it is
        /// the next channel after the existing ones. Returns the number of corners written.
        /// </summary>
        internal static int WriteUv(FbxMesh mesh, int channel, in Topology topology, double[] values, bool[] changed)
        {
            var sets = UvElements(mesh);
            FbxLayerElementUV element;
            if (channel < sets.Count) element = sets[channel];
            else if (channel == sets.Count && channel < MaxUnityUvChannels)
            {
                element = FbxLayerElementUV.Create(mesh, "UVChannel_" + (channel + 1));
                element.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
                element.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
                LayerAfterLastUv(mesh).SetUVs(element, FbxLayerElement.EType.eTextureDiffuse);
            }
            else throw new InvalidOperationException(
                $"Mesh '{mesh.GetName()}' has {sets.Count} UV set(s); UV{channel} cannot be added without inventing the channels before it.");
            var direct = element.GetDirectArray();
            return Write(element, element.GetIndexArray(), direct.GetCount(), topology, values, changed, 2,
                i => { var v = direct.GetAt(i); return new[] { v.X, v.Y }; },
                v => direct.Add(new FbxVector2(v[0], v[1])),
                (i, v) => direct.SetAt(i, new FbxVector2(v[0], v[1])));
        }

        /// <summary>
        /// Removes UV set <paramref name="channel"/> (Unity numbering). Only the last set can go:
        /// Unity numbers sets in order, so removing one before others would renumber them.
        /// </summary>
        internal static void RemoveUv(FbxMesh mesh, int channel)
        {
            var sets = UvElements(mesh);
            if (channel >= sets.Count) return;
            if (channel != sets.Count - 1)
                throw new InvalidOperationException(
                    $"Mesh '{mesh.GetName()}': UV{channel} cannot be removed while UV{sets.Count - 1} stays — the sets after it would be renumbered.");
            // The wrapper hands out a new object per call, so the set is found by its place in
            // the order UvElements walks (layer, then texture type), not by reference.
            int index = 0;
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer == null) continue;
                foreach (var type in UvTypes)
                {
                    if (layer.GetUVs(type) == null) continue;
                    if (index++ == channel) { layer.SetUVs(null, type); return; }
                }
            }
        }

        /// <summary>Removes layer 0's colour set (the one Unity imports).</summary>
        internal static bool RemoveColor(FbxMesh mesh)
        {
            if (ColorElement(mesh) == null) return false;
            mesh.GetLayer(0).SetVertexColors(null);
            return true;
        }

        /// <summary>Writes the changed corners of layer 0's colour set, creating it there when layer 0 has none.</summary>
        internal static int WriteColor(FbxMesh mesh, in Topology topology, double[] values, bool[] changed)
        {
            var element = ColorElement(mesh);
            if (element == null)
            {
                element = FbxLayerElementVertexColor.Create(mesh, "VertexColors");
                element.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
                element.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
                Layer(mesh, 0).SetVertexColors(element);
            }
            var direct = element.GetDirectArray();
            return Write(element, element.GetIndexArray(), direct.GetCount(), topology, values, changed, 4,
                i => { var v = direct.GetAt(i); return new[] { v.mRed, v.mGreen, v.mBlue, v.mAlpha }; },
                v => direct.Add(new FbxColor(v[0], v[1], v[2], v[3])),
                (i, v) => direct.SetAt(i, new FbxColor(v[0], v[1], v[2], v[3])));
        }

        /// <summary>Layer 0's normal, tangent and binormal elements: the ones Unity's importer reads.</summary>
        internal static FbxLayerElementNormal NormalElement(FbxMesh mesh) => mesh.GetLayerCount() > 0 ? mesh.GetLayer(0)?.GetNormals() : null;
        internal static FbxLayerElementTangent TangentElement(FbxMesh mesh) => mesh.GetLayerCount() > 0 ? mesh.GetLayer(0)?.GetTangents() : null;
        internal static FbxLayerElementBinormal BinormalElement(FbxMesh mesh) => mesh.GetLayerCount() > 0 ? mesh.GetLayer(0)?.GetBinormals() : null;

        /// <summary>
        /// Writes the changed corners of layer 0's normals (xyz per corner, FBX space),
        /// creating the element there when the mesh has none. A new element on a mesh known
        /// to have no smoothing groups (<paramref name="unsmoothed"/>) is per control point,
        /// the layout Max reads for such a mesh, when every point has one normal; a hard edge
        /// cannot be held per point and keeps the per-corner layout.
        /// </summary>
        internal static int WriteNormals(FbxMesh mesh, in Topology topology, double[] values, bool[] changed, bool unsmoothed = false)
        {
            var element = NormalElement(mesh);
            if (element == null)
            {
                element = FbxLayerElementNormal.Create(mesh, "Normals");
                Layer(mesh, 0).SetNormals(element);
                if (unsmoothed && values.Length == topology.CornerCount * 3 && changed.Length == topology.CornerCount
                    && changed.All(c => c) && ConsistentPerControlPoint(topology, values, changed, 3, out var perPoint))
                {
                    element.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
                    element.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
                    var direct = element.GetDirectArray();
                    // A point no polygon uses still takes an entry: the array is one per point.
                    for (int p = 0; p < topology.controlPointCount; p++)
                        direct.Add(perPoint.TryGetValue(p, out var n) ? new FbxVector4(n[0], n[1], n[2], 0) : new FbxVector4(0, 0, 1, 0));
                    return changed.Length;
                }
            }
            return WriteVectors(element, topology, values, changed);
        }

        /// <summary>
        /// Writes the changed corners of layer 0's tangents and binormals (xyz per corner each,
        /// FBX space), creating the elements there when the mesh has none.
        /// </summary>
        internal static int WriteTangentFrame(FbxMesh mesh, in Topology topology, double[] tangents, double[] binormals, bool[] changed)
        {
            var tangent = TangentElement(mesh);
            if (tangent == null)
            {
                tangent = FbxLayerElementTangent.Create(mesh, "Tangents");
                Layer(mesh, 0).SetTangents(tangent);
            }
            var binormal = BinormalElement(mesh);
            if (binormal == null)
            {
                binormal = FbxLayerElementBinormal.Create(mesh, "Binormals");
                Layer(mesh, 0).SetBinormals(binormal);
            }
            int written = WriteVectors(tangent, topology, tangents, changed);
            WriteVectors(binormal, topology, binormals, changed);
            return written;
        }

        /// <summary>Per-corner xyz of a normal, tangent or binormal element.</summary>
        internal static double[] ReadVectors(FbxLayerElementTemplateFbxVector4 element, in Topology topology)
        {
            var direct = element.GetDirectArray();
            var slots = DirectSlots(element, element.GetIndexArray(), direct.GetCount(), topology);
            var values = new double[slots.Length * 3];
            for (int c = 0; c < slots.Length; c++)
            {
                if (slots[c] == NoValue) { Array.Fill(values, double.NaN, c * 3, 3); continue; }
                var v = direct.GetAt(slots[c]);
                values[c * 3] = v.X; values[c * 3 + 1] = v.Y; values[c * 3 + 2] = v.Z;
            }
            return values;
        }

        static int WriteVectors(FbxLayerElementTemplateFbxVector4 element, in Topology topology, double[] values, bool[] changed)
        {
            var direct = element.GetDirectArray();
            return Write(element, element.GetIndexArray(), direct.GetCount(), topology, values, changed, 3,
                i => { var v = direct.GetAt(i); return new[] { v.X, v.Y, v.Z }; },
                v => direct.Add(new FbxVector4(v[0], v[1], v[2], 0)),
                (i, v) => direct.SetAt(i, new FbxVector4(v[0], v[1], v[2], 0)));
        }

        /// <summary>Removes layer 0's normals (Unity then calculates them).</summary>
        internal static bool RemoveNormals(FbxMesh mesh)
        {
            if (NormalElement(mesh) == null) return false;
            mesh.GetLayer(0).SetNormals(null);
            return true;
        }

        /// <summary>Removes layer 0's tangents and binormals (Unity then calculates them).</summary>
        internal static bool RemoveTangentFrame(FbxMesh mesh)
        {
            bool any = false;
            if (TangentElement(mesh) != null) { mesh.GetLayer(0).SetTangents(null); any = true; }
            if (BinormalElement(mesh) != null) { mesh.GetLayer(0).SetBinormals(null); any = true; }
            return any;
        }

        // ── Shared element logic ──

        // Index into the direct array for every corner, by the element's mapping and reference modes;
        // NoValue where an indexed element gives the corner a negative index, as exporters write for
        // a corner the set does not cover.
        internal static int[] DirectSlots(FbxLayerElement element, FbxLayerElementArrayTemplateInt index, int directCount, in Topology topology)
        {
            var mapping = element.GetMappingMode();
            bool indexed = element.GetReferenceMode() != FbxLayerElement.EReferenceMode.eDirect;
            int indexCount = indexed ? index.GetCount() : 0;
            var slots = new int[topology.CornerCount];
            for (int c = 0; c < slots.Length; c++)
            {
                int slot = MappedSlot(mapping, c, topology);
                if (indexed)
                {
                    if (slot >= indexCount) throw new InvalidDataException("Layer element index array is shorter than its mapping requires.");
                    slot = index.GetAt(slot);
                    if (slot < 0) { slots[c] = NoValue; continue; }
                }
                if (slot < 0 || slot >= directCount)
                    throw new InvalidDataException($"{element.GetType().Name} ({mapping}, {element.GetReferenceMode()}) references value {slot} " +
                        $"outside its direct array of {directCount}.");
                slots[c] = slot;
            }
            return slots;
        }

        internal const int NoValue = -1;

        // The mapping's slot for corner c, before any index array.
        static int MappedSlot(FbxLayerElement.EMappingMode mapping, int c, in Topology topology)
        {
            switch (mapping)
            {
                case FbxLayerElement.EMappingMode.eByPolygonVertex: return c;
                case FbxLayerElement.EMappingMode.eByControlPoint: return topology.cornerControlPoint[c];
                case FbxLayerElement.EMappingMode.eByPolygon: return topology.cornerPolygon[c];
                case FbxLayerElement.EMappingMode.eAllSame: return 0;
                default: throw new InvalidDataException($"Unsupported layer element mapping {mapping}.");
            }
        }

        // One layer element's storage and the typed accessors of its direct array.
        sealed class ElementAccess
        {
            public FbxLayerElement element;
            public FbxLayerElementArrayTemplateInt index;
            public int directCount, arity;
            public Func<int, double[]> get;
            public Func<double[], int> add;
            public Action<int, double[]> set;
        }

        static int Write(FbxLayerElement element, FbxLayerElementArrayTemplateInt index, int directCount,
            in Topology topology, double[] values, bool[] changed, int arity,
            Func<int, double[]> get, Func<double[], int> add, Action<int, double[]> set)
        {
            int corners = topology.CornerCount;
            if (values.Length != corners * arity || changed.Length != corners)
                throw new ArgumentException("Channel values do not match the mesh's corners.");
            int written = changed.Count(c => c);
            if (written == 0) return 0;
            if (directCount == 0 && written != corners)
                throw new InvalidOperationException("A new layer element needs a value at every corner.");

            var access = new ElementAccess { element = element, index = index, directCount = directCount, arity = arity, get = get, add = add, set = set };
            if (directCount > 0 && WriteInPlace(access, topology, values, changed)) return written;
            WriteIndexedPerCorner(access, topology, values, changed);
            return written;
        }

        // Keeps the element's layout when the change fits it: per corner and direct, or per
        // control point with every corner of each touched point changed to one value.
        static bool WriteInPlace(ElementAccess access, in Topology topology, double[] values, bool[] changed)
        {
            var mapping = access.element.GetMappingMode();
            bool direct = access.element.GetReferenceMode() == FbxLayerElement.EReferenceMode.eDirect;
            if (mapping == FbxLayerElement.EMappingMode.eByPolygonVertex && direct)
            {
                for (int c = 0; c < changed.Length; c++)
                    if (changed[c]) access.set(c, Slice(values, c, access.arity));
                return true;
            }
            if (mapping != FbxLayerElement.EMappingMode.eByControlPoint
                || !ConsistentPerControlPoint(topology, values, changed, access.arity, out var perPoint))
                return false;
            foreach (var kv in perPoint)
            {
                if (direct) access.set(kv.Key, kv.Value);
                else access.index.SetAt(kv.Key, access.add(kv.Value));
            }
            return true;
        }

        // Anything else becomes per corner, indexed: the existing values stay where they
        // are, unchanged corners keep pointing at them, changed corners point at new ones.
        // Corners share an entry only on the same control point with the same value — a
        // continuous UV there; equal values on different points (overlapping or mirrored
        // shells) stay separate, or DCC importers would weld those islands together.
        static void WriteIndexedPerCorner(ElementAccess access, in Topology topology, double[] values, bool[] changed)
        {
            int corners = topology.CornerCount;
            int[] slots = access.directCount > 0 ? DirectSlots(access.element, access.index, access.directCount, topology) : null;
            var shared = new Dictionary<(int point, ValueKey value), int>();
            var cornerIndex = new int[corners];
            for (int c = 0; c < corners; c++)
            {
                if (changed[c]) continue;
                cornerIndex[c] = slots[c];
                if (slots[c] != NoValue) shared[(topology.cornerControlPoint[c], new ValueKey(access.get(slots[c])))] = slots[c];
            }
            for (int c = 0; c < corners; c++)
            {
                if (!changed[c]) continue;
                var value = Slice(values, c, access.arity);
                var key = (topology.cornerControlPoint[c], new ValueKey(value));
                if (!shared.TryGetValue(key, out int at)) shared[key] = at = access.add(value);
                cornerIndex[c] = at;
            }
            access.element.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
            access.element.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
            access.index.SetCount(corners);
            for (int c = 0; c < corners; c++) access.index.SetAt(c, cornerIndex[c]);
        }

        static bool ConsistentPerControlPoint(in Topology topology, double[] values, bool[] changed, int arity, out Dictionary<int, double[]> perPoint)
        {
            perPoint = new Dictionary<int, double[]>();
            var untouched = new HashSet<int>();
            for (int c = 0; c < topology.CornerCount; c++)
            {
                int cp = topology.cornerControlPoint[c];
                if (!changed[c]) { untouched.Add(cp); continue; }
                var value = Slice(values, c, arity);
                if (perPoint.TryGetValue(cp, out var existing))
                {
                    if (!new ValueKey(existing).Equals(new ValueKey(value))) return false;
                }
                else perPoint[cp] = value;
            }
            return !perPoint.Keys.Any(untouched.Contains);
        }

        static double[] Slice(double[] values, int corner, int arity)
        {
            var v = new double[arity];
            Array.Copy(values, corner * arity, v, 0, arity);
            return v;
        }

        internal static FbxLayer Layer(FbxMesh mesh, int index)
        {
            while (mesh.GetLayerCount() <= index)
                if (mesh.CreateLayer() < 0) throw new InvalidOperationException($"Cannot create layer {index} on '{mesh.GetName()}'.");
            return mesh.GetLayer(index);
        }

        // The layer after the last one holding a UV set: a new set there is numbered after all existing ones.
        static FbxLayer LayerAfterLastUv(FbxMesh mesh)
        {
            int last = -1;
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer == null) continue;
                foreach (var type in UvTypes)
                    if (layer.GetUVs(type) != null) { last = l; break; }
            }
            return Layer(mesh, last + 1);
        }

        internal readonly struct ValueKey : IEquatable<ValueKey>
        {
            readonly long a, b, c, d;
            public ValueKey(double[] v)
            {
                a = BitConverter.DoubleToInt64Bits(v[0]); b = BitConverter.DoubleToInt64Bits(v[1]);
                c = v.Length > 2 ? BitConverter.DoubleToInt64Bits(v[2]) : 0;
                d = v.Length > 3 ? BitConverter.DoubleToInt64Bits(v[3]) : 0;
            }
            public bool Equals(ValueKey o) => a == o.a && b == o.b && c == o.c && d == o.d;
            public override bool Equals(object obj) => obj is ValueKey k && Equals(k);
            public override int GetHashCode() => unchecked((a.GetHashCode() * 397) ^ (b.GetHashCode() * 31) ^ c.GetHashCode() ^ (d.GetHashCode() * 17));
        }
    }
}
#endif
