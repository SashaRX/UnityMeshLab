// PivotTool.Elements.cs — reStruct's Take pieces out: the picked mesh's pieces (elements in the code: a stretch of its
// surface that touches no other) coloured in the 3D view, matched across its LODs (PivotElements, the paint library's
// keys), picked by clicks (one key = that element on every LOD). Reading the meshes is one short main-thread step; the
// elements, their matching and the ray trees are worked out on a worker.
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
        // How many are picked on each LOD, in words: made where the picks change, the section only draws it.
        string pickedWords = "";
        Mesh[] elementOverlays;
        // The models of the LODs whose elements are shown: the 3D view shows only the chosen LOD of them.
        readonly HashSet<Transform> elementModels = new HashSet<Transform>();

        const string ElementsTooltip =
            "Gives each piece of the picked mesh (a stretch of its surface that touches no other) its own colour in the 3D view, the same colour " +
            "on every LOD. Click a piece in the 3D view to pick it, again to drop it; it is picked on every LOD at once.";

        bool ElementsShown => showElements && part == Part.Meshes && elements != null && elements.Ready && elementOverlays != null
            && ReferenceEquals(elements.target, target) && elements.node == edited;

        void DrawElements()
        {
            if (target == null || edited < 0 || edited >= target.nodes.Count) return;
            if (elements != null && (!ReferenceEquals(elements.target, target) || elements.node != edited)) DropElements();
            if (elementsProblem != null && (!ReferenceEquals(problemTarget, target) || problemNode != edited)) elementsProblem = null;
            bool hasMesh = Node.hasMesh;
            if (showElements && hasMesh && elements == null && !elementsWorking && elementsProblem == null && JobBlockedBy == null) Later(StartElements);

            UiSection.Draw("Take pieces out", () =>
            {
                if (!hasMesh)
                {
                    UiStatus.Note($"'{Short(Node.name)}' shows no mesh of its own: click a part that does.");
                    return;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Chip(ref showElements, "Show Pieces", ElementsTooltip))
                    {
                        elementsProblem = null;
                        Repaint();
                    }
                    if (ElementsShown && elements.lods.Count > 1)
                    {
                        var names = elements.lods.Select(l => new GUIContent(l.lodIndex >= 0 ? "LOD" + l.lodIndex : l.name,
                            $"Show the pieces of '{l.name}' in the 3D view")).ToArray();
                        int chosen = UiActions.Segments(elementsLod, names);
                        if (chosen != elementsLod) { elementsLod = chosen; Repaint(); }
                    }
                    GUILayout.FlexibleSpace();
                }
                if (!showElements)
                {
                    UiStatus.Note("Colours the pieces of the mesh in the 3D view (stretches of its surface that touch no other), to pick those that become a part of their own.");
                    return;
                }
                if (elementsProblem != null) { UiStatus.Line(UiState.Error, elementsProblem); return; }
                if (!ElementsShown)
                {
                    UiStatus.Line(UiState.Running, elementsWorking ? "Finding the pieces and matching them across the LODs…"
                        : JobBlockedBy ?? "Starting…");
                    return;
                }
                if (canvasInUv) DrawShow3D("The canvas shows the UV layout: the pieces to click are on the model.");
                UiStatus.Line(UiState.Ok, string.Join(" · ", elements.lods.Select(l => $"{l.name}: {MeshValidation.Plural(l.elements, "piece", "pieces")}")),
                    "How many pieces each LOD has. A piece of a lower LOD takes the colour of the nearest one of the first.");
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Line(pickedElements.Count == 0 ? UiState.NotRun : UiState.Ok, pickedWords,
                        "Pieces picked on each LOD. A click picks or drops the piece under the cursor on every LOD at once.");
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("Clear", "Drops every picked piece.", UiTheme.DefaultsWidth, blockedBy: pickedElements.Count == 0 ? "Nothing is picked" : null))
                    {
                        pickedElements.Clear();
                        Recolour();
                    }
                }
                DrawWrite("Take Out Picked", DetachTooltip, "The picked pieces become a part of their own, on every LOD.", DetachProblem(), DetachBlockedBy(), StartDetach);
                if (elements.lods.Exists(l => l.node == 0)) DrawRootMeshWay();
            }, ElementsTooltip, "reStruct.Elements");
        }

        const string DetachTooltip =
            "Takes the picked pieces out of the mesh into a new node {name}_Part{N} beside it, on every LOD where they are: with LODs, the new part gets the same " +
            "levels and a LODGroup of its own. The pieces stay where they are, with their materials, UVs, normals and colours; the rest stays in the mesh.\n\n" +
            "Undo does not take the file back (Show Backup).";

        string DetachProblem()
            => pickedElements.Count == 0 ? "Click the pieces to take out in the 3D view."
                : elements.lods.Exists(l => l.node == 0) ? RootMeshProblem : null;

        string DetachBlockedBy() => WriteNowBlockedBy(elements.lods.Select(l => l.node).ToArray());

        void StartDetach()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!ElementsShown || DetachProblem() != null || DetachBlockedBy() != null) return;
            string modelPath = target.fbxPath;
            var picks = new List<FbxNodeRename.ElementPick>();
            for (int i = 0; i < elements.lods.Count; i++)
            {
                var places = elements.PickedPlaces(i, pickedElements);
                if (places.Length == 0) continue;
                var lod = elements.lods[i];
                picks.Add(new FbxNodeRename.ElementPick
                {
                    path = FilePath(lod.node),
                    meshName = lod.meshName,
                    positions = places,
                    others = elements.PickedPlaces(i, pickedElements, others: true),
                });
            }
            string what = string.Join(", ", picks.Select(p => $"'{CollisionHierarchyAnalyzer.NodeName(p.path)}'"));
            RunMeshWrite(Place.Elements, $"Taking the picked pieces out of {what}", () => FbxNodeRename.DetachElements(modelPath, picks),
                "The pieces were not taken out", _ => $"The picked pieces of {what} are a part of their own now", $"pieces taken out of {what}");
#endif
        }

        void StartElements()
        {
            if (!showElements || elements != null || elementsWorking || target == null || JobBlockedBy != null) return;
            var source = target;
            int node = edited;
            PivotElements found = null;
            elementsWorking = true;
            Run(new UiJob("reStruct")
                .InSlices($"Reading the meshes of '{Node.name}' and its LODs", () => PivotElements.Reading(source, node, read => found = read))
                .OnWorker("Finding the pieces and matching them across the LODs", worker => found?.Work(worker.Token))
                .Then((outcome, error) =>
                {
                    elementsWorking = false;
                    if (!ReferenceEquals(target, source) || edited != node) return;
                    problemTarget = source;
                    problemNode = node;
                    if (error != null)
                    {
                        elementsProblem = "The pieces were not found: " + error.Message;
                        UvtLog.Error(LogTag + error);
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
                    else if (outcome == UiJobOutcome.Done) elementsProblem = $"'{Node.name}' draws no mesh in this copy of the model";
                    else showElements = false;
                    Repaint();
                }));
        }

        void Recolour()
        {
            if (elements == null || elementOverlays == null) return;
            for (int i = 0; i < elementOverlays.Length; i++)
                if (elementOverlays[i] != null) elementOverlays[i].colors = elements.Colours(i, pickedElements);
            pickedWords = pickedElements.Count == 0 ? "Nothing picked: click a piece in the 3D view"
                : "Picked: " + string.Join(", ", elements.lods.Select((l, i) => $"{(l.lodIndex >= 0 ? "LOD" + l.lodIndex : l.name)} {elements.Count(i, pickedElements)}"));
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
