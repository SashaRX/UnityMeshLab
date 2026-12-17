// PivotTool.Elements.cs — reStruct's Elements: the picked mesh's elements coloured in the 3D view, matched
// across its LODs (PivotElements, the paint library's keys), picked by clicks (one key = that element on
// every LOD). Reading the meshes is one short main-thread step; the elements, their matching and the ray
// trees are worked out on a worker.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool
    {
        bool showElements;
        PivotElements elements;
        bool elementsWorking;
        int elementsLod;
        string elementsProblem;
        // The target and node the problem was found for: another pick tries again.
        PivotTarget problemTarget;
        int problemNode = -1;
        readonly HashSet<int> pickedElements = new HashSet<int>();
        Mesh[] elementOverlays;
        // The models of the LODs whose elements are shown: the 3D view shows only the chosen LOD of them.
        readonly HashSet<Transform> elementModels = new HashSet<Transform>();

        const string ElementsTooltip =
            "Colours each element of the picked mesh (a piece whose polygons share no point with the rest) in the 3D view, each its own " +
            "colour, and matches the elements of its other LODs to it (by centre, as the vertex paint does): an element keeps its colour " +
            "on every LOD. Click an element in the 3D view to pick it, again to drop it; the pick is the same element on every LOD.";

        bool ElementsShown => showElements && elements != null && elements.Ready && elementOverlays != null
            && ReferenceEquals(elements.target, target) && elements.node == edited;

        void DrawElements()
        {
            if (target == null || edited < 0 || edited >= target.nodes.Count || !Node.hasMesh) return;
            if (elements != null && (!ReferenceEquals(elements.target, target) || elements.node != edited)) DropElements();
            if (elementsProblem != null && (!ReferenceEquals(problemTarget, target) || problemNode != edited)) elementsProblem = null;
            if (showElements && elements == null && !elementsWorking && elementsProblem == null && JobBlockedBy == null) Later(StartElements);

            UiSection.Draw("Elements", () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Chip(ref showElements, "Show Elements", ElementsTooltip))
                    {
                        elementsProblem = null;
                        Repaint();
                    }
                    if (ElementsShown && elements.lods.Count > 1)
                    {
                        var names = elements.lods.Select(l => new GUIContent(l.lodIndex >= 0 ? "LOD" + l.lodIndex : l.name,
                            $"Show the elements of '{l.name}' in the 3D view")).ToArray();
                        int chosen = UiActions.Segments(elementsLod, names);
                        if (chosen != elementsLod) { elementsLod = chosen; Repaint(); }
                    }
                    GUILayout.FlexibleSpace();
                }
                if (!showElements)
                {
                    UiStatus.Note("Colour the mesh's elements to pick the ones to take out.");
                    return;
                }
                if (elementsProblem != null) { UiStatus.Line(UiState.Error, elementsProblem); return; }
                if (!ElementsShown)
                {
                    UiStatus.Line(UiState.Running, elementsWorking ? "Finding the elements and matching them across the LODs…"
                        : JobBlockedBy ?? "Starting…");
                    return;
                }
                UiStatus.Line(UiState.Ok, string.Join(" · ", elements.lods.Select(l => $"{l.name}: {l.elements} element(s)")),
                    "Each LOD's elements; an element of a lower LOD takes the colour of the nearest one (by centre) of the first.");
                using (new EditorGUILayout.HorizontalScope())
                {
                    string picked = pickedElements.Count == 0 ? "Nothing picked: click an element in the 3D view"
                        : "Picked: " + string.Join(", ", elements.lods.Select((l, i) => $"{(l.lodIndex >= 0 ? "LOD" + l.lodIndex : l.name)} {elements.Count(i, pickedElements)}"));
                    UiStatus.Line(pickedElements.Count == 0 ? UiState.NotRun : UiState.Ok, picked,
                        "Elements picked on each LOD. A click picks or drops the element under the cursor on every LOD at once.");
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("Clear", "Drop every picked element", UiTheme.DefaultsWidth, blockedBy: pickedElements.Count == 0 ? "Nothing is picked" : null))
                    {
                        pickedElements.Clear();
                        Recolour();
                    }
                }
                if (UiActions.Button("Take Out Picked", DetachTooltip, UiRole.Overwrite, DetachBlockedBy()))
                    Later(StartDetach);
            }, ElementsTooltip);
            UiSection.Gap();
        }

        const string DetachTooltip =
            "Takes the picked elements out of the mesh on every LOD where they are, in the FBX. The parts of a LOD chain go together into one " +
            "new node beside the LOD nodes, {name}_Part{N}, as {name}_Part{N}_LOD0, _LOD1 … inside it, so the import makes the part one object " +
            "with a LODGroup of its own; a mesh with no LOD suffix gets its part {name}_Part{N} beside it. The parts stand where they were, " +
            "with the node's materials and their polygons, UVs, normals and colours as the file has them; the node keeps the rest in its mesh " +
            "(its name and ID kept). Scenes and prefabs using the model are rebound. The file cannot be undone.";

        string DetachBlockedBy()
        {
            if (!ElementsShown || pickedElements.Count == 0) return "Pick elements in the 3D view first";
            if (draft != null && draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (CopyBlockedBy(elements.lods.Select(l => l.node)) is string copyBlock) return copyBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            if (elements.lods.Exists(l => l.node == 0)) return "The model's root shows this mesh: put the mesh on a child node first";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartDetach()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (DetachBlockedBy() != null) return;
            string modelPath = target.fbxPath;
            var picks = new List<FbxNodeRename.ElementPick>();
            for (int i = 0; i < elements.lods.Count; i++)
            {
                var places = elements.PickedPlaces(i, pickedElements);
                if (places.Length == 0) continue;
                var lod = elements.lods[i];
                picks.Add(new FbxNodeRename.ElementPick
                {
                    path = CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, target.nodes[lod.node].model),
                    meshName = lod.meshName,
                    positions = places,
                    others = elements.PickedPlaces(i, pickedElements, others: true),
                });
            }
            string what = string.Join(", ", picks.Select(p => $"'{CollisionHierarchyAnalyzer.NodeName(p.path)}'"));
            FbxNodeRename.Outcome outcome = null;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"Taking the picked elements out of {what} in {System.IO.Path.GetFileName(modelPath)}",
                    () => FbxNodeRename.DetachElements(modelPath, picks), took => outcome = took)
                .Then((_, error) => Detached(error, outcome, what)));
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // Take Out Picked over: its result in the tab's line, the elements read again from the changed model.
        void Detached(System.Exception error, FbxNodeRename.Outcome outcome, string what)
        {
            if (error is System.OperationCanceledException) { resultState = UiState.NotRun; resultLine = "Stopped: the file was not changed"; }
            else if (error != null)
            {
                resultState = UiState.Error;
                resultLine = "The elements were not taken out: " + error.Message;
                UvtLog.Error("[Pivot] " + error);
            }
            else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
            else if (!outcome.Done) { resultState = UiState.Error; resultLine = "The elements were not taken out: " + outcome.refusal; }
            else
            {
                resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                resultLine = $"The picked elements of {what} are taken out; {outcome.rebound.Count} scene/prefab file(s) rebound"
                    + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                Context?.RefreshShown();
            }
            DropElements();
            draft = null;
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }
#endif

        void StartElements()
        {
            if (!showElements || elements != null || elementsWorking || target == null || JobBlockedBy != null) return;
            var source = target;
            int node = edited;
            PivotElements found = null;
            elementsWorking = true;
            Run(new UiJob("reStruct")
                .InSlices($"Reading the meshes of '{Node.name}' and its LODs", () => PivotElements.Reading(source, node, read => found = read))
                .OnWorker("Finding the elements and matching them across the LODs", worker => found?.Work(worker.Token))
                .Then((outcome, error) =>
                {
                    elementsWorking = false;
                    if (!ReferenceEquals(target, source) || edited != node) return;
                    problemTarget = source;
                    problemNode = node;
                    if (error != null)
                    {
                        elementsProblem = "The elements were not found: " + error.Message;
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == UiJobOutcome.Done && found != null && found.Ready)
                    {
                        elements = found;
                        elementsLod = Mathf.Clamp(found.lods.FindIndex(l => l.node == node), 0, found.lods.Count - 1);
                        elementModels.Clear();
                        foreach (var lod in found.lods) elementModels.Add(target.nodes[lod.node].model);
                        elementOverlays = new Mesh[found.lods.Count];
                        for (int i = 0; i < elementOverlays.Length; i++) elementOverlays[i] = found.Overlay(i);
                        Recolour();
                    }
                    else if (outcome == UiJobOutcome.Done) elementsProblem = "The picked node shows no mesh the instance draws";
                    else showElements = false;
                    Repaint();
                }));
        }

        void Recolour()
        {
            if (elements == null || elementOverlays == null) return;
            for (int i = 0; i < elementOverlays.Length; i++)
                if (elementOverlays[i] != null) elementOverlays[i].colors = elements.Colours(i, pickedElements);
            Repaint();
        }

        void DropElements()
        {
            if (elementOverlays != null)
                foreach (var overlay in elementOverlays)
                    if (overlay != null) Object.DestroyImmediate(overlay);
            elementOverlays = null;
            elements = null;
            elementsProblem = null;
            elementModels.Clear();
            pickedElements.Clear();
        }

        // The 3D view shows one LOD of the elements' meshes: the chosen one.
        bool HiddenForElements(Transform source) =>
            ElementsShown && source != null && elementModels.Contains(source) && source != target.nodes[elements.lods[elementsLod].node].model;

        // The shown LOD's object hidden by its eye: its elements are neither drawn nor picked, as its mesh is not drawn.
        bool ElementsLodHidden()
        {
            var at = target.nodes[elements.lods[elementsLod].node].shownAt;
            return at != null && SceneVisibilityManager.instance.IsHidden(at.gameObject);
        }

        // A mesh the 3D view leaves out (hidden by its eye) hides nothing behind it.
        bool ShownHidden(Transform source) =>
            source != null && shownObjects.TryGetValue(source, out var go) && go != null && SceneVisibilityManager.instance.IsHidden(go);

        void DrawElementsIn3D(MeshViewport3D view)
        {
            if (!ElementsShown || ElementsLodHidden()) return;
            view.DrawHighlightMesh(elementOverlays[elementsLod], Matrix4x4.identity, PivotPalette.ElementTint, true);
        }

        // A click on an element picks it, or drops it if it was picked; a click off the mesh is the view's.
        bool ElementClick(MeshViewport3D view, Event input)
        {
            if (!ElementsShown || input.type != EventType.MouseDown || input.button != 0 || ElementsLodHidden()) return false;
            if (!view.TryScreenRay(input.mousePosition, out var origin, out var direction)) return false;
            int key = elements.KeyAt(elementsLod, origin, direction, out float distance);
            if (key < 0) return false;
            // Without X-Ray the element is drawn under the meshes in front of it: a click there is on them.
            if (!view.XRay && elements.Occluded(origin, direction, distance, ShownHidden)) return false;
            if (!pickedElements.Remove(key)) pickedElements.Add(key);
            Recolour();
            input.Use();
            return true;
        }
    }
}
