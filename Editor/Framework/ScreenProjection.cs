// ScreenProjection.cs — where a view puts points on its screen, read from its camera once for many points: asking the
// camera for each of a mesh's vertices is several calls into Unity per vertex, on every move of the mouse.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal readonly struct ScreenProjection
    {
        // From a point to its place across the screen, -1 to 1 once divided by w; how far ahead of the camera it stands (w of
        // an orthographic camera does not say); and the screen's middle and half its size, the height negative where y goes down.
        readonly Matrix4x4 clip;
        readonly Vector4 ahead;
        readonly Vector2 middle, half;

        /// <param name="ahead">Its product with a point is the point's distance in front of the camera.</param>
        /// <param name="down">Whether the screen's y goes down, as IMGUI's does.</param>
        internal ScreenProjection(Matrix4x4 clip, Vector4 ahead, Rect screen, bool down)
        {
            this.clip = clip;
            this.ahead = ahead;
            middle = screen.center;
            half = new Vector2(screen.width * .5f, down ? screen.height * -.5f : screen.height * .5f);
        }

        /// <summary>A camera's, in the pixels of its screen, y up (as <c>HandleUtility.GUIPointToScreenPixelCoordinate</c> gives the cursor).</summary>
        internal static ScreenProjection Of(Camera camera)
        {
            var view = camera.worldToCameraMatrix;
            return new ScreenProjection(camera.projectionMatrix * view, -view.GetRow(2), camera.pixelRect, false);
        }

        /// <summary>
        /// The point that stands nearest to <paramref name="cursor"/> on the screen, within <paramref name="reach"/>, and how far;
        /// -1 when none is that near. One behind the camera and the one at <paramref name="skip"/> are none; ties go to the first.
        /// </summary>
        internal int Nearest(Vector3[] points, Matrix4x4 toWorld, Vector2 cursor, float reach, int skip, out float distance)
        {
            var m = clip * toWorld;
            var front = toWorld.transpose * ahead;
            int best = -1;
            float bestSquare = reach * reach;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                if (i == skip || front.x * p.x + front.y * p.y + front.z * p.z + front.w <= 0f) continue;
                float w = m.m30 * p.x + m.m31 * p.y + m.m32 * p.z + m.m33;
                float x = middle.x + (m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03) / w * half.x - cursor.x;
                float y = middle.y + (m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13) / w * half.y - cursor.y;
                float square = x * x + y * y;
                bool nearer = best < 0 ? square <= bestSquare : square < bestSquare;
                if (!nearer) continue;
                best = i;
                bestSquare = square;
            }
            distance = best >= 0 ? Mathf.Sqrt(bestSquare) : float.MaxValue;
            return best;
        }
    }
}
