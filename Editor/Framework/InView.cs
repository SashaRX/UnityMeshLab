// InView.cs — what the Scene view's camera sees, for leaving out the marks a tab would draw outside it: thousands of
// spheres and buttons to draw and to test for the mouse in each event, most of them off screen on a level.

using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The camera's view in one event of the Scene view: read by <see cref="Of"/>, good until the next one is read.</summary>
    internal readonly struct InView
    {
        static readonly Plane[] Planes = new Plane[6];
        readonly bool culls;

        InView(bool culls) { this.culls = culls; }

        internal static InView Of(SceneView view)
        {
            if (view == null || view.camera == null) return new InView(false);
            GeometryUtility.CalculateFrustumPlanes(view.camera, Planes);
            return new InView(true);
        }

        /// <summary>Whether a mark of this radius reaches into the view; always, where there was no camera to read.</summary>
        internal bool Holds(Vector3 point, float radius)
        {
            if (!culls) return true;
            for (int i = 0; i < Planes.Length; i++)
                if (Planes[i].GetDistanceToPoint(point) < -radius) return false;
            return true;
        }
    }
}
