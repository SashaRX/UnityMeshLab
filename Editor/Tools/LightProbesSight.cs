// LightProbesSight.cs — which of the placed probes the Scene view shows, so that a level of thousands reads: only those
// within the distance set in the overlay, and, with Through Walls off, only the ones no surface stands in front of. The
// GPU's depth test hides what is behind the scene's surfaces; a click goes only to a probe whose line to the eye no
// surface crosses, tested for the few probes next to the mouse and never for the whole set. What the tab reports (a dark
// probe, a problem place, a probe with a remark) and what the user chose stand over the geometry whatever the switch: they
// are inside models and behind walls more often than not, and a mark nobody can see or click helps nobody.

using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        // Unity hands a click to the nearest control within a few points: a probe farther from the mouse than this needs no test.
        const float PickReach = 12f;
        // How far the eye moves, as a share of the distance, before the links within it are gathered again.
        const float LinkRegather = .1f;
        static readonly int ProbeButtonHash = "LightProbesProbeButton".GetHashCode();

        // What the Scene view's eye shows of the probes for one event: how far, and whether through walls.
        readonly struct Sight
        {
            readonly Vector3 eye, forward;
            readonly bool orthographic, depthTest;
            readonly float reachSquared;
            readonly LightProbesTool tool;

            Sight(LightProbesTool tool, Camera camera, float reach, bool depthTest)
            {
                this.tool = tool;
                eye = camera != null ? camera.transform.position : Vector3.zero;
                forward = camera != null ? camera.transform.forward : Vector3.forward;
                orthographic = camera != null && camera.orthographic;
                reachSquared = camera != null && reach > 0f ? reach * reach : 0f;
                this.depthTest = camera != null && depthTest;
            }

            internal static Sight Of(LightProbesTool tool, SceneView view) =>
                new Sight(tool, view != null ? view.camera : null, tool.state.probeDistance, !tool.state.probesThroughWalls);

            // Within the distance set: everything when none is.
            internal bool Near(Vector3 point) => reachSquared <= 0f || (point - eye).sqrMagnitude <= reachSquared;

            // Whether a click may go to the probe: always through walls, and to one with a mark drawn over the geometry; else
            // only one next to the mouse that no surface hides.
            internal bool Clickable(Vector3 point, float size, bool marked = false)
            {
                if (!depthTest || marked)
                    return true;
                var e = Event.current;
                if (e == null || e.type == EventType.Repaint || (HandleUtility.WorldToGUIPoint(point) - e.mousePosition).sqrMagnitude > PickReach * PickReach)
                    return true;
                var origin = orthographic ? point - forward * Vector3.Dot(point - eye, forward) : eye;
                var toPoint = point - origin;
                float distance = toPoint.magnitude;
                if (distance < 1e-4f || !tool.TryHitSurface(new Ray(origin, toPoint / distance), out var hit, out _))
                    return true;
                // The sphere's own half and a little: a probe a few centimetres off a wall is not behind it.
                return (hit - origin).magnitude >= distance - size * .5f - .02f || tool.StandsAtDarkMark(point);
            }
        }

        // Whether a dark probe's ring is drawn at the point: the ring is drawn over the geometry, so its probe takes the click.
        bool StandsAtDarkMark(Vector3 point)
        {
            if (dark == null || !state.showDark)
                return false;
            foreach (var finding in ShownDark())
                if ((finding.position - point).sqrMagnitude <= BakedProbeCheck.MatchDistance * BakedProbeCheck.MatchDistance)
                    return true;
            return false;
        }

        // The probes and their marks drawn against the scene's depth while Through Walls is off; the old test given back after.
        CompareFunction BeginProbeDepth()
        {
            var old = Handles.zTest;
            if (!state.probesThroughWalls)
                Handles.zTest = CompareFunction.LessEqual;
            return old;
        }

        // Marks drawn over the geometry: dimmed through what stands in front of them, then as they are where nothing does. draw
        // gets the colour to use for a colour, and is called on a repaint only.
        static void DrawOverSurfaces(Action<Func<Color, Color>> draw)
        {
            var depth = Handles.zTest;
            if (depth != CompareFunction.Always)
            {
                Handles.zTest = CompareFunction.Always;
                draw(ProbePalette.Dimmed);
                Handles.zTest = depth;
            }
            draw(color => color);
        }

        // A probe's sphere as a button that takes a click only where it may (Sight.Clickable). A control id is taken in every
        // event, clickable or not, so that the ids of the probes after it stay the same between the mouse's down and up.
        static bool ProbeButton(Vector3 position, float size, bool clickable)
        {
            int id = GUIUtility.GetControlID(ProbeButtonHash, FocusType.Passive);
            var e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.Layout:
                    if (clickable)
                        Handles.SphereHandleCap(id, position, Quaternion.identity, size, EventType.Layout);
                    break;
                case EventType.MouseDown:
                    if (HandleUtility.nearestControl == id && e.button == 0 && !e.alt)
                    {
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id && e.button == 0)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                        return HandleUtility.nearestControl == id;
                    }
                    break;
                case EventType.Repaint:
                    Handles.SphereHandleCap(id, position, Quaternion.identity, size, EventType.Repaint);
                    break;
            }
            return false;
        }

        // The links within the distance, gathered again only when the eye has moved a share of it or the links changed.
        Vector3[] nearLinks;
        Vector3 nearLinksEye;
        float nearLinksReach;
        Vector3[] nearLinksSource;

        Vector3[] LinksInSight(Vector3[] segments, SceneView view)
        {
            float reach = state.probeDistance;
            if (reach <= 0f || view == null || view.camera == null)
                return segments;
            var eye = view.camera.transform.position;
            if (nearLinks != null && ReferenceEquals(nearLinksSource, segments) && Mathf.Approximately(nearLinksReach, reach)
                && (eye - nearLinksEye).sqrMagnitude <= LinkRegather * reach * LinkRegather * reach)
                return nearLinks;
            // A little past the distance, so that a link does not drop out before the eye moves enough to gather again.
            float within = reach * (1f + LinkRegather);
            float withinSquared = within * within;
            int kept = 0;
            for (int i = 0; i + 1 < segments.Length; i += 2)
                if (SegmentWithin(segments[i], segments[i + 1], eye, withinSquared))
                    kept++;
            var near = new Vector3[kept * 2];
            for (int i = 0, at = 0; i + 1 < segments.Length; i += 2)
                if (SegmentWithin(segments[i], segments[i + 1], eye, withinSquared))
                {
                    near[at++] = segments[i];
                    near[at++] = segments[i + 1];
                }
            nearLinks = near;
            nearLinksSource = segments;
            nearLinksEye = eye;
            nearLinksReach = reach;
            return near;
        }

        // Whether any point of a link stands within the distance: a long link may pass by the eye with both ends far.
        static bool SegmentWithin(Vector3 a, Vector3 b, Vector3 eye, float withinSquared)
        {
            var along = b - a;
            float lengthSquared = along.sqrMagnitude;
            float t = lengthSquared > 0f ? Mathf.Clamp01(Vector3.Dot(eye - a, along) / lengthSquared) : 0f;
            return (a + along * t - eye).sqrMagnitude <= withinSquared;
        }
    }
}
