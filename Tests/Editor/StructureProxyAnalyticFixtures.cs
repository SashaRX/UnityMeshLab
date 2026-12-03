using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Asset-free analytic inputs and independent coverage oracles for structure proxies.</summary>
    internal static class StructureProxyAnalyticFixtures
    {
        internal enum Role { Structure, OpaqueRecess, ProtectedRupture, Decoration }

        internal sealed class Part
        {
            internal readonly Role role;
            internal readonly int firstTriangle;
            internal readonly int triangleCount;

            internal Part(Role role, int firstTriangle, int triangleCount)
            {
                this.role = role;
                this.firstTriangle = firstTriangle;
                this.triangleCount = triangleCount;
            }
        }

        internal sealed class Geometry
        {
            internal readonly Vector3[] positions;
            internal readonly int[] indices;
            internal readonly Part[] parts;

            internal Geometry(Vector3[] positions, int[] indices, Part[] parts)
            {
                this.positions = positions;
                this.indices = indices;
                this.parts = parts;
            }
        }

        internal sealed class Builder
        {
            readonly List<Vector3> positions = new List<Vector3>();
            readonly List<int> indices = new List<int>();
            readonly List<Part> parts = new List<Part>();

            internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Role role = Role.Structure)
            {
                int offset = positions.Count;
                positions.AddRange(new[] { a, b, c });
                parts.Add(new Part(role, indices.Count / 3, 1));
                indices.AddRange(new[] { offset, offset + 1, offset + 2 });
            }

            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Role role = Role.Structure)
            {
                int offset = positions.Count;
                positions.AddRange(new[] { a, b, c, d });
                parts.Add(new Part(role, indices.Count / 3, 2));
                indices.AddRange(new[] { offset, offset + 1, offset + 2, offset, offset + 2, offset + 3 });
            }

            internal void Rectangle(float left, float bottom, float right, float top,
                float depth = 0f, Role role = Role.Structure)
            {
                Quad(new Vector3(left, bottom, depth), new Vector3(right, bottom, depth),
                    new Vector3(right, top, depth), new Vector3(left, top, depth), role);
            }

            internal Geometry Finish() => new Geometry(positions.ToArray(), indices.ToArray(), parts.ToArray());
        }

        // Area 7; the empty upper-right quadrant is architectural concavity, not decoration.
        internal static Geometry LFootprint()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 4, 1);
            builder.Rectangle(0, 1, 1, 4);
            return builder.Finish();
        }

        // A rotated L has long diagonal boundaries and a real concave missing quadrant.
        internal static Geometry DiagonalConcaveFootprint() => Transform(LFootprint(),
            Matrix4x4.TRS(new Vector3(5, 2, 0), Quaternion.Euler(0, 0, 30), Vector3.one));

        // Two occupied components touch only at a single vertex, never across a positive-area bridge.
        internal static Geometry CornerTouchingSquares()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 1, 1);
            builder.Rectangle(1, 1, 2, 2);
            return builder.Finish();
        }

        // A narrow exterior-connected rupture is not an enclosed window and must stay open.
        internal static Geometry ThinExteriorRupture()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 2.4f, 4, 0, Role.ProtectedRupture);
            builder.Rectangle(2.6f, 0, 5, 4, 0, Role.ProtectedRupture);
            builder.Rectangle(2.4f, 0, 2.6f, 1, 0, Role.ProtectedRupture);
            return builder.Finish();
        }
        internal static Geometry LBuilding()
        {
            Vector2[] boundary = {
                new Vector2(0, 0), new Vector2(4, 0), new Vector2(4, 1),
                new Vector2(1, 1), new Vector2(1, 4), new Vector2(0, 4)
            };
            int[] cap = { 0, 1, 2, 0, 2, 3, 0, 3, 5, 3, 4, 5 };
            return Prism(boundary, cap, 3f);
        }

        // Four wings surround a real 2 x 2 courtyard. Area 32, never the convex area 36.
        internal static Geometry Courtyard()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 6, 2);
            builder.Rectangle(0, 4, 6, 6);
            builder.Rectangle(0, 2, 2, 4);
            builder.Rectangle(4, 2, 6, 4);
            return builder.Finish();
        }

        internal static Geometry WindowFrame(Role role)
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 6, 1, 0, role);
            builder.Rectangle(0, 3, 6, 4, 0, role);
            builder.Rectangle(0, 1, 2, 3, 0, role);
            builder.Rectangle(4, 1, 6, 3, 0, role);
            return builder.Finish();
        }

        // The opaque backing and four reveals are explicit geometry, not inferred from a name.
        internal static Geometry OpaqueWindowRecess()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 6, 1);
            builder.Rectangle(0, 3, 6, 4);
            builder.Rectangle(0, 1, 2, 3);
            builder.Rectangle(4, 1, 6, 3);
            builder.Rectangle(2, 1, 4, 3, -.2f, Role.OpaqueRecess);
            Vector3[] front = {
                new Vector3(2, 1, 0), new Vector3(4, 1, 0),
                new Vector3(4, 3, 0), new Vector3(2, 3, 0)
            };
            for (int i = 0; i < front.Length; i++)
            {
                Vector3 a = front[i];
                Vector3 b = front[(i + 1) % front.Length];
                builder.Quad(a, a + Vector3.back * .2f, b + Vector3.back * .2f, b,
                    Role.OpaqueRecess);
            }
            return builder.Finish();
        }

        // A jagged notch connected to the exterior is a real rupture, not a fillable window.
        internal static Geometry BrokenFacade()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 3, 4, 0, Role.ProtectedRupture);
            builder.Rectangle(4, 0, 6, 4, 0, Role.ProtectedRupture);
            builder.Rectangle(3, 0, 4, 2, 0, Role.ProtectedRupture);
            builder.Triangle(new Vector3(3, 2, 0), new Vector3(4, 2, 0),
                new Vector3(3.5f, 2.3f, 0), Role.ProtectedRupture);
            return builder.Finish();
        }

        internal static Geometry DisconnectedVolumes()
        {
            var left = Prism(new[] {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1)
            }, new[] { 0, 1, 2, 0, 2, 3 }, 2f);
            var right = Transform(left, Matrix4x4.Translate(new Vector3(3, 0, 0)));
            return Combine(left, right);
        }

        internal static Geometry WallWithThinDecoration()
        {
            var builder = new Builder();
            builder.Rectangle(0, 0, 4, 4);
            builder.Rectangle(5, 0, 5.02f, 3, 0, Role.Decoration);
            return builder.Finish();
        }

        internal static Geometry Transform(Geometry source, Matrix4x4 matrix)
        {
            var transformed = source.positions.Select(matrix.MultiplyPoint3x4).ToArray();
            var indices = (int[])source.indices.Clone();
            if (matrix.determinant < 0)
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int swap = indices[i + 1];
                    indices[i + 1] = indices[i + 2];
                    indices[i + 2] = swap;
                }
            return new Geometry(transformed, indices, source.parts);
        }

        internal static Geometry Combine(params Geometry[] items)
        {
            var positions = new List<Vector3>();
            var indices = new List<int>();
            var parts = new List<Part>();
            foreach (var item in items)
            {
                int offset = positions.Count;
                int triangleOffset = indices.Count / 3;
                positions.AddRange(item.positions);
                indices.AddRange(item.indices.Select(i => i + offset));
                parts.AddRange(item.parts.Select(p => new Part(p.role,
                    p.firstTriangle + triangleOffset, p.triangleCount)));
            }
            return new Geometry(positions.ToArray(), indices.ToArray(), parts.ToArray());
        }

        static Geometry Prism(Vector2[] footprint, int[] cap, float depth)
        {
            var builder = new Builder();
            for (int i = 0; i < cap.Length; i += 3)
            {
                Vector3 a = footprint[cap[i]];
                Vector3 b = footprint[cap[i + 1]];
                Vector3 c = footprint[cap[i + 2]];
                builder.Triangle(a, c, b);
                builder.Triangle(a + Vector3.forward * depth, b + Vector3.forward * depth,
                    c + Vector3.forward * depth);
            }
            for (int i = 0; i < footprint.Length; i++)
            {
                Vector3 a = footprint[i];
                Vector3 b = footprint[(i + 1) % footprint.Length];
                builder.Quad(a, b, b + Vector3.forward * depth, a + Vector3.forward * depth);
            }
            return builder.Finish();
        }

        internal static double Area(Vector3[] positions, int[] indices)
        {
            double area = 0;
            for (int i = 0; i < indices.Length; i += 3)
                area += Vector3.Cross(positions[indices[i + 1]] - positions[indices[i]],
                    positions[indices[i + 2]] - positions[indices[i]]).magnitude * .5;
            return area;
        }

        // Independent Moller-Trumbore oracle. Two-sided coverage avoids dependence on renderer culling.
        internal static bool RayHits(Vector3[] positions, int[] indices, Vector3 origin, Vector3 direction)
        {
            direction.Normalize();
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]];
                Vector3 edge1 = positions[indices[i + 1]] - a;
                Vector3 edge2 = positions[indices[i + 2]] - a;
                Vector3 h = Vector3.Cross(direction, edge2);
                float determinant = Vector3.Dot(edge1, h);
                if (Mathf.Abs(determinant) < 1e-7f) continue;
                float inverse = 1f / determinant;
                Vector3 s = origin - a;
                float u = inverse * Vector3.Dot(s, h);
                if (u < -1e-6f || u > 1f + 1e-6f) continue;
                Vector3 q = Vector3.Cross(s, edge1);
                float v = inverse * Vector3.Dot(direction, q);
                if (v < -1e-6f || u + v > 1f + 1e-6f) continue;
                if (inverse * Vector3.Dot(edge2, q) >= 0) return true;
            }
            return false;
        }

        internal static bool CoversXY(Vector3[] positions, int[] indices, float x, float y) =>
            RayHits(positions, indices, new Vector3(x, y, 100), Vector3.back);

        internal static double SignedVolume(Vector3[] positions, int[] indices)
        {
            double volume = 0;
            for (int i = 0; i < indices.Length; i += 3)
                volume += Vector3.Dot(positions[indices[i]],
                    Vector3.Cross(positions[indices[i + 1]], positions[indices[i + 2]])) / 6.0;
            return volume;
        }
    }
}
