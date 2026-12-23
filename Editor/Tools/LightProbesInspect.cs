// LightProbesInspect.cs — the Scene view's point inspector. A click picks where the player stands (a metre over a floor, or
// off a wall), and the Scene view shows what lights that point through the probes: the tetrahedron of Unity's
// tetrahedralization that holds it, its four probes with their weights, the line to each probe (red where a wall stands in the
// way, with the first wall and where it is met) and the tetrahedron's six edges (dotted where one crosses geometry). The
// probes are those shown: the draft, else the result, else every Light Probe Group of the scene that is on.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        bool inspecting;
        ProbeInfluence inspected;
        List<string> inspectedLines;
        string inspectedOf;

        // The panel's switch.
        void DrawInspectToggle()
        {
            if (!UiActions.Chip(ref inspecting, inspecting ? "Inspecting: click a place (Esc ends)" : "Inspect a point",
                    "Click where the player stands: the four probes Unity takes the light there from, how much each of them gives, and which are behind a wall",
                    width: OverlayRow))
                return;
            if (!inspecting)
                inspected = null;
            SceneView.RepaintAll();
        }

        void InspectScene(SceneView sv)
        {
            if (!inspecting)
                return;
            var e = Event.current;
            // A click picks a place, not the scene object under it.
            if (e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && !e.control && !e.command && !e.shift)
            {
                if (TryHitSurface(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var point, out var normal))
                    Inspect(normal.y > .5f ? point + Vector3.up * new ProbeOutdoorSettings().MeasureHeight : point + normal * .3f);
                e.Use();
            }
            else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                inspecting = false;
                inspected = null;
                e.Use();
                SceneView.RepaintAll();
                return;
            }
            if (inspected != null && e.type == EventType.Repaint)
                DrawInspected(sv);
        }

        // The probes shown and what stops light between them: the calculation's geometry with its walls when the result has it
        // (an open space, or rooms calculated together), else the scene's colliders, every one of them. A result of rooms and the
        // open space after them has two captures, neither of the whole: the colliders answer for it.
        void Inspect(Vector3 point)
        {
            var probes = InspectedProbes(out inspectedOf);
            if (probes.Count < 4)
            {
                inspected = null;
                inspectedLines = new List<string> { $"{inspectedOf}: fewer than 4 probes, no light is blended between them" };
                SceneView.RepaintAll();
                return;
            }
            var hull = ProbeLayout.Hull.Build(probes.Select(position => new ProbeCandidate { position = position }).ToList(), Lightmapping.Tetrahedralize);
            if (result?.WholeGeometry != null)
            {
                var sources = result.Sources;
                var layout = new ProbeLayoutSettings { GlassIsolates = result.GlassIsolates };
                inspected = ProbeInfluence.Of(point, hull, result.Geometry, source => ProbeLayout.Separates(sources[source], layout));
                inspectedLines = inspected.Describe(source => source >= 0 && source < sources.Count ? sources[source].path : null);
            }
            else
            {
                var colliders = new List<Collider>();
                bool Linecast(Vector3 from, Vector3 to, out Vector3 at, out int source)
                {
                    if (Physics.Linecast(from, to, out var hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    {
                        colliders.Add(hit.collider);
                        source = colliders.Count - 1;
                        at = hit.point;
                        return true;
                    }
                    at = default;
                    source = -1;
                    return false;
                }
                inspected = ProbeInfluence.Of(point, hull, Linecast, Linecast);
                inspectedLines = inspected.Describe(source => source >= 0 && source < colliders.Count ? "the collider " + PathOf(colliders[source].transform) : null);
            }
            inspectedLines.Insert(0, $"Probes: {inspectedOf}, {probes.Count}");
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        List<Vector3> InspectedProbes(out string what)
        {
            if (ShowsDraft)
            {
                what = "the draft";
                return draft.probes.Select(probe => probe.position).ToList();
            }
            if (result != null && (Step)state.step != Step.Groups)
            {
                what = "the result";
                return result.Accepted.Select(candidate => candidate.position).ToList();
            }
            what = "the scene's Light Probe Groups";
            return Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None)
                .Where(group => group.isActiveAndEnabled)
                .SelectMany(group => group.probePositions.Select(position => group.transform.TransformPoint(position))).ToList();
        }

        static string PathOf(Transform transform)
        {
            var path = new System.Text.StringBuilder(transform.name);
            for (var parent = transform.parent; parent != null; parent = parent.parent)
                path.Insert(0, "/").Insert(0, parent.name);
            return path.ToString();
        }

        void DrawInspected(SceneView sv)
        {
            var point = inspected.Point;
            float size = HandleUtility.GetHandleSize(point);
            Handles.color = ProbePalette.Marked;
            Handles.SphereHandleCap(0, point, Quaternion.identity, size * .08f, EventType.Repaint);
            if (inspected.Inside)
            {
                var corners = inspected.Corners;
                foreach (var edge in inspected.Edges)
                {
                    Vector3 a = corners[edge.from].position, b = corners[edge.to].position;
                    Handles.color = edge.crosses ? ProbePalette.EdgeCrossing : ProbePalette.Edge;
                    if (edge.crosses)
                        Handles.DrawDottedLine(a, b, 4f);
                    else
                        Handles.DrawLine(a, b);
                }
                for (int k = 0; k < 4; k++)
                {
                    var corner = corners[k];
                    Handles.color = corner.blocked ? ProbePalette.Blocked : ProbePalette.Lighting;
                    Handles.DrawLine(point, corner.position, 3f);
                    Handles.SphereHandleCap(0, corner.position, Quaternion.identity, HandleUtility.GetHandleSize(corner.position) * .1f, EventType.Repaint);
                    Handles.Label(corner.position + Vector3.up * .15f, $"{k + 1}: {UiNumber.Of(corner.weight, "0.00")}", EditorStyles.whiteBoldLabel);
                    if (corner.blocked)
                    {
                        float x = HandleUtility.GetHandleSize(corner.hit) * .06f;
                        Handles.DrawLine(corner.hit + new Vector3(-x, -x, 0f), corner.hit + new Vector3(x, x, 0f), 3f);
                        Handles.DrawLine(corner.hit + new Vector3(-x, x, 0f), corner.hit + new Vector3(x, -x, 0f), 3f);
                    }
                }
            }
            if (inspectedLines == null)
                return;
            Handles.BeginGUI();
            var text = string.Join("\n", inspectedLines);
            var style = EditorStyles.helpBox;
            var content = new GUIContent(text);
            float width = Mathf.Min(sv.position.width - 16f, 560f);
            float height = style.CalcHeight(content, width);
            GUI.Box(new Rect(8f, 8f, width, height), content, style);
            Handles.EndGUI();
        }
    }
}
