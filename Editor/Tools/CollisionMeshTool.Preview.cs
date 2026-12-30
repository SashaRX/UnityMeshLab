// CollisionMeshTool.Preview.cs — Per Part's live preview: a moment after the plan stops changing, the
// model's parts are made again in the background and drawn on the model, each in its method's colour, with
// what each row came to after its name. The editor's update drives it, as it drives the Simplified estimate:
// the meshes read a few milliseconds a step (once: a change of the plan is none of theirs, MeshesRead), the parts built on a worker (a part whose geometry and settings
// stand as they were is taken as built before: CollisionPartCache), a run for an older plan cancelled.
// Nothing is kept for the save before Generate, which reads the meshes again and finds the parts the preview
// built in the same cache: a part is taken as built only while its geometry, read now, is what it was built of.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class CollisionMeshTool
    {
        /// <summary>How long the plan stays unchanged before the parts are made again, in seconds.</summary>
        internal const double PreviewSettleSeconds = .3;
        // Seconds between two looks at the plan, and the most a step spends reading meshes.
        const double PreviewLookSeconds = .1;
        const double PreviewReadSeconds = .004;

        bool livePreview = true;
        /// <summary>The quiet spell before a run, in seconds: a test sets none.</summary>
        internal double PreviewQuiet { get; set; } = PreviewSettleSeconds;

        /// <summary>The model's parts as a run of the preview made them.</summary>
        sealed class PartsPreview
        {
            // What it was made of: the model's meshes and the plan, as one key.
            internal string key;
            internal CollisionPlan.Model plan;
            internal CollisionPlan.Target target;
            internal float modelSize;
            internal bool wrap;
            // The parts as built: the worker's, then read once when the run is taken, and let go.
            internal List<Source> parts;
            internal CollisionBudget.Result budget;
            // Worker: each piece's part and edges. Main thread, once the run is over: the pieces as the views draw them.
            internal readonly List<(Source part, Vector3[] lines)> edges = new List<(Source part, Vector3[] lines)>();
            internal readonly List<Shown> shown = new List<Shown>();
            internal readonly Dictionary<string, CollisionReport.Node> byRow = new Dictionary<string, CollisionReport.Node>(StringComparer.Ordinal);
            internal int colliders, triangles, failed;
        }

        /// <summary>
        /// The meshes the preview read, for its next run: a slider moved changes the plan and none of them. Each is
        /// known by what the preview's key knows it by, its stamp, and goes when a run asks for it no more. Generate
        /// reads the meshes themselves. The arrays are never written to: a run given up may still work on them.
        /// Main thread.
        /// </summary>
        sealed class MeshesRead
        {
            readonly Dictionary<Mesh, (ulong stamp, Vector3[] positions, int[] indices)> meshes = new Dictionary<Mesh, (ulong stamp, Vector3[] positions, int[] indices)>();
            readonly HashSet<Mesh> asked = new HashSet<Mesh>();

            /// <summary>How many times a mesh was read: what a test counts.</summary>
            internal int Reads { get; private set; }

            internal void BeginRun() => asked.Clear();

            /// <summary>As <see cref="CollisionMeshBuilder.ReadSource"/>, of a mesh as it was read before while its stamp stands.</summary>
            internal string Read(Mesh mesh, out Vector3[] positions, out int[] indices)
            {
                ulong stamp = LodSourceCache.StampHash(mesh, HashSeed);
                if (!meshes.TryGetValue(mesh, out var read) || read.stamp != stamp)
                {
                    Reads++;
                    string error = CollisionMeshBuilder.ReadSource(mesh, out positions, out indices);
                    if (error != null) return error;
                    meshes[mesh] = read = (stamp, positions, indices);
                }
                asked.Add(mesh);
                positions = read.positions;
                indices = read.indices;
                return null;
            }

            /// <summary>A run has read what it is made of: the meshes it did not ask for go.</summary>
            internal void EndRun()
            {
                var gone = new List<Mesh>();
                foreach (var mesh in meshes.Keys)
                    if (!asked.Contains(mesh)) gone.Add(mesh);
                foreach (var mesh in gone) meshes.Remove(mesh);
            }

            internal void Clear()
            {
                meshes.Clear();
                asked.Clear();
            }
        }

        readonly MeshesRead meshesRead = new MeshesRead();
        internal int PreviewMeshesRead => meshesRead.Reads;

        // A refresh can mean new contents with the very same cheap stamp. Dropping only the arrays
        // would leave the completed preview current, or let the worker publish its old snapshot.
        void InvalidatePreview()
        {
            StopPreview();
            DropPreview();
            meshesRead.Clear();
            ForgetElements();
            previewStoppedKey = null;
            previewNow = null;
            // A fresh preview must not be hidden by a generated result with the same cheap stamp.
            madeKey = null;
            previewFailure = null;
            previewNextLook = 0;
        }

        // The preview shown, and the run under way: its meshes being read, then its parts built on a worker.
        PartsPreview preview;
        PartsPreview previewReading;
        IEnumerator<float> previewRead;
        Task<PartsPreview> previewTask;
        CancellationTokenSource previewCancel;
        UiJobWorker previewWorker;
        string previewPendingKey, previewRunningKey, previewStoppedKey, previewFailure;
        double previewSettleAt, previewNextLook;
        // Raised when a hierarchy changes, the model's or any other: the model's nodes are read again (ModelNodes).
        int previewHierarchy;
        // The model's nodes as a number, as of previewNodesAt: the key holds what the nodes are, not how often a
        // hierarchy changed, so an object made elsewhere in the scene is no change of the model.
        ulong previewNodes;
        int previewNodesAt = -1, previewNodesOf;

        /// <summary>A run of the preview is reading or building.</summary>
        internal bool PreviewBusy => previewRead != null || previewTask != null;

        /// <summary>The preview was made for the plan and the meshes as they are now.</summary>
        internal bool PreviewCurrent => preview != null && ModelObject != null && preview.key == PreviewKey();

        // The key as of the last look (PreviewStep, ten times a second): what drawing compares the result with, so
        // that a pass of drawing makes no key. Null before the first look at a model.
        string previewNow;

        // The result was made of the plan, the meshes and the nodes as they stand: it is what is shown, whatever
        // preview is still held (one of a plan before, the one for this plan cancelled).
        bool ResultCurrent => madeKey != null && madeKey == previewNow;

        // The views and the rows show the preview, not the result: there is one, and the result is of something else
        // than what stands now: another plan, another mesh, a node moved (the same key the preview is made again by).
        bool PreviewShown => livePreview && preview != null && mode == CollisionMode.Parts && !ResultCurrent;

        // The pieces the views draw: the preview's while the result is of another plan or there is none, else the result's.
        List<Shown> PiecesShown => PreviewShown ? preview.shown : shownPieces;

        protected override bool OwnWork => PreviewBusy;
        protected override string OwnWorkWords => "Previewing collision";
        protected override float OwnWorkProgress
        {
            get
            {
                if (previewWorker == null) return -1f;
                previewWorker.Read(out float fraction, out _);
                return fraction;
            }
        }

        // The strip's Cancel: the run stops, and no other starts before the plan changes again.
        protected override void CancelOwnWork()
        {
            previewStoppedKey = previewRunningKey ?? previewPendingKey;
            StopPreview();
            Repaint();
        }

        /// <summary>
        /// What a preview is made of, as a key: the model, its meshes on every level (each with what tells its contents
        /// from before without reading them: its counts, its bounds, how often the editor marked it changed)
        /// and where it stands against the model, the hierarchy as read, whether a shell can be made, and the plan. Two equal keys make the same
        /// parts, as far as a mesh edited in place shows in its stamp; Generate reads the meshes themselves.
        /// </summary>
        string PreviewKey() => PartsModelKey() + "|" + JsonUtility.ToJson(plan);

        // All of the preview's key but the plan: the model as the parts are made of it.
        // Where each mesh stands against the model too: meshes joined into a part are put together by their placement,
        // and a node moved is no change of the hierarchy.
        string PartsModelKey() => SourcesKey() + FormattableString.Invariant($"/{ModelNodes()}{(WrapAvailable ? "|w|" : "|-|")}{MeshStamps(true)}");

        // The contents of every level's meshes, as far as their stamps show them, as a number, and where each stands
        // against the model when asked. Not the source level's alone: a part made as a LOD is another level's mesh.
        // A number and no text: the open tab makes it ten times a second for as long as nothing changes.
        ulong MeshStamps(bool placed)
        {
            ulong hash = HashSeed;
            if (ctx.MeshEntries == null) return hash;
            var toModel = ModelObject.transform.worldToLocalMatrix;
            foreach (var entry in ctx.MeshEntries)
            {
                hash = LodSourceCache.StampHash(entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh, hash);
                if (placed) hash = PlacementHash(entry.renderer != null ? toModel * entry.renderer.transform.localToWorldMatrix : Matrix4x4.zero, hash);
            }
            return hash;
        }

        // The model's nodes as a number: each one's name, the node it stands under, whether it is on and the mesh it
        // holds. The rows are the nodes by their paths and a collision mesh made by hand is a node by its name, so a
        // node renamed, moved, added or removed is another model to the plan. Not the ones Mesh Lab saved: they are
        // what the plan made, and a save that puts them under the model leaves the plan's result as it is. Walked only
        // after a hierarchy changed.
        ulong ModelNodes()
        {
            int model = ModelObject.SessionId();
            if (previewNodesAt == previewHierarchy && previewNodesOf == model) return previewNodes;
            ulong hash = HashSeed;
            unchecked
            {
                foreach (var node in ModelObject.GetComponentsInChildren<Transform>(true))
                {
                    if (CollisionHierarchyAnalyzer.InstanceMesh(node.name) != null) continue;
                    foreach (char letter in node.name) hash = (hash ^ letter) * 1099511628211UL;
                    hash = (hash ^ (uint)(node.parent != null ? node.parent.SessionId() : 0)) * 1099511628211UL;
                    var filter = node.GetComponent<MeshFilter>();
                    var mesh = filter != null ? filter.sharedMesh : null;
                    hash = (hash ^ (uint)(mesh != null ? mesh.SessionId() : 0)) * 1099511628211UL;
                    hash = (hash ^ (node.gameObject.activeSelf ? 1UL : 2UL)) * 1099511628211UL;
                }
            }
            previewNodes = hash;
            previewNodesAt = previewHierarchy;
            previewNodesOf = model;
            return hash;
        }

        // What the numbers the keys are made of start from (FNV-1a).
        const ulong HashSeed = 14695981039346656037UL;

        // A placement folded into a number: every coefficient's bits, so a node moved by the least step is another.
        static ulong PlacementHash(Matrix4x4 placement, ulong hash)
        {
            unchecked
            {
                for (int i = 0; i < 16; i++) hash = (hash ^ (uint)placement[i].GetHashCode()) * 1099511628211UL;
            }
            return hash;
        }

        /// <summary>
        /// A step of the preview, from the editor's update: takes a finished run, reads a run's meshes for a few
        /// milliseconds, and looks ten times a second whether the plan is another than the one shown or under
        /// way; one that has stood for the quiet spell is made.
        /// </summary>
        internal void PreviewStep()
        {
            if (CollectPreview())
            {
                Repaint();
                SceneView.RepaintAll();
            }
            if (!IsActive || !livePreview || mode != CollisionMode.Parts || ModelObject == null)
            {
                if (PreviewBusy) StopPreview();
                meshesRead.Clear();
                return;
            }
            if (previewRead != null)
            {
                ReadPreview();
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            if (now < previewNextLook) return;
            previewNextLook = now + Math.Min(PreviewLookSeconds, PreviewQuiet);
            // The rows are read first (the plan is the shown model's from then on), and a job has the editor's attention.
            if (partRowsStale || JobBlockedBy != null) return;
            string key = PreviewKey();
            if (key != previewNow)
            {
                previewNow = key;
                Repaint();
                SceneView.RepaintAll();
            }
            if (key == previewStoppedKey) return;
            previewStoppedKey = null;
            if (key == preview?.key || key == previewRunningKey)
            {
                // Back to the plan shown: what was waiting or running for another is not wanted any more.
                previewPendingKey = null;
                if (key != previewRunningKey && PreviewBusy) StopPreview();
                return;
            }
            if (PreviewBusy) StopPreview();
            if (previewPendingKey != key)
            {
                previewPendingKey = key;
                previewSettleAt = now + PreviewQuiet;
                Repaint();
                if (PreviewQuiet > 0) return;
            }
            if (now < previewSettleAt) return;
            previewPendingKey = null;
            StartPreview(key);
        }

        // Main thread: the parts the plan makes (the hierarchy, no mesh data), their meshes to be read in the steps after.
        void StartPreview(string key)
        {
            previewFailure = null;
            var sources = PartSources(out float modelSize);
            if (sources.Count == 0)
            {
                DropPreview();
                return;
            }
            previewReading = new PartsPreview
            {
                key = key, modelSize = modelSize, parts = sources, target = plan.target, wrap = WrapAvailable,
                // The worker reads the plan for the elements it finds: a copy, so a change made meanwhile is not half of it.
                plan = JsonUtility.FromJson<CollisionPlan.Model>(JsonUtility.ToJson(plan)),
            };
            meshesRead.BeginRun();
            previewRead = ReadParts(sources, meshesRead);
            previewRunningKey = key;
            Repaint();
        }

        // Main thread, a few milliseconds a step: the run's meshes into plain arrays; then its parts on a worker.
        void ReadPreview()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (previewRead.MoveNext())
                    if (clock.Elapsed.TotalSeconds >= PreviewReadSeconds) return;
            }
            catch (Exception error)
            {
                FailPreview(error);
                return;
            }
            previewRead.Dispose();
            previewRead = null;
            meshesRead.EndRun();
            var making = previewReading;
            previewReading = null;
            previewCancel = new CancellationTokenSource();
            var token = previewCancel.Token;
            var worker = previewWorker = new UiJobWorker(token);
            previewTask = Task.Run(() => MakePreview(making, worker), token);
        }

        // Worker: the parts built (each as built before where nothing of it changed), what each came to, and the
        // edges of every piece. Plain data only; nothing to the log.
        static PartsPreview MakePreview(PartsPreview making, UiJobWorker worker)
        {
            making.budget = BuildParts(making.parts, making.plan, making.target, making.modelSize, making.wrap, worker);
            var pieces = new List<Piece>();
            foreach (var part in making.parts)
            {
                worker.ThrowIfCancelled();
                ReportPart(part, pieces, true);
            }
            foreach (var piece in pieces)
            {
                worker.ThrowIfCancelled();
                making.edges.Add((piece.part, EdgesOf(piece.positions, piece.indices, worker.Token)));
            }
            return making;
        }

        // Main thread: a run that is over becomes the preview shown. True when what is shown changed.
        bool CollectPreview()
        {
            if (previewTask == null || !previewTask.IsCompleted) return false;
            var task = previewTask;
            previewTask = null;
            previewRunningKey = null;
            previewWorker = null;
            previewCancel?.Dispose();
            previewCancel = null;
            if (task.IsCanceled) return false;
            if (task.IsFaulted)
            {
                var error = task.Exception.GetBaseException();
                if (error is OperationCanceledException) return false;
                FailPreview(error);
                return true;
            }
            var made = task.Result;
            // The model or plan may have changed between the last look and this worker's completion.
            if (!IsActive || !livePreview || mode != CollisionMode.Parts || ModelObject == null || made.key != PreviewKey()) return false;
            foreach (var (part, lines) in made.edges)
                made.shown.Add(new Shown { source = PlaceOf(part), method = part.decision.method, row = part.host, lines = lines });
            made.edges.Clear();
            foreach (var part in made.parts)
            {
                made.byRow[part.host] = part.node;
                // The elements the run found on a mesh the plan looks into: the tree lists them from now on, as after Generate.
                if (!part.element)
                    foreach (string row in part.members.Where(member => member.found != null).Select(member => member.row).Distinct())
                    {
                        RememberElements(row, part.members.FindAll(member => member.row == row && member.found != null), made.modelSize);
                        partRowsStale = true;
                    }
                if (CollisionReport.Failed(part.node)) made.failed++;
                else if (!CollisionReport.Empty(part.node))
                {
                    made.colliders++;
                    made.triangles += part.node.resultTriangles;
                }
            }
            // What was built is in the cache by what it was built of; the preview keeps what it shows.
            made.parts = null;
            DropPreview();
            preview = made;
            return true;
        }

        void FailPreview(Exception error)
        {
            StopPreview();
            DropPreview();
            previewFailure = error.Message;
            // Not again for the same plan: the failure would only repeat.
            previewStoppedKey = PreviewKey();
            UvtLog.Warn("[Collision] The preview of the parts failed: " + error.Message + (error.InnerException != null ? " " + error.InnerException.Message : ""));
        }

        /// <summary>The run under way stops: its worker at its next look at the cancel. What is shown stays.</summary>
        void StopPreview()
        {
            previewRead?.Dispose();
            previewRead = null;
            previewReading = null;
            if (previewTask != null)
            {
                var source = previewCancel;
                source.Cancel();
                // The fault is looked at and the token released once the worker has stopped; nothing of the window in it.
                _ = previewTask.ContinueWith(task => { _ = task.Exception; source.Dispose(); }, TaskScheduler.Default);
            }
            else previewCancel?.Dispose();
            previewTask = null;
            previewCancel = null;
            previewWorker = null;
            previewRunningKey = null;
            previewPendingKey = null;
        }

        /// <summary>What the preview shows goes: another model, the preview turned off, the window closed.</summary>
        void DropPreview()
        {
            if (preview != null)
                foreach (var piece in preview.shown) DestroyCachedMesh(piece.wire);
            preview = null;
        }

        // The tab is left: the 3D view's copies go, as the result's do; what was made stays for the Scene view.
        void DropPreviewWires()
        {
            if (preview == null) return;
            foreach (var piece in preview.shown)
            {
                DestroyCachedMesh(piece.wire);
                piece.wire = null;
            }
        }

        /// <summary>The switch and what the preview holds, over Generate.</summary>
        void DrawPreviewLine()
        {
            bool live = UiFields.Check("Live Preview",
                "Makes the parts in the background a moment after each change and draws them on the model, each in its method's colour. " +
                "It is only shown, not kept: Generate keeps it for the save. Off: nothing is made before Generate, for a model that takes long.",
                livePreview);
            if (live != livePreview) Later(() => SetLivePreview(live));
            if (!livePreview) return;
            const string tooltip = "What the settings make as they stand. It is only shown: press Generate to keep it for the save.";
            if (previewFailure != null) UiStatus.Line(UiState.Warning, "The preview failed: " + previewFailure, tooltip);
            else if (PreviewBusy || previewPendingKey != null)
                UiStatus.Line(UiState.Running, preview != null ? PreviewWords(preview) + ", making it again…" : "Making the preview…", tooltip);
            else if (preview != null)
            {
                bool over = preview.budget != null && preview.budget.Over;
                UiStatus.Line(preview.failed > 0 || over ? UiState.Warning : UiState.Ok,
                    PreviewWords(preview) + (ResultCurrent ? ", as Generate made it." : ". Press Generate to keep it."), tooltip);
                if (CollisionReport.Says(preview.budget)) UiStatus.Note(CollisionReport.Line(preview.budget));
            }
            else UiStatus.Line(UiState.NotRun, "No preview yet", tooltip);
            if (PreviewShown) DrawMethodKey();
        }

        void SetLivePreview(bool live)
        {
            livePreview = live;
            WritePreferences();
            InvalidatePreview();
            Repaint();
            SceneView.RepaintAll();
        }

        static string PreviewWords(PartsPreview made)
        {
            // Of a part each, and one can be several shapes. Collision, not colliders: those come after the save.
            string words = FormattableString.Invariant($"Preview: collision for {made.colliders} {(made.colliders == 1 ? "part" : "parts")}, {made.triangles:N0} triangles");
            return made.failed > 0 ? words + FormattableString.Invariant($", {made.failed} not built") : words;
        }

        /// <summary>What the preview made of a row, or null: what a test reads.</summary>
        internal CollisionReport.Node PreviewOn(string row) =>
            preview != null && preview.byRow.TryGetValue(row ?? "", out var node) ? node : null;
    }
}
