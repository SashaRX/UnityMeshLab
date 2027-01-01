using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // Role of geometry in space analysis (spec §9.1). Glass is a barrier for isolation but is told apart for windows.
    internal enum ProbeGeometryClass : byte
    {
        Architecture = 1,
        Glass = 2,
        Furniture = 4,
    }

    // One renderer submesh. Names are hints for reports and filters, never a substitute for shape checks.
    [Serializable]
    internal sealed class ProbeGeometrySource
    {
        public string path;
        // Scene instance identity, captured on the main thread; never used as a serialized key.
        public int rendererId;
        public ProbeGeometryClass kind;
        public string area;
        public string group;
        public Bounds groupBounds;
        // Oriented box of the object in its own axes (upright objects only; otherwise world axes). For furniture candidates.
        public Vector3 groupCenter;
        public Quaternion groupRotation = Quaternion.identity;
        public Vector3 groupExtents;
        public float groupSize;
        public float groupThickness;
        // Volume of the furniture object's body in m³ (ProbeCandidateGenerator.MeasureFurniture), -1 until measured.
        public float groupVolume = -1f;
        // Share of the object's plan taken at seat height (0.25–0.55 m over its bottom): an armchair's seat, a table's legs only.
        public float groupSeatCover;
        public bool architecture;
        public bool transparent;
        // Not baked into the lighting (no Contribute GI static flag): it moves in play, a door that opens. A leaf that moves
        // leaves its opening open for the light; a static one is a wall.
        public bool moves;
        // Part of an object that moves in play by the project's rules (ProbeSceneRules.centreComponents: a network door): a
        // leaf of it opens, and its opening is open. A leaf that is no such object never opens, baked or not: for the light
        // and the probes its opening is a wall (the user's decision, 2026-12-14: "not every door opens"). With no such
        // components named in the rules, a leaf not baked into the lighting is taken to open, as before, but never the shell
        // (architecture): a level whose walls are not baked still has walls.
        public bool opens;
        // Its renderer casts shadows (Cast Shadows not Off). With `moves`, whether it is in a baked sun's shadow.
        public bool castsShadows = true;
        // The material the submesh renders with; null for a submesh past the renderer's materials.
        public Material material;

        // The same submesh filed under another room: the part of it inside a room given by a box (AssignAreas). shell: it is
        // large, static and not glass, so it is taken as the room's shell when the rules did not name it architecture (a room
        // found in the geometry is found by its walls, wherever the scene files them).
        public ProbeGeometrySource WithArea(string room, bool shell = false)
        {
            var copy = (ProbeGeometrySource)MemberwiseClone();
            copy.area = room;
            if (shell && !transparent && !moves && kind != ProbeGeometryClass.Glass)
            {
                copy.kind = ProbeGeometryClass.Architecture;
                copy.architecture = true;
            }
            return copy;
        }
    }

    // Copy of scene geometry taken on the main thread. Building triangles from it is safe on a worker.
    internal sealed class ProbeGeometrySnapshot
    {
        private struct MeshCopy
        {
            public Vector3[] Vertices;
            public int[][] Submeshes;
        }

        private struct Instance
        {
            public int Mesh;
            public Matrix4x4 Matrix;
            public int FirstSource;
            // The box round its vertices in the world, from the first time it is asked for (WorldBounds).
            public Bounds? Box;
        }

        private readonly List<MeshCopy> _meshes = new List<MeshCopy>();
        private readonly List<Instance> _instances = new List<Instance>();
        private readonly List<ProbeGeometrySource> _sources = new List<ProbeGeometrySource>();
        private readonly List<(Bounds bounds, int source)> _boxes = new List<(Bounds bounds, int source)>();
        private long _triangleCount;
        // Rooms given by a box, not by the hierarchy (ProbeRoomFinder's): a triangle under no room whose middle is in one is filed
        // under it, through a copy of its source made by AssignAreas.
        private (string room, ProbeTurnedBox box)[] _areaBoxes;
        // Each box's room, as an index: a room of any shape is given by several boxes, and its copy of a source is one.
        private int[] _areaRooms;
        private int _areaRoomCount;
        // Per room box, the other rooms' boxes inside it (HoldsInside), found once in AssignAreas.
        private int[][] _innerBoxes;
        // The rooms' copies of a source (their indices by room, -1: none); a source no room's box takes a part of has no entry.
        private readonly Dictionary<int, int[]> _areaSources = new Dictionary<int, int[]>();
        // How far a triangle's middle may stand outside a room's box and still be the room's: a floor or a ceiling on its face.
        public const float AreaBoxMargin = .05f;
        // A piece under no room at least this long on some side is a shell piece of a room given by a box (a wall, a floor
        // slab), not furniture.
        public const float ShellMinSize = 2.5f;

        public IReadOnlyList<ProbeGeometrySource> Sources => _sources;
        public long TriangleCount => _triangleCount;

        public int AddMesh(Vector3[] vertices, int[][] submeshes)
        {
            _meshes.Add(new MeshCopy { Vertices = vertices, Submeshes = submeshes });
            return _meshes.Count - 1;
        }

        public void AddInstance(int mesh, Matrix4x4 matrix, IReadOnlyList<ProbeGeometrySource> submeshSources)
        {
            var copy = _meshes[mesh];
            if (submeshSources.Count != copy.Submeshes.Length)
                throw new ArgumentException($"Expected {copy.Submeshes.Length} submesh sources, got {submeshSources.Count}.");

            _instances.Add(new Instance { Mesh = mesh, Matrix = matrix, FirstSource = _sources.Count });
            _sources.AddRange(submeshSources);
            foreach (var indices in copy.Submeshes)
                _triangleCount += indices.Length / 3;
        }

        // A world-space box standing in for an object (12 triangles, outward normals).
        public void AddBox(Bounds bounds, ProbeGeometrySource source)
        {
            _sources.Add(source);
            _boxes.Add((bounds, _sources.Count - 1));
            _triangleCount += 12;
        }

        public int BoxCount => _boxes.Count;

        // Rooms given by boxes, a room by as many as its shape takes (a name given more than once): the geometry under no room
        // that reaches into one is filed under it, triangle by triangle, when the triangles are built; a triangle in two rooms'
        // boxes (by a wall between them) goes to the room it is deepest in. After the geometry is added, before the triangles are
        // built (the sources' copies are made here, so building them changes nothing); plain data, safe on a worker.
        public void AssignAreas(IReadOnlyList<(string room, ProbeTurnedBox box)> rooms)
        {
            _areaSources.Clear();
            _areaBoxes = null;
            _areaRooms = null;
            _innerBoxes = null;
            if (rooms == null || rooms.Count == 0)
                return;
            _areaBoxes = new (string room, ProbeTurnedBox box)[rooms.Count];
            _areaRooms = new int[rooms.Count];
            var roomIndex = new Dictionary<string, int>();
            for (int i = 0; i < rooms.Count; i++)
            {
                _areaBoxes[i] = (rooms[i].room, rooms[i].box.Grown(AreaBoxMargin));
                if (!roomIndex.TryGetValue(rooms[i].room, out int room))
                    roomIndex.Add(rooms[i].room, room = roomIndex.Count);
                _areaRooms[i] = room;
            }
            _areaRoomCount = roomIndex.Count;
            _innerBoxes = new int[rooms.Count][];
            for (int i = 0; i < rooms.Count; i++)
                _innerBoxes[i] = Enumerable.Range(0, rooms.Count)
                    .Where(other => _areaRooms[other] != _areaRooms[i] && HoldsInside(_areaBoxes[i].box, _areaBoxes[other].box)).ToArray();
            for (int i = 0; i < _instances.Count; i++)
            {
                var instance = _instances[i];
                var mesh = _meshes[instance.Mesh];
                var bounds = WorldBounds(i);
                bool shell = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) >= ShellMinSize;
                for (int submesh = 0; submesh < mesh.Submeshes.Length; submesh++)
                    CopyForRooms(instance.FirstSource + submesh, bounds, shell);
            }
            // A box stands in for a small piece of furniture: never a shell.
            foreach (var (bounds, source) in _boxes)
                CopyForRooms(source, bounds, false);
        }

        // A room's shell, wherever the scene files it. The rules name a room's walls by their container (Scene Rules' shell
        // containers); a level that files its walls and floors with the props (Level_Plan's Univer and SovietBuilding rooms
        // under StaticProps) has rooms with no architecture, and the calculation of such a room has nothing to stand on. A room
        // found in the geometry is found by its walls, and a named room is given its shell the same way, by what the pieces are:
        // first its own large static pieces (OwnShells), then, for a room still bare, the large static pieces under no room
        // that make its box (BareRooms). After the geometry is added, before AssignAreas; plain data, safe on a worker.

        // A static opaque piece at least this long on some side is a wall or a slab, not furniture (as ShellMinSize for a room
        // given by a box). The rooms of `rooms` with no architecture of their own get theirs: every such piece filed under the
        // room is taken as its shell. Answers the rooms given a shell so.
        public List<string> OwnShells(IEnumerable<string> rooms)
        {
            var shelled = Shelled();
            var wanted = new HashSet<string>(rooms.Where(room => room != null && !shelled.Contains(room)));
            var given = new HashSet<string>();
            if (wanted.Count == 0)
                return new List<string>();
            for (int i = 0; i < _instances.Count; i++)
            {
                var instance = _instances[i];
                var mesh = _meshes[instance.Mesh];
                var bounds = WorldBounds(i);
                if (Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) < ShellMinSize)
                    continue;
                for (int submesh = 0; submesh < mesh.Submeshes.Length; submesh++)
                {
                    int index = instance.FirstSource + submesh;
                    var source = _sources[index];
                    if (source.area == null || !wanted.Contains(source.area))
                        continue;
                    var shell = source.WithArea(source.area, true);
                    if (shell.kind != ProbeGeometryClass.Architecture)
                        continue;
                    _sources[index] = shell;
                    given.Add(source.area);
                }
            }
            return given.OrderBy(room => room, StringComparer.Ordinal).ToList();
        }

        // A room the rules name whose shell is filed beside it, not under it (Level_Plan's Area_Service: the garage's props under
        // the room, its walls one model next to it under the same parent; a roof whose slab is the building's): the room has no
        // architecture of its own, and large static pieces under no room make its box. A piece is the room's when its box holds
        // at least HandOverShare of the room's box and is at most HandOverTimes its volume (one model round the room: no
        // mountain, no road), or when at least half of it stands in the room's box grown by HandOverReach (a wall or a slab of
        // the room, the building's shell cut into pieces); the room takes them when together they span at least HandOverShare
        // of its box. Each such room with its box grown round those pieces, for AssignAreas to file them under it as its shell.
        public List<(string room, ProbeTurnedBox box)> BareRooms(IEnumerable<(string room, ProbeTurnedBox box)> rooms)
        {
            var bare = new List<(string room, ProbeTurnedBox box)>();
            var shelled = Shelled();
            // A turned box is a found room's, found by its walls: never bare.
            var wanted = rooms.Where(room => !room.box.Turned && !shelled.Contains(room.room) && room.box.Volume > 0f)
                .Select(room => (room.room, box: room.box.Bounds)).ToList();
            if (wanted.Count == 0)
                return bare;
            var pieces = new List<Bounds>();
            for (int i = 0; i < _instances.Count; i++)
            {
                var instance = _instances[i];
                var mesh = _meshes[instance.Mesh];
                bool free = true;
                for (int submesh = 0; submesh < mesh.Submeshes.Length && free; submesh++)
                {
                    var source = _sources[instance.FirstSource + submesh];
                    free = source.area == null && !source.moves && !source.transparent && source.kind != ProbeGeometryClass.Glass;
                }
                if (!free)
                    continue;
                var bounds = WorldBounds(i);
                if (Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) >= ShellMinSize)
                    pieces.Add(bounds);
            }
            foreach (var (room, box) in wanted)
            {
                var reach = box;
                reach.Expand(HandOverReach * 2f);
                var taken = new List<Bounds>();
                foreach (var piece in pieces)
                {
                    float volume = Volume(piece);
                    bool round = volume <= HandOverTimes * Volume(box) && Overlap(box, piece) >= HandOverShare * Volume(box);
                    // A flat piece (a wall, a slab) has no volume: by its box grown by the reach, so a wall on the box's face counts.
                    var solid = piece;
                    solid.Expand(HandOverReach);
                    bool part = Overlap(reach, solid) >= .5f * Volume(solid);
                    if (round || part)
                        taken.Add(piece);
                }
                if (taken.Count == 0)
                    continue;
                var span = taken[0];
                foreach (var piece in taken)
                    span.Encapsulate(piece);
                if (Overlap(box, span) < HandOverShare * Volume(box))
                    continue;
                var grown = box;
                grown.Encapsulate(span);
                bare.Add((room, grown));
            }
            return bare;
        }

        // Whether some of the rooms have no architecture of their own: only then is there a shell to look for (OwnShells, BareRooms).
        public bool AnyWithoutShell(IEnumerable<string> rooms)
        {
            var shelled = Shelled();
            return rooms.Any(room => !shelled.Contains(room));
        }

        private HashSet<string> Shelled() => new HashSet<string>(_sources
            .Where(source => source.kind == ProbeGeometryClass.Architecture && source.area != null).Select(source => source.area));

        // How far past a bare room's box a piece of its shell may stand: a wall's thickness and a facade's reveal.
        public const float HandOverReach = .5f;

        // A piece's box holds at least this share of the room's box and is at most this many times its volume.
        public const float HandOverShare = .8f, HandOverTimes = 8f;

        private static float Volume(Bounds box) => Mathf.Max(0f, box.size.x) * Mathf.Max(0f, box.size.y) * Mathf.Max(0f, box.size.z);

        private static float Overlap(Bounds a, Bounds b)
        {
            var min = Vector3.Max(a.min, b.min);
            var max = Vector3.Min(a.max, b.max);
            return Volume(new Bounds((min + max) * .5f, max - min));
        }

        private void CopyForRooms(int source, Bounds bounds, bool shell)
        {
            if (_sources[source].area != null)
                return;
            for (int box = 0; box < _areaBoxes.Length; box++)
            {
                int room = _areaRooms[box];
                if (!_areaBoxes[box].box.Intersects(bounds))
                    continue;
                if (!_areaSources.TryGetValue(source, out var copies))
                    _areaSources[source] = copies = Enumerable.Repeat(-1, _areaRoomCount).ToArray();
                if (copies[room] >= 0)
                    continue;
                _sources.Add(_sources[source].WithArea(_areaBoxes[box].room, shell));
                copies[room] = _sources.Count - 1;
            }
        }

        // The box round an instance's vertices in the world, worked out once: up to three questions of a room's read ask for it.
        // Tighter than the renderer's bounds where the object is turned, and the sizes and shares above are held against it.
        private Bounds WorldBounds(int index)
        {
            var instance = _instances[index];
            if (instance.Box == null)
            {
                instance.Box = WorldBounds(_meshes[instance.Mesh].Vertices, instance.Matrix);
                _instances[index] = instance;
            }
            return instance.Box.Value;
        }

        private static Bounds WorldBounds(Vector3[] vertices, Matrix4x4 matrix)
        {
            if (vertices.Length == 0)
                return new Bounds(matrix.MultiplyPoint3x4(Vector3.zero), Vector3.zero);
            var bounds = new Bounds(matrix.MultiplyPoint3x4(vertices[0]), Vector3.zero);
            foreach (var vertex in vertices)
                bounds.Encapsulate(matrix.MultiplyPoint3x4(vertex));
            return bounds;
        }

        // How far a point inside a box is from its nearest side. A floor or a ceiling lies a margin from the bottom or the top of
        // every room's box: up and down count that much less, so a floor by a wall goes by the walls.
        private const float FloorAllowance = .5f;

        private static float Depth(ProbeTurnedBox box, Vector3 point)
        {
            var local = box.Local(point);
            var min = local + box.Extents;
            var max = box.Extents - local;
            float across = Mathf.Min(Mathf.Min(min.x, max.x), Mathf.Min(min.z, max.z));
            return Mathf.Min(across, Mathf.Min(min.y, max.y) + FloorAllowance);
        }

        // The source a triangle under no room is filed under: the copy of the room whose box it is deepest in; at equal depth
        // (a piece in the middle of a wall), the room whose name comes first, whatever order the rooms were given in. A box that
        // holds the whole of another room's box holding the point too (a closet drawn inside a hall's box) gives way to it: the
        // shared part is the inner room's, however much deeper the point stands in the outer box.
        // copies: the rooms' copies of the source (_areaSources); null: no room takes a part of it.
        private int AreaSource(int source, int[] copies, Vector3 middle, out int filedRoom)
        {
            filedRoom = -1;
            if (copies == null)
                return source;
            int best = source;
            float bestDepth = float.MinValue;
            for (int box = 0; box < _areaBoxes.Length; box++)
            {
                var bounds = _areaBoxes[box].box;
                int room = _areaRooms[box];
                int copy = copies[room];
                if (copy < 0 || !bounds.Contains(middle) || HoldsInner(box, copies, middle))
                    continue;
                float depth = Depth(bounds, middle);
                if (depth > bestDepth + DepthTie
                    || depth > bestDepth - DepthTie && string.CompareOrdinal(_areaBoxes[box].room, _sources[best].area) < 0)
                {
                    best = copy;
                    bestDepth = Mathf.Max(depth, bestDepth);
                    filedRoom = room;
                }
            }
            return best;
        }

        private const float DepthTie = 1e-4f;

        // Whether another room's box holding the point lies inside this box.
        private bool HoldsInner(int box, int[] copies, Vector3 middle)
        {
            foreach (int other in _innerBoxes[box])
            {
                if (copies[_areaRooms[other]] >= 0 && _areaBoxes[other].box.Contains(middle))
                    return true;
            }
            return false;
        }

        // Whether `inner` lies inside `outer` and is the smaller of the two: equal boxes hold each other, and neither gives way.
        internal static bool HoldsInside(Bounds outer, Bounds inner)
        {
            var min = inner.min - outer.min;
            var max = outer.max - inner.max;
            return Mathf.Min(Mathf.Min(min.x, min.y), min.z) >= -InsideTolerance && Mathf.Min(Mathf.Min(max.x, max.y), max.z) >= -InsideTolerance
                && Volume(inner) < InsideVolume * Volume(outer);
        }

        // The same for turned boxes: every corner of `inner` in `outer`, within the tolerance.
        internal static bool HoldsInside(ProbeTurnedBox outer, ProbeTurnedBox inner)
        {
            if (!outer.Turned && !inner.Turned)
                return HoldsInside(new Bounds(outer.center, outer.size), new Bounds(inner.center, inner.size));
            if (inner.Volume >= InsideVolume * outer.Volume)
                return false;
            var half = outer.Extents + Vector3.one * InsideTolerance;
            float bottom = inner.center.y - inner.size.y * .5f, top = inner.center.y + inner.size.y * .5f;
            foreach (float y in new[] { bottom, top })
                foreach (var corner in inner.Footprint(y))
                {
                    var local = outer.Local(corner);
                    if (Mathf.Abs(local.x) > half.x || Mathf.Abs(local.y) > half.y || Mathf.Abs(local.z) > half.z)
                        return false;
                }
            return true;
        }

        // How far a box may stick out of another and still be inside it (an author's box drawn to the outer wall's face), and how
        // much smaller it must be to be the inner one.
        internal const float InsideTolerance = .05f;
        internal const float InsideVolume = .9f;

        // A large piece (a floor slab, a ceiling) reaching from the room its middle is in into another room, past the walls
        // between (ShareInset in from that room's boxes): no room is filed the whole of it, or the box it would give the room
        // reaches next door, and no room is left without its floor because the slab's middle stands next door. The piece stays
        // whole under no room (it still blocks), and each room it reaches is filed the part of it in each of its boxes.
        private const float ShareInset = .5f;

        // Whether a piece reaches into another room's boxes than the one it is filed under (-1: none), past the walls.
        private bool ReachesOtherRoom(int[] copies, int filedRoom, Vector3 a, Vector3 b, Vector3 c)
        {
            if (copies == null)
                return false;
            // A piece inside one of its own room's boxes is that room's, whatever other box holds it too. A piece whose middle
            // is in no room (a slab under a U, its middle between the arms) is shared out to every room it reaches.
            for (int box = 0; box < _areaBoxes.Length; box++)
            {
                var own = _areaBoxes[box].box;
                if (_areaRooms[box] == filedRoom && own.Contains(a) && own.Contains(b) && own.Contains(c))
                    return false;
            }
            for (int box = 0; box < _areaBoxes.Length; box++)
                if (_areaRooms[box] != filedRoom && copies[_areaRooms[box]] >= 0 && Overlaps(box, a, b, c))
                    return true;
            return false;
        }

        // In the box's own frame: a turned box (a found room at a slant) cuts along its own sides.
        private bool Overlaps(int box, Vector3 a, Vector3 b, Vector3 c)
        {
            var frame = _areaBoxes[box].box;
            var half = frame.Extents;
            var clip = new Vector4(-half.x + ShareInset, half.x - ShareInset, -half.z + ShareInset, half.z - ShareInset);
            if (clip.x >= clip.y || clip.z >= clip.w)
                return false;
            Vector3 la = frame.Local(a), lb = frame.Local(b), lc = frame.Local(c);
            if (Mathf.Max(la.y, Mathf.Max(lb.y, lc.y)) < -half.y || Mathf.Min(la.y, Mathf.Min(lb.y, lc.y)) > half.y)
                return false;
            return ClipY(ClipXZ(new List<Vector3> { la, lb, lc }, clip), -half.y, half.y).Count >= 3;
        }

        // The parts of a large piece in each room's boxes, filed under the rooms (where two boxes overlap, by a wall or where
        // one room's boxes meet, the part is in both).
        private void AddParts(List<ProbeTriangle> result, int[] copies, Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
        {
            for (int box = 0; box < _areaBoxes.Length; box++)
            {
                int copy = copies[_areaRooms[box]];
                if (copy < 0)
                    continue;
                // In the box's own frame, back to the world after the cut.
                var frame = _areaBoxes[box].box;
                var half = frame.Extents;
                Vector3 la = frame.Local(a), lb = frame.Local(b), lc = frame.Local(c);
                float minY = Mathf.Min(la.y, Mathf.Min(lb.y, lc.y)), maxY = Mathf.Max(la.y, Mathf.Max(lb.y, lc.y));
                if (maxY < -half.y || minY > half.y)
                    continue;
                // Cut to the box up and down too: a piece through two storeys gives each room only its own storey's part.
                var piece = ClipY(ClipXZ(new List<Vector3> { la, lb, lc }, new Vector4(-half.x, half.x, -half.z, half.z)), -half.y, half.y);
                for (int i = 0; i < piece.Count; i++)
                    piece[i] = frame.World(piece[i]);
                for (int i = 1; i + 1 < piece.Count; i++)
                {
                    if (Vector3.Cross(piece[i] - piece[0], piece[i + 1] - piece[0]).sqrMagnitude < 1e-12f)
                        continue;
                    result.Add(new ProbeTriangle(piece[0], piece[i], piece[i + 1], normal, copy, _sources[copy].architecture));
                }
            }
        }

        // A polygon cut to a rectangle of x and z, its heights carried along the cut edges.
        private static List<Vector3> ClipY(List<Vector3> polygon, float y0, float y1)
        {
            if (polygon.Count < 3)
                return polygon;
            return ClipPlane(ClipPlane(polygon, p => p.y - y0), p => y1 - p.y);
        }

        // rect: x from, x to, z from, z to.
        private static List<Vector3> ClipXZ(List<Vector3> polygon, Vector4 rect)
        {
            if (rect.x >= rect.y || rect.z >= rect.w)
                return new List<Vector3>();
            polygon = ClipPlane(polygon, p => p.x - rect.x);
            polygon = ClipPlane(polygon, p => rect.y - p.x);
            polygon = ClipPlane(polygon, p => p.z - rect.z);
            return ClipPlane(polygon, p => rect.w - p.z);
        }

        // The part of a polygon where inside(point) >= 0, the cut edges at the line between.
        private static List<Vector3> ClipPlane(List<Vector3> input, Func<Vector3, float> inside)
        {
            var output = new List<Vector3>(input.Count + 2);
            for (int i = 0; i < input.Count; i++)
            {
                var from = input[i];
                var to = input[(i + 1) % input.Count];
                float d0 = inside(from), d1 = inside(to);
                if (d0 >= 0f)
                    output.Add(from);
                if (d0 >= 0f != d1 >= 0f)
                    output.Add(Vector3.Lerp(from, to, d0 / (d0 - d1)));
            }
            return output;

        }

        // Front-face normals follow Unity's rendering: a mirrored transform flips the winding, so the sign of the determinant flips the normal back.
        public ProbeTriangle[] BuildTriangles(CancellationToken cancel)
        {
            var result = new List<ProbeTriangle>((int)Math.Min(_triangleCount, int.MaxValue));
            foreach (var instance in _instances)
            {
                cancel.ThrowIfCancellationRequested();
                var mesh = _meshes[instance.Mesh];
                var world = new Vector3[mesh.Vertices.Length];
                for (int i = 0; i < world.Length; i++)
                    world[i] = instance.Matrix.MultiplyPoint3x4(mesh.Vertices[i]);

                float side = instance.Matrix.determinant < 0 ? -1f : 1f;
                for (int submesh = 0; submesh < mesh.Submeshes.Length; submesh++)
                {
                    int source = instance.FirstSource + submesh;
                    _areaSources.TryGetValue(source, out var copies);
                    var indices = mesh.Submeshes[submesh];
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        var a = world[indices[i]];
                        var b = world[indices[i + 1]];
                        var c = world[indices[i + 2]];
                        var cross = Vector3.Cross(b - a, c - a);
                        float length = cross.magnitude;
                        if (length < 1e-10f)
                            continue;
                        int filed = AreaSource(source, copies, (a + b + c) / 3f, out int filedRoom);
                        var normal = cross * (side / length);
                        if (ReachesOtherRoom(copies, filedRoom, a, b, c))
                        {
                            result.Add(new ProbeTriangle(a, b, c, normal, source, _sources[source].architecture));
                            AddParts(result, copies, a, b, c, normal);
                        }
                        else
                            result.Add(new ProbeTriangle(a, b, c, normal, filed, _sources[filed].architecture));
                    }
                }
            }
            foreach (var (bounds, source) in _boxes)
            {
                _areaSources.TryGetValue(source, out var copies);
                int filed = AreaSource(source, copies, bounds.center, out _);
                AddBoxTriangles(result, bounds, filed, _sources[filed].architecture);
            }
            return result.ToArray();
        }

        // The corners of each side of a box, a corner's index one bit an axis (x, y, z), wound to look outwards.
        internal static readonly int[][] BoxFaces =
        {
            new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },
            new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 },
            new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 },
        };

        private static void AddBoxTriangles(List<ProbeTriangle> result, Bounds bounds, int source, bool architecture)
        {
            var min = bounds.min; var max = bounds.max;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            foreach (var face in BoxFaces)
            {
                var normal = Vector3.Cross(corners[face[1]] - corners[face[0]], corners[face[2]] - corners[face[0]]).normalized;
                if (Vector3.Dot(normal, (corners[face[0]] + corners[face[2]]) * .5f - bounds.center) < 0f)
                    normal = -normal;
                result.Add(new ProbeTriangle(corners[face[0]], corners[face[1]], corners[face[2]], normal, source, architecture));
                result.Add(new ProbeTriangle(corners[face[0]], corners[face[2]], corners[face[3]], normal, source, architecture));
            }
        }
    }
}
