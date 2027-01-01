using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Opt-in, exact transfer inputs. No scene/assets are changed by capture or replay.</summary>
    internal sealed class TransferCaseCapture
    {
        internal const long MaxManifestBytes = 64L * 1024 * 1024;
        internal const int MaxPairs = 10000;
        static string LastPathKey => "MeshLab.TransferCapture.LastManifest." +
            TransferMeshSnapshot.Hash(System.Text.Encoding.UTF8.GetBytes(Application.dataPath));
        [Serializable] internal sealed class Setting { public string owner, name, value; }
        [Serializable] internal sealed class MeshState
        {
            public string renderer, group, importedAsset, working, repacked, transferred;
            public int lod; public bool welded, edgeWelded, symmetrySplit;
            public uint atlasWidth, atlasHeight, nativePackedWidth, nativePackedHeight;
            public Matrix4x4 localToWorld;
            public SourceTextureUvMetric textureMetric;
            public TransferUvQuality uv0, textureUv0, uv2;
        }
        [Serializable] internal sealed class Stage
        {
            public string name, details;
            public List<Setting> settings = new List<Setting>();
            public List<MeshState> meshes = new List<MeshState>();
        }
        [Serializable] internal sealed class Pair
        {
            public int index, targetLod, atlasWidth, atlasHeight;
            public string source, target, group, sourceMesh, targetMesh, outputMesh, baselineUvHash, status = "pending";
            public string details;
            public bool clamp;
            public bool preparedProjection;
            public int[] projectionSources;
            public bool hasBoundaryTolerance;
            public float boundaryToleranceTexels;
            internal float BoundaryToleranceTexels => hasBoundaryTolerance ? boundaryToleranceTexels : UvTransferTolerance.BoundaryTexels;
            public Matrix4x4 localToWorld;
            public bool hasSourceTransform;
            public Matrix4x4 sourceLocalToWorld;
            public List<GroupedShellTransfer.OverlapSourceHint> overlapHints;
            public List<GroupedShellTransfer.CrossLodMatchHint> matchHints;
            // The other meshes that shared the source atlas, whose faces the transfer kept clear of.
            public string[] atlasNeighbourMeshes;
            public GroupedShellTransfer.TransferResult result;
            public TransferMatchTrace trace = new TransferMatchTrace();
            public TransferUvQuality quality;
            public Validation validation;
        }
        [Serializable] internal sealed class PairDetails
        {
            public int[] projectionSources;
            public List<GroupedShellTransfer.OverlapSourceHint> overlapHints;
            public List<GroupedShellTransfer.CrossLodMatchHint> matchHints;
            public GroupedShellTransfer.TransferResult result;
            public TransferMatchTrace trace;
            public TransferUvQuality quality;
            public Validation validation;
        }
        [Serializable] internal sealed class Validation
        {
            public int inverted, stretched, zeroArea, outOfBounds, differentSourceOverlapPairs, sameSourceOverlapPairs, badDensity;
            public TransferValidator.TriIssue[] perTriangle;
        }
        [Serializable] internal sealed class Manifest
        {
            public int schema = 2;
            public string createdUtc, unityVersion, packageName, packageVersion, gitSha, gitBranch, packagePath;
            public bool gitDirty;
            public string run, status = "recording", error;
            public List<Stage> stages = new List<Stage>();
            public List<Pair> pairs = new List<Pair>();
        }

        /// <summary>What the manifest of a capture of the model alone names as its run: there is none in it.</summary>
        internal const string ModelOnly = "Current snapshot (no historical transfer inputs)";

        internal readonly string Folder;
        internal readonly Manifest Data;
        readonly UvToolContext context;
        // git is asked for the package's commit while the run goes on; the first save after its answer writes it.
        readonly System.Threading.Tasks.Task<BenchmarkSweep.Provenance> package;
        bool packageNamed;
        bool failed;
        /// <summary>The manifest of the last capture made in this project, "" for none; Replay Last Capture opens it. A test puts back the one it found.</summary>
        internal static string LastManifest
        {
            get => EditorPrefs.GetString(LastPathKey, "");
            set => EditorPrefs.SetString(LastPathKey, value);
        }

        TransferCaseCapture(UvToolContext ctx, string run)
        {
            context = ctx;
            Folder = Path.Combine(SweepRunner.ReportsRoot(), "transfer_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(Folder, "meshes"));
            Directory.CreateDirectory(Path.Combine(Folder, "details"));
            package = BenchmarkSweep.ProvenanceAsync();
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TransferCaseCapture).Assembly);
            Data = new Manifest { createdUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                unityVersion = Application.unityVersion, run = run, packagePath = info?.resolvedPath ?? "" };
            Save();
            LastManifest = ManifestPath;
        }

        internal static TransferCaseCapture Begin(UvToolContext ctx, object workflow, string run)
        {
            if (ctx.DiagnosticCapture != null || !ctx.CaptureNextTransfer) return null;
            ctx.CaptureNextTransfer = false;
            try {
                var capture = new TransferCaseCapture(ctx, run);
                ctx.DiagnosticCapture = capture;
                capture.StageSafe(workflow, "before-run");
                UvtLog.Info(UvtLog.Category.Benchmark, "[TransferCapture] Recording to " + capture.Folder);
                return capture;
            }
            catch (Exception error) { UvtLog.Warn(UvtLog.Category.Benchmark, "[TransferCapture] Cannot start: " + error.Message); return null; }
        }

        internal void StageSafe(object workflow, string name)
        {
            Safe(() => {
                var stage = new Stage { name = name };
                ReadSettings(stage.settings, context, "context");
                if (workflow is UvTransferWorkflow uvWorkflow) uvWorkflow.AppendDiagnosticSettings(stage.settings);
                stage.settings.Add(new Setting { owner = "context", name = "PipeSettings", value = JsonUtility.ToJson(context.PipeSettings) });
                foreach (var entry in context.MeshEntries) {
                    if (!entry.include || !entry.originalMesh) continue;
                    stage.meshes.Add(CaptureMeshState(entry));
                }
                RecordStage(stage);
            });
        }

        MeshState CaptureMeshState(MeshEntry entry)
        {
            var metric = SourceTextureUvMetric.Resolve(entry.renderer, entry.previewTexture, entry.originalMesh);
            var matrix = context.PreviewMatrix(entry.renderer ? entry.renderer.transform : null);
            var state = new MeshState { renderer = entry.renderer ? entry.renderer.name : entry.originalMesh.name,
                group = entry.meshGroupKey, lod = entry.lodIndex, importedAsset = AssetDatabase.GetAssetPath(entry.fbxMesh),
                working = StoreMesh(entry.originalMesh), repacked = StoreMesh(entry.repackedMesh), transferred = StoreMesh(entry.transferredMesh),
                welded = entry.wasWelded, edgeWelded = entry.wasEdgeWelded, symmetrySplit = entry.wasSymmetrySplit,
                atlasWidth = entry.repackedAtlasWidth, atlasHeight = entry.repackedAtlasHeight,
                nativePackedWidth = entry.repackedMesh ? entry.diagnosticPackedAtlasWidth : 0,
                nativePackedHeight = entry.repackedMesh ? entry.diagnosticPackedAtlasHeight : 0,
                localToWorld = matrix, textureMetric = metric };
            Mesh readable = MeshAccess.ReadableCopy(entry.originalMesh);
            try {
                state.uv0 = TransferUvQuality.Measure(readable, readable.uv, Vector2.one, matrix);
                state.textureUv0 = TransferUvQuality.Measure(readable, readable.uv, metric.uvScale, matrix);
            }
            finally { UnityEngine.Object.DestroyImmediate(readable); }
            var output = entry.transferredMesh ? entry.transferredMesh : entry.repackedMesh;
            if (output) state.uv2 = TransferUvQuality.Measure(output, output.uv2, Vector2.one, matrix);
            return state;
        }

        internal void RecordStage(Stage stage)
        {
            stage.details = StoreDetails(stage);
            Data.stages.Add(stage); Save();
        }

        internal Pair BeforePair(MeshEntry source, MeshEntry target, Mesh sourceMesh, Mesh targetMesh,
            List<GroupedShellTransfer.OverlapSourceHint> overlapHints, List<GroupedShellTransfer.CrossLodMatchHint> matchHints,
            float boundaryToleranceTexels = UvTransferTolerance.BoundaryTexels, int[] projectionSources = null,
            IReadOnlyList<Mesh> atlasNeighbours = null, (int width, int height)? atlas = null)
        {
            Pair pair = null;
            Safe(() => {
                if (Data.pairs.Count >= MaxPairs) throw new InvalidDataException("Transfer capture exceeds the replay pair limit.");
                pair = new Pair { index = Data.pairs.Count, source = source.renderer ? source.renderer.name : sourceMesh.name,
                    target = target.renderer ? target.renderer.name : targetMesh.name, targetLod = target.lodIndex, group = target.meshGroupKey,
                    sourceMesh = StoreMesh(sourceMesh), targetMesh = StoreMesh(targetMesh), clamp = true,
                    preparedProjection = projectionSources != null, projectionSources = projectionSources == null ? null : (int[])projectionSources.Clone(),
                    // The size Transfer measured the source at: its repacked atlas, or the one given for its own UV2.
                    atlasWidth = atlas?.width ?? (int)source.repackedAtlasWidth, atlasHeight = atlas?.height ?? (int)source.repackedAtlasHeight,
                    localToWorld = context.PreviewMatrix(target.renderer ? target.renderer.transform : null),
                    hasSourceTransform = true, hasBoundaryTolerance = true, boundaryToleranceTexels = boundaryToleranceTexels,
                    sourceLocalToWorld = context.PreviewMatrix(source.renderer ? source.renderer.transform : null),
                    overlapHints = overlapHints == null || overlapHints.Count == 0 ? null : new List<GroupedShellTransfer.OverlapSourceHint>(overlapHints),
                    matchHints = matchHints == null || matchHints.Count == 0 ? null : new List<GroupedShellTransfer.CrossLodMatchHint>(matchHints),
                    atlasNeighbourMeshes = atlasNeighbours?.Select(StoreMesh).ToArray() };
                StorePairDetails(pair);
                Data.pairs.Add(pair); Save();
            });
            return failed ? null : pair;
        }

        internal Pair ReplacePair(Pair previous, MeshEntry source, MeshEntry target, Mesh sourceMesh, Mesh targetMesh,
            GroupedShellTransfer.TransferResult trial, float boundaryToleranceTexels, int[] projectionSources)
        {
            if (previous != null) Safe(() => {
                previous.result = trial;
                previous.status = "superseded";
                StorePairDetails(previous);
                Save();
            });
            // The trial has never been published to entry.transferredMesh. Keep it
            // for diagnosis, but only replay the replacement with its actual inputs.
            return BeforePair(source, target, sourceMesh, targetMesh, null, null, boundaryToleranceTexels, projectionSources);
        }

        internal void AfterPair(Pair pair, MeshEntry entry, GroupedShellTransfer.TransferResult result)
        {
            if (pair == null) return;
            Safe(() => {
                pair.result = result;
                pair.baselineUvHash = TransferMeshSnapshot.UvHash(result.uv2);
                if (result.uv2 != null && entry.transferredMesh) {
                    pair.outputMesh = StoreMesh(entry.transferredMesh);
                    pair.quality = TransferUvQuality.Measure(entry.transferredMesh, result.uv2, Vector2.one, pair.localToWorld);
                    var validation = entry.validationReport;
                    if (validation != null) pair.validation = new Validation {
                        inverted = validation.invertedCount, stretched = validation.stretchedCount, zeroArea = validation.zeroAreaCount,
                        outOfBounds = validation.oobCount, differentSourceOverlapPairs = validation.overlapShellPairs,
                        sameSourceOverlapPairs = validation.overlapSameSrcPairs, badDensity = validation.texelDensityBadCount,
                        perTriangle = validation.perTriangle == null ? null : (TransferValidator.TriIssue[])validation.perTriangle.Clone()
                    };
                }
                StorePairDetails(pair);
                pair.status = result.uv2 == null ? "failed" : "complete";
                Save();
            });
        }

        internal void Finish(bool complete)
        {
            if (failed) Data.status = "capture-failed";
            else if (complete) Data.status = "complete";
            else Data.status = "aborted";
            bool whole = false;
            try { whole = Save() && packageNamed; }
            catch (Exception error) { CannotFinish(error); whole = true; }
            finally { if (context.DiagnosticCapture == this) context.DiagnosticCapture = null; }
            if (whole) TellResult();
            else _ = FinishLater();
        }

        // The package's commit is not known yet, or another program holds the manifest: the capture is said to be there once
        // its manifest is whole.
        async System.Threading.Tasks.Task FinishLater()
        {
            await package;
            if (!Directory.Exists(Folder)) return;
            try
            {
                byte[] bytes = ManifestBytes();
                await System.Threading.Tasks.Task.Run(() => WholeFile.WriteAllBytes(ManifestPath, bytes));
            }
            catch (Exception error) { CannotFinish(error); }
            TellResult();
        }

        void CannotFinish(Exception error)
        {
            failed = true; Data.status = "capture-failed"; Data.error = error.ToString();
            UvtLog.Warn(UvtLog.Category.Benchmark, "[TransferCapture] Cannot finish: " + error.Message);
        }

        // Only of the last capture, the one Replay Last Capture opens: one that ends after a newer one was started tells nothing.
        void TellResult()
        {
            if (LastManifest != ManifestPath) return;
            var (state, words) = Told(Data);
            DiagnosticResults.Tell(DiagnosticGroup.Capture, state, words, ManifestPath);
        }

        /// <summary>How a capture ended, for the Diagnostics tab.</summary>
        internal static (UiState state, string words) Told(Manifest data)
        {
            if (data.status == "capture-failed") return (UiState.Error, "The capture is incomplete: " + DiagnosticResults.FirstLine(data.error));
            int finished = data.pairs.Count(LastTransferCapture.IsFinished), pairs = data.pairs.Count(p => p.status != "superseded");
            if (data.run == ModelOnly && data.status == "complete")
                return (UiState.Ok, "The model was captured as it is now. No run is in it, so it cannot be replayed.");
            if (pairs == 0 && data.status == "complete")
                return (UiState.Ok, "The UV2 run was captured. The model has no other LODs, so there is no transfer to replay.");
            string transfers = finished + " of " + pairs + (pairs == 1 ? " transfer" : " transfers");
            return data.status == "complete"
                ? (UiState.Ok, "The UV2 run was captured: " + transfers + " finished.")
                : (UiState.Warning, "The captured UV2 run did not get to its end: " + transfers + " finished.");
        }

        internal static void CaptureCurrent(UvToolContext ctx)
        {
            if (UvProgress.IsActive || ctx.DiagnosticCapture != null) throw new InvalidOperationException("Wait for the active operation to finish.");
            var capture = new TransferCaseCapture(ctx, ModelOnly);
            capture.StageSafe(null, "current"); capture.Finish(true);
            if (capture.Data.status == "complete")
                UvtLog.Info(UvtLog.Category.Benchmark, "[TransferCapture] Snapshot: " + capture.Folder + ". It holds the meshes only: tick Capture the next UV2 run for a capture that can be replayed.");
            else UvtLog.Warn(UvtLog.Category.Benchmark, "[TransferCapture] Snapshot incomplete: " + capture.Folder + ". " + capture.Data.error);
        }

        string StoreMesh(Mesh mesh)
        {
            if (!mesh) return "";
            Mesh readable = mesh.isReadable ? mesh : MeshAccess.ReadableCopy(mesh);
            try {
                byte[] bytes = TransferMeshSnapshot.Capture(readable);
                string hash = TransferMeshSnapshot.Hash(bytes);
                string path = Path.Combine(Folder, "meshes", hash + ".bin");
                if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
                return hash;
            }
            finally { if (readable != mesh) UnityEngine.Object.DestroyImmediate(readable); }
        }

        void Safe(Action action)
        {
            if (failed) return;
            try { action(); }
            catch (Exception error) {
                failed = true; Data.error = error.ToString();
                UvtLog.Warn(UvtLog.Category.Benchmark, "[TransferCapture] Capture incomplete: " + error.Message);
            }
        }

        string ManifestPath => Path.Combine(Folder, "manifest.json");

        // False when another program holds the manifest: it stays as it was, and the next save writes it. No waiting for that
        // program here, on the main thread.
        bool Save()
        {
            byte[] bytes = ManifestBytes();
            try { return WholeFile.Write(ManifestPath, temporary => File.WriteAllBytes(temporary, bytes), giveUp: () => true); }
            catch (IOException) when (File.Exists(ManifestPath)) { return false; }
        }

        byte[] ManifestBytes()
        {
            if (!packageNamed && package.IsCompleted) {
                var known = package.Result;
                packageNamed = true;
                Data.packageName = known.pkgName; Data.packageVersion = known.pkgVersion;
                Data.gitSha = known.gitSha; Data.gitBranch = known.gitBranch; Data.gitDirty = known.gitDirty;
            }
            // Keep metadata bounded independently of vertex/face counts and pipeline attempts.
            var compact = new Manifest { schema = Data.schema, createdUtc = Data.createdUtc,
                unityVersion = Data.unityVersion, packageName = Data.packageName, packageVersion = Data.packageVersion,
                gitSha = Data.gitSha, gitBranch = Data.gitBranch, gitDirty = Data.gitDirty, packagePath = Data.packagePath,
                run = Data.run, status = Data.status, error = Data.error };
            foreach (var stage in Data.stages) compact.stages.Add(new Stage { name = stage.name, details = stage.details });
            foreach (var pair in Data.pairs) compact.pairs.Add(new Pair { index = pair.index, targetLod = pair.targetLod,
                atlasWidth = pair.atlasWidth, atlasHeight = pair.atlasHeight, source = pair.source, target = pair.target,
                group = pair.group, sourceMesh = pair.sourceMesh, targetMesh = pair.targetMesh, outputMesh = pair.outputMesh,
                baselineUvHash = pair.baselineUvHash, status = pair.status, clamp = pair.clamp, preparedProjection = pair.preparedProjection,
                localToWorld = pair.localToWorld, hasSourceTransform = pair.hasSourceTransform,
                sourceLocalToWorld = pair.sourceLocalToWorld, hasBoundaryTolerance = pair.hasBoundaryTolerance,
                boundaryToleranceTexels = pair.boundaryToleranceTexels, atlasNeighbourMeshes = pair.atlasNeighbourMeshes,
                details = pair.details, trace = null });
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(compact, true));
            if (bytes.LongLength > MaxManifestBytes) throw new InvalidDataException("Transfer manifest exceeds the replay size limit.");
            return bytes;
        }

        void StorePairDetails(Pair pair)
        {
            pair.details = StoreDetails(new PairDetails { projectionSources = pair.projectionSources, overlapHints = pair.overlapHints, matchHints = pair.matchHints,
                result = pair.result, trace = pair.trace, quality = pair.quality, validation = pair.validation });
        }

        string StoreDetails(object details)
        {
            byte[] bytes = EncodeDetails(details);
            string hash = TransferMeshSnapshot.Hash(bytes);
            string path = Path.Combine(Folder, "details", hash + ".json");
            if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
            return hash;
        }

        internal static async System.Threading.Tasks.Task<string> StoreDetailsAsync(string folder, object details)
        {
            byte[] bytes = EncodeDetails(details);
            string hash = TransferMeshSnapshot.Hash(bytes);
            string directory = Path.Combine(folder, "details");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, hash + ".json");
            if (!File.Exists(path)) await File.WriteAllBytesAsync(path, bytes);
            return hash;
        }

        internal static byte[] EncodeDetails(object details,long maxBytes = TransferMeshSnapshot.MaxFileBytes)
        {
            // JsonUtility cannot stream. Bound its field graph before either the
            // UTF-16 JSON string or the UTF-8 byte array can be materialized.
            new DetailSizeBudget(maxBytes).Check(details);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(details, false));
            if (bytes.LongLength > maxBytes) throw new InvalidDataException("Transfer diagnostic payload exceeds the size limit.");
            return bytes;
        }

        sealed class DetailSizeBudget
        {
            readonly long limit;
            long used;
            readonly Dictionary<Type,FieldInfo[]> fields=new Dictionary<Type,FieldInfo[]>();
            readonly Dictionary<Type,long> fixedSizes=new Dictionary<Type,long>();
            readonly HashSet<object> visiting=new HashSet<object>();
            // Every loaded assembly's fields: read once, they change only with a domain reload.
            static readonly Dictionary<Type,FieldInfo[]> serializedPrivateFields=TypeCache.GetFieldsWithAttribute<SerializeField>()
                .Concat(TypeCache.GetFieldsWithAttribute<SerializeReference>()).Distinct()
                .Where(f=>!f.IsPublic && !f.IsStatic && !f.IsDefined(typeof(NonSerializedAttribute),true))
                .GroupBy(f=>f.DeclaringType).ToDictionary(g=>g.Key,g=>g.ToArray());

            internal DetailSizeBudget(long limit) { this.limit=limit; }
            void Add(long bytes)
            {
                if (bytes>limit-used) throw new InvalidDataException("Transfer diagnostic payload exceeds the size limit before JSON allocation.");
                used+=bytes;
            }
            FieldInfo[] Fields(Type type)
            {
                if (fields.TryGetValue(type,out var result)) return result;
                var members=new List<FieldInfo>();
                for (var current=type;current!=null;current=current.BaseType)
                    members.AddRange(current.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly)
                        .Where(f=>!f.IsDefined(typeof(NonSerializedAttribute),true)));
                result=members.ToArray(); fields.Add(type,result); return result;
            }
            IEnumerable<FieldInfo> PrivateFieldMetadata(Type type)
            {
                for (var current=type;current!=null;current=current.BaseType)
                    if (serializedPrivateFields.TryGetValue(current,out var members))
                        foreach (var field in members) yield return field;
            }
            long FixedSize(Type type)
            {
                if (typeof(ISerializationCallbackReceiver).IsAssignableFrom(type))
                    throw new InvalidDataException("Transfer diagnostic payload cannot run serialization callbacks after its size preflight.");
                if (type==typeof(bool)) return 5;
                if (type==typeof(char)) return 8;
                if (type==typeof(float)) return 64;
                if (type==typeof(double)) return 384;
                if (type==typeof(decimal)) return 128;
                if (type.IsPrimitive || type.IsEnum) return 24;
                if (fixedSizes.TryGetValue(type,out long size)) return size;
                if (!type.IsValueType) return 0;
                var underlying=Nullable.GetUnderlyingType(type);
                if (underlying!=null) {long inner=FixedSize(underlying);return inner>0 ? Math.Max(4,inner) : 0;}
                size=2;
                foreach (var field in Fields(type).Concat(PrivateFieldMetadata(type))) {
                    long member=FixedSize(field.FieldType);
                    if (member==0) {size=0;break;}
                    size+=6L*field.Name.Length+6+member;
                }
                fixedSizes.Add(type,size); return size;
            }
            internal void Check(object value,int depth=0)
            {
                if (depth>64) throw new InvalidDataException("Transfer diagnostic payload exceeds the supported JSON depth.");
                if (value==null) {Add(4);return;}
                if (value is ISerializationCallbackReceiver) throw new InvalidDataException("Transfer diagnostic payload cannot run serialization callbacks after its size preflight.");
                if (value is string text) {Add(2+6L*text.Length);return;}
                if (value is UnityEngine.Object) {Add(64);return;}
                var type=value.GetType(); long size=FixedSize(type);
                if (size>0) {Add(size);return;}
                if (!visiting.Add(value)) throw new InvalidDataException("Transfer diagnostic payload contains a cyclic reference.");
                try {
                    if (value is System.Collections.IList list) {
                        var element=type.IsArray ? type.GetElementType() : type.IsGenericType ? type.GetGenericArguments()[0] : null;
                        long item=element==null ? 0 : FixedSize(element);
                        if (item>0) Add(2+(long)list.Count*(item+1));
                        else {Add(2+list.Count);foreach (var child in list) Check(child,depth+1);}
                    }
                    else {
                        Add(2);
                        // Metadata can bound private scalar fields without reading
                        // their values. Variable-sized private data has no safe bound.
                        foreach (var field in PrivateFieldMetadata(type)) {
                            long member=FixedSize(field.FieldType);
                            if (member==0) throw new InvalidDataException("Transfer diagnostic payload contains variable-sized private serialized data.");
                            Add(6L*field.Name.Length+6+member);
                        }
                        foreach (var field in Fields(type)) {Add(6L*field.Name.Length+6);Check(field.GetValue(value),depth+1);}
                    }
                }
                finally {visiting.Remove(value);}
            }
        }

        internal static T ReadDetails<T>(string root, string hash)
            => JsonUtility.FromJson<T>(System.Text.Encoding.UTF8.GetString(TransferCaseReplay.Verify(root, hash, "details", ".json")));

        internal static void RestorePairDetails(string root, Pair pair)
        {
            var details = ReadDetails<PairDetails>(root, pair.details);
            if (details == null) throw new InvalidDataException("Invalid transfer pair payload.");
            pair.overlapHints = details.overlapHints; pair.matchHints = details.matchHints;
            pair.projectionSources = details.projectionSources;
            pair.result = details.result; pair.trace = details.trace;
            pair.quality = details.quality; pair.validation = details.validation;
        }

        static void ReadSettings(List<Setting> output, object source, string owner)
        {
            if (source == null) return;
            foreach (var field in source.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                var type = field.FieldType;
                if (!type.IsPrimitive && !type.IsEnum && type != typeof(string)) continue;
                output.Add(new Setting { owner = owner, name = field.Name,
                    value = Convert.ToString(field.GetValue(source), CultureInfo.InvariantCulture) });
            }
            output.Sort((a, b) => string.CompareOrdinal(a.owner + a.name, b.owner + b.name));
        }
    }
}
