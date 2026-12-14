using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // A box of a room's shape that may be turned about the world's up axis: a room built at a slant to the world's axes is one
    // box along its own walls, not a staircase of boxes along the world's. yaw: degrees about up, the box's own x axis from the
    // world's x (as Quaternion.Euler(0, yaw, 0) turns it). A box with no yaw is a Bounds, and a Bounds converts to one. Pure
    // data, safe on a worker.
    [Serializable]
    internal struct ProbeTurnedBox : IEquatable<ProbeTurnedBox>
    {
        public Vector3 center;
        public Vector3 size;
        public float yaw;

        public ProbeTurnedBox(Vector3 center, Vector3 size, float yaw = 0f)
        {
            this.center = center;
            this.size = size;
            this.yaw = yaw;
        }

        public static implicit operator ProbeTurnedBox(Bounds bounds) => new ProbeTurnedBox(bounds.center, bounds.size);
        public static implicit operator ProbeTurnedBox(ProbeBox box) => new ProbeTurnedBox(box.Center, box.Size);

        // How far off the world's axes a box must be to be turned at all.
        public const float StraightYaw = .01f;

        public bool Turned => Mathf.Abs(Mathf.DeltaAngle(0f, yaw)) > StraightYaw;
        public Vector3 Extents => size * .5f;
        public float Volume => size.x * size.y * size.z;
        public Quaternion Rotation => Quaternion.Euler(0f, yaw, 0f);
        // From the box's own frame (its middle at zero, its sides along the axes) to the world.
        public Matrix4x4 Matrix => Matrix4x4.TRS(center, Rotation, Vector3.one);

        // A point of the world in the box's own frame.
        public Vector3 Local(Vector3 point) => Turned ? Quaternion.Inverse(Rotation) * (point - center) : point - center;

        // A point of the box's own frame in the world.
        public Vector3 World(Vector3 local) => center + (Turned ? Rotation * local : local);

        // Whether a point stands over or under its footprint, at any height.
        public bool ContainsXZ(Vector3 point)
        {
            var local = Local(point);
            var half = Extents;
            return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.z) <= half.z;
        }

        public bool Contains(Vector3 point)
        {
            var local = Local(point);
            var half = Extents;
            return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
        }

        // The box grown by margin on every side.
        public ProbeTurnedBox Grown(float margin) => new ProbeTurnedBox(center, size + Vector3.one * (margin * 2f), yaw);

        // The world box around it.
        public Bounds Bounds
        {
            get
            {
                if (!Turned)
                    return new Bounds(center, size);
                var half = Extents;
                float cos = Mathf.Abs(Mathf.Cos(yaw * Mathf.Deg2Rad)), sin = Mathf.Abs(Mathf.Sin(yaw * Mathf.Deg2Rad));
                return new Bounds(center, new Vector3((half.x * cos + half.z * sin) * 2f, size.y, (half.x * sin + half.z * cos) * 2f));
            }
        }

        // The four corners of its footprint at height y, in order round it.
        public Vector3[] Footprint(float y)
        {
            var half = Extents;
            var corners = new[]
            {
                World(new Vector3(-half.x, 0f, -half.z)), World(new Vector3(half.x, 0f, -half.z)),
                World(new Vector3(half.x, 0f, half.z)), World(new Vector3(-half.x, 0f, half.z)),
            };
            for (int i = 0; i < corners.Length; i++)
                corners[i].y = y;
            return corners;
        }

        // Whether it shares any volume with a world box: by their heights, then by the four axes their footprints are
        // separated along, if any (the world's two and the box's own two).
        public bool Intersects(Bounds other)
        {
            if (!Turned)
                return new Bounds(center, size).Intersects(other);
            if (center.y - size.y * .5f > other.max.y || center.y + size.y * .5f < other.min.y)
                return false;
            if (!Bounds.Intersects(other))
                return false;
            // Along the box's own axes: the world box's footprint projected onto each.
            float rad = yaw * Mathf.Deg2Rad;
            var axisX = new Vector2(Mathf.Cos(rad), -Mathf.Sin(rad));
            var axisZ = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad));
            var offset = new Vector2(other.center.x - center.x, other.center.z - center.z);
            var otherHalf = other.extents;
            var half = Extents;
            return Overlaps(axisX, half.x) && Overlaps(axisZ, half.z);

            bool Overlaps(Vector2 axis, float own)
            {
                float reach = Mathf.Abs(axis.x) * otherHalf.x + Mathf.Abs(axis.y) * otherHalf.z;
                return Mathf.Abs(Vector2.Dot(offset, axis)) <= own + reach;
            }
        }

        public bool Equals(ProbeTurnedBox other) => center == other.center && size == other.size && yaw.Equals(other.yaw);
        public override bool Equals(object obj) => obj is ProbeTurnedBox other && Equals(other);
        public override int GetHashCode() => (center, size, yaw).GetHashCode();
        public static bool operator ==(ProbeTurnedBox a, ProbeTurnedBox b) => a.Equals(b);
        public static bool operator !=(ProbeTurnedBox a, ProbeTurnedBox b) => !a.Equals(b);
        public override string ToString() => Turned ? $"{center} {size} turned {yaw:0.#}°" : $"{center} {size}";
    }
}
