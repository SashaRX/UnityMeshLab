// FbxChannelWrite.cs — the strict FBX re-save for per-vertex channels (UV sets, vertex
// colours, and for the hub's save normals and tangents). The FBX document is edited
// through the FBX SDK: only the layer elements of the channels the tool changed are
// touched, and within them only the corners whose value changed. A polygon with a new
// internal seam is split using the import's triangles. Other polygons, control points,
// smoothing, the other channels, materials and nodes come through from the source.
// Nearby UV seams receive separate control-point identities so Unity's importer
// retains their distinct values; positions and polygon corners do not move.
// Output format and embedding follow project settings;
// the source file version is preserved, subject to the SDK's supported versions.
// Unity's FBX Exporter is not involved, so nothing is welded, re-packed
// or quantised. Normals and
// tangents are directions in the mesh's space, so they go back through the map fitted
// to the mesh's import (FbxSpaceFit).
//
// Unity numbers a mesh's vertices after splitting, welding and triangulating the FBX
// polygons; which FBX corner a vertex belongs to is recovered from a throwaway import
// of a tagged copy of the file (each corner's index stored in an extra UV set), whose
// vertices are bit-identical in position to the working meshes. FbxCornerMatch then
// pairs every corner with the working mesh's vertex. A corner that cannot be paired
// keeps its stored value; a write that would have to invent values is refused.
//
// The hub's full save also hands over a structure plan (generated LODs, sidecar
// collision, meshes with edited faces); FbxStructureWrite applies it to the same
// document after the channels, so one load and one save cover both.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal static class FbxChannelWrite
    {
        /// <summary>UV sets and vertex colours: what "Save channels only" writes.</summary>
        internal const FbxExportIntent ChannelsOnly = FbxExportIntent.AnyUv | FbxExportIntent.VertexColors;
        /// <summary>Everything this path writes: the channels, plus normals and tangents through the mesh's fit.</summary>
        internal const FbxExportIntent Supported = ChannelsOnly | FbxExportIntent.Normals | FbxExportIntent.Tangents;

        /// <summary>Whether <paramref name="assetPath"/> is one of the temporary copies a write imports and deletes.</summary>
        internal static bool IsTemporary(string assetPath) => FbxTempFolder.Contains(assetPath);

        /// <summary>
        /// Moves the FBX file at <paramref name="file"/>, written outside the project, into the temporary folder and imports it
        /// there once with the settings of <paramref name="sourceFbxPath"/>, its sidecar left out. Answers its asset path, which the
        /// caller gives to <see cref="DropTrial"/>. One import: a step of its own.
        /// </summary>
        internal static string ImportTrial(string file, string sourceFbxPath, FbxTempImport.Needs needs)
        {
            FbxTempFolder.MakeOnDisk();
            string tempPath = FbxTempFolder.NewPath("trial");
            Uv2AssetPostprocessor.bypassPaths.Add(tempPath);
            try
            {
                File.Move(file, Path.GetFullPath(tempPath));
                FbxTempImport.Import(tempPath, sourceFbxPath, needs);
                return tempPath;
            }
            catch
            {
                DropTrial(tempPath);
                throw;
            }
        }

        /// <summary>Deletes a copy <see cref="ImportTrial"/> imported; nothing for null.</summary>
        internal static void DropTrial(string tempPath)
        {
            if (tempPath == null) return;
            Uv2AssetPostprocessor.bypassPaths.Remove(tempPath);
            FbxTempFolder.Drop(tempPath);
        }

        /// <summary>True when every bit of <paramref name="intent"/> is a channel this path writes.</summary>
        internal static bool Handles(FbxExportIntent intent) => intent != FbxExportIntent.None && (intent & ~Supported) == 0;

        // The working mesh's data, read before anything is imported.
        sealed class Donor
        {
            public string name;
            public float[] positions;
            public int[] faces, faceSizes;
            public readonly Vector2[][] uvs = new Vector2[8][];
            /// <summary>UV channels the write leaves alone, for telling coincident candidates apart.</summary>
            public readonly Vector2[][] signatureUvs = new Vector2[8][];
            /// <summary>Colours the save does not write, compared like <see cref="signatureUvs"/>: bytes for an 8-bit stream, floats otherwise.</summary>
            public Color32[] signatureColors32;
            public Color[] signatureColors;
            /// <summary>Channels the import has and the working mesh no longer does (Cleanup removed them).</summary>
            public readonly bool[] removedUvs = new bool[8];
            /// <summary>UV channels the import has; a channel it lacks was added after the import.</summary>
            public readonly bool[] importedUvs = new bool[8];
            /// <summary>UV channels that may be what the import shows, though the tagged copy shows others.</summary>
            public readonly bool[] mayBeImported = new bool[8];
            /// <summary>UV channels of which the tagged copy shows other values than an untagged import: compared with the file's own.</summary>
            public readonly bool[] otherOnTags = new bool[8];
            public bool removedColors, removedNormals, removedTangents;
            /// <summary>The channels a tool says it wrote: edits whatever they hold.</summary>
            public FbxExportIntent written;
            /// <summary>Unity-space normals the save writes; with <see cref="tangents"/>, the normals the binormals are built from.</summary>
            public Vector3[] normals, frameNormals;
            public Vector4[] tangents;
            /// <summary>The tangents are taken only because the normals moved: a file without a frame keeps none.</summary>
            public bool tangentsFollowNormals;
            /// <summary>
            /// A normals-only save: the file's tangents stay, and only their binormals are rebuilt
            /// on the new normals.
            /// </summary>
            public bool keepFileTangents;
            public bool[] shadingSubmeshes, selectedCorners;
            public int[] cornerSubmeshes;
            public HashSet<int>[] submeshVertices;
            /// <summary>The corner match the seam splits were found by, for the write to take; null when it has to be made again.</summary>
            public FbxCornerMatch.Result match;
            public bool HasValues => colors != null || normals != null || tangents != null || uvs.Any(uv => uv != null);
            public Color32[] colors32;
            public Color[] colors;
            /// <summary>The mesh stores colours as bytes: compare them as Color32, not as floats.</summary>
            public bool colorsAreBytes;
        }

        // What the tagged import says about each FBX corner of one mesh.
        internal sealed class Tagged
        {
            public int ordinal;
            /// <summary>Another FBX mesh imported under the same name: a lookup by name may mean either.</summary>
            public bool ambiguous;
            public float[] cornerPositions;
            public readonly Vector2[][] uvs = new Vector2[8][];
            public Color32[] colors32;
            public Color[] colors;
            public Vector3[] normals;
            public Vector4[] tangents;
            /// <summary>The FBX corner of each vertex of the import's triangles, submesh by submesh.</summary>
            public int[][] submeshCorners;
            /// <summary>Corners per face of each submesh: 3, or 4 for a Keep Quads submesh.</summary>
            public int[] submeshFaceSizes;

            /// <summary>The file's faces with the values of UV channel <paramref name="ch"/>, by corner.</summary>
            internal FbxUvCompare.Side UvSide(int ch) => new FbxUvCompare.Side
            {
                positions = cornerPositions, uv0 = ch == 0 ? null : uvs[0], values = uvs[ch],
                faces = submeshCorners.SelectMany(corners => corners).ToArray(),
                faceSizes = submeshCorners.SelectMany((corners, s) => Enumerable.Repeat(submeshFaceSizes[s], corners.Length / submeshFaceSizes[s])).ToArray(),
            };

            /// <summary>A copy that shares no array with this one: a cached import is handed out as copies.</summary>
            public Tagged Clone()
            {
                var copy = new Tagged
                {
                    ordinal = ordinal,
                    ambiguous = ambiguous,
                    cornerPositions = (float[])cornerPositions?.Clone(),
                    colors32 = (Color32[])colors32?.Clone(),
                    colors = (Color[])colors?.Clone(),
                    normals = (Vector3[])normals?.Clone(),
                    tangents = (Vector4[])tangents?.Clone(),
                    submeshCorners = submeshCorners == null ? null : Array.ConvertAll(submeshCorners, c => (int[])c?.Clone()),
                    submeshFaceSizes = (int[])submeshFaceSizes?.Clone(),
                };
                for (int ch = 0; ch < uvs.Length; ch++) copy.uvs[ch] = (Vector2[])uvs[ch]?.Clone();
                return copy;
            }

            /// <summary>The triangles of the import's faces, a quad two.</summary>
            public int TriangleCount => submeshCorners.Select((corners, s) => corners.Length / submeshFaceSizes[s] * (submeshFaceSizes[s] - 2)).Sum();

            /// <summary>The import's faces as triangles (quads split along their first diagonal), as FBX corners.</summary>
            public int[] TriangleCorners()
            {
                var triangles = new List<int>();
                for (int s = 0; s < submeshCorners.Length; s++)
                {
                    var corners = submeshCorners[s];
                    if (submeshFaceSizes[s] != 4) { triangles.AddRange(corners); continue; }
                    for (int f = 0; f + 3 < corners.Length; f += 4)
                        triangles.AddRange(new[] { corners[f], corners[f + 1], corners[f + 2], corners[f], corners[f + 2], corners[f + 3] });
                }
                return triangles.ToArray();
            }
        }

        // Counts are provisional until the caller has the file outcome. A failed import
        // can be retried without rewriting points only if the required settings were applied.
        internal sealed class WeldWriteReport
        {
            internal readonly Dictionary<string, int> joined = new Dictionary<string, int>(StringComparer.Ordinal);
            internal Action<string, ImportAssetOptions> importAsset = AssetDatabase.ImportAsset;
            internal bool retryImport;
        }

        /// <summary>
        /// Writes the intent's channels of <paramref name="entries"/> into the FBX at
        /// <paramref name="sourceFbxPath"/> (or into a new file at <paramref name="outputFbxPath"/>),
        /// together with the new and replaced geometry of <paramref name="structure"/> when one
        /// is given, then reimports it and relinks <paramref name="sceneRoot"/>. Everything goes
        /// into one load and one save of the document: a refusal anywhere leaves the file as
        /// it was. Validation-only mode checks the disposable document without saving or importing the output.
        /// Returns true when validation succeeded or a file was written with the required import settings;
        /// <see cref="WriteOutcome"/> tells a file written without them from one not written.
        /// </summary>
        internal static bool Write(string sourceFbxPath, IEnumerable<MeshEntry> entries, FbxExportIntent intent,
            string outputFbxPath, LODGroup sceneRoot, FbxStructurePlan structure = null, FbxExport.ShadingSelection shadingSelection = null, bool validationOnly = false)
            => WriteOutcome(sourceFbxPath, entries, intent, outputFbxPath, sceneRoot, structure, shadingSelection, validationOnly) == FbxWriteOutcome.Written;

        /// <summary>
        /// <see cref="Write"/> with what it came to: not written, nothing to change, written, or
        /// written without an import setting it needs (the file is changed and imported either
        /// way). Validation-only mode returns <see cref="FbxWriteOutcome.Written"/> for a save that would be.
        /// </summary>
        internal static FbxWriteOutcome WriteOutcome(string sourceFbxPath, IEnumerable<MeshEntry> entries, FbxExportIntent intent,
            string outputFbxPath, LODGroup sceneRoot, FbxStructurePlan structure = null, FbxExport.ShadingSelection shadingSelection = null, bool validationOnly = false,
            WeldWriteReport weld = null)
        {
            var run = new WriteRun();
            UiJob.RunToEnd(WriteSteps(sourceFbxPath, entries, intent, outputFbxPath, sceneRoot, structure, shadingSelection, validationOnly, weld, run, sliced: false));
            return run.outcome;
        }

        /// <summary>What a <see cref="WriteSteps"/> came to, once its steps are over.</summary>
        internal sealed class WriteRun
        {
            internal FbxWriteOutcome outcome = FbxWriteOutcome.NotWritten;
            /// <summary>Whether the steps ran to their end (false: stopped before the file was touched, or an error).</summary>
            internal bool over;
            /// <summary>Whether the file on disk was replaced: what follows (its import) must not be stopped.</summary>
            internal bool written;
        }

        /// <summary>
        /// <see cref="WriteOutcome"/> in the steps of a job's sliced stage (<paramref name="sliced"/>): the meshes read, the FBX
        /// loaded on a worker while the editor draws, the tagged copy imported, the document edited, the trial imports, each a
        /// step of its own, the document written beside the file on a worker, and the swap of the file with the import that
        /// follows it the last step, which never stops half way. A job that stops before that last step (Cancel) leaves the
        /// file as it was. The progress yielded goes from 0 to 1 over the file.
        /// Not <paramref name="sliced"/>: the FBX is loaded on the caller's thread (a drain such as <see cref="WriteOutcome"/>).
        /// </summary>
        internal static IEnumerator<float> WriteSteps(string sourceFbxPath, IEnumerable<MeshEntry> entries, FbxExportIntent intent,
            string outputFbxPath, LODGroup sceneRoot, FbxStructurePlan structure, FbxExport.ShadingSelection shadingSelection, bool validationOnly,
            WeldWriteReport weld, WriteRun run, bool sliced, ModelImportBatch batch = null)
        {
            using var tempFolderHold = FbxTempFolder.Hold();
            string targetFbxPath = string.IsNullOrEmpty(outputFbxPath) ? sourceFbxPath : outputFbxPath;
            using var phases = validationOnly ? null : FbxSavePhases.Begin(targetFbxPath);
            bool isVariant = !string.Equals(targetFbxPath, sourceFbxPath, StringComparison.OrdinalIgnoreCase);
            bool hasStructure = structure != null && !structure.IsEmpty;
            if (shadingSelection != null && ((!isVariant && !shadingSelection.allowSourceOverwrite) || hasStructure ||
                (intent & ~(FbxExportIntent.Normals | FbxExportIntent.Tangents)) != 0))
                throw new InvalidOperationException("Selected shading requires a separate FBX or explicit source overwrite, with normals/tangents intent and no structure edits.");
            // A changed material reaches Unity through the written file's importer remap; a file
            // written outside the project has no importer, so its slots would carry a name only.
            bool inProject = targetFbxPath.StartsWith("Assets/", StringComparison.Ordinal) || targetFbxPath.StartsWith("Packages/", StringComparison.Ordinal);
            if (!inProject && hasStructure && FbxStructureWrite.NeedsImporterRemap(structure, sourceFbxPath))
                throw new FbxStructureRefusalException(
                    $"'{Path.GetFileName(targetFbxPath)}' is written outside the project: the changed materials could only go in as names, without the importer remap that maps them to their assets");

            // The import that follows a source save recreates the file's meshes: the renderers
            // showing them are noted now, by name, so a node whose name differs from its mesh's
            // (Wheel_LOD0 showing Wheel) takes the recreated mesh after the import.
            // Written by this session from these very meshes and untouched since: nothing to write, known before any import.
            // The meshes are read one a step when sliced: a model of many meshes is read while the editor draws.
            var entryList = entries as IList<MeshEntry> ?? entries.ToList();
            Hash128? savedContent = null;
            // Not a variant: a caller of a variant export asks for the file and takes "unchanged" for a file not made.
            if (!validationOnly && !hasStructure && shadingSelection == null && !isVariant)
            {
                var content = new Hash128();
                using (var read = SavedContentSteps(sourceFbxPath, entryList, intent, h => content = h))
                    while (read.MoveNext()) if (sliced) yield return 0.01f;
                savedContent = content;
            }
            if (savedContent.HasValue && SavedAsIs(targetFbxPath, savedContent.Value))
            {
                UvtLog.Info($"[FBX Export] '{Path.GetFileName(targetFbxPath)}': nothing changed since its last save; file left as is.");
                run.outcome = FbxWriteOutcome.Unchanged;
                run.over = true;
                yield break;
            }
            var bindings = !isVariant && sceneRoot != null && !validationOnly ? FbxExport.CaptureSceneMeshReferences(sourceFbxPath, entries) : null;
            // A source node the write renames: the import replaces its objects, and the slots holding them take the new ones.
            var nodeRenames = !isVariant && !validationOnly && hasStructure ? structure.nodeRenames : null;
            nodeRenames?.NoteSlots(sceneRoot);
            var importer = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
            bool swapUv = importer != null && importer.swapUVChannels;
            bool generatedUv1 = importer != null && importer.generateSecondaryUV;
            // Meshes the structure step writes whole are not channel donors.
            var skip = hasStructure ? structure.WholeMeshNames() : null;
            bool fileNormals = importer != null && importer.importNormals == ModelImporterNormals.Import;
            var capture = new Capture
            {
                intent = intent, generatedUv1 = generatedUv1,
                fileNormals = shadingSelection != null || fileNormals,
                fileTangents = shadingSelection != null || (fileNormals && importer.importTangents == ModelImporterTangents.Import),
                shadingSelection = shadingSelection,
                replayed = ReplayedNames(sourceFbxPath),
            };
            // The meshes are read first without the lightmap UV baseline, which only takes edits away (a UV the
            // import already holds): with nothing to write the file is left before any import, and the baseline,
            // an import of the whole file, is made only when a UV is read as edited and it may say otherwise.
            List<Donor> donors = null;
            bool needsBaseline = false;
            using (var read = DonorsBeforeBaselineSteps(entryList, capture, skip, (d, n) => { donors = d; needsBaseline = n; }))
                while (read.MoveNext()) if (sliced) yield return 0.02f;
            FbxSavePhases.Mark("read meshes");
            if (donors != null && donors.Count == 0 && !hasStructure)
            {
                LogNothingToWrite(sourceFbxPath, entries, intent);
                run.outcome = FbxWriteOutcome.NotWritten;
                run.over = true;
                yield break;
            }
            // A structure edit of a mesh's UV1 bakes every generated UV1 into the file, read against the baseline too.
            bool againstImport = intent.IncludesUv(1) && (needsBaseline || (generatedUv1 && hasStructure && structure.wholeMeshUv1Edited));
            // The tagged copy read below holds the file's own UVs too, a value per corner, and the donors are held against
            // them there: no import for the baseline alone. Lightmap UVs that Unity generates are in no file, and Mesh
            // Compression rounds all UVs of a mesh by one range: the tags widen it, so a UV nobody edited is off there.
            bool compressed = importer != null && importer.meshCompression != ModelImporterMeshCompression.Off;
            bool againstTags = againstImport && !generatedUv1 && !compressed && donors != null;
            if (donors == null || (againstImport && !againstTags))
                using (var read = CaptureAgainstImportSteps(sourceFbxPath, entryList, capture, skip, againstImport, 0.1f, sliced, d => donors = d))
                    while (read.MoveNext()) if (sliced) yield return read.Current;
            // Writing UV1 switches 'Generate Lightmap UVs' off for the whole model, so every
            // mesh's generated UV1 goes into the file with it, edited or not.
            bool bakeUv1 = generatedUv1 && intent.IncludesUv(1)
                && (donors.Any(d => d.uvs[1] != null) || (hasStructure && structure.wholeMeshUv1Edited));
            var unloaded = new HashSet<string>(StringComparer.Ordinal);
            if (bakeUv1)
            {
                donors = new List<Donor>();
                using (var read = CaptureDonorsSteps(entryList, capture.WithBake(true), skip, donors))
                    while (read.MoveNext()) if (sliced) yield return 0.13f;
                var captured = CaptureUnloadedUv1(sourceFbxPath, donors, skip);
                unloaded.UnionWith(captured.Select(d => d.name));
                donors.AddRange(captured);
            }
            // A variant had UVs to write until they were found to be the file's own: it is asked for all the same.
            if (donors.Count == 0 && !hasStructure && !isVariant)
            {
                // The meshes carry edits, and the baseline finds every one of them in the file: it is saved already.
                bool upToDate = !validationOnly;
                if (upToDate) UvtLog.Info($"[FBX Export] '{Path.GetFileName(sourceFbxPath)}': nothing changed; file left as is.");
                else LogNothingToWrite(sourceFbxPath, entries, intent);
                run.outcome = upToDate ? FbxWriteOutcome.Unchanged : FbxWriteOutcome.NotWritten;
                run.over = true;
                yield break;
            }

            FbxSavePhases.Mark("read meshes");
            // The SDK reads the file on a worker (no Unity object in it) while the editor draws.
            FbxSourceDocument loaded = null;
            string fullSource = Path.GetFullPath(sourceFbxPath);
            if (sliced)
            {
                using var load = UiJob.Wait("Loading " + Path.GetFileName(sourceFbxPath), _ => FbxSourceDocument.Load(fullSource),
                    d => loaded = d, 0.2f, abandon: d => d.Dispose());
                while (load.MoveNext()) yield return load.Current;
            }
            else loaded = FbxSourceDocument.Load(fullSource);
            using var document = loaded;
            string file = Path.GetFileName(sourceFbxPath);
            FbxSavePhases.Mark("load FBX");
            if (sliced) yield return 0.35f;
            Dictionary<string, Tagged> tagged = null;
            HashSet<string> importedNames = null;
            using (var tagging = ImportTaggedSteps(sourceFbxPath, swapUv, false, sliced, (t, n) => { tagged = t; importedNames = n; }))
                while (tagging.MoveNext()) if (sliced) yield return tagging.Current;
            // The temporary copy deleted and the tags kept for the next save are the last mesh's step; what follows is its own.
            if (sliced) yield return 0.49f;
            FbxSavePhases.Mark("reading the tags");
            // It may leave no donor: a source is then left as it is further down, and a variant is written all the same.
            if (againstTags)
                using (var compare = AgainstTagsSteps(document, sourceFbxPath, entryList, capture, skip, tagged, donors, sliced, d => donors = d))
                    while (compare.MoveNext()) if (sliced) yield return compare.Current;
            LeaveOutUnplaceableUvs(document, donors, tagged, swapUv, file);
            // A Weld by position keeps hard edges. Read here: the setting is an editor preference, out of a worker's reach.
            bool weldKeepsHardEdges = hasStructure && WeldSettings.Mode == WeldMode.ByPosition;
            int splitPolygons = 0, joinedPoints = 0;
            var joinedByMesh = new Dictionary<string, int>(StringComparer.Ordinal);
            var weldClock = new System.Diagnostics.Stopwatch();
            // The polygons and points the channels need, before the channels: FBX SDK and arrays alone, as the channels are.
            void SplitAndJoin()
            {
                // An unloaded mesh keeps its polygons: one its imported lightmap UVs do not fit
                // has them unwrapped again instead (WriteRegeneratedUv1).
                splitPolygons = PrepareSeamSplits(document, donors.Where(d => !unloaded.Contains(d.name)).ToList(), tagged);
                if (!hasStructure) return;
                // A Weld's merged vertices: their coincident points are joined in the file, corners kept.
                weldClock.Start();
                joinedPoints = JoinWeldedPoints(document, structure.joins, tagged, file, weldKeepsHardEdges, joinedByMesh);
                weldClock.Stop();
            }
            using (var edit = document.Work("Matching the corners of " + file, SplitAndJoin, 0.5f, sliced))
                while (edit.MoveNext()) yield return edit.Current;
            if (weld != null)
                foreach (var joined in joinedByMesh) weld.joined[joined.Key] = joined.Value;
            if (sliced) yield return 0.52f;

            int meshesWritten = 0, cornersWritten = 0, donorsFound = 0, donorsMissing = 0;
            var written = new HashSet<int>();
            var channelsWritten = new HashSet<string>();
            var regenerate = new Dictionary<string, string>(StringComparer.Ordinal);
            // The channels into the document: FBX SDK and arrays alone, on a worker in a job's steps.
            void WriteDonors()
            {
                foreach (var donor in donors)
                {
                    if (!tagged.TryGetValue(donor.name, out var tag))
                    {
                        if (unloaded.Contains(donor.name))
                        {
                            regenerate[donor.name] = "its corner tags did not survive the import's mesh compression";
                            continue;
                        }
                        if (shadingSelection != null)
                            throw new InvalidOperationException($"'{donor.name}': no exact FBX corner mapping was found; foliage export was refused.");
                        if (importedNames.Contains(donor.name))
                            throw new InvalidOperationException(
                                $"'{donor.name}': the corner tags could not be decoded safely after import. " +
                                $"Mesh Compression may need to be reduced for '{sourceFbxPath}'; nothing was written.");
                        UvtLog.Warn($"[FBX Export] '{donor.name}' is not a mesh of '{sourceFbxPath}'; skipped.");
                        donorsMissing++;
                        continue;
                    }
                    donorsFound++;
                    if (tag.ambiguous)
                        throw new FbxStructureRefusalException($"'{donor.name}': several meshes of '{Path.GetFileName(sourceFbxPath)}' import under that name; which one it is cannot be told");
                    var mesh = document.Meshes[tag.ordinal];
                    RequireSelectedInstances(mesh, donor.name, shadingSelection);
                    if (unloaded.Contains(donor.name) && !PairUnloadedUv1)
                    {
                        regenerate[donor.name] = "pairing is off";
                        continue;
                    }
                    int corners;
                    try { corners = WriteMesh(mesh, donor, tag, swapUv, document.HasSmoothing(mesh.GetName()) == false, channelsWritten); }
                    catch (CornerPairingException ex) when (unloaded.Contains(donor.name))
                    {
                        regenerate[donor.name] = ex.reason;
                        continue;
                    }
                    if (corners == 0) continue;
                    if (!written.Add(tag.ordinal))
                        throw new InvalidOperationException($"FBX mesh '{mesh.GetName()}' is instanced by several Unity meshes; it cannot take edits from more than one.");
                    meshesWritten++;
                    cornersWritten += corners;
                }
            }
            using (var writing = document.Work("Writing the channels of " + file, WriteDonors, 0.55f, sliced))
                while (writing.MoveNext()) yield return writing.Current;
            if (sliced) yield return 0.6f;
            if (regenerate.Count > 0)
            {
                using (var unwrap = WriteRegeneratedUv1(document, sourceFbxPath, swapUv, regenerate, written, sliced,
                    (corners, splits) => { cornersWritten += corners; splitPolygons += splits; }))
                    while (unwrap.MoveNext()) if (sliced) yield return unwrap.Current;
                meshesWritten += regenerate.Count;
                channelsWritten.Add("UV1");
            }

            // After the channels: new nodes take the UV sets their source has by now, the ones
            // MeshLab added within the intent, and UV1 when it is being baked for the whole model.
            var structureLog = new List<string>();
            var options = new FbxStructureWrite.Options
            {
                swapUv = swapUv,
                preserveHierarchy = importer != null && importer.preserveHierarchy,
                writeTangents = importer != null && importer.importTangents == ModelImporterTangents.Import,
                requiredUvSets = bakeUv1 ? 2 : 0,
                editableUvSets = EditableUvSets(intent, swapUv, generatedUv1 && !bakeUv1),
                uv1Regenerated = generatedUv1 && !bakeUv1,
                writeColors = (intent & FbxExportIntent.VertexColors) != 0,
                keepsQuads = importer != null && importer.keepQuads,
                existingRemaps = MaterialRemaps(importer),
                fbxPath = targetFbxPath,
                sourceFbxPath = sourceFbxPath,
            };
            // The FBX meshes the channels write UV1 into, captured before the structure step
            // changes the mesh list; it writes none of them whole. With them those a Weld joined points
            // of: two values of a lightmap seam that had points of their own are on one now.
            var uvMeshes = donors.Where(d => d.uvs[1] != null && tagged.ContainsKey(d.name)).Select(d => d.name)
                .Concat(joinedByMesh.Where(joined => joined.Value > 0).Select(joined => joined.Key))
                .Select(name => document.Meshes[tagged[name].ordinal]).ToHashSet();
            int structural = 0;
            if (hasStructure)
            {
                using var edit = FbxStructureWrite.ApplySteps(document, tagged, structure, options, structureLog, sliced, made => structural = made);
                while (edit.MoveNext()) if (sliced) yield return 0.6f + 0.05f * edit.Current;
            }
            // A mesh a merge removed with its nodes is no longer in the file: its UV1 went with it.
            uvMeshes.ExceptWith(options.removedMeshes);
            if (structural > 0) document.RefreshMeshes();
            // A collision node put at the root's placement is imported once more before the
            // file is replaced: it must land at the root, its mesh where it was.
            FbxSavePhases.Mark("edit");
            if (sliced) yield return 0.65f;
            if (hasStructure && structure.rootPlacements.Count > 0)
                FbxCollisionPlacement.Verify(document, sourceFbxPath, structure.rootPlacements);
            // A pivot move is imported once more too: each shifted mesh must come back with every
            // vertex where the shift put it.
            if (hasStructure && (structure.pointShifts.Count > 0 || structure.nodeMoves.Count > 0))
                PivotMove.Verify(document, sourceFbxPath, structure);
            FbxSavePhases.Mark("trial import");
            if (sliced) yield return 0.8f;
            bool uv1Written = channelsWritten.Contains("UV1") || (options.uv1Written && structural > 0);
            // Lightmap UVs that Unity generates are not the file's: their seams need no points there.
            bool keepSeams = uv1Written || (joinedPoints > 0 && !generatedUv1);
            int seamPoints = 0;
            // Both replace the document's scene through the FBX SDK, with no Unity object: no mesh of it taken before is good after.
            void SmoothAndKeepSeams()
            {
                var wholeMeshes = options.wholeMeshes;
                if (wholeMeshes.Count > 0)
                {
                    // Meshes written whole carry Unity's normals but no smoothing; give them smoothing
                    // that follows those normals. The scene is replaced, so carry meshes by ordinal.
                    var uvOrdinals = uvMeshes.Select(m => document.Meshes.IndexOf(m)).ToList();
                    var wholeOrdinals = wholeMeshes.Select(m => document.Meshes.IndexOf(m)).ToList();
                    if (uvOrdinals.Contains(-1) || wholeOrdinals.Contains(-1))
                        throw new InvalidOperationException("FBX meshes written whole are not in the document; nothing was written.");
                    document.SmoothFromNormals(wholeMeshes);
                    uvMeshes = uvOrdinals.Select(i => document.Meshes[i]).ToHashSet();
                    wholeMeshes = wholeOrdinals.Select(i => document.Meshes[i]).ToList();
                }
                if (!keepSeams) return;
                if (hasStructure && options.uv1Written) uvMeshes.UnionWith(wholeMeshes);
                seamPoints = document.PreserveSmallUvSeams(uvMeshes, FbxUvSet(1, swapUv));
            }
            if (options.wholeMeshes.Count > 0 || keepSeams)
            {
                using (var edit = document.Work("Keeping the seams and smoothing of " + file, SmoothAndKeepSeams, 0.8f, sliced))
                    while (edit.MoveNext()) yield return edit.Current;
                if (sliced) yield return 0.82f;
            }
            if (options.wholeMeshes.Count > 0)
                structureLog.Add($"{options.wholeMeshes.Count} mesh(es) written whole take edge smoothing that follows their normals");
            if (seamPoints > 0)
                UvtLog.Info($"[FBX Export] Preserved nearby lightmap seams with {seamPoints} duplicate control points; positions and UVs unchanged.");

            // A variant none of whose meshes is in its source would be the source copied under the variant's name.
            // One asked for and not in it would be left out of the variant without a word: refused too.
            if (isVariant && donors.Count > 0 && donorsFound == 0 && regenerate.Count == 0 && structural == 0)
                throw new InvalidOperationException($"None of the meshes is a mesh of '{Path.GetFileName(sourceFbxPath)}'; the variant was not written.");
            if (isVariant && donorsMissing > 0)
                throw new InvalidOperationException($"{donorsMissing} of the meshes are not meshes of '{Path.GetFileName(sourceFbxPath)}'; the variant was not written.");
            // A variant written to another file is written whatever matches its source: the target may hold another variant.
            if (meshesWritten == 0 && structural == 0 && joinedPoints == 0 && shadingSelection == null && !isVariant)
            {
                UvtLog.Info($"[FBX Export] '{Path.GetFileName(sourceFbxPath)}': nothing changed; file left as is.");
                // A mesh skipped above is not in the file: what it carries was not saved, and a caller must not take it so.
                run.outcome = donorsMissing > 0 ? FbxWriteOutcome.NotWritten : FbxWriteOutcome.Unchanged;
                run.over = true;
                yield break;
            }
            if (bakeUv1 && uv1Written) RequireEveryUv1(sourceFbxPath, donors, hasStructure ? structure.WholeMeshNames() : null, importedNames);

            // The sidecar's UV2 replay is held off for the import that follows only when that
            // import brings a UV1 written (or removed) here; otherwise the sidecar still applies.
            bool uv1Changed = uv1Written || channelsWritten.Contains("UV1 (removed)");
            // Preflight exercises the same donor, instance and corner mapping checks in a disposable document.
            if (validationOnly) { run.outcome = FbxWriteOutcome.Written; run.over = true; yield break; }
            // A variant has its source's UV1 whether or not it is an edit: a sidecar left beside an earlier file of that
            // name holds other values.
            bool holdSidecar = uv1Changed || (isVariant && intent.IncludesUv(1) && ShowsItsOwnUv1(document, targetFbxPath, generatedUv1, FbxUvSet(1, swapUv), tagged));
            // A variant written over one already imported has an importer to set up before the
            // file's one import; a new file has one only once imported, and is imported again.
            bool variantImporter = isVariant && inProject && AssetImporter.GetAtPath(targetFbxPath) is ModelImporter;
            // A source overwritten in a batch (ModelImportBatch) is imported with the batch's other files, after all of
            // them are written; it is kept first, so a stop before that import puts it back. A variant, a file outside
            // the project or a foliage export imports on its own.
            var kept = batch != null && !batch.Imported && !isVariant && inProject && shadingSelection == null ? batch.Keep(targetFbxPath) : null;
            // The marker is set in the step that replaces the file, so that no other import takes it: a write that does not
            // happen leaves none, and a written file whose steps after the replacement failed has it, so the import that
            // follows skips the stale sidecar.
            void Replaced()
            {
                run.written = true;
                if (holdSidecar) Uv2AssetPostprocessor.fbxOverwritePaths.Add(targetFbxPath);
                FbxSavePhases.Written();
            }
            FbxSavePhases.Mark("edit");
            // The maps the save takes out of the file: they go with it when it is put back.
            var media = kept != null ? new FbxSourceDocument.MediaOwnership() : shadingSelection?.mediaOwnership;
            using (var save = document.SaveAtomicSteps(Path.GetFullPath(targetFbxPath), media, sliced))
            {
                bool saving = true;
                while (saving)
                {
                    try { saving = save.MoveNext(); }
                    catch (FbxExport.PostCommitException) { Replaced(); throw; }
                    finally { FbxSavePhases.Mark("write FBX"); }
                    if (saving) yield return 0.82f + 0.03f * save.Current;
                }
            }
            Replaced();
            // The file is written: what follows (its import, the scene relinked to it) is no longer stopped by a Cancel,
            // which waits for the file's last step. Each is a step of its own, so the editor draws between them.
            // In a batch the file can still be put back until the batch's import: Cancel is held from there (by the batch's owner).
            using var pastCancel = sliced && kept == null ? UiJob.HoldCancel() : null;
            string format = $"FBX {document.Major}.{document.Minor}, {FbxWriteSettings.FromProject().FormatName}";
            if (meshesWritten > 0)
                UvtLog.Info($"[FBX Export] {meshesWritten} mesh(es), {cornersWritten} corner value(s) of {string.Join(", ", channelsWritten.OrderBy(c => c))} -> {targetFbxPath} " +
                    $"({format}; {splitPolygons} polygon(s) split at new internal seams; other channels retained)");
            foreach (string line in structureLog) UvtLog.Info($"[FBX Export] {line} -> {targetFbxPath} ({format})");
            if (joinedPoints > 0)
                UvtLog.Info($"[FBX Export] Weld: {joinedPoints} coincident control point(s) joined in {weldClock.Elapsed.TotalSeconds:F1} s -> {targetFbxPath} ({format}; polygons and channels unchanged)");
            // What the written file lost of its polygons: said once it is on disk.
            if (splitPolygons > 0)
                UvtLog.Warn($"[FBX Export] '{Path.GetFileName(targetFbxPath)}': {splitPolygons} polygon(s) (quads or n-gons) were split into triangles " +
                    "where a new UV seam runs through them; the file's other polygons are as they were.");
            foreach (string warning in options.warnings) UvtLog.Warn($"[FBX Export] {warning} -> {targetFbxPath}");
            // A file of a batch goes on to its wait in the same step: no stop falls between its write and the wait that
            // puts it back when stopped.
            if (sliced && kept == null) yield return 0.85f;

            // A save-as outside the project is a plain file; nothing to import.
            if (!inProject)
            {
                Uv2AssetPostprocessor.fbxOverwritePaths.Remove(targetFbxPath);
                run.outcome = FbxWriteOutcome.Written;
                run.over = true;
                yield break;
            }
            // The file is written from here on. Import settings it needs (UV1 kept, material
            // remaps) that cannot be set (read-only metadata) fail the save: the file is still
            // imported, but the caller keeps the working copies unsaved, and a save once the
            // cause is fixed sets them. An import that fails (a third-party postprocessor) is
            // reported. A Weld caller needs that failure to keep its working meshes. Partial
            // foliage variants instead propagate import failures and remove the failed output. The
            // postprocessor consumes the overwrite marker; an import that throws before it runs
            // must not leave it for a later, unrelated import.
            bool configured = true, importFailed = false;
            void ConfigureVariant()
            {
                ConfigureLikeSource(sourceFbxPath, targetFbxPath, uv1Changed, options.materialRemaps);
                if (shadingSelection != null)
                {
                    var variant = (ModelImporter)AssetImporter.GetAtPath(targetFbxPath);
                    variant.importNormals = ModelImporterNormals.Import;
                    // A partial shading export must keep the source tangent calculation
                    // mode. Importing stored frames instead would change excluded shading.
                    EditorUtility.SetDirty(variant);
                    AssetDatabase.WriteImportSettingsIfDirty(targetFbxPath);
                }
            }
            void SetSourceImportSettings() => configured = SetImportSettings(targetFbxPath, () =>
            {
                if (uv1Written) KeepWrittenUv1(sourceFbxPath);
                MapMaterials(sourceFbxPath, options.materialRemaps);
                // A renamed node's mesh keeps its ID under its new name; the sidecar's names follow.
                nodeRenames?.BeforeImport();
            });
            void ImportFailed(Exception ex)
            {
                if (weld != null && !isVariant) weld.retryImport = configured;
                // The file still needs an import: the caller hears it as written without its import set up.
                configured = false;
                importFailed = true;
                UvtLog.Error($"[FBX Export] '{targetFbxPath}' was written, but setting up or running its import failed: {ex.Message}. Reimport it once the cause is fixed.");
                UvtLog.Verbose(ex.ToString());
            }
            if (kept != null)
            {
                // The settings now, the import with the batch's other files: these steps wait for it, and a stop meanwhile
                // (Cancel before the batch's import, an error in another file) puts the file and its .meta back.
                SetSourceImportSettings();
                var ticket = batch.Wait(targetFbxPath, kept, weld?.importAsset);
                // The sidecar's renames go back with the file, before it (its put-back may import it), however the
                // batch stops: a cancel disposing these steps here, or the batch putting back every waiting file.
                if (nodeRenames != null) ticket.undo = nodeRenames.RollBack;
                ticket.putBack = () =>
                {
                    foreach (var error in media.Rollback())
                        UvtLog.Warn($"[FBX Export] A map that the stopped save had taken out of '{targetFbxPath}' could not be removed: {error.Message}");
                };
                var parked = FbxSavePhases.Park();
                try
                {
                    while (!ticket.Over && !ticket.RolledBack) yield return 0.85f;
                }
                finally
                {
                    ModelImportBatch.RollBack(ticket);
                    FbxSavePhases.Unpark(parked, "import (with the other files)");
                }
                if (ticket.RolledBack)
                {
                    // Put back by the batch's end with no import: as a save stopped before its write.
                    run.written = false;
                    run.outcome = FbxWriteOutcome.NotWritten;
                    run.over = true;
                    yield break;
                }
                if (ticket.Error != null) ImportFailed(ticket.Error);
            }
            else
            {
                try
                {
                    try
                    {
                        if (!isVariant) SetSourceImportSettings();
                        else if (variantImporter)
                            configured = SetImportSettings(targetFbxPath, ConfigureVariant);
                        ModelImportPass.Run("Unity's import of the written FBX", 1, () =>
                        {
                            // The copies this write read go in the same pass, not in a refresh of their own.
                            FbxTempFolder.DeleteSpent();
                            if (!isVariant && weld != null)
                                weld.importAsset(targetFbxPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                            else ImportWrittenAsset(targetFbxPath, shadingSelection);
                        });
                    }
                    finally { Uv2AssetPostprocessor.fbxOverwritePaths.Remove(targetFbxPath); FbxSavePhases.Mark("import"); }
                    if (isVariant && !variantImporter)
                    {
                        // A new file has an importer only once imported: its settings follow the first import.
                        try
                        {
                            configured = SetImportSettings(targetFbxPath, ConfigureVariant);
                            if (configured) ReimportVariant(targetFbxPath, holdSidecar, shadingSelection);
                        }
                        finally { FbxSavePhases.Mark("import"); }
                    }
                }
                catch (Exception ex)
                {
                    if (shadingSelection != null) throw;
                    ImportFailed(ex);
                }
            }
            // The scene takes the imported meshes in a step of its own, after the import's.
            if (!importFailed && !isVariant && sceneRoot != null)
            {
                if (sliced) yield return 0.95f;
                try
                {
                    var meshNames = nodeRenames?.MeshNames;
                    bindings?.Relink(sourceFbxPath, meshNames);
                    FbxExport.RelinkSceneMeshReferences(sourceFbxPath, meshNames, sceneRoot);
                }
                catch (Exception ex)
                {
                    if (weld != null) weld.retryImport = configured;
                    configured = false;
                    UvtLog.Error($"[FBX Export] '{targetFbxPath}' was written and imported, but relinking the scene to it failed: {ex.Message}. Reimport it once the cause is fixed.");
                    UvtLog.Verbose(ex.ToString());
                }
            }
            // The renamed nodes' objects have new IDs: the LOD slots and the scenes and prefabs using the model follow.
            if (!importFailed && nodeRenames != null)
            {
                if (sliced)
                {
                    yield return 0.97f;
                    using var rebind = nodeRenames.RebindAhead(0.97f);
                    while (true)
                    {
                        // Work made ready early: without it the rebind below does all of it itself.
                        try { if (!rebind.MoveNext()) break; }
                        catch (Exception ex) when (!(ex is OutOfMemoryException))
                        {
                            UvtLog.Verbose($"[FBX Rename] '{targetFbxPath}': the files using it are rebound without the work done ahead: {ex}");
                            break;
                        }
                        yield return rebind.Current;
                    }
                }
                var warnings = new List<string>();
                try { nodeRenames.AfterImport(sceneRoot, warnings); }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    if (weld != null) weld.retryImport = configured;
                    configured = false;
                    UvtLog.Error($"[FBX Export] '{targetFbxPath}' was written and imported, but following the rename of its nodes failed: {ex.Message}");
                    UvtLog.Verbose(ex.ToString());
                }
                foreach (string warning in warnings) UvtLog.Warn($"[FBX Rename] '{targetFbxPath}': {warning}");
            }
            if (configured && !hasStructure && shadingSelection == null && savedContent.HasValue) RememberSaved(targetFbxPath, savedContent.Value);
            // The source's meshes now hold what its file holds: what was written into them in memory is in the file.
            if (configured && !isVariant)
                foreach (var entry in entryList)
                    if (entry?.fbxMesh != null) VertexChannels.ForgetWritten(entry.fbxMesh);
            // The UV1 now in the file was made for the import as it is: the settings turned off for it are no longer
            // offered back, whichever tab the save was made from.
            if (uv1Written && !isVariant) UvTransferInputPreparation.Keep(new[] { targetFbxPath });
            run.outcome = configured ? FbxWriteOutcome.Written : FbxWriteOutcome.WrittenUnconfigured;
            run.over = true;
        }

        // A lit mesh of the model the save did not load (another object of the same file)
        // keeps the lightmap UVs it imports with now: they go into the file as they are.
        // A name several meshes share cannot be told apart and is left to RequireEveryUv1.
        // A mesh without vertices (an FBX node whose geometry has no polygons) has no lightmap
        // UVs to keep.
        static List<Donor> CaptureUnloadedUv1(string sourceFbxPath, List<Donor> donors, ICollection<string> skip)
        {
            var loaded = new HashSet<string>(donors.Select(d => d.name), StringComparer.Ordinal);
            var unloaded = AssetDatabase.LoadAllAssetsAtPath(sourceFbxPath).OfType<Mesh>()
                .Where(m => m.vertexCount > 0)
                .GroupBy(m => m.name, StringComparer.Ordinal)
                .Where(g => g.Count() == 1 && !loaded.Contains(g.Key) && !MeshNaming.IsCollision(g.Key) && (skip == null || !skip.Contains(g.Key)))
                .Select(g => g.Single());
            var uv1Only = new Capture { intent = FbxExportIntent.UV1, generatedUv1 = true, bakeUv1 = true };
            var captured = new List<Donor>();
            foreach (var mesh in unloaded)
            {
                var donor = CaptureDonor(new MeshEntry { fbxMesh = mesh }, uv1Only);
                if (donor?.uvs[1] != null) captured.Add(donor);
            }
            if (captured.Count > 0)
                UvtLog.Info($"[FBX Export] 'Generate Lightmap UVs' goes off with this save; {string.Join(", ", captured.Select(d => $"'{d.name}'"))} " +
                    "(not loaded here) keep the lightmap UVs they import with now, written into the file.");
            return captured;
        }

        // With generation switched off, a mesh whose UV1 is not in the file has none: refuse
        // rather than drop the lightmap UVs of meshes the save could not carry.
        static void RequireEveryUv1(string sourceFbxPath, List<Donor> donors, ICollection<string> wholeMeshes, HashSet<string> importedNames)
        {
            var withUv1 = new HashSet<string>(donors.Where(d => d.uvs[1] != null).Select(d => d.name), StringComparer.Ordinal);
            if (wholeMeshes != null) withUv1.UnionWith(wholeMeshes);
            var lost = importedNames.Where(n => !withUv1.Contains(n) && !MeshNaming.IsCollision(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (lost.Count == 0) return;
            throw new InvalidOperationException(
                $"'Generate Lightmap UVs' is on for '{sourceFbxPath}'. Writing UV1 switches it off for the whole model, and " +
                $"{string.Join(", ", lost.Select(n => $"'{n}'"))} would lose the lightmap UVs Unity generates for them " +
                "(their imported lightmap UVs could not be carried into the file: several meshes share the name, or the import has none). " +
                "Load the whole model, or switch the setting off first; nothing was written.");
        }

        // ── Lightmap UVs unwrapped again for unloaded meshes ──

        /// <summary>Tests turn this off to send every unloaded mesh to <see cref="WriteRegeneratedUv1"/>.</summary>
        internal static bool PairUnloadedUv1 { get; set; } = true;

        /// <summary>A donor's vertices cannot be paired with the FBX corners exactly; <see cref="reason"/> says why, briefly.</summary>
        internal sealed class CornerPairingException : InvalidOperationException
        {
            public readonly string reason;
            /// <summary>The working mesh's faces are not the file's: no channel save can carry it, a rebuild can.</summary>
            public readonly bool geometryDiffers;
            public CornerPairingException(string reason, string message, bool geometryDiffers = false) : base(message)
            {
                this.reason = reason;
                this.geometryDiffers = geometryDiffers;
            }
        }

        /// <summary>
        /// Writes Unity's lightmap unwrap, with the model's own unwrap settings, into the UV1
        /// set of each mesh in <paramref name="reasons"/>: meshes the save did not load whose
        /// imported lightmap UVs could not be paired with the file's corners. Their corners
        /// come from an uncompressed tagged import, welded by position, UV0 and normal as
        /// Unity's import welds them, so the unwrap sees the import's connectivity; a polygon
        /// a chart seam runs through is split along the import's triangles. An FBX mesh several Unity
        /// meshes come from holds one UV1: it is refused when the save has written it already
        /// (<paramref name="taken"/>, by ordinal), or when the unwrap splits it. <paramref name="done"/> gets
        /// the corners written and the polygons split. In steps when <paramref name="sliced"/>: the import, one mesh's
        /// unwrap a step (Unity's, main thread only), then the file's polygons split in one pass and the values written on a worker.
        /// </summary>
        static IEnumerator<float> WriteRegeneratedUv1(FbxSourceDocument document, string sourceFbxPath, bool swapUv,
            Dictionary<string, string> reasons, HashSet<int> taken, bool sliced, Action<int, int> done)
        {
            InvalidOperationException TakenTwice(int ordinal) => new InvalidOperationException(
                $"FBX mesh '{document.Meshes[ordinal].GetName()}' is instanced by several Unity meshes; it cannot take the lightmap UVs of more than one.");
            var importer = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
            // Without Mesh Compression this is the import this save's tags came from, which the cache still holds.
            bool uncompressed = importer != null && importer.meshCompression != ModelImporterMeshCompression.Off;
            Dictionary<string, Tagged> tagged = null;
            using (var tagging = ImportTaggedSteps(sourceFbxPath, swapUv, uncompressed, sliced, (t, _) => tagged = t))
                while (tagging.MoveNext()) if (sliced) yield return 0.6f;
            var settings = LightmapUnwrapSettings(importer);
            var plans = new Dictionary<int, FbxPolygonSplit>();
            var unwrapped = new List<(string name, Tagged tag, FbxPolygonSplit plan, int[] triangles, Vector2[] uvs, Vector2?[] first)>();
            foreach (var pair in reasons)
            {
                if (sliced) yield return 0.61f;
                if (!tagged.TryGetValue(pair.Key, out var tag) || tag.ambiguous)
                    throw new InvalidOperationException(
                        $"'{pair.Key}': its lightmap UVs could not be carried into the file ({pair.Value}), and its corners cannot be told apart to unwrap it again; nothing was written.");
                if (taken.Contains(tag.ordinal)) throw TakenTwice(tag.ordinal);
                var topology = new FbxLayerChannels.Topology(document.Meshes[tag.ordinal]);
                var triangles = tag.TriangleCorners();
                var triangleUvs = UnwrapTriangles(pair.Key, tag, topology.CornerCount, triangles, settings);

                var conflicts = new bool[topology.CornerCount];
                var first = new Vector2?[topology.CornerCount];
                for (int i = 0; i < triangles.Length; i++)
                {
                    int c = triangles[i];
                    if (first[c] == null) first[c] = triangleUvs[i];
                    else if (first[c].Value != triangleUvs[i]) conflicts[c] = true;
                }
                var plan = FbxPolygonSplit.Plan(topology.polygonSizes, conflicts, triangles);
                if (plan.splitCount > 0) plans[tag.ordinal] = plan;
                unwrapped.Add((pair.Key, tag, plan, triangles, triangleUvs, first));
            }
            // A split numbers the mesh's corners anew: the unwrap of another Unity mesh of it, made on the old corners, no longer fits.
            foreach (int split in plans.Keys)
                if (unwrapped.Count(u => u.tag.ordinal == split) > 1) throw TakenTwice(split);

            int written = 0;
            void WriteUnwrapped()
            {
                if (plans.Count > 0) SplitKeepingOrder(document, plans);
                foreach (var (name, tag, plan, triangles, uvs, first) in unwrapped)
                {
                    var mesh = document.Meshes[tag.ordinal];
                    var topology = new FbxLayerChannels.Topology(mesh);
                    var values = SplitCornerUvs(plan, triangles, uvs, first, topology);
                    written += FbxLayerChannels.WriteUv(mesh, FbxUvSet(1, swapUv), topology, values, Enumerable.Repeat(true, topology.CornerCount).ToArray());
                    UvtLog.Warn($"[FBX Export] '{name}' (not loaded here): its imported lightmap UVs could not be carried into the file ({reasons[name]}); " +
                        "Unity's lightmap unwrap of the file's own corners, with this model's unwrap settings, was written instead. Rebake its lightmap if it was baked.");
                }
            }
            using (var writing = document.Work("Writing the lightmap UVs of " + Path.GetFileName(sourceFbxPath), WriteUnwrapped, 0.63f, sliced))
                while (writing.MoveNext()) yield return writing.Current;
            done(written, plans.Values.Sum(p => p.splitCount));
        }

        // One export and import of the document for every mesh to split; the meshes keep their ordinals.
        static void SplitKeepingOrder(FbxSourceDocument document, Dictionary<int, FbxPolygonSplit> plans)
        {
            var names = document.Meshes.Select(m => m.GetName()).ToArray();
            document.SplitPolygons(plans);
            if (!names.SequenceEqual(document.Meshes.Select(m => m.GetName())))
                throw new InvalidOperationException("FBX mesh order changed during the seam split; nothing was written.");
        }

        // The unwrap settings Unity's importer uses for this model's generated lightmap UVs.
        static UnwrapParam LightmapUnwrapSettings(ModelImporter importer)
        {
            UnwrapParam.SetDefaults(out var settings);
            if (importer == null) return settings;
            settings.angleError = Mathf.Clamp01(importer.secondaryUVAngleDistortion / 100f);
            settings.areaError = Mathf.Clamp01(importer.secondaryUVAreaDistortion / 100f);
            settings.hardAngle = importer.secondaryUVHardAngle;
            settings.packMargin = importer.secondaryUVPackMargin / 1024f;
            return settings;
        }

        // Unity's per-triangle lightmap unwrap of the import's triangles (FBX corners), welded
        // by position, UV0 and normal so charts follow the import's connectivity.
        static Vector2[] UnwrapTriangles(string name, Tagged tag, int corners, int[] triangles, UnwrapParam settings)
        {
            var weld = new Dictionary<(Vector3, Vector2, Vector3), int>();
            var vertexOf = new int[corners];
            var positions = new List<Vector3>();
            var uvs = new List<Vector2>();
            var normals = new List<Vector3>();
            for (int c = 0; c < corners; c++)
            {
                vertexOf[c] = -1;
                if (c * 3 >= tag.cornerPositions.Length || float.IsNaN(tag.cornerPositions[c * 3])) continue;
                var key = (new Vector3(tag.cornerPositions[c * 3], tag.cornerPositions[c * 3 + 1], tag.cornerPositions[c * 3 + 2]),
                    tag.uvs[0] != null ? tag.uvs[0][c] : Vector2.zero, tag.normals != null ? tag.normals[c] : Vector3.zero);
                if (!weld.TryGetValue(key, out int v))
                {
                    weld[key] = v = positions.Count;
                    positions.Add(key.Item1); uvs.Add(key.Item2); normals.Add(key.Item3);
                }
                vertexOf[c] = v;
            }
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            try
            {
                mesh.SetVertices(positions);
                mesh.SetUVs(0, uvs);
                if (tag.normals != null) mesh.SetNormals(normals);
                mesh.SetTriangles(Array.ConvertAll(triangles, c => vertexOf[c]), 0);
                var uv = Unwrapping.GeneratePerTriangleUV(mesh, settings);
                if (uv == null || uv.Length != triangles.Length)
                    throw new InvalidOperationException($"'{name}': Unity's lightmap unwrap failed; nothing was written.");
                return uv;
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // UV1 per corner of the (possibly split) mesh: a split polygon's triangles take their
        // own unwrap values, an unsplit polygon's corners the value all their triangles agree
        // on, and a corner no triangle covers (a degenerate polygon) another corner's value on
        // its control point, else zero.
        static double[] SplitCornerUvs(FbxPolygonSplit plan, int[] triangles, Vector2[] triangleUvs, Vector2?[] first, in FbxLayerChannels.Topology topology)
        {
            var values = new double[topology.CornerCount * 2];
            var covered = new bool[topology.CornerCount];
            var splitTriangles = SplitTriangleCorners(plan);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var old = new[] { triangles[t], triangles[t + 1], triangles[t + 2] };
                var sorted = old.OrderBy(c => c).ToArray();
                if (!splitTriangles.TryGetValue((sorted[0], sorted[1], sorted[2]), out var triangle)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int c = triangle.First(n => plan.corners[n] == old[k]);
                    values[c * 2] = triangleUvs[t + k].x; values[c * 2 + 1] = triangleUvs[t + k].y;
                    covered[c] = true;
                }
            }
            for (int c = 0; c < topology.CornerCount; c++)
            {
                if (covered[c] || first[plan.corners[c]] == null) continue;
                var uv = first[plan.corners[c]].Value;
                values[c * 2] = uv.x; values[c * 2 + 1] = uv.y;
                covered[c] = true;
            }
            var byPoint = new Dictionary<int, int>();
            for (int c = 0; c < topology.CornerCount; c++) if (covered[c]) byPoint[topology.cornerControlPoint[c]] = c;
            for (int c = 0; c < topology.CornerCount; c++)
            {
                if (covered[c] || !byPoint.TryGetValue(topology.cornerControlPoint[c], out int from)) continue;
                values[c * 2] = values[from * 2]; values[c * 2 + 1] = values[from * 2 + 1];
            }
            return values;
        }

        // ── Donors ──

        // Unity UV channel ↔ FBX UV set: 'Swap UVs' on the importer exchanges the first two.
        internal static int FbxUvSet(int unityChannel, bool swapUv) => swapUv && unityChannel < 2 ? 1 - unityChannel : unityChannel;

        /// <summary>
        /// Asked whether to save without the UV channels the file cannot take, with the list of
        /// them; false (or null) refuses the save. Whether their values would come back after
        /// the import cannot be told (a sidecar may add the channel, an AO bake may have
        /// changed it), so leaving them out is the user's call. Batch mode refuses.
        /// </summary>
        internal static Func<string, bool> ConfirmLeavingOutUvs { get; set; } = message => !Application.isBatchMode
            && UiDialogs.Ask("UV channels the FBX cannot take", message, "Save without them", "Cancel");

        /// <summary>
        /// The question for <see cref="ConfirmLeavingOutUvs"/>. A long dialog text is cut off, so
        /// it shows a few channels when the Console has them all, and every one when the Console
        /// line is muted: the user decides with the whole list either way.
        /// </summary>
        internal static string LeaveOutMessage(string fileName, IReadOnlyList<string> channels, bool consoleListsAll)
        {
            int shown = consoleListsAll ? Math.Min(3, channels.Count) : channels.Count;
            string list = string.Join("\n", channels.Take(shown))
                + (channels.Count > shown ? $"\n…and {channels.Count - shown} more (see the Console)" : "");
            return $"'{fileName}': {channels.Count} UV channel(s) cannot be added without inventing the UV sets before them:\n\n{list}\n\n" +
                "Save the rest without them? Cancel writes nothing.";
        }

        // A channel the file cannot take (UV3 on a mesh with UV0 and UV1 only) refuses the
        // save unless the user agrees to save the rest without it.
        static void LeaveOutUnplaceableUvs(FbxSourceDocument document, List<Donor> donors, Dictionary<string, Tagged> tagged, bool swapUv, string fileName)
        {
            var left = new List<(Donor donor, int channel, int sets)>();
            foreach (var donor in donors)
            {
                if (!tagged.TryGetValue(donor.name, out var tag) || tag.ambiguous) continue;
                int sets = FbxLayerChannels.UvElements(document.Meshes[tag.ordinal]).Count;
                foreach (int ch in UnplaceableUvChannels(donor.uvs.Select(uv => uv != null).ToArray(), sets, swapUv))
                    left.Add((donor, ch, sets));
            }
            if (left.Count == 0) return;
            bool logged = UvtLog.Current >= UvtLog.Level.Info && UvtLog.IsCategoryEnabled(UvtLog.Category.General);
            UvtLog.Info($"[FBX Export] '{fileName}': UV channels the file cannot take: " +
                string.Join(", ", left.Select(l => $"'{l.donor.name}' UV{l.channel} ({l.sets} UV set(s) in the file" +
                    (l.donor.importedUvs[l.channel] ? "" : $"; the import has no UV{l.channel}") + ")")) + ".");
            if (ConfirmLeavingOutUvs == null || !ConfirmLeavingOutUvs(
                    LeaveOutMessage(fileName, left.Select(l => $"'{l.donor.name}': UV{l.channel}").ToList(), logged)))
                throw new InvalidOperationException($"{string.Join("; ", left.Select(l => $"'{l.donor.name}': UV{l.channel}"))} cannot be added without inventing " +
                    "the UV sets before them; write the channel to the next free UV set, or save without it. Nothing was written.");
            foreach (var (donor, channel, sets) in left)
            {
                donor.uvs[channel] = null;
                UvtLog.Warn($"[FBX Export] '{donor.name}': UV{channel} is not saved: its FBX mesh has {sets} UV set(s), and UV{channel} cannot be added without inventing the sets before it.");
            }
        }

        /// <summary>
        /// The Unity UV channels of <paramref name="present"/> a mesh with <paramref name="existingSets"/>
        /// UV sets cannot take. A new set goes right after the last one, in FBX set order, so a
        /// channel past a gap is left out, and every channel after it.
        /// </summary>
        internal static List<int> UnplaceableUvChannels(bool[] present, int existingSets, bool swapUv)
        {
            var left = new List<int>();
            int sets = existingSets;
            foreach (int ch in Enumerable.Range(0, present.Length).Where(c => present[c]).OrderBy(c => FbxUvSet(c, swapUv)))
            {
                int set = FbxUvSet(ch, swapUv);
                if (set < sets) continue;
                if (set == sets && set < FbxLayerChannels.MaxUnityUvChannels) { sets++; continue; }
                left.Add(ch);
            }
            return left;
        }

        // What a capture takes from each working mesh.
        sealed class Capture
        {
            public FbxExportIntent intent;
            public bool generatedUv1, bakeUv1;
            /// <summary>The importer reads normals / tangents from the file; otherwise Unity computes them and a changed set is no edit of it.</summary>
            public bool fileNormals, fileTangents;

            public FbxExport.ShadingSelection shadingSelection;
            public Dictionary<string, Uv1Baseline> uv1Baseline;
            /// <summary>The meshes the model's sidecar replays onto on import: their asset mesh is not what the file holds.</summary>
            public HashSet<string> replayed;
            public Capture WithBake(bool bake) => new Capture
                { intent = intent, generatedUv1 = generatedUv1, bakeUv1 = bake, fileNormals = fileNormals, fileTangents = fileTangents,
                    shadingSelection = shadingSelection, uv1Baseline = uv1Baseline, replayed = replayed };
        }

        // The channels the entry's tool says it wrote, and those written into its imported or working mesh in memory.
        static FbxExportIntent WrittenBy(MeshEntry entry, Mesh working)
            => entry.writtenChannels | VertexChannels.WrittenInPlace(entry.fbxMesh) | VertexChannels.WrittenInPlace(working);

        // The mesh names a model's sidecar replays onto its import (UV2, welds), or null with no sidecar.
        static HashSet<string> ReplayedNames(string fbxPath)
        {
            var sidecar = SidecarStore.Load(fbxPath);
            if (sidecar?.entries == null || sidecar.entries.Count == 0) return null;
            return new HashSet<string>(sidecar.entries.Where(e => e != null && e.meshName != null).Select(e => e.meshName), StringComparer.Ordinal);
        }

        // Whether the file's import has lightmap UVs of its own to show before those of the sidecar left beside it. The import
        // takes a sidecar whole or not at all: not when a mesh gets from it lightmap UVs that the file does not have, or another
        // channel alone (its AO). That mesh keeps them, as on every import, and the others show the sidecar's too.
        static bool ShowsItsOwnUv1(FbxSourceDocument document, string fbxPath, bool generatedUv1, int uvSet, Dictionary<string, Tagged> tagged)
        {
            var entries = SidecarStore.Load(fbxPath)?.entries?.Where(e => e?.uv2 != null).ToList();
            if (entries == null || !entries.Any(GivesUv1)) return false;
            var others = entries.Where(e => !GivesUv1(e)).ToList();
            var inFile = document.Meshes.SelectMany(NodeNames).ToHashSet(StringComparer.Ordinal);
            bool shows = false;
            foreach (var mesh in document.Meshes)
            {
                bool own = generatedUv1 || FbxLayerChannels.UvElements(mesh).Count > uvSet;
                if (MayBeGiven(mesh, own ? others : entries, inFile, tagged)) return false;
                shows |= own;
            }
            return shows;
        }

        static bool GivesUv1(MeshUv2Entry entry)
            => entry.targetUvChannel == 1 || (entry.HasAuxiliaryUv && entry.auxiliaryTargetUvChannel == 1);

        // The names an import may give the mesh: Unity names it after a node that shows it.
        static IEnumerable<string> NodeNames(Autodesk.Fbx.FbxMesh mesh) => Enumerable.Range(0, mesh.GetNodeCount()).Select(i => mesh.GetNode(i).GetName());

        // Whether an import may find one of the entries for the mesh, by its name or else, where no mesh of the file has the
        // entry's, by the geometry (FindRobust). Of that the number of triangles is known: the file's, or fewer where Unity
        // leaves a polygon out, as the tagged copy shows.
        static bool MayBeGiven(Autodesk.Fbx.FbxMesh mesh, List<MeshUv2Entry> entries, HashSet<string> inFile, Dictionary<string, Tagged> tagged)
        {
            if (entries.Count == 0) return false;
            var names = NodeNames(mesh).ToHashSet(StringComparer.Ordinal);
            var triangles = names.Where(tagged.ContainsKey).Select(name => tagged[name].TriangleCount).ToHashSet();
            triangles.Add(FbxPolygonCopy.Triangles(mesh, Enumerable.Range(0, mesh.GetPolygonCount())));
            return entries.Any(e => names.Contains(e.meshName)
                || (e.sourceFingerprint != null && !inFile.Contains(e.meshName) && triangles.Contains(e.sourceFingerprint.triangleCount)));
        }

        sealed class Uv1Baseline
        {
            readonly Vector3[] positions;
            readonly Vector2[] uvs;
            readonly Vector2[][] channels = new Vector2[8][];
            readonly int[] faces, faceSizes;

            public Uv1Baseline(Mesh mesh)
            {
                positions = mesh.vertices;
                uvs = mesh.uv2;
                var list = new List<Vector2>();
                for (int ch = 0; ch < channels.Length; ch++)
                {
                    mesh.GetUVs(ch, list);
                    channels[ch] = list.Count == mesh.vertexCount ? list.ToArray() : null;
                }
                ReadFaces(mesh, out faces, out faceSizes);
            }

            /// <summary><see cref="KeepsImportedUvs"/> against this import, for a mesh whose vertex count differs from it.</summary>
            public bool Keeps(Mesh mesh, List<Vector2> values, int channel)
            {
                var uv0 = new List<Vector2>();
                mesh.GetUVs(0, uv0);
                return KeepsImportedUvs(mesh.vertices, uv0, values, positions, channels[0], channels[channel], faces);
            }

            /// <summary>Whether the donor's vertices are not this import's one for one (a Weld, a seam split), so that only its faces can be compared.</summary>
            public bool HasOtherVertices(Donor donor) => uvs.Length == positions.Length && donor.positions.Length != positions.Length * 3;

            /// <summary>Whether the donor has this import's faces with its lightmap UVs, on whatever vertices. Safe on a worker.</summary>
            public bool KeepsFaces(Donor donor) => FbxUvCompare.Keeps(
                new FbxUvCompare.Side { positions = donor.positions, values = donor.uvs[1], faces = donor.faces, faceSizes = donor.faceSizes }, Shown(uvs));

            /// <summary>
            /// Whether the tagged copy shows other values in a UV channel than this import: a postprocessor of the project tells
            /// the two apart, and what the copy shows is not what the model does. Safe on a worker.
            /// </summary>
            public bool DiffersFrom(Tagged tag, int ch)
            {
                if (tag.uvs[ch] == null || channels[ch] == null) return true;
                var copy = tag.UvSide(ch);
                copy.uv0 = null;
                return FbxUvCompare.Compare(Shown(channels[ch]), copy) == FbxUvCompare.Answer.Edited;
            }

            FbxUvCompare.Side Shown(Vector2[] values)
            {
                var points = new float[positions.Length * 3];
                for (int i = 0; i < positions.Length; i++)
                {
                    points[i * 3] = positions[i].x; points[i * 3 + 1] = positions[i].y; points[i * 3 + 2] = positions[i].z;
                }
                return new FbxUvCompare.Side { positions = points, values = values, faces = faces, faceSizes = faceSizes };
            }

            public bool Matches(Mesh mesh, List<Vector2> values)
            {
                if (!uvs.SequenceEqual(values) || !positions.SequenceEqual(mesh.vertices)) return false;
                ReadFaces(mesh, out var otherFaces, out var otherSizes);
                return faces.SequenceEqual(otherFaces) && faceSizes.SequenceEqual(otherSizes);
            }
        }

        static void RequireSelectedInstances(Autodesk.Fbx.FbxMesh mesh, string name, FbxExport.ShadingSelection selection)
        {
            if (selection == null || mesh.GetNodeCount() <= 1) return;
            var expected = Enumerable.Range(0, mesh.GetNodeCount()).Select(i => mesh.GetNode(i).GetName()).ToArray();
            if (expected.Distinct(StringComparer.Ordinal).Count() != expected.Length ||
                !selection.sourceNodes.TryGetValue(name, out var captured) || !expected.All(captured.Contains))
                throw new InvalidOperationException($"'{name}' is instanced in the FBX. Capture every source-model node using this mesh with compatible foliage edits; excluded or unidentifiable instances cannot be changed. Nothing was written.");
        }

        // The donors into donors, one mesh a step (a step's answer: the share of the meshes read), so a save in steps
        // reads a model of many meshes while the editor draws.
        static IEnumerator<float> CaptureDonorsSteps(IList<MeshEntry> entries, Capture capture, ICollection<string> skip, List<Donor> donors)
        {
            var byName = new Dictionary<string, (Donor donor, MeshEntry entry)>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry == null || !entry.include) continue;
                if (i > 0) yield return (float)i / entries.Count;
                var donor = CaptureDonor(entry, capture);
                if (donor == null || (skip != null && skip.Contains(donor.name))) continue;
                // Instances of one FBX mesh share its data: the same edit twice is one edit,
                // different edits cannot both be written. Imports that differ are not instances
                // but different meshes under one name, which the save cannot tell apart.
                if (byName.TryGetValue(donor.name, out var first))
                {
                    if (!SameEdit(first.donor, donor))
                        throw new InvalidOperationException(MeshInstances.SameContent(first.entry.fbxMesh, entry.fbxMesh)
                            ? $"'{donor.name}' is instanced and its instances were edited differently; they share one FBX mesh, so only one edit can be written. Nothing was written."
                            : $"'{donor.name}' names several different meshes of the FBX, and the save tells the file's meshes apart by name; give them unique names in the DCC. Nothing was written.");
                    continue;
                }
                byName[donor.name] = (donor, entry);
                donors.Add(donor);
            }
        }

        // The donors read again, against an import of the untouched file when asked for (againstImport); the import is a
        // step of its own, so the reading is not added to it. progress: what the steps yield.
        static IEnumerator<float> CaptureAgainstImportSteps(string sourceFbxPath, IList<MeshEntry> entries, Capture capture, ICollection<string> skip,
            bool againstImport, float progress, bool sliced, Action<List<Donor>> take)
        {
            if (againstImport)
            {
                yield return progress;
                capture.uv1Baseline = ImportUv1Baseline(sourceFbxPath);
                FbxSavePhases.Mark("UV1 baseline import");
                yield return progress;
            }
            var donors = new List<Donor>();
            using (var read = CaptureDonorsSteps(entries, capture, skip, donors))
                while (read.MoveNext()) yield return progress;
            // Lightmap UVs that came through a Weld or a seam split are no edit either. Those that Unity generates are baked then.
            var moved = !againstImport || capture.generatedUv1 ? new List<Donor>() : donors.Where(d => d.uvs[1] != null && !d.written.IncludesUv(1)
                && capture.uv1Baseline.TryGetValue(d.name, out var import) && import != null && import.HasOtherVertices(d)).ToList();
            if (moved.Count > 0)
            {
                List<Donor> Kept() => moved.Where(d => capture.uv1Baseline[d.name].KeepsFaces(d)).ToList();
                List<Donor> kept = null;
                if (sliced)
                {
                    using var compare = UiJob.Wait("Comparing the UVs with " + Path.GetFileName(sourceFbxPath), _ => Kept(), k => kept = k, progress);
                    while (compare.MoveNext()) yield return compare.Current;
                }
                else kept = Kept();
                LeaveOut(donors, kept.Select(d => (d, 1)));
            }
            FbxSavePhases.Mark("read meshes");
            take(donors);
        }

        // The donors without the UVs the file holds already, told from the corner tags (FbxUvCompare); where they cannot
        // tell, the donors read again against an import of the untouched file.
        static IEnumerator<float> AgainstTagsSteps(FbxSourceDocument document, string sourceFbxPath, IList<MeshEntry> entries, Capture capture,
            ICollection<string> skip, Dictionary<string, Tagged> tagged, List<Donor> donors, bool sliced, Action<List<Donor>> take)
        {
            bool swapUv = AssetImporter.GetAtPath(sourceFbxPath) is ModelImporter { swapUVChannels: true };
            string unsure = null;
            using (var compare = document.Work("Comparing the UVs with " + Path.GetFileName(sourceFbxPath),
                () => unsure = LeaveOutKeptUvs(document, donors, tagged, swapUv), 0.49f, sliced))
                while (compare.MoveNext()) yield return compare.Current;
            FbxSavePhases.Mark("comparing the UVs");
            if (unsure == null)
            {
                take(donors);
                yield break;
            }
            UvtLog.Verbose($"[FBX Export] {unsure}: the FBX is imported once more to tell whether it is an edit.");
            List<Donor> again = null;
            using (var read = CaptureAgainstImportSteps(sourceFbxPath, entries, capture, skip, true, 0.49f, sliced, d => again = d))
                while (read.MoveNext()) yield return read.Current;
            using (var compare = document.Work("Comparing the UVs with " + Path.GetFileName(sourceFbxPath),
                () => CompareImports(again, tagged, capture.uv1Baseline), 0.49f, sliced))
                while (compare.MoveNext()) yield return compare.Current;
            FbxSavePhases.Mark("comparing the UVs");
            take(again);
        }

        // Which UVs of the donors the tagged copy shows otherwise than the untagged import. No Unity object: safe on a worker.
        static void CompareImports(List<Donor> donors, Dictionary<string, Tagged> tagged, Dictionary<string, Uv1Baseline> untagged)
        {
            foreach (var donor in donors)
            {
                if (!tagged.TryGetValue(donor.name, out var tag) || tag.ambiguous || !untagged.TryGetValue(donor.name, out var import) || import == null) continue;
                for (int ch = 0; ch < donor.uvs.Length; ch++)
                    donor.otherOnTags[ch] = donor.uvs[ch] != null && import.DiffersFrom(tag, ch);
            }
        }

        // Takes out of the donors the UVs that are the file's, and the donors left with nothing to write. The first UV that
        // the tags cannot tell, in words, and the donors as they were; else null. No Unity object: safe on a worker.
        static string LeaveOutKeptUvs(FbxSourceDocument document, List<Donor> donors, Dictionary<string, Tagged> tagged, bool swapUv)
        {
            var kept = new List<(Donor donor, int channel)>();
            foreach (var donor in donors)
            {
                foreach (int ch in Enumerable.Range(0, 8).Where(c => donor.uvs[c] != null))
                {
                    var answer = AgainstTags(document, donor, ch, tagged, swapUv);
                    if (answer == FbxUvCompare.Answer.Unsure) return $"'{donor.name}': UV{ch} cannot be told from the file's by the corner tags";
                    if (answer == FbxUvCompare.Answer.Kept) kept.Add((donor, ch));
                }
            }
            LeaveOut(donors, kept);
            return null;
        }

        // Takes the UVs named out of what is written, and the donors that have nothing left; they still tell corners apart.
        static void LeaveOut(List<Donor> donors, IEnumerable<(Donor donor, int channel)> kept)
        {
            foreach (var (donor, ch) in kept)
            {
                donor.signatureUvs[ch] = donor.uvs[ch];
                donor.uvs[ch] = null;
            }
            donors.RemoveAll(d => Channels(d) == FbxExportIntent.None);
        }

        // The answer for a channel the tool says it wrote: an edit whatever the file holds. An untagged import has to say what the
        // corners nobody edited hold (Uv1Baseline.DiffersFrom) where the tagged copy shows other values than the file.
        static FbxUvCompare.Answer AnswerForWritten(Tagged tag, int ch, Func<double[]> own)
        {
            var copy = tag.UvSide(ch);
            if (copy.values == null) return FbxUvCompare.Answer.Unsure;
            // The faces of corners that are not known tell nothing here, nor would an import.
            return Array.IndexOf(copy.faces, -1) >= 0 || FbxUvCompare.ShowsOwnValues(copy, own())
                ? FbxUvCompare.Answer.Edited : FbxUvCompare.Answer.Unsure;
        }

        static FbxUvCompare.Answer AgainstTags(FbxSourceDocument document, Donor donor, int ch, Dictionary<string, Tagged> tagged, bool swapUv)
        {
            if (!tagged.TryGetValue(donor.name, out var tag) || tag.ambiguous) return FbxUvCompare.Answer.Unsure;
            var fbxMesh = document.Meshes[tag.ordinal];
            var sets = FbxLayerChannels.UvElements(fbxMesh);
            int set = FbxUvSet(ch, swapUv);
            bool written = donor.written.IncludesUv(ch);
            // Even a matching sidecar name proves neither which channel it targets nor that replay succeeded.
            if (set >= sets.Count)
                return donor.importedUvs[ch] && !written ? FbxUvCompare.Answer.Unsure : FbxUvCompare.Answer.Edited;
            double[] Own() => FbxLayerChannels.ReadUv(sets[set], new FbxLayerChannels.Topology(fbxMesh));
            if (written) return AnswerForWritten(tag, ch, Own);
            var mesh = new FbxUvCompare.Side
            {
                positions = donor.positions, faces = donor.faces, faceSizes = donor.faceSizes,
                uv0 = ch == 0 ? null : donor.uvs[0] ?? donor.signatureUvs[0], values = donor.uvs[ch],
            };
            var file = tag.UvSide(ch);
            // UV0 and the channel being tested may have moved together between coincident faces.
            if (donor.uvs[0] != null) mesh.uv0 = file.uv0 = null;
            var answer = FbxUvCompare.Compare(mesh, file);
            if (answer == FbxUvCompare.Answer.Unsure) return answer;
            // A postprocessor can run only on untagged imports, or only on the tagged one.
            if (donor.mayBeImported[ch] && answer == FbxUvCompare.Answer.Edited)
                return FbxUvCompare.Answer.Unsure;
            return FbxUvCompare.ShowsOwnValues(file, Own())
                ? answer : FbxUvCompare.Answer.Unsure;
        }

        // The entry's working mesh with the intent's channels it edited, or null when it edited
        // none. With bakeUv1, its UV1 counts as edited whatever it holds.
        /// <summary>Whether a save with <paramref name="intent"/> takes anything of the entry's mesh.</summary>
        static void LogNothingToWrite(string sourceFbxPath, IEnumerable<MeshEntry> entries, FbxExportIntent intent)
        {
            int unreadable = entries.Count(e => (e.repackedMesh ?? e.transferredMesh ?? e.originalMesh ?? e.fbxMesh) is Mesh m && !m.isReadable);
            UvtLog.Warn($"[FBX Export] '{Path.GetFileName(sourceFbxPath)}': no meshes carry data for {intent}." +
                (unreadable > 0 ? $" {unreadable} of its {entries.Count()} mesh(es) are imported with Read/Write off and count as unedited." : ""));
        }

        /// <summary>
        /// The donors read without the lightmap UV baseline (<paramref name="capture"/> has none), or null when they cannot be
        /// told without it (instances that differ only by a UV the baseline may call unedited). <paramref name="needsBaseline"/>:
        /// a donor carries a UV, which the baseline may find the import already holds (null donors need it too). The baseline
        /// only takes donors and UVs away, never adds one: no donor here means none with it.
        /// </summary>
        static IEnumerator<float> DonorsBeforeBaselineSteps(IList<MeshEntry> entries, Capture capture, ICollection<string> skip,
            Action<List<Donor>, bool> answer)
        {
            var donors = new List<Donor>();
            using (var read = CaptureDonorsSteps(entries, capture, skip, donors))
            {
                while (true)
                {
                    try { if (!read.MoveNext()) break; }
                    catch (InvalidOperationException) { answer(null, true); yield break; }
                    yield return read.Current;
                }
            }
            answer(donors, donors.Any(d => d.uvs.Any(uv => uv != null)));
        }

        // What each file was last written with by a save of this session: the working meshes' content and the file's and
        // its .meta's length and time once written and imported. A save that finds both as they were has nothing to
        // write and is left before any import (a second Save right after the first): an import of the written file
        // gives meshes the working copies no longer compare with cheaply, which would otherwise take two imports to
        // find out. Anything else that touched the file or its import settings changes a stamp, and the save runs.
        static readonly Dictionary<string, (Hash128 content, string stamp)> lastSaved = new Dictionary<string, (Hash128, string)>(StringComparer.OrdinalIgnoreCase);

        static string FileStamp(string assetPath)
        {
            string full = Path.GetFullPath(assetPath);
            var file = new FileInfo(full);
            var meta = new FileInfo(full + ".meta");
            if (!file.Exists) return null;
            return file.Length + ":" + file.LastWriteTimeUtc.Ticks + ":" + (meta.Exists ? meta.Length + ":" + meta.LastWriteTimeUtc.Ticks : "-");
        }

        /// <summary>The content of the working meshes a save of <paramref name="entries"/> reads, for <paramref name="intent"/>, one mesh a step.</summary>
        static IEnumerator<float> SavedContentSteps(string sourceFbxPath, IList<MeshEntry> entries, FbxExportIntent intent, Action<Hash128> answer)
        {
            var hash = new Hash128();
            hash.Append(sourceFbxPath);
            hash.Append((int)intent);
            var replayed = ReplayedNames(sourceFbxPath);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (i > 0) yield return (float)i / entries.Count;
                var source = entry.originalMesh ?? entry.fbxMesh;
                var working = entry.repackedMesh ?? entry.transferredMesh ?? source;
                hash.Append(entry.fbxMesh != null ? entry.fbxMesh.name : "-");
                hash.Append((int)entry.writtenChannels);
                // An entry left out (Include off) writes nothing: a flip of it changes what the save writes.
                hash.Append(entry.include ? 1 : 0);
                if (working == null) { hash.Append(-1); continue; }
                hash.Append(working.vertexCount);
                if (!working.isReadable)
                {
                    // A mesh that cannot be read is told apart by its object: a new one is a new edit.
                    hash.Append(working.GetInstanceID());
                    // One the sidecar replays onto is read too: a new UV2 beside the FBX comes in the same object.
                    if (replayed == null || entry.fbxMesh == null || !replayed.Contains(entry.fbxMesh.name)) continue;
                }
                var mesh = MeshAccess.Readable(working, out bool isCopy);
                try { AppendChannels(ref hash, mesh); }
                finally { if (isCopy) UnityEngine.Object.DestroyImmediate(mesh); }
            }
            answer(hash);
        }

        static void AppendChannels(ref Hash128 hash, Mesh mesh)
        {
            hash.Append(mesh.vertices);
            var uvs = new List<Vector4>();
            for (int ch = 0; ch < 8; ch++)
            {
                if (!mesh.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + ch))) continue;
                mesh.GetUVs(ch, uvs);
                hash.Append(ch);
                hash.Append(uvs.ToArray());
            }
            // Colours at full precision: a float colour stream is written and compared as floats.
            if (mesh.HasVertexAttribute(VertexAttribute.Color))
            {
                hash.Append((int)mesh.GetVertexAttributeFormat(VertexAttribute.Color));
                hash.Append(mesh.colors);
            }
            if (mesh.HasVertexAttribute(VertexAttribute.Normal)) hash.Append(mesh.normals);
            if (mesh.HasVertexAttribute(VertexAttribute.Tangent)) hash.Append(mesh.tangents);
        }

        /// <summary>Whether <paramref name="fbxPath"/> was written by this session from <paramref name="content"/> and is as it was left.</summary>
        static bool SavedAsIs(string fbxPath, Hash128 content)
        {
            if (!lastSaved.TryGetValue(fbxPath, out var saved) || saved.content != content) return false;
            string stamp = FileStamp(fbxPath);
            return stamp != null && saved.stamp == stamp;
        }

        static void RememberSaved(string fbxPath, Hash128 content) => lastSaved[fbxPath] = (content, FileStamp(fbxPath));

        /// <summary>
        /// Whether a save of <paramref name="entries"/> into <paramref name="sourceFbxPath"/> would write a channel for
        /// <paramref name="intent"/>, read as the write reads them but without the lightmap UV baseline: true may still find
        /// nothing once the baseline is read, false is final. No import is made.
        /// </summary>
        internal static bool MayWriteChannels(string sourceFbxPath, IEnumerable<MeshEntry> entries, FbxExportIntent intent, ICollection<string> skip = null)
        {
            bool may = true;
            UiJob.RunToEnd(MayWriteChannelsSteps(sourceFbxPath, entries as IList<MeshEntry> ?? entries.ToList(), intent, m => may = m, skip));
            return may;
        }

        /// <summary>
        /// <see cref="MayWriteChannels"/> one mesh a step, the answer given at the end; <paramref name="written"/>, when
        /// given, hears the channels the write would take (before the lightmap UV baseline, which may still find one
        /// unchanged), None when there are none or the meshes could not be read here.
        /// </summary>
        internal static IEnumerator<float> MayWriteChannelsSteps(string sourceFbxPath, IList<MeshEntry> entries, FbxExportIntent intent,
            Action<bool> answer, ICollection<string> skip = null, Action<FbxExportIntent> written = null)
        {
            var content = new Hash128();
            using (var read = SavedContentSteps(sourceFbxPath, entries, intent, h => content = h))
                while (read.MoveNext()) yield return 0.5f * read.Current;
            if (SavedAsIs(sourceFbxPath, content)) { answer(false); yield break; }
            yield return 0.5f;
            var importer = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
            bool fileNormals = importer != null && importer.importNormals == ModelImporterNormals.Import;
            var capture = new Capture
            {
                intent = intent, generatedUv1 = importer != null && importer.generateSecondaryUV,
                fileNormals = fileNormals,
                fileTangents = fileNormals && importer.importTangents == ModelImporterTangents.Import,
                replayed = ReplayedNames(sourceFbxPath),
            };
            List<Donor> donors = null;
            using (var read = DonorsBeforeBaselineSteps(entries, capture, skip, (d, _) => donors = d))
                while (read.MoveNext()) yield return 0.5f + 0.5f * read.Current;
            written?.Invoke(donors == null ? FbxExportIntent.None : Channels(donors));
            answer(donors == null || donors.Count > 0);
        }

        // The channels the donors carry: a value to write or one to take out.
        static FbxExportIntent Channels(List<Donor> donors)
        {
            var channels = FbxExportIntent.None;
            foreach (var donor in donors) channels |= Channels(donor);
            return channels;
        }

        static FbxExportIntent Channels(Donor donor)
        {
            var channels = FbxExportIntent.None;
            for (int ch = 0; ch < 8; ch++)
                if (donor.uvs[ch] != null || donor.removedUvs[ch]) channels |= (FbxExportIntent)(1 << ch);
            if (donor.colors != null || donor.colors32 != null || donor.removedColors) channels |= FbxExportIntent.VertexColors;
            if (donor.normals != null || donor.removedNormals) channels |= FbxExportIntent.Normals;
            if (donor.tangents != null || donor.removedTangents) channels |= FbxExportIntent.Tangents;
            return channels;
        }

        internal static bool HasEdits(MeshEntry entry, FbxExportIntent intent) => CaptureDonor(entry, new Capture { intent = intent }) != null;

        static Donor CaptureDonor(MeshEntry entry, Capture capture)
        {
            var source = entry.originalMesh ?? entry.fbxMesh;
            var working = entry.repackedMesh ?? entry.transferredMesh ?? source;
            var identity = entry.fbxMesh ?? source;
            if (working == null || identity == null) return null;
            // A Read/Write-disabled import is untouched and edited nothing; when UV1 is baked
            // its generated UV1 still goes into the file, read through a copy. So does a channel
            // the tool says it wrote: in the editor a tool writes a Read/Write-disabled mesh too.
            // Nor is a mesh the sidecar replays its UV2 onto untouched: the file may not have that UV2.
            bool replayed = capture.replayed != null && capture.replayed.Contains(identity.name) && capture.intent.IncludesUv(1);
            if (!working.isReadable && !capture.bakeUv1 && !replayed && (entry.writtenChannels & capture.intent) == 0) return null;
            var mesh = MeshAccess.Readable(working, out bool isCopy);
            try { return CaptureDonor(entry, identity.name, working, mesh, capture); }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(mesh); }
        }

        // working: the entry's mesh; mesh: the same, readable.
        static Donor CaptureDonor(MeshEntry entry, string name, Mesh working, Mesh mesh, Capture capture)
        {
            // A mesh without vertices has no channel to write, and the file no corner to write it to.
            if (mesh.vertexCount == 0) return null;
            var intent = capture.intent;
            bool generatedUv1 = capture.generatedUv1;
            var donor = new Donor { name = name };
            if (capture.shadingSelection != null)
            {
                if (!capture.shadingSelection.submeshes.TryGetValue(name, out donor.shadingSubmeshes) || donor.shadingSubmeshes.Length != mesh.subMeshCount)
                    throw new InvalidOperationException($"'{name}': the foliage submesh selection no longer matches the mesh.");
                donor.submeshVertices = new HashSet<int>[mesh.subMeshCount];
                for (int s = 0; s < mesh.subMeshCount; s++) donor.submeshVertices[s] = new HashSet<int>(mesh.GetIndices(s));
            }
            // Most channels matching the current import were not edited here and can be
            // left out. Lightmap UVs use an import without sidecars: Apply/replay can
            // replace them even while Generate Lightmap UVs is enabled. A
            // mesh edited in place (the working copy is the asset mesh) cannot be told
            // apart, so its channels go on to the per-corner comparison. Nor is the asset
            // mesh a baseline once it was edited in memory (Vertex AO's Apply writes the
            // channel into it): it then holds the edit, not what the file has.
            bool inPlace = working == entry.fbxMesh;
            // The asset mesh itself, as the import left it: never written in memory (a tool that writes it marks it
            // dirty or names the channel), no sidecar replaying onto it, no lightmap UV to bake. It holds what the
            // file gives, so none of its channels is an edit, and no import is needed to find that out.
            if (inPlace && !capture.bakeUv1 && capture.shadingSelection == null && (WrittenBy(entry, working) & intent) == 0
                && AssetDatabase.Contains(working) && !EditorUtility.IsDirty(working) && (capture.replayed == null || !capture.replayed.Contains(name)))
                return null;
            var imported = entry.fbxMesh != null && !inPlace && entry.fbxMesh.isReadable
                && !EditorUtility.IsDirty(entry.fbxMesh)
                && entry.fbxMesh.vertexCount == mesh.vertexCount ? entry.fbxMesh : null;
            for (int ch = 0; ch < 8; ch++)
                donor.importedUvs[ch] = entry.fbxMesh != null && entry.fbxMesh.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + ch));
            // A weld or a seam split changes the vertex count, and a Read/Write-disabled import
            // cannot be compared in place: its channels are then compared vertex by vertex, by
            // position and UV0, with the sidecar-free import the UV1 comparison uses (a sidecar's
            // replay is an edit to write, not a baseline). Without it they count as edited.
            var weldedBaseline = imported == null && entry.fbxMesh != null && !inPlace && capture.uv1Baseline != null
                && capture.uv1Baseline.TryGetValue(name, out var baseline) ? baseline : null;
            // A channel the tool says it wrote is an edit whatever the asset mesh holds.
            var written = donor.written = WrittenBy(entry, working) & intent;
            bool any = CaptureUvs(donor, mesh, imported, weldedBaseline, capture, written);
            if ((intent & FbxExportIntent.VertexColors) != 0)
                any |= CaptureColors(donor, mesh, (written & FbxExportIntent.VertexColors) != 0 ? null : imported);
            any |= CaptureRemovals(donor, mesh, inPlace ? null : entry.fbxMesh, intent, generatedUv1);
            any |= CaptureShading(donor, mesh, imported, inPlace ? null : entry.fbxMesh, capture);
            if (!any) return null;
            // Colours not written still tell coincident polygons apart.
            if (donor.colors == null && mesh.HasVertexAttribute(VertexAttribute.Color))
            {
                if (mesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8) donor.signatureColors32 = mesh.colors32;
                else donor.signatureColors = mesh.colors;
            }

            var vertices = mesh.vertices;
            donor.positions = new float[vertices.Length * 3];
            for (int i = 0; i < vertices.Length; i++)
            {
                donor.positions[i * 3] = vertices[i].x; donor.positions[i * 3 + 1] = vertices[i].y; donor.positions[i * 3 + 2] = vertices[i].z;
            }
            ReadFaces(mesh, out donor.faces, out donor.faceSizes);
            return donor;
        }

        static bool CaptureUvs(Donor donor, Mesh mesh, Mesh imported, Uv1Baseline weldedBaseline, Capture capture, FbxExportIntent written = FbxExportIntent.None)
        {
            bool any = false;
            bool generatedUv1 = capture.generatedUv1;
            var list = new List<Vector2>();
            var importedList = new List<Vector2>();
            for (int ch = 0; ch < 8; ch++)
            {
                mesh.GetUVs(ch, list);
                if (list.Count != mesh.vertexCount) continue;
                if (!capture.intent.IncludesUv(ch))
                {
                    if (ch != 1 || !generatedUv1) donor.signatureUvs[ch] = list.ToArray();
                    continue;
                }
                if (written.IncludesUv(ch))
                {
                    // A channel the tool says it wrote is an edit: no baseline is consulted.
                }
                // The current import is not a baseline for UV1: sidecar replay may
                // already have changed it. Compare with a disposable import using
                // the same settings, including Unity's generation, but no sidecar.
                else if (ch == 1)
                {
                    if (capture.uv1Baseline == null && !capture.bakeUv1)
                    {
                        donor.mayBeImported[1] = donor.importedUvs[1];
                        if (imported != null)
                        {
                            imported.GetUVs(ch, importedList);
                            donor.mayBeImported[1] = importedList.SequenceEqual(list);
                        }
                    }
                    if (!capture.bakeUv1 && capture.uv1Baseline != null
                        && capture.uv1Baseline.TryGetValue(donor.name, out var baseline)
                        && baseline != null && baseline.Matches(mesh, list))
                    {
                        if (!generatedUv1) donor.signatureUvs[ch] = list.ToArray();
                        continue;
                    }
                }
                else if (imported != null)
                {
                    imported.GetUVs(ch, importedList);
                    if (importedList.SequenceEqual(list))
                    {
                        donor.signatureUvs[ch] = list.ToArray();
                        continue;
                    }
                }
                else if (weldedBaseline != null && weldedBaseline.Keeps(mesh, list, ch))
                {
                    donor.signatureUvs[ch] = list.ToArray();
                    continue;
                }
                else donor.mayBeImported[ch] = donor.importedUvs[ch];
                donor.uvs[ch] = list.ToArray();
                any = true;
            }
            return any;
        }

        /// <summary>
        /// True when a UV channel came through a weld or a seam split unchanged: each position and
        /// UV0 the import's faces use carries one value, every vertex holds the value of its
        /// position and UV0, and none of them is gone. A position and UV0 with two values (whose
        /// corners cannot be told apart) or a merge that dropped one counts as an edit.
        /// </summary>
        internal static bool KeepsImportedUvs(Vector3[] positions, IList<Vector2> uv0, IList<Vector2> values,
            Vector3[] importedPositions, IList<Vector2> importedUv0, IList<Vector2> importedValues, IEnumerable<int> importedCorners)
        {
            if (values == null || importedValues == null || values.Count != positions.Length || importedValues.Count != importedPositions.Length) return false;
            bool withUv0 = uv0 != null && importedUv0 != null && uv0.Count == positions.Length && importedUv0.Count == importedPositions.Length;
            var byKey = new Dictionary<(Vector3, Vector2), Vector2>();
            foreach (int v in importedCorners)
            {
                var key = (importedPositions[v], withUv0 ? importedUv0[v] : default);
                if (!byKey.TryGetValue(key, out var value)) byKey.Add(key, importedValues[v]);
                else if (!value.Equals(importedValues[v])) return false;
            }
            var kept = new HashSet<(Vector3, Vector2)>();
            for (int i = 0; i < positions.Length; i++)
            {
                var key = (positions[i], withUv0 ? uv0[i] : default);
                if (!byKey.TryGetValue(key, out var value) || !value.Equals(values[i])) return false;
                kept.Add(key);
            }
            return kept.Count == byKey.Count;
        }

        static bool CaptureColors(Donor donor, Mesh mesh, Mesh imported)
        {
            var colors = mesh.colors;
            if (colors == null || colors.Length != mesh.vertexCount) return false;
            bool bytes = mesh.HasVertexAttribute(VertexAttribute.Color)
                && mesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8;
            if (imported != null && (bytes
                ? imported.colors32.SequenceEqual(mesh.colors32, Color32Comparer.Instance)
                : imported.colors.SequenceEqual(colors)))
                return false;
            donor.colors = colors;
            donor.colors32 = mesh.colors32;
            donor.colorsAreBytes = bytes;
            return true;
        }

        // Normals and tangents the working mesh changed, added or dropped. They count only
        // where the importer reads them from the file; under Calculate Unity recomputes them on
        // every import, so a changed set is reported and left out of the file.
        static bool CaptureShading(Donor donor, Mesh mesh, Mesh imported, Mesh importedAny, Capture capture)
        {
            // The asset mesh itself (edited in place, or untouched): nothing to tell apart.
            if (importedAny == null) return false;
            bool any = false;
            bool hasNormals = mesh.HasVertexAttribute(VertexAttribute.Normal);
            bool hasTangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);
            if ((capture.intent & FbxExportIntent.Normals) != 0)
            {
                if (hasNormals)
                {
                    var normals = mesh.normals;
                    // An unrenumbered copy compares by index; a renumbered one goes on to the per-corner comparison.
                    bool unchanged = capture.shadingSelection == null && (imported != null
                        ? imported.normals.SequenceEqual(normals)
                        : KeepsImportedShading(mesh, importedAny, tangents: false));
                    if (unchanged) { /* nothing to write */ }
                    else if (capture.fileNormals) { donor.normals = normals; any = true; }
                    else if (imported != null)
                        UvtLog.Warn($"[FBX Export] '{donor.name}': its normals changed, but the importer calculates normals, so they are not saved into the file.");
                }
                else if (importedAny.HasVertexAttribute(VertexAttribute.Normal))
                {
                    if (capture.fileNormals) { donor.removedNormals = true; any = true; }
                    else UvtLog.Warn($"[FBX Export] '{donor.name}': its normals were removed, but the importer calculates normals, so the file's normals are left as they are.");
                }
            }
            if ((capture.intent & FbxExportIntent.Tangents) != 0 && !capture.fileTangents && imported != null
                && (hasTangents != imported.HasVertexAttribute(VertexAttribute.Tangent) || (hasTangents && !imported.tangents.SequenceEqual(mesh.tangents))))
                UvtLog.Warn($"[FBX Export] '{donor.name}': its tangents changed, but the importer calculates tangents, so they are not saved into the file.");
            // A written normal moves the binormal (cross(normal, tangent)·w), so the tangent
            // frame follows written normals even when only the normals were asked for.
            bool tangentIntent = (capture.intent & FbxExportIntent.Tangents) != 0;
            if (capture.fileTangents && (tangentIntent || donor.normals != null))
            {
                if (hasTangents && hasNormals)
                {
                    var tangents = mesh.tangents;
                    bool unchanged = donor.normals == null && (imported != null
                        ? imported.tangents.SequenceEqual(tangents)
                        : capture.shadingSelection == null && KeepsImportedShading(mesh, importedAny, tangents: true));
                    if (!unchanged)
                    {
                        donor.tangents = tangents; donor.frameNormals = mesh.normals; any = true;
                        // Under a normals-only save the tangents only follow the normals, whatever
                        // can be compared: a file without a frame gets none.
                        donor.tangentsFollowNormals = donor.normals != null
                            && (!tangentIntent || imported != null && imported.tangents.SequenceEqual(tangents));
                        donor.keepFileTangents = donor.normals != null && !tangentIntent;
                    }
                }
                else if (!tangentIntent)
                {
                    // A normals-only save adds or drops no tangents; but new normals under the
                    // file's old frame (the mesh dropped its tangents) would leave its binormals stale.
                    if (hasNormals && importedAny.HasVertexAttribute(VertexAttribute.Tangent))
                        throw new FbxStructureRefusalException($"'{donor.name}': its normals changed and its tangents were removed; save tangents too, so the FBX tangent frame goes with the normals");
                }
                else if (hasTangents)
                {
                    // The file's binormal is built from the normal: a mesh whose normals were
                    // dropped has no frame to keep (the old one would be stale once Unity
                    // recalculates the normals) or to write.
                    if (donor.removedNormals || imported == null || !imported.tangents.SequenceEqual(mesh.tangents))
                        throw new FbxStructureRefusalException($"'{donor.name}': its normals were removed while its tangents were kept; the FBX tangent frame needs the normals (remove the tangents too, or keep the normals)");
                }
                else if (importedAny.HasVertexAttribute(VertexAttribute.Tangent))
                {
                    donor.removedTangents = true;
                    any = true;
                }
            }
            // Normals removed under a normals-only save would leave the file's tangent frame
            // built on normals Unity no longer has.
            if (donor.removedNormals && !tangentIntent && capture.fileTangents && importedAny.HasVertexAttribute(VertexAttribute.Tangent))
                throw new FbxStructureRefusalException($"'{donor.name}': its normals were removed while the file keeps a tangent frame built on them; save tangents too");
            return any;
        }

        /// <summary>
        /// Whether a renumbered working mesh only kept normals (or tangents) the import has: each
        /// of its vertices carries a value some imported vertex at the same position carries. A
        /// weld for UV work merges the vertices of a hard edge whose UVs meet and keeps one of
        /// their normals, and a seam split copies one: neither authors a normal, so what is left
        /// is no edit to write (it would flatten the file's hard edges onto one face's normal).
        /// False when the import cannot be read, or a vertex has no imported vertex at its place.
        /// </summary>
        internal static bool KeepsImportedShading(Mesh mesh, Mesh importedAny, bool tangents)
        {
            if (mesh == null || importedAny == null) return false;
            var attribute = tangents ? VertexAttribute.Tangent : VertexAttribute.Normal;
            if (!mesh.HasVertexAttribute(attribute) || !importedAny.HasVertexAttribute(attribute)) return false;
            Mesh readable;
            bool isCopy;
            try { readable = MeshAccess.Readable(importedAny, out isCopy); }
            catch (Exception) { return false; }
            try
            {
                return KeepsImportedShading(mesh.vertices, Shading(mesh, tangents), readable.vertices, Shading(readable, tangents));
            }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
        }

        /// <summary>Each working value is one an imported vertex at the same position has (a direction within about half a degree, the same handedness).</summary>
        internal static bool KeepsImportedShading(Vector3[] positions, Vector4[] values, Vector3[] importedPositions, Vector4[] importedValues)
        {
            if (positions.Length != values.Length || importedPositions.Length != importedValues.Length || positions.Length == 0) return false;
            // The key only finds the candidates: two imported vertices a hair apart share a cell, and
            // a value is kept only from one at the vertex's own place.
            var at = new Dictionary<(int, int, int), List<(Vector3 position, Vector4 value)>>();
            for (int i = 0; i < importedPositions.Length; i++)
            {
                var key = ShadingKey(importedPositions[i]);
                if (!at.TryGetValue(key, out var list)) at[key] = list = new List<(Vector3, Vector4)>();
                list.Add((importedPositions[i], importedValues[i]));
            }
            for (int i = 0; i < positions.Length; i++)
            {
                if (!at.TryGetValue(ShadingKey(positions[i]), out var candidates)) return false;
                var position = positions[i];
                var value = values[i];
                if (!candidates.Any(c => (c.position - position).sqrMagnitude <= SamePlaceSqr && SameShading(c.value, value))) return false;
            }
            return true;
        }

        // A weld and a split copy a position bit for bit; a micrometre allows for a transform's rounding.
        const float SamePlaceSqr = 1e-12f;

        static bool SameShading(Vector4 a, Vector4 b)
            => Mathf.Abs(a.w - b.w) <= 1e-3f && ((Vector3)a - (Vector3)b).sqrMagnitude <= 1e-4f;

        static Vector4[] Shading(Mesh mesh, bool tangents)
            => tangents ? mesh.tangents : mesh.normals.Select(n => new Vector4(n.x, n.y, n.z, 0f)).ToArray();

        // A weld and a split keep a vertex's position as it was: a tenth of a millimetre tells the places apart.
        static (int, int, int) ShadingKey(Vector3 p)
            => (Mathf.RoundToInt(p.x * 1e4f), Mathf.RoundToInt(p.y * 1e4f), Mathf.RoundToInt(p.z * 1e4f));

        // A channel the import carries and the working mesh dropped is a removal to write.
        // Lightmap UVs Unity generates are not in the file and cannot be removed from it.
        static bool CaptureRemovals(Donor donor, Mesh mesh, Mesh imported, FbxExportIntent intent, bool generatedUv1)
        {
            if (imported == null || imported == mesh) return false;
            bool any = false;
            for (int ch = 0; ch < 8; ch++)
            {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (!intent.IncludesUv(ch) || (ch == 1 && generatedUv1)) continue;
                if (!imported.HasVertexAttribute(attribute) || mesh.HasVertexAttribute(attribute)) continue;
                donor.removedUvs[ch] = true;
                any = true;
            }
            if ((intent & FbxExportIntent.VertexColors) != 0
                && imported.HasVertexAttribute(VertexAttribute.Color) && !mesh.HasVertexAttribute(VertexAttribute.Color))
                donor.removedColors = any = true;
            return any;
        }

        static bool SameEdit(Donor a, Donor b)
        {
            if (!a.removedUvs.SequenceEqual(b.removedUvs) || a.removedColors != b.removedColors
                || a.removedNormals != b.removedNormals || a.removedTangents != b.removedTangents) return false;
            if (!SameArray(a.normals, b.normals) || !SameArray(a.tangents, b.tangents)) return false;
            if (!a.positions.SequenceEqual(b.positions) || !a.faces.SequenceEqual(b.faces)) return false;
            for (int ch = 0; ch < 8; ch++)
                if ((a.uvs[ch] == null) != (b.uvs[ch] == null) || (a.uvs[ch] != null && !a.uvs[ch].SequenceEqual(b.uvs[ch]))) return false;
            return (a.colors == null) == (b.colors == null) && (a.colors == null || a.colors.SequenceEqual(b.colors));
        }

        static bool SameArray<T>(T[] a, T[] b) => (a == null) == (b == null) && (a == null || a.SequenceEqual(b));

        static void ReadFaces(Mesh mesh, out int[] faces, out int[] faceSizes)
        {
            var indices = new List<int>();
            var sizes = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int size;
                switch (mesh.GetTopology(s))
                {
                    case MeshTopology.Triangles: size = 3; break;
                    case MeshTopology.Quads: size = 4; break;
                    default: continue; // lines and points have no corners to match
                }
                var sub = mesh.GetIndices(s);
                indices.AddRange(sub);
                for (int i = 0; i < sub.Length / size; i++) sizes.Add(size);
            }
            faces = indices.ToArray();
            faceSizes = sizes.ToArray();
        }

        // ── Tagged import ──

        // Corner tags split vertices and can change Unity's generated unwrap. Use an
        // untagged copy to identify unchanged UV1, and the other UV channels of a welded
        // mesh; the source asset is never reimported.
        static Dictionary<string, Uv1Baseline> ImportUv1Baseline(string sourceFbxPath)
        {
            // A baseline is never changed once read: the cached one is shared, the dictionary copied.
            string key = FbxImportCache.Key(sourceFbxPath, "uv1-baseline");
            if (FbxImportCache.TryGet(key, out Dictionary<string, Uv1Baseline> cached))
                return new Dictionary<string, Uv1Baseline>(cached, StringComparer.Ordinal);
            var baselines = ImportUv1BaselineUncached(sourceFbxPath);
            FbxImportCache.Put(key, new Dictionary<string, Uv1Baseline>(baselines, StringComparer.Ordinal));
            return baselines;
        }

        static Dictionary<string, Uv1Baseline> ImportUv1BaselineUncached(string sourceFbxPath)
        {
            FbxTempFolder.MakeOnDisk();
            string tempPath = FbxTempFolder.NewPath("uv1_baseline");
            Uv2AssetPostprocessor.bypassPaths.Add(tempPath);
            try
            {
                // The bytes copied, the settings written beside them: one import (FbxTempImport).
                File.Copy(Path.GetFullPath(sourceFbxPath), Path.GetFullPath(tempPath));
                // A read-only source's copy would stay in the project: Windows does not delete it.
                File.SetAttributes(Path.GetFullPath(tempPath), FileAttributes.Normal);
                FbxExport.ReimportWithoutSidecars(tempPath, () => FbxTempImport.Import(tempPath, sourceFbxPath, default));

                var baselines = new Dictionary<string, Uv1Baseline>(StringComparer.Ordinal);
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(tempPath).OfType<Mesh>())
                    // Duplicate mesh names cannot provide a safe equality shortcut.
                    baselines[mesh.name] = baselines.ContainsKey(mesh.name) ? null : new Uv1Baseline(mesh);
                return baselines;
            }
            finally
            {
                Uv2AssetPostprocessor.bypassPaths.Remove(tempPath);
                FbxTempFolder.Drop(tempPath);
            }
        }

        /// <summary>
        /// Imports <paramref name="document"/> as it stands into a temporary asset with the
        /// source's import settings (readable and uncompressed, no materials or animation), hands its path to
        /// <paramref name="read"/>, and deletes it. The document is not changed.
        /// </summary>
        internal static T ImportEditedCopy<T>(FbxSourceDocument document, string sourceFbxPath, Func<string, T> read)
        {
            FbxTempFolder.MakeOnDisk();
            string tempPath = FbxTempFolder.NewPath("edited_copy");
            Uv2AssetPostprocessor.bypassPaths.Add(tempPath);
            try
            {
                document.SaveForImport(Path.GetFullPath(tempPath));
                // Positions at full precision: compression would quantize them by the edited bounds.
                FbxTempImport.Import(tempPath, sourceFbxPath, new FbxTempImport.Needs { uncompressed = true, noSecondaryUv = true });
                return read(tempPath);
            }
            finally
            {
                Uv2AssetPostprocessor.bypassPaths.Remove(tempPath);
                FbxTempFolder.Drop(tempPath);
            }
        }

        sealed class TaggedImport
        {
            public Dictionary<string, Tagged> tagged;
            public HashSet<string> importedNames;
        }

        static Dictionary<string, Tagged> CloneTagged(Dictionary<string, Tagged> tagged)
        {
            var copy = new Dictionary<string, Tagged>(tagged.Count, StringComparer.Ordinal);
            foreach (var pair in tagged) copy[pair.Key] = pair.Value.Clone();
            return copy;
        }

        /// <summary>
        /// The tagged import of the file as it is now: a copy of the last one read from the same bytes and import
        /// settings (<see cref="FbxImportCache"/>), else a temporary import. The caller may change what it is given.
        /// </summary>
        internal static Dictionary<string, Tagged> ImportTagged(string sourceFbxPath, bool swapUv, out HashSet<string> importedNames, bool uncompressed = false)
        {
            Dictionary<string, Tagged> tagged = null;
            HashSet<string> names = null;
            UiJob.RunToEnd(ImportTaggedSteps(sourceFbxPath, swapUv, uncompressed, false, (t, n) => { tagged = t; names = n; }));
            importedNames = names;
            return tagged;
        }

        /// <summary>
        /// <see cref="ImportTagged"/> in a job's steps when <paramref name="sliced"/>: the tagged copy written by the
        /// FBX SDK on a worker, imported once in a step of its own (<see cref="FbxTempImport"/>), its tags read in
        /// the next; a compressed model's uncompressed reimport another step. <paramref name="take"/> gets the result.
        /// </summary>
        internal static IEnumerator<float> ImportTaggedSteps(string sourceFbxPath, bool swapUv, bool uncompressed, bool sliced,
            Action<Dictionary<string, Tagged>, HashSet<string>> take)
        {
            string kind = $"tagged|swap={swapUv}|uncompressed={uncompressed}";
            string key = null;
            // The file's bytes hashed on a worker in a job's steps: a large model is read while the editor draws.
            if (sliced)
            {
                using var hashing = UiJob.Wait("Reading " + Path.GetFileName(sourceFbxPath), _ => FbxImportCache.Key(sourceFbxPath, kind),
                    k => key = k, 0.37f);
                while (hashing.MoveNext()) yield return hashing.Current;
            }
            else key = FbxImportCache.Key(sourceFbxPath, kind);
            if (FbxImportCache.TryGet(key, out TaggedImport cached))
            {
                take(CloneTagged(cached.tagged), new HashSet<string>(cached.importedNames, StringComparer.Ordinal));
                yield break;
            }

            string tempPath = FbxTempFolder.NewPath("corner_tags");
            string fullSource = Path.GetFullPath(sourceFbxPath);
            string fullTemp = Path.GetFullPath(tempPath);
            TagCopy copy = null;
            if (sliced)
            {
                // Written outside Assets on the worker, so no refresh can import it half written; moved in by the import's step.
                string staged = Path.Combine(Path.GetFullPath("Temp"), "MeshLabTags", Path.GetFileName(tempPath));
                try
                {
                    using (var write = UiJob.Wait("Tagging the corners of " + Path.GetFileName(sourceFbxPath),
                        _ => WriteTagCopy(fullSource, swapUv, staged, onWorker: true), c => copy = c, 0.4f,
                        abandon: _ => DeleteStaged(staged)))
                        while (write.MoveNext()) yield return write.Current;
                    // A Unity import: one step that cannot be split, its own.
                    yield return 0.42f;
                    // The maps the copy references are imported here, on the main thread, before the copy is.
                    FbxExternalMedia.ImportMedia(copy.media);
                    FbxTempFolder.MakeOnDisk();
                    File.Move(staged, fullTemp);
                }
                // A work still running when the job stopped deletes its copy itself, once written (abandon).
                finally { if (copy != null) DeleteStaged(staged); }
            }
            else
            {
                FbxTempFolder.MakeOnDisk();
                copy = WriteTagCopy(fullSource, swapUv, fullTemp);
            }

            var tagged = new Dictionary<string, Tagged>(StringComparer.Ordinal);
            var importedNames = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                Uv2AssetPostprocessor.bypassPaths.Add(tempPath);
                // Same settings as the source so vertices land where the working meshes'
                // are; nothing else is needed from this import.
                FbxSavePhases.Mark("tagging the copy");
                var importer = FbxTempImport.Import(tempPath, sourceFbxPath, new FbxTempImport.Needs { uncompressed = uncompressed, noSecondaryUv = true },
                    "tagged copy import");
                if (sliced) yield return 0.45f;
                if (importer.meshCompression == ModelImporterMeshCompression.Off)
                {
                    using var read = ReadImportedTags(tempPath, copy, importedNames, tagged);
                    while (read.MoveNext()) if (sliced) yield return 0.46f;
                }
                else
                {
                    // Mesh Compression quantizes the tag channel too: a large mesh's corner indices
                    // do not survive it. They are read from an uncompressed import of the same copy,
                    // whose vertices are the compressed import's in the same order; positions and
                    // channels stay the compressed import's, which the working meshes share.
                    var compressed = AssetDatabase.LoadAllAssetsAtPath(tempPath).OfType<Mesh>()
                        .Select(m => { var c = Object.Instantiate(m); c.name = m.name; return c; }).ToList();
                    try
                    {
                        if (sliced) yield return 0.47f;
                        importer = (ModelImporter)AssetImporter.GetAtPath(tempPath);
                        importer.meshCompression = ModelImporterMeshCompression.Off;
                        UiJob.UnityCall("Unity's import of a temporary copy, uncompressed");
                        using (ModelImportPass.InEditor()) importer.SaveAndReimport();
                        FbxSavePhases.Mark("tagged copy import, uncompressed");
                        if (sliced) yield return 0.49f;
                        using var read = ReadImportedTags(tempPath, copy, importedNames, tagged, compressed);
                        while (read.MoveNext()) if (sliced) yield return 0.49f;
                    }
                    finally { foreach (var c in compressed) Object.DestroyImmediate(c); }
                }
            }
            finally
            {
                Uv2AssetPostprocessor.bypassPaths.Remove(tempPath);
                FbxTempFolder.Drop(tempPath);
            }
            FbxImportCache.Put(key, new TaggedImport
            {
                tagged = CloneTagged(tagged),
                importedNames = new HashSet<string>(importedNames, StringComparer.Ordinal),
            });
            take(tagged, importedNames);
        }

        // What the corner tags of a copy are: made with the copy, read back after its import.
        internal sealed class TagCopy
        {
            // The media files the copy references, to import on the main thread before the copy (a copy written on a worker).
            public readonly List<string> media = new List<string>();
            public readonly Dictionary<int, int> tagChannels = new Dictionary<int, int>();
            public readonly Dictionary<int, int> cornerCounts = new Dictionary<int, int>();
            // A mesh with all eight UV sets gives its last one to the tag; that set's values come
            // from the file instead, per corner, so the corner matching still sees them.
            public readonly Dictionary<int, double[]> takenSets = new Dictionary<int, double[]>();
        }

        // The FBX SDK alone: safe on a worker.
        // onWorker: written on a worker thread, so nothing of Unity is called here: the copy's media are handed back in
        // TagCopy.media for the main thread to import (FbxExternalMedia.ImportMedia) before the copy's own import.
        internal static TagCopy WriteTagCopy(string fullSource, bool swapUv, string fullTarget, bool onWorker = false)
        {
            var copy = new TagCopy();
            Directory.CreateDirectory(Path.GetDirectoryName(fullTarget));
            try
            {
                using (var tagDocument = FbxSourceDocument.Load(fullSource))
                {
                    AddCornerTags(tagDocument, swapUv, copy.tagChannels, copy.takenSets, copy.cornerCounts);
                    tagDocument.SaveForImport(fullTarget, onWorker ? files => copy.media.AddRange(files) : null);
                }
            }
            catch
            {
                // A write that failed leaves no part of the copy behind.
                DeleteStaged(fullTarget);
                throw;
            }
            return copy;
        }

        static void DeleteStaged(string fullPath)
        {
            try { if (File.Exists(fullPath)) File.Delete(fullPath); }
            catch (IOException ex) { UvtLog.Verbose($"[FBX Export] Could not delete the staged copy '{fullPath}': {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { UvtLog.Verbose($"[FBX Export] Could not delete the staged copy '{fullPath}': {ex.Message}"); }
        }

        static void AddCornerTags(FbxSourceDocument document, bool swapUv, Dictionary<int, int> channels, Dictionary<int, double[]> takenSets, Dictionary<int, int> cornerCounts)
        {
            for (int i = 0; i < document.Meshes.Count; i++)
            {
                var mesh = document.Meshes[i];
                var sets = FbxLayerChannels.UvElements(mesh);
                if (sets.Count >= FbxLayerChannels.MaxUnityUvChannels)
                    takenSets[i] = FbxLayerChannels.ReadUv(sets[FbxLayerChannels.MaxUnityUvChannels - 1], new FbxLayerChannels.Topology(mesh));
                channels[i] = FbxUvSet(FbxLayerChannels.AddCornerTag(mesh, i), swapUv);
                cornerCounts[i] = new FbxLayerChannels.Topology(mesh).CornerCount;
            }
        }

        // Read one mesh a step: a file of many large meshes is read while the editor draws.
        // With vertexSources (the compressed import's meshes, in import order) the tags come from
        // the meshes at path and everything else from the source at the same index; a source
        // whose vertices or faces differ is read on its own, as without them.
        static IEnumerator<float> ReadImportedTags(string path, TagCopy copy, HashSet<string> importedNames, Dictionary<string, Tagged> tagged,
            List<Mesh> vertexSources = null)
        {
            var (tagChannels, cornerCounts, takenSets) = (copy.tagChannels, copy.cornerCounts, copy.takenSets);
            var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToList();
            bool paired = vertexSources != null && vertexSources.Count == meshes.Count;
            for (int i = 0; i < meshes.Count; i++)
            {
                if (i > 0) yield return (float)i / meshes.Count;
                var mesh = meshes[i];
                // A mesh without vertices has no corners: there is nothing of it to pair or to keep.
                if (mesh.vertexCount == 0) continue;
                importedNames.Add(mesh.name);
                Tagged tag;
                if (vertexSources == null) tag = ReadTags(mesh, tagChannels, cornerCounts);
                else if (paired && SameFaces(mesh, vertexSources[i])) tag = ReadTags(mesh, tagChannels, cornerCounts, vertexSources[i]);
                else
                {
                    UvtLog.Verbose($"[FBX Export] '{mesh.name}': its uncompressed import differs from the compressed one; its corner tags are read from the compressed import.");
                    tag = i < vertexSources.Count && vertexSources[i].name == mesh.name ? ReadTags(vertexSources[i], tagChannels, cornerCounts) : null;
                }
                if (tag == null) continue;
                if (tagged.TryGetValue(mesh.name, out var first)) { first.ambiguous = true; continue; }
                if (takenSets.TryGetValue(tag.ordinal, out var values)) tag.uvs[tagChannels[tag.ordinal]] = PerCornerUvs(values, tag.cornerPositions.Length / 3);
                tagged[mesh.name] = tag;
            }
        }

        static bool SameFaces(Mesh a, Mesh b)
        {
            if (a.name != b.name || a.vertexCount != b.vertexCount || a.subMeshCount != b.subMeshCount) return false;
            for (int s = 0; s < a.subMeshCount; s++)
                if (a.GetTopology(s) != b.GetTopology(s) || !a.GetIndices(s).SequenceEqual(b.GetIndices(s))) return false;
            return true;
        }

        // The tag channel is read from mesh; the vertices, faces and other channels from
        // vertexSource when given (the same vertices, in the same order, see ReadImportedTags).
        internal static Tagged ReadTags(Mesh mesh, Dictionary<int, int> tagChannels, Dictionary<int, int> cornerCounts, Mesh vertexSource = null)
        {
            var list = new List<Vector2>();
            var faceVertices = FaceVertices(mesh);
            for (int ch = 0; ch < 8; ch++)
            {
                mesh.GetUVs(ch, list);
                if (list.Count == 0 || list.Count != mesh.vertexCount) continue;
                int ordinal = TagOrdinal(list, faceVertices);
                if (ordinal < 0 || !tagChannels.TryGetValue(ordinal, out int expected) || expected != ch) continue;
                int count = cornerCounts[ordinal];
                if (list.Any(t => TagCorner(t, ordinal) >= count)) continue;
                return BuildTagged(vertexSource ?? mesh, ch, ordinal, list, count);
            }
            return null;
        }

        // The vertices a triangle or quad of the mesh uses.
        static bool[] FaceVertices(Mesh mesh)
        {
            var used = new bool[mesh.vertexCount];
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                if (topology != MeshTopology.Triangles && topology != MeshTopology.Quads) continue;
                foreach (int i in mesh.GetIndices(s)) used[i] = true;
            }
            return used;
        }

        // The ordinal every vertex of the channel agrees on, or -1 when it is not a tag channel.
        // With faceVertices, a vertex no face uses does not vote: a control point outside every
        // polygon imports as such a vertex with no corner, so its tag is (0, 0).
        internal static int TagOrdinal(List<Vector2> tags, bool[] faceVertices = null)
        {
            int ordinal = -1;
            for (int v = 0; tags != null && v < tags.Count; v++)
            {
                if (faceVertices != null && !faceVertices[v]) continue;
                if (!DecodeTag(tags[v], out _, out int candidate) || ordinal >= 0 && candidate != ordinal) return -1;
                ordinal = candidate;
            }
            return ordinal;
        }

        internal static bool DecodeTag(Vector2 tag, out int corner, out int ordinal)
        {
            corner = ordinal = -1;
            int radix = FbxLayerChannels.CornerTagRadix;
            if (!IsWhole(tag.x, out int low) || low < 0 || low >= radix
                || !IsWhole(tag.y, out int packed) || packed >= 0 || packed < -(1 << 24)) return false;
            int value = -packed - 1;
            ordinal = value / radix;
            corner = (value % radix) * radix + low;
            return true;
        }

        // The corner a vertex carries, or -1 when its tag is not one of this mesh's (a vertex no
        // face uses).
        static int TagCorner(Vector2 tag, int ordinal)
            => DecodeTag(tag, out int corner, out int tagOrdinal) && tagOrdinal == ordinal ? corner : -1;

        // Each varying component spans at most 4095. Real compressed imports can exceed
        // 0.002 even on small meshes; retain a strict margin to the half-integer boundary.
        // Non-finite, out-of-range and mixed-ordinal IDs still fail before any file write.
        static bool IsWhole(float f, out int whole)
        {
            whole = 0;
            if (float.IsNaN(f) || float.IsInfinity(f) || f < -(1 << 24) || f >= 1 << 24) return false;
            whole = Mathf.RoundToInt(f);
            return Mathf.Abs(f - whole) < .125f;
        }

        // The file's per-corner UV values as Unity imports them (single precision).
        static Vector2[] PerCornerUvs(double[] values, int corners)
        {
            var uvs = new Vector2[corners];
            for (int c = 0; c < corners && c * 2 + 1 < values.Length; c++) uvs[c] = new Vector2((float)values[c * 2], (float)values[c * 2 + 1]);
            return uvs;
        }

        static Tagged BuildTagged(Mesh mesh, int tagChannel, int ordinal, List<Vector2> tags, int corners)
        {
            var tag = new Tagged { ordinal = ordinal, cornerPositions = new float[corners * 3] };
            for (int i = 0; i < tag.cornerPositions.Length; i++) tag.cornerPositions[i] = float.NaN;

            var vertices = mesh.vertices;
            var cornerOf = new int[vertices.Length];
            for (int v = 0; v < vertices.Length; v++)
            {
                int c = cornerOf[v] = TagCorner(tags[v], ordinal);
                if (c < 0) continue;
                tag.cornerPositions[c * 3] = vertices[v].x; tag.cornerPositions[c * 3 + 1] = vertices[v].y; tag.cornerPositions[c * 3 + 2] = vertices[v].z;
            }
            tag.submeshCorners = new int[mesh.subMeshCount][];
            tag.submeshFaceSizes = new int[mesh.subMeshCount];
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                bool faces = topology == MeshTopology.Triangles || topology == MeshTopology.Quads;
                tag.submeshCorners[s] = faces ? Array.ConvertAll(mesh.GetIndices(s), i => cornerOf[i]) : new int[0];
                tag.submeshFaceSizes[s] = topology == MeshTopology.Quads ? 4 : 3;
            }
            ReadTaggedUvs(mesh, tagChannel, corners, cornerOf, tag);
            ReadTaggedShading(mesh, corners, cornerOf, tag);
            return tag;
        }

        static void ReadTaggedUvs(Mesh mesh, int tagChannel, int corners, int[] cornerOf, Tagged tag)
        {
            var list = new List<Vector2>();
            for (int ch = 0; ch < 8; ch++)
            {
                if (ch == tagChannel) continue;
                mesh.GetUVs(ch, list);
                if (list.Count != mesh.vertexCount) continue;
                tag.uvs[ch] = new Vector2[corners];
                for (int v = 0; v < mesh.vertexCount; v++) if (cornerOf[v] >= 0) tag.uvs[ch][cornerOf[v]] = list[v];
            }
        }

        static void ReadTaggedShading(Mesh mesh, int corners, int[] cornerOf, Tagged tag)
        {
            var normals = mesh.normals;
            if (normals != null && normals.Length == mesh.vertexCount)
            {
                tag.normals = new Vector3[corners];
                for (int v = 0; v < mesh.vertexCount; v++) if (cornerOf[v] >= 0) tag.normals[cornerOf[v]] = normals[v];
            }
            var tangents = mesh.tangents;
            if (tangents != null && tangents.Length == mesh.vertexCount)
            {
                tag.tangents = new Vector4[corners];
                for (int v = 0; v < mesh.vertexCount; v++) if (cornerOf[v] >= 0) tag.tangents[cornerOf[v]] = tangents[v];
            }
            var colors = mesh.colors;
            if (colors != null && colors.Length == mesh.vertexCount)
            {
                var colors32 = mesh.colors32;
                tag.colors = new Color[corners];
                tag.colors32 = new Color32[corners];
                for (int v = 0; v < mesh.vertexCount; v++)
                    if (cornerOf[v] >= 0) { tag.colors[cornerOf[v]] = colors[v]; tag.colors32[cornerOf[v]] = colors32[v]; }
            }
        }


        // ── Per mesh ──

        // Returns the number of corner values written into the document.
        static int WriteMesh(Autodesk.Fbx.FbxMesh mesh, Donor donor, Tagged tag, bool swapUv, bool unsmoothed, HashSet<string> channelsWritten)
        {
            int written = donor.HasValues ? WriteValues(mesh, donor, tag, swapUv, unsmoothed, channelsWritten) : 0;
            return written + WriteRemovals(mesh, donor, swapUv, channelsWritten);
        }

        // Removed channels go last and from the highest FBX set down, so each is the last set
        // when it goes; one before a kept set would renumber it and is refused.
        static int WriteRemovals(Autodesk.Fbx.FbxMesh mesh, Donor donor, bool swapUv, HashSet<string> channelsWritten)
        {
            int removed = 0;
            foreach (int ch in Enumerable.Range(0, 8).Where(c => donor.removedUvs[c]).OrderByDescending(c => FbxUvSet(c, swapUv)))
            {
                int set = FbxUvSet(ch, swapUv);
                if (set >= FbxLayerChannels.UvElements(mesh).Count) continue;
                FbxLayerChannels.RemoveUv(mesh, set);
                channelsWritten.Add($"UV{ch} (removed)");
                removed++;
            }
            if (donor.removedColors && FbxLayerChannels.RemoveColor(mesh))
            {
                channelsWritten.Add("vertex colours (removed)");
                removed++;
            }
            if (donor.removedNormals && FbxLayerChannels.RemoveNormals(mesh))
            {
                channelsWritten.Add("normals (removed)");
                removed++;
            }
            if (donor.removedTangents && FbxLayerChannels.RemoveTangentFrame(mesh))
            {
                channelsWritten.Add("tangents (removed)");
                removed++;
            }
            return removed;
        }

        static int WriteValues(Autodesk.Fbx.FbxMesh mesh, Donor donor, Tagged tag, bool swapUv, bool unsmoothed, HashSet<string> channelsWritten)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            PrepareShadingSelection(donor, tag, topology.CornerCount);
            var cornerToVertex = PairCorners(donor, tag, topology);

            int written = 0;
            var existingUvSets = FbxLayerChannels.UvElements(mesh);
            // In FBX set order: with 'Swap UVs', Unity UV0 is set 1, and set 0 must exist first.
            foreach (int ch in Enumerable.Range(0, 8).OrderBy(c => FbxUvSet(c, swapUv)))
            {
                if (donor.uvs[ch] == null) continue;
                int set = FbxUvSet(ch, swapUv);
                bool exists = set < existingUvSets.Count;
                var stored = exists ? tag.uvs[ch] : null;
                // The corners nobody edited hold what the import shows, which is not the file's where a postprocessor of the
                // project changes it on every import: the tagged copy's, unless that import shows others than the copy.
                if (exists && donor.otherOnTags[ch])
                    stored = PerCornerUvs(FbxLayerChannels.ReadUv(existingUvSets[set], topology), topology.CornerCount);
                if (exists && stored == null)
                    UvtLog.Verbose($"[FBX Export] '{donor.name}': UV{ch} cannot be compared with the stored set (the tagged copy used that channel); it is written whole.");
                int uvCorners = WriteChannel(donor.name, $"UV{ch}", topology, cornerToVertex, !exists, 2,
                    (c, v) => stored != null && stored[c].Equals(donor.uvs[ch][v]),
                    (v, values, at) => { values[at] = donor.uvs[ch][v].x; values[at + 1] = donor.uvs[ch][v].y; },
                    (values, changed) => FbxLayerChannels.WriteUv(mesh, set, topology, values, changed));
                if (uvCorners > 0) channelsWritten.Add($"UV{ch}");
                written += uvCorners;
            }
            if (donor.colors != null)
            {
                bool exists = FbxLayerChannels.ColorElement(mesh) != null;
                bool comparable = exists && tag.colors != null;
                int colorCorners = WriteChannel(donor.name, "vertex colours", topology, cornerToVertex, !exists, 4,
                    (c, v) => comparable && (donor.colorsAreBytes ? Same(tag.colors32[c], donor.colors32[v]) : tag.colors[c].Equals(donor.colors[v])),
                    // Written values are clamped to [0, 1] (checklist §4); stored ones stay as they are.
                    (v, values, at) =>
                    {
                        var col = donor.colors[v];
                        values[at] = Mathf.Clamp01(col.r); values[at + 1] = Mathf.Clamp01(col.g);
                        values[at + 2] = Mathf.Clamp01(col.b); values[at + 3] = Mathf.Clamp01(col.a);
                    },
                    (values, changed) => FbxLayerChannels.WriteColor(mesh, topology, values, changed));
                if (colorCorners > 0) channelsWritten.Add("vertex colours");
                written += colorCorners;
            }
            if (donor.normals != null || donor.tangents != null)
                written += WriteShading(mesh, donor, tag, topology, cornerToVertex, unsmoothed, channelsWritten);
            return written;
        }

        // Normals and the tangent frame are directions in the mesh's space: written values go
        // back into the file through the map fitted to the mesh's import (FbxSpaceFit), and
        // corners whose value the import already has keep their stored doubles.
        static int WriteShading(Autodesk.Fbx.FbxMesh mesh, Donor donor, Tagged tag, FbxLayerChannels.Topology topology,
            int[] cornerToVertex, bool unsmoothed, HashSet<string> channelsWritten)
        {
            // Fitted only when a corner changed: a mesh whose shading matches the file needs no map.
            FbxSpaceFit fitted = null;
            var source = mesh;
            FbxSpaceFit Fit() => fitted ?? (fitted = FbxStructureWrite.FitOf(source, tag, donor.name).fit);
            int written = 0;
            if (donor.normals != null)
            {
                bool exists = FbxLayerChannels.NormalElement(mesh) != null;
                bool comparable = exists && tag.normals != null;
                int corners = WriteChannel(donor.name, "normals", topology, cornerToVertex, !exists, 3,
                    (c, v) => (exists && !SelectedShadingCorner(donor, c)) || (comparable && tag.normals[c].Equals(donor.normals[v])),
                    (v, values, at) =>
                    {
                        var n = donor.normals[v];
                        Fit().NormalToFbx(n.x, n.y, n.z, out values[at], out values[at + 1], out values[at + 2]);
                    },
                    (values, changed) => FbxLayerChannels.WriteNormals(mesh, topology, values, changed, unsmoothed));
                if (corners > 0) channelsWritten.Add("normals");
                written += corners;
            }
            // A file without a tangent frame lets Unity compute one from the new normals; only
            // tangents that changed themselves give it one.
            bool frameExists = FbxLayerChannels.TangentElement(mesh) != null && FbxLayerChannels.BinormalElement(mesh) != null;
            if (donor.tangents != null && (frameExists || !donor.tangentsFollowNormals))
            {
                bool exists = frameExists;
                bool comparable = exists && tag.tangents != null;
                // Tangents left out of the save keep the file's own (as the import read them).
                bool keep = donor.keepFileTangents && comparable;
                // Unity keeps a tangent and the bitangent's sign; the file keeps both vectors:
                // binormal = cross(normal, tangent) · w, both mapped as directions.
                int corners = WriteChannel(donor.name, "tangents", topology, cornerToVertex, !exists, 6,
                    (c, v) => (exists && !SelectedShadingCorner(donor, c)) || (comparable && (keep || tag.tangents[c].Equals(donor.tangents[v]))
                        && (donor.normals == null || (tag.normals != null && tag.normals[c].Equals(donor.frameNormals[v])))),
                    (v, values, at) =>
                    {
                        var t = keep ? tag.tangents[at / 6] : donor.tangents[v];
                        // The frame is built on the normal the file will hold: the written one, or
                        // (normals not written) the corner's stored normal as the import read it.
                        var normal = donor.normals == null && tag.normals != null ? tag.normals[at / 6] : donor.frameNormals[v];
                        var b = Vector3.Cross(normal, new Vector3(t.x, t.y, t.z)) * t.w;
                        var map = Fit();
                        map.DirectionToFbx(t.x, t.y, t.z, out values[at], out values[at + 1], out values[at + 2]);
                        map.DirectionToFbx(b.x, b.y, b.z, out values[at + 3], out values[at + 4], out values[at + 5]);
                    },
                    (values, changed) =>
                    {
                        var tangents = new double[changed.Length * 3];
                        var binormals = new double[changed.Length * 3];
                        for (int c = 0; c < changed.Length; c++)
                        {
                            Array.Copy(values, c * 6, tangents, c * 3, 3);
                            Array.Copy(values, c * 6 + 3, binormals, c * 3, 3);
                        }
                        return FbxLayerChannels.WriteTangentFrame(mesh, topology, tangents, binormals, changed);
                    });
                if (corners > 0) channelsWritten.Add("tangents");
                written += corners;
            }
            return written;
        }

        // Every FBX corner's vertex in the working mesh; refuses what the file cannot hold.
        static bool SelectedShadingCorner(Donor donor, int corner) => donor.selectedCorners == null || donor.selectedCorners[corner];

        static void PrepareShadingSelection(Donor donor, Tagged tag, int corners)
        {
            if (donor.shadingSubmeshes == null) return;
            if (tag.submeshCorners.Length != donor.shadingSubmeshes.Length)
                throw new InvalidOperationException($"'{donor.name}': FBX material/submesh layout differs from the captured foliage selection.");
            donor.selectedCorners = new bool[corners];
            donor.cornerSubmeshes = Enumerable.Repeat(-1, corners).ToArray();
            for (int s = 0; s < tag.submeshCorners.Length; s++)
            {
                foreach (int c in tag.submeshCorners[s])
                {
                    if (c < 0 || c >= corners || (donor.cornerSubmeshes[c] >= 0 && donor.cornerSubmeshes[c] != s))
                        throw new InvalidOperationException($"'{donor.name}': ambiguous FBX material corner; nothing was written.");
                    donor.cornerSubmeshes[c] = s;
                    donor.selectedCorners[c] = donor.shadingSubmeshes[s];
                }
            }
        }

        // The welded meshes' points joined in the document; one that cannot be told or has
        // deformers keeps its points, and the import brings its vertices back unwelded.
        static int JoinWeldedPoints(FbxSourceDocument document, List<string> names, Dictionary<string, Tagged> tagged, string file,
            bool keepHardEdges, Dictionary<string, int> joinedByMesh)
        {
            var ordinals = new Dictionary<int, string>();
            var units = new Dictionary<int, double>();
            foreach (string name in names)
            {
                if (!tagged.TryGetValue(name, out var tag) || tag.ambiguous)
                {
                    UvtLog.Warn($"[FBX Export] '{name}': its mesh in '{file}' cannot be told apart, so the Weld is not written; the import keeps its vertices apart.");
                    continue;
                }
                if (FbxStructureEdit.HasDeformers(document.Meshes[tag.ordinal]))
                {
                    UvtLog.Warn($"[FBX Export] '{name}': the mesh has deformers (skin or blend shapes), so the Weld is not written into '{file}'.");
                    continue;
                }
                ordinals[tag.ordinal] = name;
                units[tag.ordinal] = FileUnitsPerUnityUnit(document.Meshes[tag.ordinal], tag, name);
            }
            if (ordinals.Count == 0) return 0;
            var order = document.Meshes.Select(m => m.GetName()).ToArray();
            // Two sides a Weld by position makes one take the hard edge.
            // The join replaces the scene, so the meshes are named by ordinal, not by wrapper.
            var joined = document.JoinWeldedPoints(ordinals.Keys, keepHardEdges, units);
            if (!order.SequenceEqual(document.Meshes.Select(m => m.GetName())))
                throw new InvalidOperationException("FBX mesh order changed while joining welded points; nothing was written.");
            foreach (var mesh in ordinals)
            {
                if (joined.TryGetValue(mesh.Key, out int points)) joinedByMesh[mesh.Value] = points;
                if (points > 0) continue;
                UvtLog.Warn($"[FBX Export] '{mesh.Value}': no additional control points joined in '{file}'. " +
                    "The points may already be joined, or differ in edge smoothing or per-point values, or repeat in a polygon.");
            }
            return joined.Values.Sum();
        }

        // How many of the file's units one Unity unit of the import is (100 for a file in
        // centimetres imported in metres); 1 where the import does not tell.
        static double FileUnitsPerUnityUnit(Autodesk.Fbx.FbxMesh mesh, Tagged tag, string name)
        {
            try
            {
                // unity = M · fbx: the cube root of |det M| is Unity units per file unit.
                double determinant = Math.Abs(FbxStructureWrite.FitOf(mesh, tag, name).fit.Determinant);
                return determinant > 0 ? Math.Pow(determinant, -1.0 / 3.0) : 1;
            }
            catch (FbxStructureRefusalException) { return 1; }
        }

        static int PrepareSeamSplits(FbxSourceDocument document, List<Donor> donors, Dictionary<string, Tagged> tagged)
        {
            // The document is read one mesh after another, as the FBX SDK needs; a match is arrays alone, so they are made side by side.
            var matched = new List<(Donor donor, Tagged tag, FbxLayerChannels.Topology topology)>();
            foreach (var donor in donors)
            {
                if (!donor.HasValues || !tagged.TryGetValue(donor.name, out var tag) || tag.ambiguous) continue;
                matched.Add((donor, tag, new FbxLayerChannels.Topology(document.Meshes[tag.ordinal])));
            }
            var matches = MatchCorners(matched);
            var plans = new Dictionary<int, FbxPolygonSplit>();
            var expanded = new List<(Tagged tag, FbxPolygonSplit plan, int cornerCount)>();
            for (int i = 0; i < matches.Length; i++)
            {
                var (_, tag, topology) = matched[i];
                // A conflict is split whatever else the mesh has: an unresolved corner is refused
                // later on its own, with its own reason.
                if (matches[i].conflicts == 0) continue;
                var plan = FbxPolygonSplit.Plan(topology.polygonSizes, matches[i].conflictingCorners, tag.TriangleCorners());
                if (plan.splitCount == 0) continue;
                if (!plans.TryAdd(tag.ordinal, plan))
                    throw new InvalidOperationException($"FBX mesh '{document.Meshes[tag.ordinal].GetName()}' has several conflicting donors.");
                expanded.Add((tag, plan, topology.CornerCount));
            }
            // The write takes the same match, but for a mesh whose corners the split numbers anew, and for a foliage
            // selection, which the write tells apart by its submeshes too.
            for (int i = 0; i < matches.Length; i++)
                if (matched[i].donor.shadingSubmeshes == null && !plans.ContainsKey(matched[i].tag.ordinal)) matched[i].donor.match = matches[i];
            if (plans.Count == 0) return 0;
            SplitKeepingOrder(document, plans);
            foreach (var item in expanded) ExpandTag(item.tag, item.plan, item.cornerCount);
            return plans.Values.Sum(p => p.splitCount);
        }

        internal static void ExpandTag(Tagged tag, FbxPolygonSplit plan, int cornerCount)
        {
            var positions = Enumerable.Repeat(float.NaN, cornerCount * 3).ToArray();
            Array.Copy(tag.cornerPositions, positions, tag.cornerPositions.Length);
            tag.cornerPositions = plan.Expand(positions, 3);
            for (int channel = 0; channel < tag.uvs.Length; ++channel) tag.uvs[channel] = plan.Expand(tag.uvs[channel]);
            tag.colors = plan.Expand(tag.colors); tag.colors32 = plan.Expand(tag.colors32);
            tag.normals = plan.Expand(tag.normals); tag.tangents = plan.Expand(tag.tangents);
            var firstCopy = FirstCornerCopies(plan, cornerCount);
            var splitTriangles = SplitTriangleCorners(plan);
            for (int s = 0; s < tag.submeshCorners.Length; ++s)
            {
                tag.submeshCorners[s] = ExpandSubmeshCorners(tag.submeshCorners[s], tag.submeshFaceSizes[s], plan, firstCopy, splitTriangles);
                tag.submeshFaceSizes[s] = 3;
            }
        }

        static int[] FirstCornerCopies(FbxPolygonSplit plan, int count)
        {
            var first = new int[count]; Array.Fill(first, -1);
            for (int c = 0; c < plan.corners.Length; ++c)
                if (first[plan.corners[c]] < 0) first[plan.corners[c]] = c;
            return first;
        }

        static Dictionary<(int,int,int),int[]> SplitTriangleCorners(FbxPolygonSplit plan)
        {
            var triangles = new Dictionary<(int,int,int),int[]>(); int offset = 0;
            foreach (int size in plan.sizes)
            {
                if (size == 3)
                {
                    var triangle = Enumerable.Range(offset, 3).ToArray();
                    var old = triangle.Select(c => plan.corners[c]).OrderBy(c => c).ToArray();
                    triangles.Add((old[0], old[1], old[2]), triangle);
                }
                offset += size;
            }
            return triangles;
        }

        /// <summary>Remaps submesh triangles to split polygon corners, triangulating quads and preserving each triangle's corner order.</summary>
        static int[] ExpandSubmeshCorners(int[] original, int size, FbxPolygonSplit plan, int[] first,
            Dictionary<(int,int,int),int[]> splitTriangles)
        {
            var triangles = size == 4
                ? Enumerable.Range(0, original.Length / 4).SelectMany(f => new[] { original[f*4], original[f*4+1], original[f*4+2],
                    original[f*4], original[f*4+2], original[f*4+3] }).ToArray() : original;
            var mapped = new int[triangles.Length];
            for (int t = 0; t < triangles.Length; t += 3)
            {
                var old = new[] { triangles[t], triangles[t+1], triangles[t+2] }; var sorted = old.OrderBy(c => c).ToArray();
                if (splitTriangles.TryGetValue((sorted[0], sorted[1], sorted[2]), out var triangle))
                    for (int k = 0; k < 3; ++k) mapped[t+k] = triangle.Single(c => plan.corners[c] == old[k]);
                else for (int k = 0; k < 3; ++k) mapped[t+k] = old[k] < 0 ? old[k] : first[old[k]];
            }
            return mapped;
        }

        static FbxCornerMatch.Result[] MatchCorners(List<(Donor donor, Tagged tag, FbxLayerChannels.Topology topology)> meshes)
        {
            var matches = new FbxCornerMatch.Result[meshes.Count];
            try { Parallel.For(0, matches.Length, i => matches[i] = MatchCorners(meshes[i].donor, meshes[i].tag, meshes[i].topology)); }
            catch (AggregateException failed)
            {
                // A refusal goes on as itself, with its own words.
                ExceptionDispatchInfo.Capture(failed.InnerExceptions[0]).Throw();
            }
            return matches;
        }

        /// <summary>Pairs donor vertices with FBX corners using preserved attributes and the source import's winding.</summary>
        static FbxCornerMatch.Result MatchCorners(Donor donor, Tagged tag, in FbxLayerChannels.Topology topology)
        {
            var corners = SnapToVertices(CornerPositions(donor, tag, topology), donor.positions);
            return FbxCornerMatch.Match(topology.polygonSizes, corners, donor.positions, donor.faces, donor.faceSizes,
                (c, v) => SignatureMatches(donor, tag, c, v),
                (a, b) => SameWrittenValues(donor, a, b), tag.TriangleCorners(), WeldSnapTolerance);
        }

        // A weld keeps one of the vertices it merges, which may sit up to its tolerance (1e-5)
        // from the others: the corners of a dropped vertex keep the file's position and would
        // find no face. For the pairing only, a corner at no vertex's exact position takes the
        // nearest vertex position within that tolerance.
        const float WeldSnapTolerance = 1e-5f;

        static float[] SnapToVertices(float[] corners, float[] vertices)
        {
            const float cell = WeldSnapTolerance * 10f;
            var exact = new HashSet<FbxCornerMatch.PositionKey>();
            var grid = new Dictionary<(long, long, long), List<int>>();
            for (int v = 0; v * 3 < vertices.Length; ++v)
            {
                if (!exact.Add(new FbxCornerMatch.PositionKey(vertices[v * 3], vertices[v * 3 + 1], vertices[v * 3 + 2]))) continue;
                var key = SnapCell(vertices, v, cell);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    grid.Add(key, list);
                }
                list.Add(v);
            }
            float[] snapped = null;
            for (int c = 0; c * 3 < corners.Length; ++c)
            {
                if (float.IsNaN(corners[c * 3]) || exact.Contains(new FbxCornerMatch.PositionKey(corners[c * 3], corners[c * 3 + 1], corners[c * 3 + 2])))
                    continue;
                int nearest = NearestPoint(corners, c, vertices, grid, cell);
                if (nearest < 0) continue;
                snapped ??= (float[])corners.Clone();
                for (int k = 0; k < 3; ++k) snapped[c * 3 + k] = vertices[nearest * 3 + k];
            }
            return snapped ?? corners;
        }

        static (long, long, long) SnapCell(float[] p, int i, float cell)
            => ((long)Math.Floor(p[i * 3] / cell), (long)Math.Floor(p[i * 3 + 1] / cell), (long)Math.Floor(p[i * 3 + 2] / cell));

        static int NearestPoint(float[] points, int p, float[] anchors, Dictionary<(long, long, long), List<int>> grid, float cell)
        {
            var (x, y, z) = SnapCell(points, p, cell);
            int nearest = -1;
            float best = WeldSnapTolerance * WeldSnapTolerance;
            for (int i = 0; i < 27; ++i)
            {
                if (!grid.TryGetValue((x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1), out var list)) continue;
                foreach (int a in list)
                {
                    float dx = points[p * 3] - anchors[a * 3], dy = points[p * 3 + 1] - anchors[a * 3 + 1], dz = points[p * 3 + 2] - anchors[a * 3 + 2];
                    float d = dx * dx + dy * dy + dz * dz;
                    if (d <= best) { best = d; nearest = a; }
                }
            }
            return nearest;
        }

        /// <summary>Returns working-mesh vertices for FBX corners, refusing conflicts or unmatched faces and retaining missing degenerate corners as -1.</summary>
        static int[] PairCorners(Donor donor, Tagged tag, in FbxLayerChannels.Topology topology)
        {
            var match = donor.match ?? MatchCorners(donor, tag, topology);
            if (match.conflicts > 0)
                throw new CornerPairingException($"{match.conflicts} corner(s) get different values from different faces",
                    $"'{donor.name}': {match.conflicts} FBX corner(s) get different values from different triangles of the same polygon " +
                    "(a UV seam, colour edge or hard edge runs inside a polygon). The FBX polygon cannot hold that without being split; nothing was written.");
            if (match.unresolved > 0)
                throw new CornerPairingException($"{match.unresolved} corner(s) have no face in its import",
                    $"'{donor.name}': {match.unresolved} FBX corner(s) have no face in the working mesh — its geometry differs from the file " +
                    "(simplified or edited faces). Channels alone cannot carry that; save with a rebuild. Nothing was written.", geometryDiffers: true);
            if (match.missing > 0)
                UvtLog.Warn($"[FBX Export] '{donor.name}': {match.missing} corner(s) of degenerate polygons have no vertex in Unity's import; they keep their stored values.");
            if (match.zeroAreaChoices > 0)
                UvtLog.Info($"[FBX Export] '{donor.name}': {match.zeroAreaChoices} corner(s) of zero-area polygons (fewer than three distinct positions) " +
                    "get different values from their faces; they take one of them, as such polygons cover no area.");
            return match.cornerToVertex;
        }

        // The tagged corner positions, one per FBX corner; trailing corners of degenerate
        // polygons have no vertex in the import and stay NaN.
        static float[] CornerPositions(Donor donor, Tagged tag, in FbxLayerChannels.Topology topology)
        {
            int length = topology.CornerCount * 3;
            if (tag.cornerPositions.Length > length)
                throw new InvalidOperationException($"'{donor.name}': the tagged import does not match the FBX polygons.");
            if (tag.cornerPositions.Length == length) return tag.cornerPositions;
            var padded = new float[length];
            for (int i = 0; i < length; i++) padded[i] = i < tag.cornerPositions.Length ? tag.cornerPositions[i] : float.NaN;
            return padded;
        }

        static int WriteChannel(string meshName, string channel, in FbxLayerChannels.Topology topology, int[] cornerToVertex, bool newSet, int arity,
            Func<int, int, bool> unchanged, Action<int, double[], int> fill, Func<double[], bool[], int> write)
        {
            int corners = topology.CornerCount;
            var values = new double[corners * arity];
            var changed = new bool[corners];
            int count = 0;
            for (int c = 0; c < corners; c++)
            {
                int v = cornerToVertex[c];
                if (v < 0 || unchanged(c, v)) continue;
                fill(v, values, c * arity);
                changed[c] = true;
                count++;
            }
            if (count == 0) return 0;

            if (newSet) count += FillFromControlPoints(meshName, channel, topology, values, changed, arity);
            write(values, changed);
            UvtLog.Verbose($"[FBX Export] '{meshName}': {channel} — {count}/{corners} corner(s) written.");
            return count;
        }

        // A new set needs a value at every corner; an unpaired corner takes the value of a
        // paired corner on the same control point, never an invented one. Returns the corners filled.
        static int FillFromControlPoints(string meshName, string channel, in FbxLayerChannels.Topology topology, double[] values, bool[] changed, int arity)
        {
            var byPoint = new Dictionary<int, int>();
            for (int c = 0; c < changed.Length; c++) if (changed[c]) byPoint[topology.cornerControlPoint[c]] = c;
            int filled = 0;
            for (int c = 0; c < changed.Length; c++)
            {
                if (changed[c]) continue;
                if (!byPoint.TryGetValue(topology.cornerControlPoint[c], out int from))
                    throw new InvalidOperationException($"'{meshName}': {channel} would be a new set, but corner {c} has no matching vertex to take a value from; nothing was written.");
                Array.Copy(values, from * arity, values, c * arity, arity);
                changed[c] = true;
                filled++;
            }
            return filled;
        }

        // Attributes the write leaves alone must agree between the corner and the vertex.
        static bool SignatureMatches(Donor donor, Tagged tag, int corner, int vertex)
        {
            if (donor.cornerSubmeshes != null && (donor.cornerSubmeshes[corner] < 0 ||
                !donor.submeshVertices[donor.cornerSubmeshes[corner]].Contains(vertex))) return false;
            for (int ch = 0; ch < 8; ch++)
            {
                if (donor.signatureUvs[ch] == null || tag.uvs[ch] == null) continue;
                if (!donor.signatureUvs[ch][vertex].Equals(tag.uvs[ch][corner])) return false;
            }
            if (donor.signatureColors32 != null && tag.colors32 != null && corner < tag.colors32.Length)
                return Same(donor.signatureColors32[vertex], tag.colors32[corner]);
            if (donor.signatureColors != null && tag.colors != null && corner < tag.colors.Length)
                return donor.signatureColors[vertex].Equals(tag.colors[corner]);
            return true;
        }

        static bool SameWrittenValues(Donor donor, int a, int b)
        {
            for (int ch = 0; ch < 8; ch++)
                if (donor.uvs[ch] != null && !donor.uvs[ch][a].Equals(donor.uvs[ch][b])) return false;
            if (donor.normals != null && !donor.normals[a].Equals(donor.normals[b])) return false;
            if (donor.tangents != null && !donor.tangents[a].Equals(donor.tangents[b])) return false;
            return donor.colors == null || donor.colors[a].Equals(donor.colors[b]);
        }

        static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        sealed class Color32Comparer : IEqualityComparer<Color32>
        {
            public static readonly Color32Comparer Instance = new Color32Comparer();
            public bool Equals(Color32 a, Color32 b) => Same(a, b);
            public int GetHashCode(Color32 c) => (c.r << 24) | (c.g << 16) | (c.b << 8) | c.a;
        }

        // ── Importers ──

        // The leading FBX UV sets the intent covers; sets go in order, so the first one it does
        // not (or a UV1 the import regenerates anyway) ends them.
        static int EditableUvSets(FbxExportIntent intent, bool swapUv, bool uv1Generated)
        {
            int sets = 0;
            while (sets < 8)
            {
                int channel = FbxUvSet(sets, swapUv);
                if (!intent.IncludesUv(channel) || (channel == 1 && uv1Generated)) break;
                sets++;
            }
            return sets;
        }

        // Runs set (importer changes written to the .meta); false, reported, when they cannot be.
        static bool SetImportSettings(string fbxPath, Action set)
        {
            try
            {
                set();
                return true;
            }
            catch (Exception ex)
            {
                UvtLog.Error($"[FBX Export] '{fbxPath}' was written, but its import settings could not be set: {ex.Message}. " +
                    "The edits stay unsaved; save again once the cause is fixed.");
                UvtLog.Verbose(ex.ToString());
                return false;
            }
        }

        // Unity reports a .meta it cannot write without throwing: an importer about to change is
        // checked first, before anything on it changes.
        static void RequireWritableSettings(string fbxPath)
        {
            string meta = Path.GetFullPath(AssetDatabase.GetTextMetaFilePathFromAssetPath(fbxPath));
            if (File.Exists(meta) && (File.GetAttributes(meta) & FileAttributes.ReadOnly) != 0)
                throw new IOException($"'{meta}' is read-only");
        }

        // generateSecondaryUV regenerates Unity UV channel 1 on import and would replace the
        // channel just written; switch it off for this model (the one importer setting the
        // write needs).
        static void KeepWrittenUv1(string sourceFbxPath)
        {
            var importer = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
            if (importer == null || !importer.generateSecondaryUV) return;
            RequireWritableSettings(sourceFbxPath);
            importer.generateSecondaryUV = false;
            EditorUtility.SetDirty(importer);
            AssetDatabase.WriteImportSettingsIfDirty(sourceFbxPath);
            UvtLog.Info($"[FBX Export] 'Generate Lightmap UVs' switched off on '{sourceFbxPath}' so the written UV1 is used.");
        }

        // The importer's material remaps, by FBX material name.
        static Dictionary<string, Material> MaterialRemaps(ModelImporter importer)
        {
            var remaps = new Dictionary<string, Material>(StringComparer.Ordinal);
            if (importer == null) return remaps;
            foreach (var kv in importer.GetExternalObjectMap())
                if (kv.Key.type == typeof(Material) && kv.Value is Material material) remaps[kv.Key.name] = material;
            return remaps;
        }

        // A material the save put into a node slot maps, on import, to the asset the renderer
        // shows: the slot holds an FBX material of that name, the importer maps the name.
        static void MapMaterials(string fbxPath, Dictionary<string, Material> remaps)
        {
            if (remaps.Count == 0 || !(AssetImporter.GetAtPath(fbxPath) is ModelImporter importer)) return;
            RequireWritableSettings(fbxPath);
            foreach (var kv in remaps) importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            EditorUtility.SetDirty(importer);
            AssetDatabase.WriteImportSettingsIfDirty(fbxPath);
            UvtLog.Info($"[FBX Export] '{fbxPath}': {string.Join(", ", remaps.Select(kv => $"'{kv.Key}' → {kv.Value.name}"))} mapped on the importer.");
        }

        // A variant is a new file: import it the way its source is imported, so its meshes
        // carry the same names and layout as the source's — except a written UV1 is kept.
        static void ConfigureLikeSource(string sourceFbxPath, string variantFbxPath, bool uv1Changed, Dictionary<string, Material> remaps)
        {
            var source = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
            var variant = AssetImporter.GetAtPath(variantFbxPath) as ModelImporter;
            if (source == null || variant == null) return;
            RequireWritableSettings(variantFbxPath);
            FbxTempImport.CopySettings(source, variant);
            // The materials the save wrote into the variant map to their assets like the source's do.
            foreach (var kv in remaps) variant.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            // The variant's UV1 is the one just written (or removed): Unity must not regenerate it.
            if (uv1Changed) variant.generateSecondaryUV = false;
            EditorUtility.SetDirty(variant);
            AssetDatabase.WriteImportSettingsIfDirty(variantFbxPath);
        }

        // The variant imported with its source's settings; a sidecar at the variant's path must
        // not replay over a UV1 just written.
        static void ImportWrittenAsset(string path, FbxExport.ShadingSelection selection)
        {
            if (selection == null) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            else selection.importAsset(path, ImportAssetOptions.ForceUpdate);
        }

        static void ReimportVariant(string variantFbxPath, bool holdSidecar, FbxExport.ShadingSelection selection)
        {
            if (holdSidecar) Uv2AssetPostprocessor.fbxOverwritePaths.Add(variantFbxPath);
            try { ModelImportPass.Run("Unity's import of the new FBX with its settings", 1, () => ImportWrittenAsset(variantFbxPath, selection)); }
            finally { Uv2AssetPostprocessor.fbxOverwritePaths.Remove(variantFbxPath); }
        }
    }
}
#endif
