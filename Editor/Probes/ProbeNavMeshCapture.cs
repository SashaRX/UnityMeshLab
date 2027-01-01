using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.MeshLab
{
    // The baked NavMesh of the open scenes as triangles: where the level's author let agents walk, the seed of the open space's
    // reachability. Without a baked one in the region, one is built from the colliders that stop the player, for the player's
    // size, used and dropped again: the scene and its NavMesh are as they were. Main thread; the triangles are plain data.
    // Unity's AI module is built in but can be switched off in a project: without it there is no NavMesh, and Available says so.
    internal static class ProbeNavMeshCapture
    {
#if MESHLAB_AI_MODULE
        public const bool Available = true;
#else
        public const bool Available = false;
#endif

        // The player as a NavMesh agent: the one the walking is built for when the scene has no NavMesh of its own.
        internal struct Agent
        {
            public float Radius, Height, Climb, Slope;
        }

        // The level's own NavMesh, all of it: Unity's baked one, else the navmesh graphs of the A* Pathfinding Project (a level
        // whose bots walk with it has no Unity NavMesh). Empty when it has neither. source: what it was read from, in words.
        // Unity's NavMesh is of every open scene together: with other scenes open, the scene's own A* graph comes first.
        public static List<ProbeTriangle> CaptureLevel(Scene scene, out string source) => CaptureLevel(scene, out source, null);

        // unwalkable (may be null) takes the parts of the level's NavMesh its author made unwalkable (an A* graph's nodes that
        // are not Walkable), each with the source Unwalkable: no player walks there, so no walk is let into them.
        public static List<ProbeTriangle> CaptureLevel(Scene scene, out string source, List<ProbeTriangle> unwalkable)
        {
            var level = new List<ProbeTriangle>();
            string named = null;
            ProbeHierarchyWalk.Drain(LevelSteps(scene, level, unwalkable, found => named = found, null));
            source = level.Count > 0 ? named : null;
            return level;
        }

        // The whole of the level's NavMesh, wherever it lies.
        private static readonly Bounds Everywhere = new Bounds(Vector3.zero, Vector3.one * 1e7f);

        // CaptureLevel in steps, the triangles into level, what they were read from to source: Unity's triangulation is the one
        // call it is, its triangles are made on a worker, an A* graph is read in the steps of ProbeAstarCapture.Capturing (its
        // cache on a worker). due says when a step's time is up; null: all in one call, on this thread. The read looks at
        // cancel itself and ends by it once its worker has seen it.
        internal static IEnumerator<float> LevelSteps(Scene scene, List<ProbeTriangle> level, List<ProbeTriangle> unwalkable, Action<string> source,
            Func<bool> due, CancellationToken cancel = default)
        {
            // Unity's triangulation is of every open scene together and says no triangle's scene: with others open it is not
            // taken (the run builds the walking from this scene's colliders instead).
            if (SceneManager.sceneCount <= 1)
            {
                var mesh = Triangulate();
                if (due == null)
                    level.AddRange(FromTriangulation(mesh, Everywhere));
                else
                    using (var made = UiJob.Wait("Reading the level's NavMesh", _ => FromTriangulation(mesh, Everywhere), level.AddRange, .2f))
                        while (made.MoveNext())
                            yield return made.Current;
                cancel.ThrowIfCancellationRequested();
                if (level.Count > 0)
                {
                    source("Unity's baked NavMesh");
                    yield break;
                }
            }
            using (var graph = ProbeAstarCapture.Capturing(scene, ProbeAstarCapture.AstarType(), level, unwalkable, source, due, cancel: cancel))
                while (graph.MoveNext())
                    yield return graph.Current;
        }

        // The source of a triangle of the NavMesh its author made unwalkable (CaptureLevel's unwalkable).
        public const int Unwalkable = -1;

        // Triangles touching the region; source is the NavMesh area.
        public static List<ProbeTriangle> Capture(Bounds region) => FromTriangulation(Triangulate(), region);

        /// <summary>
        /// Unity's NavMesh of the open scenes as it stands now: one call, on the main thread, that cannot be split (Unity
        /// gives the triangulation whole). The arrays are a copy: FromTriangulation may read them on a worker.
        /// </summary>
        internal static ProbeNavMeshTriangulation Triangulate()
        {
#if MESHLAB_AI_MODULE
            var mesh = NavMesh.CalculateTriangulation();
            return new ProbeNavMeshTriangulation { vertices = mesh.vertices, indices = mesh.indices, areas = mesh.areas };
#else
            return default;
#endif
        }

        /// <summary>The triangles of a triangulation touching the region, as Capture gives them. Pure data: any thread.</summary>
        internal static List<ProbeTriangle> FromTriangulation(ProbeNavMeshTriangulation mesh, Bounds region)
        {
            var result = new List<ProbeTriangle>();
            if (mesh.vertices == null || mesh.indices == null)
                return result;
            var box = new ProbeBox(region.min, region.max);
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                Vector3 a = mesh.vertices[mesh.indices[i]], b = mesh.vertices[mesh.indices[i + 1]], c = mesh.vertices[mesh.indices[i + 2]];
                var triangle = new ProbeTriangle(a, b, c, Vector3.Cross(b - a, c - a).normalized, mesh.areas != null && i / 3 < mesh.areas.Length ? mesh.areas[i / 3] : 0, false);
                if (triangle.Bounds.Intersects(box))
                    result.Add(triangle);
            }
            return result;
        }

        /// <summary>
        /// What a build added to the NavMesh (ProbeNavMeshBuild's triangulations before and after its data was added), in
        /// the region: Build's answer. Pure data: any thread.
        /// </summary>
        internal static List<ProbeTriangle> Added(ProbeNavMeshTriangulation before, ProbeNavMeshTriangulation after, Bounds region) =>
            WithoutExisting(FromTriangulation(after, region), FromTriangulation(before, region));

        // A NavMesh of the region built from the scene's colliders that stop the player (not the hand-placed probes' root, not
        // an excluded area's, not one walls turns down: an open door), for the agent; its triangles, the built data dropped
        // before this returns. Empty without the AI module or when nothing is walkable.
        // also: other open scenes whose colliders in the region stop the walk too (a building of one scene standing on the
        // ground of another), each read with its own reference root.
        public static List<ProbeTriangle> Build(Scene scene, Bounds region, ProbeSceneRules rules, Agent agent, Func<Collider, bool> walls = null,
            IReadOnlyList<Scene> also = null)
        {
            using (var build = new ProbeNavMeshBuild(scene, region, rules, agent, walls, also, inSteps: false))
            {
                ProbeHierarchyWalk.Drain(build.Run(null));
                return build.Built ? Added(build.Before, build.After, region) : new List<ProbeTriangle>();
            }
        }

        // A multiset difference: two data objects can contain identical triangles, and the built copy must survive. Match
        // exact positions and area (Vector3.Equals, not its approximate ==), independent of vertex indices or winding.
        internal static List<ProbeTriangle> WithoutExisting(List<ProbeTriangle> triangles, List<ProbeTriangle> existing)
        {
            if (existing.Count == 0) return triangles;
            var counts = new Dictionary<(Vector3, Vector3, Vector3, int), int>();
            foreach (var triangle in existing)
            {
                var key = TriangleKey(triangle);
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
            }
            var result = new List<ProbeTriangle>();
            foreach (var triangle in triangles)
            {
                var key = TriangleKey(triangle);
                if (counts.TryGetValue(key, out int count) && count > 0)
                    counts[key] = count - 1;
                else
                    result.Add(triangle);
            }
            return result;
        }

        static (Vector3, Vector3, Vector3, int) TriangleKey(ProbeTriangle triangle)
        {
            var a = triangle.a;
            var b = triangle.b;
            var c = triangle.c;
            if (Compare(a, b) > 0) (a, b) = (b, a);
            if (Compare(b, c) > 0) (b, c) = (c, b);
            if (Compare(a, b) > 0) (a, b) = (b, a);
            return (a, b, c, triangle.source);
        }

        static int Compare(Vector3 a, Vector3 b)
        {
            int x = a.x.CompareTo(b.x);
            if (x != 0) return x;
            int y = a.y.CompareTo(b.y);
            return y != 0 ? y : a.z.CompareTo(b.z);
        }

#if MESHLAB_AI_MODULE
        // A collider as the NavMesh builder takes it; null for a kind it does not (a wheel, a terrain is read as its own).
        internal static NavMeshBuildSource? Source(Collider collider)
        {
            var transform = collider.transform;
            var source = new NavMeshBuildSource { area = 0, component = collider };
            switch (collider)
            {
                case BoxCollider box:
                    source.shape = NavMeshBuildSourceShape.Box;
                    source.size = box.size;
                    source.transform = transform.localToWorldMatrix * Matrix4x4.Translate(box.center);
                    return source;
                case SphereCollider sphere:
                    source.shape = NavMeshBuildSourceShape.Sphere;
                    source.size = Vector3.one * sphere.radius * 2f;
                    source.transform = transform.localToWorldMatrix * Matrix4x4.Translate(sphere.center);
                    return source;
                case CapsuleCollider capsule:
                    source.shape = NavMeshBuildSourceShape.Capsule;
                    source.size = new Vector3(capsule.radius * 2f, capsule.height, capsule.radius * 2f);
                    // The builder's capsule stands along y.
                    var turn = capsule.direction == 0 ? Quaternion.Euler(0f, 0f, 90f) : capsule.direction == 2 ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
                    source.transform = transform.localToWorldMatrix * Matrix4x4.TRS(capsule.center, turn, Vector3.one);
                    return source;
                case MeshCollider mesh when mesh.sharedMesh != null && mesh.convex:
                    // As ProbeColliderCapture reads it: the box of its mesh.
                    var bounds = mesh.sharedMesh.bounds;
                    source.shape = NavMeshBuildSourceShape.Box;
                    source.size = bounds.size;
                    source.transform = transform.localToWorldMatrix * Matrix4x4.Translate(bounds.center);
                    return source;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    source.shape = NavMeshBuildSourceShape.Mesh;
                    source.sourceObject = mesh.sharedMesh;
                    source.transform = transform.localToWorldMatrix;
                    return source;
                case TerrainCollider terrain when terrain.terrainData != null:
                    source.shape = NavMeshBuildSourceShape.Terrain;
                    source.sourceObject = terrain.terrainData;
                    source.transform = Matrix4x4.TRS(transform.position, Quaternion.identity, Vector3.one);
                    return source;
                default:
                    return null;
            }
        }
#endif

        // The pieces of a NavMesh joined by shared corners, each with its area; a piece smaller than this share of the largest is
        // dropped: a NavMesh built from every collider also covers the roof of a kiosk, the top of a wall, a ledge no one gets
        // to. 0 keeps every piece. Pure data.
        // maxRaise: a piece other than the largest whose lowest point is more than this over the largest piece's highest point
        // near it (or anywhere, when none of it is near) is dropped too, whatever its size: a roof, a wall top, the top of an
        // invisible bound of the level. 0: no height limit.
        // How far around a piece the ground's height is looked at, metres.
        private const float NearGround = 20f;

        public static List<ProbeTriangle> KeepGround(List<ProbeTriangle> triangles, float share, out int dropped, float maxRaise = 0f,
            System.Threading.CancellationToken cancel = default)
        {
            dropped = 0;
            if (share <= 0f && maxRaise <= 0f || triangles.Count == 0)
                return triangles;
            var corners = new Dictionary<Vector3Int, int>(GridKeyComparer.Cell3);
            var pieces = new DisjointSet(triangles.Count);
            for (int i = 0; i < triangles.Count; i++)
            {
                foreach (var corner in new[] { triangles[i].a, triangles[i].b, triangles[i].c })
                {
                    // Corners closer than a centimetre are one: the builder's tiles meet at the same points.
                    var key = Vector3Int.RoundToInt(corner * 100f);
                    if (corners.TryGetValue(key, out int other))
                        pieces.Union(i, other);
                    else
                        corners.Add(key, i);
                }
            }
            var labels = pieces.Labels(out int count);
            var area = new float[count];
            var low = Enumerable.Repeat(float.PositiveInfinity, count).ToArray();
            var box = new ProbeBox[count];
            var boxed = new bool[count];
            for (int i = 0; i < triangles.Count; i++)
            {
                int label = labels[i];
                area[label] += triangles[i].Area;
                var bounds = triangles[i].Bounds;
                low[label] = Mathf.Min(low[label], bounds.min.y);
                if (boxed[label]) box[label].Add(bounds);
                else { box[label] = bounds; boxed[label] = true; }
            }
            int ground = System.Array.IndexOf(area, area.Max());
            float least = area[ground] * Mathf.Max(0f, share);
            var raised = new bool[count];
            if (maxRaise > 0f)
            {
                var groundBoxes = triangles.Where((_, i) => labels[i] == ground).Select(triangle => triangle.Bounds).ToArray();
                float groundTop = groundBoxes.Max(bounds => bounds.max.y);
                for (int piece = 0; piece < count; piece++)
                {
                    cancel.ThrowIfCancellationRequested();
                    // A piece its area drops needs no look at its height: most are, thousands of box tops and ledges to a
                    // ground of tens of thousands of triangles.
                    if (piece == ground || area[piece] < least)
                        continue;
                    // The ground's highest point under and around the piece: a hillside street rises, a roof stands over it.
                    var around = box[piece];
                    float near = float.NegativeInfinity;
                    foreach (var bounds in groundBoxes)
                    {
                        if (bounds.max.x >= around.min.x - NearGround && bounds.min.x <= around.max.x + NearGround
                            && bounds.max.z >= around.min.z - NearGround && bounds.min.z <= around.max.z + NearGround)
                            near = Mathf.Max(near, bounds.max.y);
                    }
                    raised[piece] = low[piece] - (float.IsNegativeInfinity(near) ? groundTop : near) > maxRaise;
                }
            }
            var kept = new List<ProbeTriangle>();
            for (int i = 0; i < triangles.Count; i++)
            {
                if (area[labels[i]] >= least && !raised[labels[i]])
                    kept.Add(triangles[i]);
            }
            dropped = Enumerable.Range(0, count).Count(piece => area[piece] < least || raised[piece]);
            return kept;
        }

        // The agent for an open space's settings: the player's height, step and slope, a thin body so the ground by a wall is in.
        public static Agent AgentFor(ProbeOutdoorSettings settings) => new Agent
        {
            Radius = settings.AgentRadius,
            Height = settings.PoseHeight,
            Climb = settings.StepHeight,
            Slope = Mathf.Min(settings.MaxSlope, 60f),
        };
    }

    // The navmesh graphs (Recast, Navmesh) of the A* Pathfinding Project in a scene, read by reflection: Mesh Lab does not depend
    // on it. The graphs as the editor has them loaded; when none of them has nodes, they are loaded from the AstarPath's cache
    // (file_cachedStartup), as the game loads them at start. Walkable nodes; the others go to unwalkable when it is given.
    internal static class ProbeAstarCapture
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.Instance;

        /// <summary>The A* Pathfinding Project's AstarPath type in the loaded assemblies; null without it.</summary>
        internal static Type AstarType() =>
            // AstarPath is global in A* 4 and 5; a version that puts it under Pathfinding is found too.
            AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("AstarPath", false) ?? assembly.GetType("Pathfinding.AstarPath", false)).FirstOrDefault(found => found != null);

        public static List<ProbeTriangle> Capture(Scene scene, out string source, List<ProbeTriangle> unwalkable = null) =>
            Capture(scene, AstarType(), out source, unwalkable);

        internal static List<ProbeTriangle> Capture(Scene scene, Type type, out string source, List<ProbeTriangle> unwalkable = null)
        {
            var result = new List<ProbeTriangle>();
            string found = null;
            ProbeHierarchyWalk.Drain(Capturing(scene, type, result, unwalkable, named => found = named, null));
            source = found;
            return result;
        }

        /// <summary>
        /// Capture in steps: the walkable triangles into result, the others into unwalkable (when given), the source's
        /// words to source (not called when the scene has no graph). A step is yielded whenever due says so. Main thread for
        /// the editor's graphs. When the editor has no graph with nodes, the AstarPath's cache (file_cachedStartup) is read
        /// from its bytes by ProbeAstarCache, on a worker when in steps (due given), the editor's graphs left as they are;
        /// only a cache of a layout that reader does not know is loaded by A* itself (AstarData.LoadFromCache, one call).
        /// stage, when given, names each part as it begins (for a caller's timings); worker gets the milliseconds a part
        /// spent on a worker.
        /// </summary>
        internal static IEnumerator<float> Capturing(Scene scene, Type type, List<ProbeTriangle> result, List<ProbeTriangle> unwalkable,
            Action<string> source, Func<bool> due, Action<string> stage = null, Action<double> worker = null,
            CancellationToken cancel = default)
        {
            if (type == null)
                yield break;
            // The first AstarPath under the roots, as GetComponentsInChildren finds them, the hierarchy walked a few objects a step.
            Component astar = null;
            var find = ProbeHierarchyWalk.Objects(scene.GetRootGameObjects(), false, go =>
            {
                var found = go.GetComponent(type);
                if (found == null || found.gameObject.scene != scene) return false;
                astar = found;
                return true;
            }, due);
            using (find)
                while (find.MoveNext())
                {
                    yield return 0f;
                    cancel.ThrowIfCancellationRequested();
                }
            var data = astar != null ? Member(astar, "data") : null;
            if (data == null)
                yield break;
            // Named now: the component may be gone by the last step.
            string named = $"the A* Pathfinding graph of {astar.name}";
            if (!HasNodes(data) && Member(data, "file_cachedStartup") is UnityEngine.Object cache && cache != null)
            {
                // TextAsset.bytes: a copy of the asset's bytes, main thread.
                var bytes = Member(cache, "bytes") as byte[];
                ProbeAstarCache.Graphs read = null;
                if (bytes != null && bytes.Length > 0)
                {
                    stage?.Invoke("A* graph: its cache read (on a worker)");
                    double took = 0;
                    ProbeAstarCache.Graphs Timed(CancellationToken token)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        try { return ProbeAstarCache.Read(bytes, token); }
                        finally { took = clock.Elapsed.TotalMilliseconds; }
                    }
                    if (due == null)
                        read = Timed(cancel);
                    else
                    {
                        // The frames go back to the editor while it runs; a read given up cancels it.
                        var wait = UiJob.Wait("Reading the A* graph's cache", token =>
                        {
                            using (var both = CancellationTokenSource.CreateLinkedTokenSource(token, cancel))
                                return Timed(both.Token);
                        }, graphs => read = graphs, 0f);
                        using (wait)
                            while (wait.MoveNext()) yield return wait.Current;
                    }
                    worker?.Invoke(took);
                }
                if (read != null)
                {
                    result.AddRange(read.walkable);
                    unwalkable?.AddRange(read.unwalkable);
                    if (read.silent > 0 && unwalkable != null)
                        named += read.silent == 1 ? " (a graph with no walkable node left out)" : $" ({read.silent} graphs with no walkable node left out)";
                    source?.Invoke(named + " (its cache)");
                    yield break;
                }
                // A layout ProbeAstarCache does not know: A* loads it into the editor, one call that cannot be split.
                stage?.Invoke("A* graph: its cache loaded by A* (one call)");
                data.GetType().GetMethod("LoadFromCache", Members, null, Type.EmptyTypes, null)?.Invoke(data, null);
                yield return 0f;
                stage?.Invoke("A* graph: read");
            }
            var tiles = Tiles(data).ToList();
            // A graph with no walkable node at all (one switched off by making every node unwalkable, a graph left over beside
            // the bots' own) says nothing of where anyone walks: its nodes are not taken as the author's unwalkable part, which
            // would close the floors another graph walks. Its nodes looked at a few a step.
            var walking = new HashSet<object>();
            for (int t = 0; t < tiles.Count; t++)
            {
                if (walking.Contains(tiles[t].graph)) continue;
                var nodes = Nodes(tiles[t].tile);
                for (int n = 0; n < nodes.Length; n++)
                {
                    if (Walkable(nodes.GetValue(n)))
                    {
                        walking.Add(tiles[t].graph);
                        break;
                    }
                    if (due == null || !due()) continue;
                    yield return 0f;
                    cancel.ThrowIfCancellationRequested();
                }
            }
            int silent = tiles.Select(tile => tile.graph).Distinct().Count(graph => !walking.Contains(graph));
            for (int t = 0; t < tiles.Count; t++)
            {
                var nodes = Nodes(tiles[t].tile);
                var into = walking.Contains(tiles[t].graph) ? unwalkable : null;
                for (int n = 0; n < nodes.Length; n++)
                {
                    Add(nodes.GetValue(n), result, into);
                    if (due == null || !due()) continue;
                    yield return (t + n / (float)Math.Max(1, nodes.Length)) / tiles.Count;
                    cancel.ThrowIfCancellationRequested();
                }
            }
            if (silent > 0 && unwalkable != null)
                named += silent == 1 ? " (a graph with no walkable node left out)" : $" ({silent} graphs with no walkable node left out)";
            source?.Invoke(named);
        }

        // A field's or property's reader, by the owner's type and the member's name: looked up once, not per node.
        private static readonly Dictionary<(Type, string), Func<object, object>> readers = new Dictionary<(Type, string), Func<object, object>>();

        private static object Member(object owner, string name)
        {
            var type = owner.GetType();
            if (!readers.TryGetValue((type, name), out var read))
            {
                var field = type.GetField(name, Members);
                var property = field == null ? type.GetProperty(name, Members) : null;
                if (field != null) read = field.GetValue;
                else if (property != null) read = property.GetValue;
                else read = _ => null;
                readers[(type, name)] = read;
            }
            return read(owner);
        }

        // Whether any graph of the data has nodes (NavGraph.CountNodes), of whatever kind: then the editor's graphs are used as
        // they are and the cache is not loaded over them.
        private static bool HasNodes(object data)
        {
            if (!(Member(data, "graphs") is Array graphs))
                return false;
            foreach (var graph in graphs)
            {
                var count = graph?.GetType().GetMethod("CountNodes", Members, null, Type.EmptyTypes, null);
                if (count != null && count.Invoke(graph, null) is int nodes && nodes > 0)
                    return true;
            }
            return false;
        }

        // The tiles of every navmesh graph: NavmeshBase.GetTiles().
        private static IEnumerable<(object graph, object tile)> Tiles(object data)
        {
            if (!(Member(data, "graphs") is Array graphs))
                yield break;
            foreach (var graph in graphs)
            {
                var getTiles = graph?.GetType().GetMethod("GetTiles", Members, null, Type.EmptyTypes, null);
                if (getTiles?.Invoke(graph, null) is Array tiles)
                    foreach (var tile in tiles)
                        if (tile != null)
                            yield return (graph, tile);
            }
        }

        private static Array Nodes(object tile) => Member(tile, "nodes") as Array ?? Array.Empty<object>();

        private static bool Walkable(object node) => node != null && (!(Member(node, "Walkable") is bool flag) || flag);

        // A node type's GetVertex(int), and an Int3 type's conversion to Vector3: looked up once per type, not per node.
        private static readonly Dictionary<Type, MethodInfo> vertexGetters = new Dictionary<Type, MethodInfo>();
        private static readonly Dictionary<Type, MethodInfo> toVector3 = new Dictionary<Type, MethodInfo>();

        // A triangle node: its three vertices in the world (Int3, millimetres, to Vector3 by its own conversion), into result when
        // it is walkable, else into unwalkable (when given) with the source Unwalkable.
        private static void Add(object node, List<ProbeTriangle> result, List<ProbeTriangle> unwalkable)
        {
            if (node == null)
                return;
            bool walkable = !(Member(node, "Walkable") is bool flag) || flag;
            if (!walkable && unwalkable == null)
                return;
            var type = node.GetType();
            if (!vertexGetters.TryGetValue(type, out var getVertex))
                vertexGetters[type] = getVertex = type.GetMethod("GetVertex", Members, null, new[] { typeof(int) }, null);
            if (getVertex == null)
                return;
            var corners = new Vector3[3];
            for (int i = 0; i < 3; i++)
                corners[i] = ToVector3(getVertex.Invoke(node, new object[] { i }));
            var normal = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]);
            if (normal.sqrMagnitude < 1e-12f)
                return;
            // A* winds its triangles clockwise seen from above: the normal is made to point up.
            if (normal.y < 0f)
                normal = -normal;
            if (walkable)
                result.Add(new ProbeTriangle(corners[0], corners[1], corners[2], normal.normalized, 0, false));
            else
                unwalkable.Add(new ProbeTriangle(corners[0], corners[1], corners[2], normal.normalized, ProbeNavMeshCapture.Unwalkable, false));
        }

        private static Vector3 ToVector3(object int3)
        {
            var type = int3.GetType();
            if (!toVector3.TryGetValue(type, out var convert))
                toVector3[type] = convert = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(method => method.Name == "op_Explicit" && method.ReturnType == typeof(Vector3));
            return convert != null ? (Vector3)convert.Invoke(null, new[] { int3 }) : Vector3.zero;
        }
    }
}
