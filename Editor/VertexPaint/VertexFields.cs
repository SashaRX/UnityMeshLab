// VertexFields.cs — the vertex paint library's scalar fields: a value per vertex of a mesh, read
// from where it sits in its model (along a direction, around an axis, from a centre, in noise),
// from its topology (its element, its submesh), from a channel it carries, or from its normal.
// Shape remaps, repeats, cuts and inverts one; Of evaluates a VertexColorField's description.
// Pure arrays in and out, safe on a worker.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VertexFields
    {
        /// <summary>Along <paramref name="direction"/> across the model's bounds: 0 at the box corner lowest along it, 1 at the highest.</summary>
        public static float[] Linear(VertexPaintModel model, VertexPaintMesh mesh, Vector3 direction)
        {
            var dir = Direction(direction);
            float lo = Mathf.Min(0f, dir.x) + Mathf.Min(0f, dir.y) + Mathf.Min(0f, dir.z);
            float hi = Mathf.Max(0f, dir.x) + Mathf.Max(0f, dir.y) + Mathf.Max(0f, dir.z);
            float span = Mathf.Max(hi - lo, 1e-6f);
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = (Vector3.Dot(model.Normalized(mesh.positions[i]), dir) - lo) / span;
            return values;
        }

        /// <summary>
        /// Distance from the axis along <paramref name="direction"/> through <paramref name="center"/> (in the bounds'
        /// 0..1 coordinates), 1 at the bounds' corner farthest from it.
        /// </summary>
        public static float[] Radial(VertexPaintModel model, VertexPaintMesh mesh, Vector3 center, Vector3 direction)
        {
            var dir = Direction(direction);
            float far = 1e-6f;
            foreach (var corner in UnitCorners) far = Mathf.Max(far, AxisDistance(corner, center, dir));
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = AxisDistance(model.Normalized(mesh.positions[i]), center, dir) / far;
            return values;
        }

        /// <summary>Distance from <paramref name="center"/> (in the bounds' 0..1 coordinates), 1 at the farthest corner.</summary>
        public static float[] Spherical(VertexPaintModel model, VertexPaintMesh mesh, Vector3 center)
        {
            float far = 1e-6f;
            foreach (var corner in UnitCorners) far = Mathf.Max(far, Vector3.Distance(corner, center));
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = Vector3.Distance(model.Normalized(mesh.positions[i]), center) / far;
            return values;
        }

        /// <summary>Octaves of 3D noise at the vertices' model positions, <paramref name="frequency"/> cycles per unit: 0..1.</summary>
        public static float[] Noise(VertexPaintMesh mesh, float frequency, int octaves, float roughness, int seed)
        {
            var offset = SeedOffset(seed);
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = VertexNoise.Fbm(mesh.positions[i] * frequency + offset, octaves, roughness);
            return values;
        }

        /// <summary>A random value 0..1 per element, the same on all its vertices and, through the model's keys, on every LOD.</summary>
        public static float[] Element(VertexPaintMesh mesh, int seed)
        {
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++) values[i] = Random01(mesh.ElementKey(i), seed);
            return values;
        }

        /// <summary>The vertex's submesh over the last submesh's index: 0 for the first, 1 for the last.</summary>
        public static float[] Submesh(VertexPaintMesh mesh)
        {
            int last = Mathf.Max(1, mesh.submeshTriangles.Length - 1);
            var submesh = mesh.VertexSubmesh;
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++) values[i] = Mathf.Max(0, submesh[i]) / (float)last;
            return values;
        }

        /// <summary>
        /// A channel the mesh carries: a colour component (RGB reads R, as VertexChannels does; 1 where the mesh has
        /// no colours) or a UV component (0 where the mesh lacks the set).
        /// </summary>
        public static float[] Channel(VertexPaintMesh mesh, AOTargetChannel channel)
        {
            var values = new float[mesh.VertexCount];
            if (VertexChannels.IsColor(channel))
            {
                int comp = Mathf.Max(0, VertexChannels.ColorComponent(channel));
                for (int i = 0; i < values.Length; i++) values[i] = mesh.colors != null ? mesh.colors[i][comp] : 1f;
                return values;
            }
            int set = VertexChannels.UvChannel(channel), xy = VertexChannels.UvComponent(channel);
            var uv = set >= 0 && set < mesh.uvs.Length ? mesh.uvs[set] : null;
            for (int i = 0; i < values.Length; i++) values[i] = uv != null ? (xy == 0 ? uv[i].x : uv[i].y) : 0f;
            return values;
        }

        /// <summary>How much the normal faces <paramref name="direction"/>: 0 away, ½ across (and where there are no normals), 1 towards.</summary>
        public static float[] Facing(VertexPaintMesh mesh, Vector3 direction)
        {
            var dir = Direction(direction);
            var values = new float[mesh.VertexCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = mesh.normals != null ? Vector3.Dot(mesh.normals[i], dir) * 0.5f + 0.5f : 0.5f;
            return values;
        }

        /// <summary>A field's description evaluated on a mesh of the model, shaped.</summary>
        public static float[] Of(VertexColorField field, VertexPaintModel model, VertexPaintMesh mesh)
        {
            float[] values;
            switch (field.kind)
            {
                case VertexColorFieldKind.Radial: values = Radial(model, mesh, field.center, field.direction); break;
                case VertexColorFieldKind.Spherical: values = Spherical(model, mesh, field.center); break;
                case VertexColorFieldKind.Noise: values = Noise(mesh, field.frequency, field.octaves, field.roughness, field.seed); break;
                case VertexColorFieldKind.Element: values = Element(mesh, field.seed); break;
                case VertexColorFieldKind.Submesh: values = Submesh(mesh); break;
                case VertexColorFieldKind.Channel: values = Channel(mesh, field.channel); break;
                case VertexColorFieldKind.Facing: values = Facing(mesh, field.direction); break;
                default: values = Linear(model, mesh, field.direction); break;
            }
            Shape(field, values);
            return values;
        }

        // ── shape ──

        /// <summary>Shapes every value in place (see <see cref="Shape(VertexColorField, float)"/>).</summary>
        public static void Shape(VertexColorField field, float[] values)
        {
            for (int i = 0; i < values.Length; i++) values[i] = Shape(field, values[i]);
        }

        /// <summary>Remap [inMin, inMax] to 0..1, repeat with the wrap, cut into a step or a window, invert.</summary>
        public static float Shape(VertexColorField f, float raw)
        {
            float t = Mathf.Abs(f.inMax - f.inMin) > 1e-6f ? (raw - f.inMin) / (f.inMax - f.inMin) : (raw >= f.inMin ? 1f : 0f);
            t *= Mathf.Max(f.repeat, 1e-4f);
            switch (f.wrap)
            {
                case VertexColorWrap.Repeat: t -= Mathf.Floor(t); break;
                case VertexColorWrap.PingPong: t = Mathf.PingPong(t, 1f); break;
                default: t = Mathf.Clamp01(t); break;
            }
            switch (f.cut)
            {
                case VertexColorCut.Step: t = Step(t, f.edge, f.softness); break;
                case VertexColorCut.Window: t = Step(t, f.edge, f.softness) * (1f - Step(t, f.edgeHigh, f.softness)); break;
            }
            return f.invert ? 1f - t : t;
        }

        /// <summary>0 below the edge, 1 above it; with softness, a smoothstep over that width centred on the edge.</summary>
        public static float Step(float t, float edge, float softness)
        {
            if (softness <= 0f) return t >= edge ? 1f : 0f;
            float x = Mathf.Clamp01((t - (edge - softness * 0.5f)) / softness);
            return x * x * (3f - 2f * x);
        }

        // ── random ──

        /// <summary>A well-mixed 32-bit hash of a key and a seed.</summary>
        public static uint Hash(int key, int seed)
        {
            unchecked
            {
                uint h = (uint)key * 0x9E3779B1u ^ (uint)seed * 0x85EBCA77u;
                h ^= h >> 16; h *= 0x7FEB352Du;
                h ^= h >> 15; h *= 0x846CA68Bu;
                h ^= h >> 16;
                return h;
            }
        }

        /// <summary>The hash as a value in [0, 1).</summary>
        public static float Random01(int key, int seed) => (Hash(key, seed) >> 8) / 16777216f;

        static Vector3 Direction(Vector3 d) => d.sqrMagnitude > 1e-12f ? d.normalized : Vector3.up;

        static float AxisDistance(Vector3 p, Vector3 center, Vector3 dir)
        {
            var d = p - center;
            return (d - Vector3.Dot(d, dir) * dir).magnitude;
        }

        static readonly Vector3[] UnitCorners =
        {
            new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0),
            new Vector3(0, 0, 1), new Vector3(1, 0, 1), new Vector3(0, 1, 1), new Vector3(1, 1, 1),
        };

        static Vector3 SeedOffset(int seed)
            => seed == 0 ? Vector3.zero : new Vector3(Hash(1, seed) % 10007u, Hash(2, seed) % 10007u, Hash(3, seed) % 10007u) * 0.731f;
    }
}
