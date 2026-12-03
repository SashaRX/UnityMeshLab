using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Connectivity proof only. Never creates geometry or fills a component boundary.</summary>
    internal static class StructureProxySourceGapRecovery
    {
        internal static bool EligibleArea(float sourceDomainArea, float minimumComponentArea)
            => sourceDomainArea > 0 && sourceDomainArea >= minimumComponentArea;

        internal sealed class Node
        {
            internal bool Enabled = true;
            // Only a single-owner domain may carry a verified non-root direct-parent scope.
            internal int AssemblyId = -1;
            internal readonly List<(Vector3 a, Vector3 b)> Edges = new List<(Vector3, Vector3)>();
            internal readonly Dictionary<int, Vector3> Anchors = new Dictionary<int, Vector3>();
            internal readonly HashSet<int> Owners = new HashSet<int>();
        }

        internal static bool[] Supported(IReadOnlyList<Node> nodes, float tolerance, float separation,
            int maximumWork, Func<int, int, bool> distinctPlanes, CancellationToken token)
            => Supported(nodes, tolerance, separation, maximumWork, distinctPlanes, token, out _);

        internal static bool[] Supported(IReadOnlyList<Node> nodes, float tolerance, float separation,
            int maximumWork, Func<int, int, bool> distinctPlanes, CancellationToken token, out bool workExhausted)
            => Supported(nodes, tolerance, separation, maximumWork, distinctPlanes, token, out workExhausted, out _);

        internal static bool[] Supported(IReadOnlyList<Node> nodes, float tolerance, float separation,
            int maximumWork, Func<int, int, bool> distinctPlanes, CancellationToken token, out bool workExhausted,
            out StructureProxyGapWorkDiagnostic diagnostic)
        {
            diagnostic = new StructureProxyGapWorkDiagnostic { NodeCount = nodes.Count };
            workExhausted = false;
            var direct = new bool[nodes.Count]; long work = 0;
            // Independent fixed-anchor proofs remain valid even when component expansion is exhausted.
            for (int i = 0; i < nodes.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); if (!nodes[i].Enabled) continue;
                var directAnchors = new List<KeyValuePair<int, Vector3>>(nodes[i].Anchors);
                for (int a = 0; a < directAnchors.Count && !direct[i]; ++a)
                    for (int b = a + 1; b < directAnchors.Count; ++b)
                    {
                        ++diagnostic.AnchorPairs;
                        if (++work > maximumWork) { diagnostic.ExhaustionPhase = "direct-anchor-pairs"; workExhausted = true; return direct; }
                        if (distinctPlanes(directAnchors[a].Key, directAnchors[b].Key) &&
                            Vector3.Distance(directAnchors[a].Value, directAnchors[b].Value) > separation)
                        { direct[i] = true; break; }
                    }
            }
            // Reserve part of the same cap for verifying complete anchor-to-anchor paths.
            int expansionLimit = Math.Max(1, maximumWork - maximumWork / 4);
            var graph = new HashSet<int>[nodes.Count];
            for (int i = 0; i < graph.Length; ++i) graph[i] = new HashSet<int>();
            var parent = new int[nodes.Count];
            var componentProven = (bool[])direct.Clone();
            var componentAnchors = new List<KeyValuePair<int, Vector3>>[nodes.Count];
            for (int i = 0; i < parent.Length; ++i)
            {
                parent[i] = i;
                componentAnchors[i] = nodes[i].Enabled
                    ? new List<KeyValuePair<int, Vector3>>(nodes[i].Anchors)
                    : new List<KeyValuePair<int, Vector3>>();
            }
            // Exact endpoint incidence is a stronger version of the positive interval test.
            // Hash all boundaries once, then expand only from fixed-anchor nodes.
            var scopes = new long[nodes.Count][];
            for (int i = 0; i < nodes.Count; ++i)
            { token.ThrowIfCancellationRequested(); scopes[i] = ConnectivityScopes(nodes[i]); }
            var exactEdges = new Dictionary<((Vector3,Vector3),long),List<int>>();
            for (int i = 0; i < nodes.Count; ++i) if (nodes[i].Enabled)
                foreach (var edge in nodes[i].Edges)
                {
                    token.ThrowIfCancellationRequested(); ++diagnostic.ExactEdgeVisits;
                    if (Vector3.Distance(edge.a,edge.b) <= tolerance * 2) continue;
                    foreach (long owner in scopes[i])
                    {
                        var key = (EdgeKey(edge.a,edge.b),owner);
                        if (!exactEdges.TryGetValue(key,out var owners)) exactEdges.Add(key,owners = new List<int>());
                        owners.Add(i);
                    }
                }
            var processedExact = new HashSet<((Vector3,Vector3),long)>();
            var exactQueue = new Stack<int>(); var exactSeen = new bool[nodes.Count];
            for (int i = nodes.Count - 1; i >= 0; --i) if (nodes[i].Enabled && nodes[i].Anchors.Count > 0)
            { exactSeen[i] = true; exactQueue.Push(i); }
            var workDiagnostic = diagnostic;
            bool ExpandExact(List<int> discovered)
            {
                while (exactQueue.Count > 0)
                {
                    token.ThrowIfCancellationRequested(); int i = exactQueue.Pop();
                    var ownerOrder = scopes[i];
                    foreach (var edge in nodes[i].Edges) foreach (long owner in ownerOrder)
                    {
                        var key = (EdgeKey(edge.a,edge.b),owner);
                        if (!processedExact.Add(key) || !exactEdges.TryGetValue(key,out var neighbors)) continue;
                        neighbors.Sort();
                        for (int k = neighbors.Count-1; k > 0; --k) if (neighbors[k] == neighbors[k-1]) neighbors.RemoveAt(k);
                        // All members share this exact positive-length edge AND owner or verified sibling scope. A cycle
                        // preserves the clique's biconnected block without quadratic pair expansion.
                        for (int k = 0; k < neighbors.Count; ++k)
                        {
                            token.ThrowIfCancellationRequested(); int left = neighbors[k], right = neighbors[(k+1)%neighbors.Count];
                            if (left == right || graph[left].Contains(right)) continue;
                            ++workDiagnostic.ExactEdgeMatches;
                            if (++work > expansionLimit)
                            { workDiagnostic.ExhaustionPhase = "exact-edge-matches"; return false; }
                            graph[left].Add(right); graph[right].Add(left);
                            if (!MergeProof(left,right,parent,componentProven,componentAnchors,separation,distinctPlanes,
                                ref work,expansionLimit,workDiagnostic,token))
                            { return false; }
                        }
                        foreach (int neighbor in neighbors) if (!exactSeen[neighbor])
                        { exactSeen[neighbor] = true; exactQueue.Push(neighbor); discovered.Add(neighbor); }
                    }
                }
                return true;
            }
            var exactNew = new List<int>();
            if (!ExpandExact(exactNew))
            { workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
            // Index actual boundary segments globally, not broad boxes of scattered patches.
            var allEdges = new List<(int node,Vector3 a,Vector3 b)>();
            for (int i = 0; i < nodes.Count; ++i) if (nodes[i].Enabled)
                foreach (var edge in nodes[i].Edges)
                { token.ThrowIfCancellationRequested(); allEdges.Add((i,edge.a,edge.b)); }
            var edgeBounds = new Bounds[allEdges.Count]; var edgeIds = new int[allEdges.Count];
            for (int i = 0; i < allEdges.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); var edge = allEdges[i];
                edgeBounds[i] = new Bounds(edge.a,Vector3.zero); edgeBounds[i].Encapsulate(edge.b); edgeIds[i] = i;
            }
            var hierarchy = BuildBounds(edgeIds,edgeBounds,token);
            var reachable = new bool[nodes.Count]; var queue = new Queue<int>();
            for (int i = 0; i < nodes.Count; ++i) if (nodes[i].Enabled && exactSeen[i])
            { reachable[i] = true; queue.Enqueue(i); if (nodes[i].Anchors.Count > 0) ++diagnostic.AnchorSeeds; }
            while (queue.Count > 0)
            {
                token.ThrowIfCancellationRequested(); int i = queue.Dequeue(); ++diagnostic.VisitedNodes;
                // Approximate seams may enter an exact component that had no initial anchor.
                // Expand its verified owner-specific cycles before skipping identical edge pairs.
                if (!exactSeen[i])
                {
                    ++diagnostic.LazyExactExpansions; exactSeen[i] = true; exactQueue.Push(i); exactNew.Clear();
                    if (!ExpandExact(exactNew))
                    { workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
                    foreach (int reached in exactNew) if (!reachable[reached])
                    { reachable[reached] = true; queue.Enqueue(reached); }
                }
                foreach (var edge in nodes[i].Edges)
                {
                    token.ThrowIfCancellationRequested();
                    if (Vector3.Distance(edge.a,edge.b) <= tolerance * 2) continue;
                    var query = new Bounds(edge.a,Vector3.zero); query.Encapsulate(edge.b); query.Expand(tolerance * 2);
                    var pending = new Stack<BoundsNode>(); if (hierarchy != null) pending.Push(hierarchy);
                    while (pending.Count > 0)
                    {
                        token.ThrowIfCancellationRequested(); ++diagnostic.EdgeTreeVisits;
                        if (++work > expansionLimit)
                        { diagnostic.ExhaustionPhase = "global-edge-tree-visits"; workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
                        var branch = pending.Pop(); if (!query.Intersects(branch.Bounds)) continue;
                        if (branch.Id < 0) { pending.Push(branch.Left); pending.Push(branch.Right); continue; }
                        var other = allEdges[branch.Id]; int j = other.node;
                        if (j == i || graph[i].Contains(j) || !SharesConnectivityScope(nodes[i], nodes[j])) continue;
                        // The exact shared-edge owner bucket already has a cycle representing
                        // its complete biconnected clique. Do not expand that clique again.
                        if (EdgeKey(edge.a,edge.b).Equals(EdgeKey(other.a,other.b))) continue;
                        ++diagnostic.NodePairs; ++diagnostic.EdgeTests;
                        if (++work > expansionLimit)
                        { diagnostic.ExhaustionPhase = "boundary-edge-pairs"; workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
                        if (!Overlaps(edge.a,edge.b,other.a,other.b,tolerance)) continue;
                        graph[i].Add(j); graph[j].Add(i);
                        if (!MergeProof(i,j,parent,componentProven,componentAnchors,separation,distinctPlanes,
                            ref work,expansionLimit,diagnostic,token))
                        { workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
                        // Close the cheap exact component at the verified seam entry itself.
                        // Waiting for dequeue can starve both ends behind unrelated BVH work.
                        if (!exactSeen[j])
                        {
                            ++diagnostic.LazyExactExpansions; exactSeen[j] = true; exactQueue.Push(j); exactNew.Clear();
                            if (!ExpandExact(exactNew))
                            { workExhausted = true; return CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token); }
                            foreach (int reached in exactNew) if (!reachable[reached])
                            { reachable[reached] = true; queue.Enqueue(reached); }
                        }
                        if (!reachable[j]) { reachable[j] = true; queue.Enqueue(j); }
                    }
                }
            }
            var core = CoreResult(nodes,graph,direct,separation,distinctPlanes,ref work,maximumWork,diagnostic,token);
            workExhausted |= work > maximumWork;
            return core;
        }

        static long[] ConnectivityScopes(Node node)
        {
            var scopes = new List<long>();
            foreach (int owner in node.Owners) scopes.Add(owner);
            scopes.Sort();
            // Negative longs are a separate namespace from validated nonnegative owner IDs.
            if (node.Owners.Count == 1 && node.AssemblyId >= 0) scopes.Add(-1L - node.AssemblyId);
            return scopes.ToArray();
        }

        static bool SharesConnectivityScope(Node left, Node right)
            => left.Owners.Overlaps(right.Owners) ||
                (left.Owners.Count == 1 && right.Owners.Count == 1 &&
                 left.AssemblyId >= 0 && left.AssemblyId == right.AssemblyId);

        static (Vector3,Vector3) EdgeKey(Vector3 a, Vector3 b)
        {
            int order = a.x.CompareTo(b.x); if (order == 0) order = a.y.CompareTo(b.y); if (order == 0) order = a.z.CompareTo(b.z);
            return order <= 0 ? (a,b) : (b,a);
        }

        static bool MergeProof(int i, int j, int[] parent, bool[] proven,
            List<KeyValuePair<int,Vector3>>[] anchors, float separation, Func<int,int,bool> distinctPlanes,
            ref long work, int maximumWork, StructureProxyGapWorkDiagnostic diagnostic, CancellationToken token)
        {
            int left = Root(parent,i), right = Root(parent,j); if (left == right) return true;
            parent[right] = left; proven[left] |= proven[right];
            if (!proven[left]) foreach (var a in anchors[left])
            {
                foreach (var b in anchors[right])
                {
                    token.ThrowIfCancellationRequested(); if (a.Key == b.Key) continue; ++diagnostic.AnchorPairs;
                    if (++work > maximumWork) { diagnostic.ExhaustionPhase = "component-anchor-pairs"; return false; }
                    if (!distinctPlanes(a.Key,b.Key) || Vector3.Distance(a.Value,b.Value) <= separation) continue;
                    proven[left] = true; break;
                }
                if (proven[left]) break;
            }
            anchors[left].AddRange(anchors[right]); anchors[right].Clear(); return true;
        }

        static bool[] CoreResult(IReadOnlyList<Node> nodes, HashSet<int>[] graph, bool[] direct,
            float separation, Func<int,int,bool> distinctPlanes, ref long work, int maximumWork,
            StructureProxyGapWorkDiagnostic diagnostic, CancellationToken token)
        {
            var result = (bool[])direct.Clone(); var seen = new bool[nodes.Count];
            for (int seed = 0; seed < nodes.Count; ++seed)
            {
                token.ThrowIfCancellationRequested();
                if (seen[seed] || !nodes[seed].Enabled || graph[seed].Count == 0 || nodes[seed].Anchors.Count == 0) continue;
                var ids = new List<int>(); var pending = new Stack<int>(); pending.Push(seed); seen[seed] = true;
                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested(); ++diagnostic.CoreVisits;
                    if (++work > maximumWork) { diagnostic.ExhaustionPhase = "core-components"; return result; }
                    int u = pending.Pop(); ids.Add(u);
                    foreach (int v in graph[u]) if (!seen[v]) { seen[v] = true; pending.Push(v); }
                }
                ids.Sort(); var map = new Dictionary<int,int>(); var localNodes = new List<Node>();
                var localGraph = new HashSet<int>[ids.Count]; var localDirect = new bool[ids.Count];
                for (int i = 0; i < ids.Count; ++i) { map.Add(ids[i],i); localNodes.Add(nodes[ids[i]]); localGraph[i] = new HashSet<int>(); localDirect[i] = direct[ids[i]]; }
                for (int i = 0; i < ids.Count; ++i) foreach (int v in graph[ids[i]]) localGraph[i].Add(map[v]);
                var local = ComponentCore(localNodes,localGraph,localDirect,separation,distinctPlanes,ref work,maximumWork,diagnostic,token);
                for (int i = 0; i < ids.Count; ++i) result[ids[i]] |= local[i];
                if (work > maximumWork) return result;
            }
            return result;
        }

        static bool[] ComponentCore(IReadOnlyList<Node> nodes, HashSet<int>[] graph, bool[] direct,
            float separation, Func<int,int,bool> distinctPlanes, ref long work, int maximumWork,
            StructureProxyGapWorkDiagnostic diagnostic, CancellationToken token)
        {
            var result = (bool[])direct.Clone(); int count = nodes.Count;
            var adjacency = new int[count][];
            for (int i = 0; i < count; ++i) { adjacency[i] = new int[graph[i].Count]; graph[i].CopyTo(adjacency[i]); Array.Sort(adjacency[i]); }
            var discovered = new int[count]; var low = new int[count]; int time = 0;
            var edges = new Stack<(int a,int b)>(); var blocks = new List<List<int>>();
            for (int seed = 0; seed < count; ++seed)
            {
                token.ThrowIfCancellationRequested(); if (discovered[seed] != 0 || !nodes[seed].Enabled) continue;
                discovered[seed] = low[seed] = ++time;
                var dfs = new Stack<(int node,int parent,int next)>(); dfs.Push((seed,-1,0));
                while (dfs.Count > 0)
                {
                    token.ThrowIfCancellationRequested(); ++diagnostic.CoreVisits;
                    if (++work > maximumWork) { diagnostic.ExhaustionPhase = "core-blocks"; return result; }
                    var frame = dfs.Pop(); int u = frame.node;
                    if (frame.next < adjacency[u].Length)
                    {
                        int v = adjacency[u][frame.next]; dfs.Push((u,frame.parent,frame.next+1));
                        if (v == frame.parent) continue;
                        if (discovered[v] == 0)
                        { edges.Push((u,v)); discovered[v] = low[v] = ++time; dfs.Push((v,u,0)); }
                        else if (discovered[v] < discovered[u]) { edges.Push((u,v)); low[u] = Math.Min(low[u],discovered[v]); }
                        continue;
                    }
                    if (frame.parent < 0) continue;
                    int p = frame.parent; low[p] = Math.Min(low[p],low[u]);
                    if (low[u] < discovered[p]) continue;
                    var members = new HashSet<int>();
                    while (edges.Count > 0)
                    {
                        var edge = edges.Pop(); members.Add(edge.a); members.Add(edge.b);
                        if (edge.a == p && edge.b == u) break;
                    }
                    var block = new List<int>(members); block.Sort(); blocks.Add(block);
                }
            }
            var tree = new List<int>[count+blocks.Count];
            for (int i = 0; i < tree.Length; ++i) tree[i] = new List<int>();
            for (int b = 0; b < blocks.Count; ++b) foreach (int n in blocks[b]) { tree[n].Add(count+b); tree[count+b].Add(n); }
            var parents = new int[tree.Length]; var depth = new int[tree.Length]; var roots = new int[tree.Length];
            for (int i = 0; i < parents.Length; ++i) parents[i] = -2;
            for (int i = 0; i < tree.Length; ++i) if (parents[i] == -2)
            {
                parents[i] = -1; roots[i] = i; var pending = new Stack<int>(); pending.Push(i);
                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested(); ++diagnostic.CoreVisits;
                    if (++work > maximumWork) { diagnostic.ExhaustionPhase = "core-tree"; return result; }
                    int u = pending.Pop();
                    foreach (int v in tree[u]) if (parents[v] == -2)
                    { parents[v] = u; roots[v] = i; depth[v] = depth[u]+1; pending.Push(v); }
                }
            }
            var publishedBlocks = new bool[blocks.Count];
            var publishedConnectivity = new int[count];
            for (int i = 0; i < count; ++i) publishedConnectivity[i] = i;
            var facts = new List<(int node,int plane,Vector3 point)>();
            for (int i = 0; i < count; ++i) if (nodes[i].Enabled)
                foreach (var anchor in nodes[i].Anchors) facts.Add((i,anchor.Key,anchor.Value));
            for (int i = 0; i < facts.Count; ++i) for (int j = i+1; j < facts.Count; ++j)
            {
                token.ThrowIfCancellationRequested(); var a = facts[i]; var b = facts[j];
                if (a.plane == b.plane || roots[a.node] != roots[b.node]) continue;
                // In a block-cut tree the path is unique. If previously published blocks
                // already connect these endpoints, this fact pair cannot add any new core.
                if (Root(publishedConnectivity,a.node) == Root(publishedConnectivity,b.node)) continue;
                ++diagnostic.CoreAnchorPairs;
                if (++work > maximumWork) { diagnostic.ExhaustionPhase = "core-anchor-pairs"; return result; }
                if (!distinctPlanes(a.plane,b.plane) || Vector3.Distance(a.point,b.point) <= separation) continue;
                int u = a.node, v = b.node; var path = new List<int>();
                while (u != v)
                {
                    token.ThrowIfCancellationRequested(); ++diagnostic.CoreVisits;
                    if (++work > maximumWork) { diagnostic.ExhaustionPhase = "core-paths"; return result; }
                    if (depth[u] >= depth[v]) { path.Add(u); u = parents[u]; }
                    else { path.Add(v); v = parents[v]; }
                }
                path.Add(u); long publishWork = 0;
                foreach (int item in path)
                    publishWork += item < count ? (result[item] ? 0 : 1) : (publishedBlocks[item-count] ? 0 : blocks[item-count].Count);
                if (work + publishWork > maximumWork) { work = maximumWork + 1L; diagnostic.ExhaustionPhase = "core-publish"; return result; }
                work += publishWork;
                foreach (int item in path) { token.ThrowIfCancellationRequested(); MarkCore(item,count,blocks,publishedBlocks,publishedConnectivity,result); }
            }
            return result;
        }

        static void MarkCore(int node, int count, List<List<int>> blocks, bool[] publishedBlocks, int[] publishedConnectivity, bool[] result)
        {
            if (node < count) result[node] = true;
            else if (!publishedBlocks[node-count])
            {
                int first = blocks[node-count][0];
                foreach (int member in blocks[node-count])
                { result[member] = true; publishedConnectivity[Root(publishedConnectivity,member)] = Root(publishedConnectivity,first); }
                publishedBlocks[node-count] = true;
            }
        }

        sealed class BoundsNode
        {
            internal Bounds Bounds;
            internal int Id = -1;
            internal BoundsNode Left, Right;
        }

        static BoundsNode BuildBounds(int[] ids, Bounds[] bounds, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); if (ids.Length == 0) return null;
            var node = new BoundsNode { Bounds = bounds[ids[0]] };
            foreach (int id in ids) { token.ThrowIfCancellationRequested(); node.Bounds.Encapsulate(bounds[id]); }
            if (ids.Length == 1) { node.Id = ids[0]; return node; }
            var size = node.Bounds.size; int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            try
            {
                Array.Sort(ids, (a,b) => { token.ThrowIfCancellationRequested(); int c = bounds[a].center[axis].CompareTo(bounds[b].center[axis]); return c != 0 ? c : a.CompareTo(b); });
            }
            catch (InvalidOperationException) when (token.IsCancellationRequested)
            { token.ThrowIfCancellationRequested(); throw; }
            int split = ids.Length / 2; var left = new int[split]; var right = new int[ids.Length - split];
            Array.Copy(ids,left,split); Array.Copy(ids,split,right,0,right.Length);
            node.Left = BuildBounds(left,bounds,token); node.Right = BuildBounds(right,bounds,token);
            return node;
        }

        static int Root(int[] parent, int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }

        static bool Overlaps(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float tolerance)
        {
            var delta = b - a; float length = delta.magnitude;
            if (length <= tolerance) return false;
            var direction = delta / length;
            if (Vector3.Cross(direction, c-a).magnitude > tolerance ||
                Vector3.Cross(direction, d-a).magnitude > tolerance) return false;
            float low = Mathf.Max(0, Mathf.Min(Vector3.Dot(c-a,direction), Vector3.Dot(d-a,direction)));
            float high = Mathf.Min(length, Mathf.Max(Vector3.Dot(c-a,direction), Vector3.Dot(d-a,direction)));
            // Positive length beyond numerical uncertainty, never point contacts or gap bridging.
            return high - low > tolerance * 2;
        }
    }
}
