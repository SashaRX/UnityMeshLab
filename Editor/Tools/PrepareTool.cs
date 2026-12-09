// PrepareTool.cs — the Prepare tab: the prepare chain (PrepareRunner) over the models, prefabs
// and scene objects selected in the Project window or a scene. The settings column holds the
// selection with the recipe each target takes, a box per step of the chain (what it does, and
// whether it runs this time: a run's choice, the recipes stay as they are, Edit Recipes opens
// them in Project Settings), and Preview and Apply. Preview plans the chain and changes nothing.
// Apply makes the changes, an Error in a plan blocking it. Both are the tab's job, a target a
// step. The result pane shows a block per target and a row per step, its report's lines under it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("prepare", MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    internal sealed class PrepareTool : MeshLabTab, IUvToolFullWindow
    {
        const string OffThisRun = "off for this run";
        const string ColumnsKey = "Prepare.Columns";
        const string About = "Checks the selected models, prefabs and scene objects against their recipe and makes them ready: "
            + "the fixes in the FBX, the importer, materials, collision where the recipe asks for it, colliders, the prefab.";
        const string NothingSelected = "Select FBX models, prefabs or scene objects in the Project window or a scene.";
        // A step's name beside its fold arrow in a result, a line's level in words, a line under its step, and how
        // many of a long selection the column lists.
        const float StepWidth = UiTheme.CheckNameWidth, LevelWidth = UiTheme.NumberWidth, LineIndent = 2f * UiTheme.StateIconWidth;
        const int MaxListed = 12;

        readonly HashSet<string> offThisRun = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, bool> openRows = new Dictionary<string, bool>(StringComparer.Ordinal);
        List<(PrepareTarget target, PrepareChain chain)> selection = new List<(PrepareTarget, PrepareChain)>();
        List<PrepareResult> results = new List<PrepareResult>();
        IReadOnlyList<IPrepareStep> chainSteps;
        string resultTitle;
        Vector2 settingsScroll, resultScroll;

        public override string ToolName => "Prepare";
        public override string ToolId => "prepare";
        public override int ToolOrder => 46;

        protected override void OnActivated()
        {
            Listen(OnSelectionChanged, true);
            ReadSelection();
        }

        // A run in flight goes on behind the next tab: it took its targets when it started.
        protected override void OnDeactivating() => Listen(OnSelectionChanged, false);

        // The steps edit through the runner; the scene view only shows a finding asked for (Show in Scene).
        public override void OnSceneGUI(SceneView sv)
        {
            if (Event.current.type == EventType.Repaint) DrawFinding();
        }

        // The tab follows the selection and the recipes; their events are static.
        static void Listen(Action handler, bool on)
        {
            if (on)
            {
                Selection.selectionChanged += handler;
                MeshLabProjectSettings.Changed += handler;
            }
            else
            {
                Selection.selectionChanged -= handler;
                MeshLabProjectSettings.Changed -= handler;
            }
        }

        void OnSelectionChanged()
        {
            ReadSelection();
            Repaint();
        }

        // The selected targets and their chains; the chain's steps (names, purposes) from the first, else a recipe's.
        void ReadSelection()
        {
            selection = PrepareTarget.FromSelection().Select(t => (t, PrepareRunner.Chain(t))).ToList();
            chainSteps = selection.Count > 0 ? selection[0].chain.Steps : new PrepareRecipe { colliderSurfaces = false }.Steps();
        }

        public void OnDrawWindowContent() => UiColumns.Draw(ColumnsKey, ref settingsScroll, DrawChainColumn, DrawResultPane);

        // ── The settings column: what is selected, the steps of this run, Preview and Apply ──

        void DrawChainColumn()
        {
            UiStatus.Note(About);
            using (new EditorGUI.DisabledScope(Busy))
            {
                DrawSelection();
                UiSection.Gap();
                for (int i = 0; i < chainSteps.Count; i++) DrawStep(i, chainSteps[i]);
            }
            UiSection.Gap();
            DrawActions();
            UiSection.Gap();
            if (UiActions.Button("Edit Recipes…", "Open the recipes in Project Settings ▸ Mesh Lab: the steps, their settings and the requirements Validate checks."))
                SettingsService.OpenProjectSettings("Project/Mesh Lab");
        }

        void DrawSelection()
        {
            if (selection.Count == 0)
            {
                UiEmptyState.Draw("Nothing selected", NothingSelected);
                return;
            }
            UiSection.Draw("Selected: " + SelectionName(), () =>
            {
                foreach (var (target, chain) in selection.Take(MaxListed)) DrawTarget(target, chain);
                if (selection.Count > MaxListed)
                    UiStatus.Note($"… and {selection.Count - MaxListed} more.");
                int without = selection.Count - WithRecipe;
                if (without > 0)
                    UiStatus.Line(UiState.Warning, $"{without} of {selection.Count} with no recipe: no step runs on {(without == 1 ? "it" : "them")}.",
                        "A recipe takes a target by its name or folder. Add one in Edit Recipes…");
            }, "What the chain runs on: the selection in the Project window or a scene, each with the recipe it takes.");
        }

        static void DrawTarget(PrepareTarget target, PrepareChain chain)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(KindName(target.Kind), EditorStyles.miniLabel, GUILayout.Width(UiTheme.RowLabelWidth));
                if (GUILayout.Button(new GUIContent(target.Name, target.Display), EditorStyles.label)) Ping(target);
                GUILayout.FlexibleSpace();
                UiStatus.Line(chain.Recipe != null ? UiState.Ok : UiState.Skipped, chain.Recipe != null ? chain.Recipe.name : "no recipe", chain.Match);
            }
        }

        string SelectionName()
        {
            var kinds = selection.GroupBy(s => s.target.Kind).Select(g => KindCount(g.Key, g.Count()));
            return string.Join(", ", kinds);
        }

        static string KindCount(PrepareTargetKind kind, int count)
        {
            switch (kind)
            {
                case PrepareTargetKind.ModelAsset: return $"{count} FBX";
                case PrepareTargetKind.PrefabAsset: return MeshValidation.Plural(count, "prefab", "prefabs");
                default: return MeshValidation.Plural(count, "scene object", "scene objects");
            }
        }

        static string KindName(PrepareTargetKind kind)
        {
            switch (kind)
            {
                case PrepareTargetKind.ModelAsset: return "FBX";
                case PrepareTargetKind.PrefabAsset: return "Prefab";
                default: return "Scene object";
            }
        }

        static void Ping(PrepareTarget target)
        {
            var obj = target.SceneObject != null ? target.SceneObject : AssetDatabase.LoadMainAssetAtPath(target.AssetPath);
            if (obj != null) EditorGUIUtility.PingObject(obj);
        }

        // A step of the chain: whether it runs this time, what it does, and what the selection's recipes say of it.
        void DrawStep(int index, IPrepareStep step)
        {
            UiSection.Draw(null, () =>
            {
                bool on = !offThisRun.Contains(step.Name);
                bool next = EditorGUILayout.ToggleLeft(new GUIContent($"{index + 1}  {step.Name}",
                    "Run this step this time; the recipes are unchanged."), on, EditorStyles.boldLabel);
                if (next != on)
                {
                    if (next) offThisRun.Remove(step.Name);
                    else offThisRun.Add(step.Name);
                }
                UiStatus.Note(step.Purpose);
                if (selection.Count > 0)
                    UiStatus.Line(next ? StepState(index) : UiState.Skipped, next ? InRecipes(index) : "Off for this run.");
            });
        }

        int OnInRecipes(int index) => selection.Count(s => index < s.chain.Steps.Count && !(s.chain.Steps[index] is SkippedStep));

        // The targets a recipe takes: a step's line counts these, the rest are named once under the selection.
        int WithRecipe => selection.Count(s => s.chain.Recipe != null);

        // On for every target a recipe takes, for some, or for none: a step no recipe runs is not this run's to turn on.
        UiState StepState(int index)
        {
            int on = OnInRecipes(index);
            if (on == 0) return UiState.Skipped;
            return on >= WithRecipe ? UiState.Ok : UiState.Warning;
        }

        // "On in the recipe of all 3", "On for 2 of 3; off in the recipe of the rest."
        string InRecipes(int index)
        {
            int on = OnInRecipes(index), with = WithRecipe;
            if (with == 0) return "Off: no recipe matches.";
            if (on == 0) return "Off in the recipe.";
            if (on >= with) return with == 1 ? "On in the recipe." : $"On in the recipe of all {with}.";
            return $"On for {on} of {with}; off in the recipe of the rest.";
        }

        // Preview looks, Apply is the tab's one main action. Both wait for a selection and for the job in flight.
        void DrawActions()
        {
            string blocked = selection.Count == 0 ? NothingSelected : JobBlockedBy;
            if (UiActions.Button("Preview", "Plan every step and change nothing.", UiRole.Check, blocked))
                Later(() => StartRun(false));
            if (UiActions.Primary("Apply", "Make the changes; an error in any step's plan blocks them.", blocked))
                Later(() => StartRun(true));
        }

        // ── The run: the tab's job, a target a step ──

        void StartRun(bool apply)
        {
            ReadSelection();
            if (selection.Count == 0) return;
            var targets = selection.ToList();
            var runs = new List<PrepareResult>();
            Run(new UiJob(apply ? "Prepare: Apply" : "Prepare: Preview")
                .InSlices(apply ? "Applying the chain" : "Planning the chain", () => RunTargets(targets, apply, runs))
                .Then((outcome, error) => ShowRun(runs, apply ? "Apply" : "Preview", outcome)));
        }

        // One target after another: a preview a step; an Apply in the runner's steps (PrepareRunner.ApplySteps). The
        // editor has a frame between two steps, and a cancel stops at the next one.
        IEnumerator<float> RunTargets(List<(PrepareTarget target, PrepareChain chain)> targets, bool apply, List<PrepareResult> runs)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var (target, chain) = targets[i];
                var run = chain.Without(offThisRun, OffThisRun);
                // The model's FBX read on a worker first: the file checks of the step below find it read.
                using (var read = ModelFileReads.Prefetch(target.ModelPath, run, (float)i / targets.Count))
                    while (read.MoveNext()) yield return read.Current;
                if (apply)
                {
                    // In steps: a step that reads or writes the model's file does it with the editor drawing meanwhile.
                    // Stopped on the way, the target's result is the run as far as it came.
                    using var steps = PrepareRunner.ApplySteps(target, run, result => { result.Log(); runs.Add(result); });
                    while (steps.MoveNext()) yield return (i + Mathf.Clamp01(steps.Current)) / targets.Count;
                }
                else
                {
                    var result = PrepareRunner.Preview(target, run);
                    result.Log();
                    runs.Add(result);
                }
                yield return (i + 1f) / targets.Count;
            }
        }

        // What the run did, also when it was cancelled or failed on the way: the targets it reached.
        void ShowRun(List<PrepareResult> runs, string what, UiJobOutcome outcome)
        {
            results = runs;
            openRows.Clear();
            HideFinding();   // the run may have changed the mesh it was drawn from
            resultTitle = $"{what} at {DateTime.Now:HH:mm:ss}" + (outcome == UiJobOutcome.Done ? "" : outcome == UiJobOutcome.Cancelled ? ", cancelled" : ", failed");
            ReadSelection();
            Repaint();
        }

        // ── The result pane: a block per target, a row per step, its lines under it ──

        void DrawResultPane()
        {
            if (results.Count == 0)
            {
                if (Busy) UiEmptyState.Draw("Running…", "The result appears when the run is over. The editor stays usable meanwhile.");
                else UiEmptyState.Draw("No result yet", "Preview the chain to see what it finds and would change, or Apply it.");
                return;
            }
            // Stacked under the settings the whole tab scrolls; beside them the result scrolls on its own, up and down only.
            if (!UiColumns.ResultStacked)
                resultScroll = EditorGUILayout.BeginScrollView(resultScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            UiStatus.Line(ResultState(), $"{resultTitle}: {ResultCounts()}");
            for (int r = 0; r < results.Count; r++) DrawResult(r, results[r]);
            if (!UiColumns.ResultStacked)
                EditorGUILayout.EndScrollView();
        }

        UiState ResultState() => results.Select(r => r.Refused != null ? UiState.Error : LevelState(r.Level)).Aggregate(UiState.Skipped, UiStatus.Worst);

        string ResultCounts()
        {
            int blocked = results.Count(r => r.Refused != null);
            int changed = results.Count(r => r.Changes);
            return $"{MeshValidation.Plural(results.Count, "target", "targets")}, {changed} with changes, {blocked} not applied";
        }

        // A report's level as the layer's state: nothing to do, done, look at it, blocks Apply.
        static UiState LevelState(PrepareLevel level)
        {
            switch (level)
            {
                case PrepareLevel.Changed: return UiState.Ok;
                case PrepareLevel.Warning: return UiState.Warning;
                case PrepareLevel.Error: return UiState.Error;
                default: return UiState.Skipped;
            }
        }

        void DrawResult(int index, PrepareResult result)
        {
            UiSection.Draw(null, () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Icon(result.Refused != null ? UiState.Error : LevelState(result.Level));
                    if (GUILayout.Button(new GUIContent(result.Target.Name, result.Target.Display), EditorStyles.boldLabel)) Ping(result.Target);
                    GUILayout.FlexibleSpace();
                    if (result.Refused != null) UiStatus.Line(UiState.Error, result.State());
                    else GUILayout.Label(result.State(), EditorStyles.miniLabel);
                }
                if (result.Recipe != null) UiStatus.Note(result.Recipe);
                for (int s = 0; s < result.Steps.Count; s++) DrawStepRow($"{index}/{s}", s, result.Steps[s], result.Target);
            });
        }

        void DrawStepRow(string key, int index, PrepareStepResult step, PrepareTarget target)
        {
            bool hasLines = step.Skipped == null && step.Report.Lines.Count > 0;
            if (!openRows.TryGetValue(key, out bool open)) open = step.Report.Level >= PrepareLevel.Warning;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Icon(step.Skipped != null ? UiState.Skipped : LevelState(step.Report.Level));
                string title = $"{index + 1}  {step.Step.Name}";
                var rect = GUILayoutUtility.GetRect(StepWidth, EditorGUIUtility.singleLineHeight, GUILayout.Width(StepWidth));
                if (hasLines) open = EditorGUI.Foldout(rect, open, title, true);
                else EditorGUI.LabelField(rect, title);
                UiStatus.Note(step.Summary);
            }
            openRows[key] = open;
            if (!hasLines || !open) return;
            foreach (var line in step.Report.Lines.OrderByDescending(l => l.level)) DrawLine(line, target);
        }

        void DrawLine(PrepareLine line, PrepareTarget target)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LineIndent);
                UiStatus.Text(LevelState(line.level), line.level.ToString(), LevelWidth);
                UiStatus.Note($"{line.subject} — {line.check}: {line.message}");
            }
            foreach (string detail in line.details) DrawUnderLine(() => UiStatus.Note(detail));
            DrawHint(line, target);
        }

        // Under a line's words, past its level.
        static void DrawUnderLine(Action body)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LineIndent + LevelWidth + UiTheme.RowGap * 2f);
                body();
            }
        }

        // A warning or an error says, under its message, why it matters and how it is fixed
        // (PrepareHelp); a mesh finding has a button that draws its faces, edges or vertices on
        // the model in the Scene view and frames them (FindingGeometry).
        void DrawHint(PrepareLine line, PrepareTarget target)
        {
            if (line.level < PrepareLevel.Warning) return;
            bool hasHint = PrepareHelp.TryGet(line.check, out var hint);
            bool draws = FindingGeometry.Draws(line.check);
            if (!hasHint && !draws) return;
            DrawUnderLine(() =>
            {
                UiStatus.Note(hasHint ? hint.Why : "");
                if (line.check == LightmapCheck && UiActions.Row("Fix: clamp UV",
                        "Clamp the model's lightmap UVs that lie outside [0,1] onto the unit square's edge, in its FBX, now, and preview again. "
                        + "However far out they lie: far out, their faces are squashed on the edge and a repack is the better fix. "
                        + "The file's change has no Undo.", UiTheme.RowLabelWidth, UiRole.Apply, JobBlockedBy))
                    Later(() => ClampLightmap(target));
                if (!draws) return;
                // A subject is a path within its target: two instances of one model have the same.
                string key = TargetKey(target) + "|" + line.subject + "|" + line.check;
                bool shown = shownKey == key;
                if (!UiActions.Row(shown ? "Hide" : "Show in Scene", "Draw the faces, edges or vertices this finding is about on the model, and frame them in the Scene view.",
                        UiTheme.RowLabelWidth))
                    return;
                if (shown) Later(HideFinding);
                else Later(() => ShowFinding(key, target, line));
            });
        }

        const string LightmapCheck = "Lightmap UV";

        // The Fix step's clamp for this one target, asked for by hand: whatever the recipe's limit
        // and whether or not the recipe has the step on. The preview follows, on the fixed model. The
        // tab's job: the FBX write in steps (the file loaded on a worker), then the results' targets previewed again, one a step.
        void ClampLightmap(PrepareTarget target)
        {
            var step = new FixStep(float.MaxValue, ModelFixes.LightmapUv);
            var context = new PrepareContext(target, target.SceneObject, target.Kind == PrepareTargetKind.SceneObject);
            string skipped = step.SkipReason(context);
            if (skipped != null)
            {
                UvtLog.Warn($"[{PrepareRunner.Tag}] {target.Display}: the lightmap UVs were not clamped: {skipped}");
                return;
            }
            var again = results.ToList();
            var previews = new List<PrepareResult>();
            IEnumerator<float> Clamp()
            {
                var report = new PrepareReport(target.Display);
                try
                {
                    using var steps = step.ApplySteps(context, report);
                    while (steps.MoveNext()) yield return steps.Current;
                }
                finally { report.Log(FixStep.StepName); }
            }
            Run(new UiJob("Prepare: Fix")
                .InSlices("Clamping lightmap UVs into [0,1]", Clamp)
                .InSlices("Previewing again", () => PreviewAgain(again, previews))
                .Then((outcome, error) =>
                {
                    // Cancelled or failed on the way: the rows not reached keep their last result.
                    previews.AddRange(again.Skip(previews.Count));
                    ShowRun(previews, "Preview", outcome);
                }));
        }

        // The results' own targets previewed again, whatever is selected now: the row a fix was
        // asked from shows the fixed model. A scene object deleted since keeps its last result.
        IEnumerator<float> PreviewAgain(List<PrepareResult> again, List<PrepareResult> previews)
        {
            for (int i = 0; i < again.Count; i++)
            {
                var target = again[i].Target;
                if (target.Kind == PrepareTargetKind.SceneObject && target.SceneObject == null) previews.Add(again[i]);
                else
                {
                    var chain = PrepareRunner.Chain(target).Without(offThisRun, OffThisRun);
                    using (var read = ModelFileReads.Prefetch(target.ModelPath, chain, (float)i / again.Count))
                        while (read.MoveNext()) yield return read.Current;
                    var preview = PrepareRunner.Preview(target, chain);
                    preview.Log();
                    previews.Add(preview);
                }
                yield return (i + 1f) / again.Count;
            }
        }

        static string TargetKey(PrepareTarget target)
            => target.SceneObject != null ? "scene:" + target.SceneObject.GetInstanceID() : "asset:" + target.AssetPath;

        // ── A finding drawn on the model ──

        string shownKey;
        Transform shownNode;
        SkinnedMeshRenderer shownSkin;   // its pose is read again at each repaint: bones and animation previews move it
        FindingShape shownShape;
        string shownLabel;
        const int MaxDrawn = 4000;

        void HideFinding()
        {
            shownKey = null; shownNode = null; shownShape = null; shownLabel = null; shownSkin = null;
            SceneView.RepaintAll();
            Repaint();
        }

        // Selects the node the finding is about and, when it is in a scene, draws the finding on it.
        void ShowFinding(string key, PrepareTarget target, PrepareLine line)
        {
            HideFinding();
            var node = SubjectNode(target, line.subject);
            if (node == null) return;
            Selection.activeObject = node;
            EditorGUIUtility.PingObject(node);
            if (!node.scene.IsValid())
            {
                UvtLog.Info($"[{PrepareRunner.Tag}] {line.subject}: the finding is drawn on a scene object; place the model in a scene and prepare that object to see it");
                return;
            }
            var mesh = SubjectMesh(node, line.subject, out var skinned);
            if (mesh == null) return;
            var requirements = PrepareRunner.Chain(target).Recipe?.requirements;
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            FindingShape shape;
            try { shape = FindingGeometry.Build(line.check, readable, requirements); }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
            if (shape == null || shape.IsEmpty)
            {
                UvtLog.Info($"[{PrepareRunner.Tag}] {line.subject}: nothing of '{line.check}' is left on the mesh to draw; run Preview again");
                return;
            }
            if (skinned != null) Pose(shape, skinned);
            shownKey = key; shownNode = node.transform; shownShape = shape; shownSkin = skinned;
            shownLabel = $"{line.check}: {line.message}";
            Frame(shownNode, shape);
            SceneView.RepaintAll();
            Repaint();
        }

        // The mesh a finding is about: the node's render mesh or a collider's (a collision mesh is
        // checked too), the one the subject names when the node carries several.
        static Mesh SubjectMesh(GameObject node, string subject, out SkinnedMeshRenderer skinned)
        {
            skinned = null;
            var meshes = new List<Mesh>();
            if (node.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) meshes.Add(filter.sharedMesh);
            if (node.TryGetComponent(out SkinnedMeshRenderer renderer) && renderer.sharedMesh != null) meshes.Add(renderer.sharedMesh);
            meshes.AddRange(node.GetComponents<MeshCollider>().Select(c => c.sharedMesh).Where(m => m != null));
            if (meshes.Count == 0) return null;
            // 'path' (mesh 'Name'): the second quoted name; without it the mesh is named as its node.
            var quoted = (subject ?? "").Split('\'');
            string name = quoted.Length > 3 ? quoted[3] : node.name;
            var mesh = meshes.FirstOrDefault(m => m.name == name) ?? meshes[0];
            if (renderer != null && renderer.sharedMesh == mesh) skinned = renderer;
            return mesh;
        }

        // A skinned mesh is drawn where it is rendered: its vertices in the current pose, not in
        // the bind pose its shared mesh holds. The bake keeps the vertex order.
        static void Pose(FindingShape shape, SkinnedMeshRenderer skinned)
        {
            var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                skinned.BakeMesh(baked, true);
                if (baked.vertexCount == shape.positions.Length) shape.positions = baked.vertices;
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }

        static void Frame(Transform node, FindingShape shape)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            bool any = false;
            var bounds = new Bounds();
            foreach (int i in shape.Vertices())
            {
                var p = node.TransformPoint(shape.positions[i]);
                if (any) bounds.Encapsulate(p);
                else { bounds = new Bounds(p, Vector3.zero); any = true; }
            }
            if (!any) return;
            // A single vertex or a sliver frames to nothing: keep some of the model around it.
            float room = Mathf.Max(bounds.size.magnitude, .25f);
            bounds.Expand(room);
            view.Frame(bounds, false);
        }

        void DrawFinding()
        {
            if (shownShape == null) return;
            if (shownNode == null) { HideFinding(); return; }
            var shape = shownShape;
            if (shownSkin != null) Pose(shape, shownSkin);
            var zTest = Handles.zTest;
            var color = Handles.color;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            Vector3 P(int i) => shownNode.TransformPoint(shape.positions[i]);
            Handles.color = PreparePalette.FindingFill;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAConvexPolygon(P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]));
            Handles.color = PreparePalette.FindingLine;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAPolyLine(2f, P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]), P(shape.triangles[t]));
            for (int e = 0; e + 1 < shape.edges.Count && e < MaxDrawn * 2; e += 2)
                Handles.DrawAAPolyLine(4f, P(shape.edges[e]), P(shape.edges[e + 1]));
            for (int k = 0; k < shape.points.Count && k < MaxDrawn; ++k)
            {
                var p = P(shape.points[k]);
                Handles.DotHandleCap(0, p, Quaternion.identity, HandleUtility.GetHandleSize(p) * .04f, EventType.Repaint);
            }
            Handles.Label(shownNode.position, shownLabel, EditorStyles.whiteBoldLabel);
            Handles.color = color;
            Handles.zTest = zTest;
        }

        static GameObject SubjectNode(PrepareTarget target, string subject)
        {
            // A prefab's own hierarchy, not its model's: a node may be the prefab's alone.
            string asset = target.Kind == PrepareTargetKind.PrefabAsset ? target.AssetPath : target.ModelPath ?? target.AssetPath;
            var root = target.SceneObject != null ? target.SceneObject : AssetDatabase.LoadAssetAtPath<GameObject>(asset ?? "");
            if (root == null) return null;
            string path = PrepareHelp.SubjectPath(subject);
            if (string.IsNullOrEmpty(path) || path == root.name) return root;
            var node = root.transform.Find(path);
            // A part (a LOD chain's subject) is named by its group key: its first node.
            if (node == null)
                node = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t != root.transform && MeshNaming.GroupKey(t.name) == path);
            return node != null ? node.gameObject : root;
        }
    }
}
