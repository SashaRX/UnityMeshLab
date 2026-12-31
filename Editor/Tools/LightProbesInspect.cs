// LightProbesInspect.cs — the Scene view's point inspector. A click picks where the player stands (a metre over a floor, or
// off a wall), and the Scene view shows what lights that point through the probes: the tetrahedron of Unity's
// tetrahedralization that holds it, its four probes with their weights, the line to each probe (red where a wall stands in the
// way, with the first wall and where it is met) and the tetrahedron's six edges (dotted where one crosses geometry). The
// probes are those shown: the draft, else the result, else, as in the Groups step, every Light Probe Group of the scene that is
// on. The answer goes when those probes do: with an edit of the draft, another result, another step or scene.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The set of probes the Scene view shows, and the inspector answers for.
        enum ProbeSet { Draft, Result, Groups }

        bool inspecting;
        ProbeInfluence inspected;
        // The answer in words; alone, with nothing to mark, for a set of fewer than four probes.
        List<string> inspectedLines;
        // Whose probes the answer is of, the probes themselves and Unity's tetrahedra over them, kept for the next click.
        ProbeSet inspectedSet;
        List<Vector3> inspectedProbes;
        ProbeLayout.Hull inspectedHull;

        // The Groups step shows the scene's groups alone, whatever the draft and the result hold.
        ProbeSet ShownSet => (Step)state.step == Step.Groups ? ProbeSet.Groups : ShowsDraft ? ProbeSet.Draft : result != null ? ProbeSet.Result : ProbeSet.Groups;

        void ForgetInspected()
        {
            inspected = null;
            inspectedLines = null;
            inspectedProbes = null;
            inspectedHull = null;
        }

        // The panel's switch.
        void DrawInspectToggle()
        {
            if (!UiActions.Chip(ref inspecting, inspecting ? "Inspecting: click a place (Esc ends)" : "Inspect a point",
                    "Click where the player stands: the four probes Unity takes the light there from, how much each of them gives, and which are behind a wall",
                    width: OverlayRow))
                return;
            if (!inspecting)
                ForgetInspected();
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
                ForgetInspected();
                e.Use();
                SceneView.RepaintAll();
                return;
            }
            if (inspectedLines != null && inspectedSet != ShownSet)
                ForgetInspected();
            if (e.type != EventType.Repaint)
                return;
            if (inspected != null)
                DrawInspectedMarks();
            if (inspectedLines != null)
                DrawInspectedText(sv);
        }

        // The probes shown and what stops light between them: the calculation's geometry with its walls when the result has it
        // (an open space, or rooms calculated together), else the scene's colliders, every one of them. A result of rooms and the
        // open space after them has two captures, neither of the whole: the colliders answer for it.
        void Inspect(Vector3 point)
        {
            var set = ShownSet;
            var probes = ProbesOf(set);
            // Unity joins thousands of probes in a tenth of a second: once for a set, not at every click on it.
            if (inspectedProbes == null || !probes.SequenceEqual(inspectedProbes))
                inspectedHull = null;
            inspectedSet = set;
            inspectedProbes = probes;
            if (probes.Count < 4)
            {
                inspected = null;
                inspectedLines = new List<string> { $"{NameOf(set)}: fewer than 4 probes, no light is blended between them" };
                SceneView.RepaintAll();
                return;
            }
            inspectedHull ??= ProbeLayout.Hull.Build(probes.Select(position => new ProbeCandidate { position = position }).ToList(), Lightmapping.Tetrahedralize);
            if (result?.WholeGeometry != null)
            {
                var sources = result.Sources;
                var layout = new ProbeLayoutSettings { GlassIsolates = result.GlassIsolates };
                inspected = ProbeInfluence.Of(point, inspectedHull, result.Geometry, source => ProbeLayout.Separates(sources[source], layout));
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
                inspected = ProbeInfluence.Of(point, inspectedHull, Linecast, Linecast);
                inspectedLines = inspected.Describe(source => source >= 0 && source < colliders.Count ? "the collider " + PathOf(colliders[source].transform) : null);
            }
            inspectedLines.Insert(0, $"Probes: {NameOf(set)}, {probes.Count}");
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // The scene's groups were read again: an answer over their probes as they were before goes.
        void FollowInspectedGroups()
        {
            if (inspectedProbes != null && inspectedSet == ProbeSet.Groups && !ProbesOf(ProbeSet.Groups).SequenceEqual(inspectedProbes))
                ForgetInspected();
        }

        static string NameOf(ProbeSet set)
        {
            switch (set)
            {
                case ProbeSet.Draft: return "the draft";
                case ProbeSet.Result: return "the result";
                default: return "the scene's Light Probe Groups";
            }
        }

        List<Vector3> ProbesOf(ProbeSet set)
        {
            switch (set)
            {
                case ProbeSet.Draft: return draft.probes.Select(probe => probe.position).ToList();
                case ProbeSet.Result: return result.Accepted.Select(candidate => candidate.position).ToList();
                // The groups the Groups step lists and draws: the active scene's, not those of a scene open beside it.
                // In one order from read to read: the same groups are the same probes.
                default:
                    var scene = SceneManager.GetActiveScene();
                    return Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None)
                        .Where(group => group.isActiveAndEnabled && group.gameObject.scene == scene)
                        .OrderBy(group => group.SessionId())
                        .SelectMany(group => group.probePositions.Select(position => group.transform.TransformPoint(position))).ToList();
            }
        }

        static string PathOf(Transform transform)
        {
            var path = new System.Text.StringBuilder(transform.name);
            for (var parent = transform.parent; parent != null; parent = parent.parent)
                path.Insert(0, "/").Insert(0, parent.name);
            return path.ToString();
        }

        void DrawInspectedMarks()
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
        }

        void DrawInspectedText(SceneView sv)
        {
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
