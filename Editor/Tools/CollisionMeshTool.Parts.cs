// CollisionMeshTool.Parts.cs — the Collision tab's Parts mode: the model as a tree of its parts.
// A row per node of the model's hierarchy that holds a mesh of the source LOD (the model itself
// first), each with the method it is made by; the picked row's settings under the tree. A row sets
// only what it wants different from the row above (CollisionPlan): what it sets is marked and can be
// given back. Generate makes each part by its row: the meshes joined into it read in slices, the
// part built on the job's worker (or taken as the live preview built it, CollisionMeshTool.Preview.cs;
// a part whose geometry and settings stand as they were is never built twice), its mesh made at the end. Under a mesh's row stand its elements
// (CollisionElements), once they were found: an element goes with its mesh unless its row names a
// method or the mesh's row takes its elements apart, when it is a part of its own; the colliders
// made of one source mesh are kept together, as hulls when all are convex, else as one mesh.

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class CollisionMeshTool
    {
        // ── The plan ──

        /// <summary>What each row of the model asks for. The model's own row is the empty path.</summary>
        internal CollisionPlan.Model plan = new CollisionPlan.Model();
        // The model the plan is of (its FBX, empty for a model with none; null before the first read), and the
        // plans of the other models seen since the window opened.
        string planModel;
        readonly Dictionary<string, CollisionPlan.Model> sessionPlans = new Dictionary<string, CollisionPlan.Model>(StringComparer.OrdinalIgnoreCase);
        // The plan the last generation was made by, as text: saved with its collision, and what the rows'
        // results are compared against. Null with no result of this mode.
        string madePlan;
        // What the last generation was made of, as the preview's key (PreviewKey): the plan, the meshes, where they stand.
        string madeKey;
        // What the model's triangle limit came to in the last generation, null with no limit.
        CollisionBudget.Result modelBudget;
        internal CollisionBudget.Result ModelBudget => modelBudget;
        bool madeOutOfDate;
        // What the last generation made of each part, by its row, and the meshes it joined into each.
        readonly Dictionary<string, CollisionReport.Node> madeByRow = new Dictionary<string, CollisionReport.Node>(StringComparer.Ordinal);
        // Sources the last generation gave no collider of their own: nothing asked for, or joined into another part.
        readonly List<(Transform node, string meshName)> clearedSources = new List<(Transform node, string meshName)>();
        // The collision meshes made by hand that the last generation made colliders in place of: they leave the
        // file with the next save. Each with the FBX of the parts it is of.
        readonly List<(Transform node, string name, string fbx)> replacedHandMade = new List<(Transform node, string name, string fbx)>();
        // What the result says of each collision mesh made by hand a part of which was given a method.
        readonly List<CollisionReport.HandMade> handMadeReport = new List<CollisionReport.HandMade>();

        /// <summary>A row of the tree: a node of the model that holds a mesh of the source LOD, or has one below it.</summary>
        sealed class PartRow
        {
            internal string path, name;
            internal int depth;
            internal bool mesh, holds;
            // The node's object in the scene, for the eye; null for a model that is an asset.
            internal GameObject shown;
            internal CollisionPlan.Facts facts;
            // An element's row: its number among its mesh's elements, its mesh's row, its triangles (0: not found yet).
            internal int element = -1;
            internal string meshRow;
            internal int triangles;
            // A mesh's row: how many element rows stand under it.
            internal int elements;
        }

        /// <summary>A mesh's elements as the last look at it found them: a generation that took them apart, or Find Elements.</summary>
        sealed class ElementList
        {
            internal int count;
            internal int[] triangles;
            // Each element's box in its mesh's frame, and its size against the model's.
            internal Vector3[] min, max;
            internal float[] share;
            internal Transform node;
        }

        readonly Dictionary<string, ElementList> elementsOf = new Dictionary<string, ElementList>(StringComparer.Ordinal);
        // The mesh rows whose elements are listed in the tree: a mesh can have hundreds, so they are shown when asked for.
        readonly HashSet<string> openElements = new HashSet<string>(StringComparer.Ordinal);

        readonly List<PartRow> partRows = new List<PartRow>();
        readonly List<PartRow> shownRows = new List<PartRow>();
        // The mesh rows joined into each row that makes a collider, by the plan as it stands.
        readonly Dictionary<string, int> joinedInto = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, string> hostOf = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly HashSet<string> foldedRows = new HashSet<string>(StringComparer.Ordinal);
        bool partRowsStale = true;
        string pickedRow = "", hoverRow;
        Vector2 partsScroll;

        /// <summary>A mesh that goes into a part, and its node's placement in the part's frame.</summary>
        sealed class PartMember
        {
            internal Mesh mesh;
            internal string name;
            // Its node under the model, or null for a mesh with none.
            internal Transform node;
            internal Matrix4x4 toPart;
            // Whether its node is mirrored against the part's frame (its faces are turned back), and its placement in the model's.
            internal bool mirrored;
            internal Matrix4x4 toModel;
            // The source LOD's mesh and entry it is of (the collider made of its own elements is kept on it), its
            // row and that row's name.
            internal MeshEntry entry;
            internal Mesh sourceMesh;
            internal string row, path;
            // Whether the plan may make some of its elements parts of their own: they are found before it is built.
            internal bool elements;
            // Its geometry in its own frame, read on the main thread; its elements, found on the worker, and the
            // number of its first one among its row's.
            internal Vector3[] positions;
            internal int[] indices;
            internal CollisionElements.Found found;
            internal int firstElement;
        }

        static readonly string[] TargetOptions = { "Static", "Dynamic" };

        // The methods a row can name, the model's row first: it has no row above to be as, or to join.
        static readonly CollisionPlan.Method[] ModelMethods =
        {
            CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Compound,
            CollisionPlan.Method.Hull, CollisionPlan.Method.Primitive, CollisionPlan.Method.Lod, CollisionPlan.Method.Keep, CollisionPlan.Method.None,
        };
        static readonly CollisionPlan.Method[] RowMethods =
        {
            CollisionPlan.Method.Inherit, CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Compound,
            CollisionPlan.Method.Hull, CollisionPlan.Method.Primitive, CollisionPlan.Method.Lod, CollisionPlan.Method.Keep, CollisionPlan.Method.None,
            CollisionPlan.Method.Join,
        };
        static readonly string[] ModelMethodNames = Array.ConvertAll(ModelMethods, CollisionReport.Method);
        // An element has no LOD and no hand-made mesh of its own, and is one piece, which a compound makes one shape of
        // as a hull does; Join is to go with its mesh, offered where the mesh takes its elements apart.
        static readonly CollisionPlan.Method[] ElementMethods =
        {
            CollisionPlan.Method.Inherit, CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Hull,
            CollisionPlan.Method.Primitive, CollisionPlan.Method.None, CollisionPlan.Method.Join,
        };
        static readonly string[] ElementsOptions = { "Together", "Each on Its Own" };

        // In the order of CollisionConvex.Want after Hull.
        static readonly string[] PrimitiveOptions = { "Closest", "Box", "Capsule", "Sphere" };

        const string MethodTooltip =
            "How the part's collider is made. Auto: by what the part is (a hand-made collision mesh is kept, a part under Ignore Parts Under gets none, " +
            "a part a convex shape follows is that shape, the rest a proxy on a Static model and a compound on a Dynamic one). " +
            "Proxy: one mesh of the part's own elements, none cut: boxes and convex shapes where they follow, simplified surfaces where not. " +
            "Wrap: a shell wrapped around the part on a grid, for geometry with no clean parts: rubble, a ruin, parts that pass through each other. " +
            "Compound: a few convex shapes of the part's own elements, none cut, the nearest joined down to Max Shapes: what moves and is more than one lump. " +
            "Hull: one convex shape on a few corners, a box where a box follows. Primitive: a box, a capsule or a sphere. " +
            "LOD: one of the part's LOD meshes as it is. Keep Hand-made: the collision mesh that is in the model stays. None: no collider. " +
            "Join: the part's geometry goes into the collider of the row above.";

        // ── Rows ──

        // Read once after the model or its hierarchy changed (an event), not on every repaint.
        void ReadPartRows()
        {
            partRowsStale = false;
            partRows.Clear();
            var root = ctx?.LodGroup != null ? ctx.LodGroup.transform : null;
            if (root == null) return;
            var sources = SourceMeshes();
            LoadPlan(sources);
            var facts = ReadFacts(root, sources);
            var meshNodes = new HashSet<Transform>();
            var inTree = new HashSet<Transform> { root };
            foreach (var source in sources)
            {
                var node = NodeOf(root, source);
                if (node == null) continue;
                meshNodes.Add(node);
                // Its node and every node above it up to the model's, until one already in the tree.
                var at = node;
                while (at != null && at != root && inTree.Add(at)) at = at.parent;
            }
            bool scene = !EditorUtility.IsPersistent(root.gameObject);
            AddRows(root, root, 0, inTree, meshNodes, facts, scene);
            // A source with no node under the model (unusual) is a row of its own under the model's.
            foreach (var source in sources)
                if (NodeOf(root, source) == null)
                {
                    string path = RowPath(root, source);
                    facts.TryGetValue(path, out var known);
                    partRows.Add(new PartRow { path = path, name = source.meshName, depth = 1, mesh = true, facts = known });
                    partRows[0].holds = true;
                }
            AddElementRows();
            if (partRows.All(row => row.path != pickedRow)) pickedRow = "";
            ReadJoins();
        }

        // Under each mesh's row: its elements as they were found, and before that the ones the plan has a row for.
        void AddElementRows()
        {
            for (int i = partRows.Count - 1; i >= 0; i--)
            {
                var row = partRows[i];
                if (!row.mesh) continue;
                elementsOf.TryGetValue(row.path, out var known);
                var planned = CollisionPlan.ElementRows(plan, row.path);
                int count = Mathf.Max(known != null ? known.count : 0, planned.Count > 0 ? planned[planned.Count - 1] + 1 : 0);
                var rows = new List<PartRow>();
                for (int e = 0; e < count; e++)
                {
                    bool found = known != null && e < known.count;
                    if (!found && !planned.Contains(e)) continue;
                    rows.Add(new PartRow
                    {
                        path = CollisionPlan.Element(row.path, e), name = "Element " + (e + 1), depth = row.depth + 1, element = e, meshRow = row.path,
                        triangles = found ? known.triangles[e] : 0,
                        facts = new CollisionPlan.Facts { element = true, lods = 1, hullAir = -1, sizeShare = found ? known.share[e] : 1f },
                    });
                }
                row.elements = rows.Count;
                partRows.InsertRange(i + 1, rows);
            }
        }

        void AddRows(Transform root, Transform node, int depth, HashSet<Transform> inTree, HashSet<Transform> meshNodes,
            Dictionary<string, CollisionPlan.Facts> facts, bool scene)
        {
            var row = new PartRow
            {
                path = CollisionPlan.Row(CollisionHierarchyAnalyzer.RelativePath(root, node)), name = node.name, depth = depth,
                mesh = meshNodes.Contains(node), shown = scene ? node.gameObject : null,
            };
            facts.TryGetValue(row.path, out row.facts);
            partRows.Add(row);
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!inTree.Contains(child)) continue;
                row.holds = true;
                AddRows(root, child, depth + 1, inTree, meshNodes, facts, scene);
            }
        }

        // The node a source's mesh is on, when it is the model's root or below it.
        static Transform NodeOf(Transform root, Source source)
        {
            var node = source.entry.renderer != null ? source.entry.renderer.transform : null;
            return node != null && node.IsChildOf(root) ? node : null;
        }

        // A source's row: its node's path below the model, or for a source with no node there a name of its own.
        static string RowPath(Transform root, Source source)
        {
            var node = NodeOf(root, source);
            return node != null ? CollisionPlan.Row(CollisionHierarchyAnalyzer.RelativePath(root, node))
                : "~" + Uri.EscapeDataString(source.meshName ?? "");
        }

        // The plan of the model shown: the one it had in this window, else the one saved with its collision, else a new one.
        void LoadPlan(List<Source> sources)
        {
            string model = "";
            foreach (var source in sources)
            {
                string path = source.entry.fbxMesh != null ? AssetDatabase.GetAssetPath(source.entry.fbxMesh) : null;
                if (!SidecarStore.IsFbxPath(path)) continue;
                model = path;
                break;
            }
            if (model == planModel) return;
            if (planModel != null) sessionPlans[planModel] = plan;
            planModel = model;
            if (!sessionPlans.TryGetValue(model, out plan))
                plan = SidecarStore.CollisionPlanOf(model) ?? new CollisionPlan.Model();
            pickedRow = "";
            foldedRows.Clear();
            ForgetElements();
        }

        // What is known of each mesh row before anything is built: a collision mesh made by hand, the LOD
        // levels it has a mesh on, its share of the model's size.
        Dictionary<string, CollisionPlan.Facts> ReadFacts(Transform root, List<Source> sources)
        {
            var hand = HandMadeUnder(root).ConvertAll(made => (made.parent, made.key));
            // Where each name is in the model: two parts of one name under different nodes are two parts.
            var places = new HashSet<(Transform parent, string key)>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                string key = GroupKeyOf(source);
                keys.Add(key);
                var at = NodeOf(root, source);
                places.Add((at != null ? at.parent : null, key));
            }
            // A mesh left out of the generation is a part of the model all the same: a collision mesh of its name is its own.
            foreach (var part in LeftOutParts(root))
            {
                keys.Add(part.key);
                places.Add((part.parent, part.key));
            }
            // One named after no part is the whole model's: every part has it.
            bool whole = hand.Any(made => !keys.Contains(made.key));

            var model = new Bounds();
            bool any = false;
            var sizes = new Dictionary<string, Bounds>(StringComparer.Ordinal);
            var facts = new Dictionary<string, CollisionPlan.Facts>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                string row = RowPath(root, source);
                var node = NodeOf(root, source);
                var bounds = InModel(source.mesh.bounds, node != null ? root.worldToLocalMatrix * node.localToWorldMatrix : Matrix4x4.identity);
                if (sizes.TryGetValue(row, out var seen)) bounds.Encapsulate(seen);
                sizes[row] = bounds;
                if (any) model.Encapsulate(bounds);
                else model = bounds;
                any = true;
                facts.TryGetValue(row, out var known);
                known.handMade = whole || IsHandMade(hand, places, GroupKeyOf(source), node != null ? node.parent : null);
                known.lods = LodLevels(source);
                known.hullAir = -1;
                facts[row] = known;
            }
            float size = model.size.magnitude;
            foreach (var pair in sizes)
            {
                var known = facts[pair.Key];
                known.sizeShare = size > 0 ? pair.Value.size.magnitude / size : 1f;
                facts[pair.Key] = known;
            }
            return facts;
        }

        // A collision object under the model that no saved generation of this tab made is made by hand: each with
        // the node it stands under and the name it is of.
        List<(Transform node, Transform parent, string key)> HandMadeUnder(Transform root)
        {
            var ours = new List<string>();
            foreach (string fbx in SidecarStore.FbxPaths(ctx.MeshEntries)) ours.AddRange(SidecarStore.CollisionSources(fbx).Keys);
            var hand = new List<(Transform node, Transform parent, string key)>();
            foreach (var go in FindExistingCollisionObjects(root))
                if (!ours.Any(key => MeshNaming.IsCollisionOf(go.name, key))) hand.Add((go.transform, go.transform.parent, MeshNaming.GroupKey(go.name)));
            return hand;
        }

        // The source LOD's meshes under the model that are left out of the generation (not included in Setup):
        // each with the node it stands under, the name it is of and its own name.
        List<(Transform parent, string key, string name)> LeftOutParts(Transform root)
        {
            var parts = new List<(Transform parent, string key, string name)>();
            if (ctx?.MeshEntries == null) return parts;
            foreach (var entry in ctx.MeshEntries)
            {
                if (entry == null || entry.include || entry.lodIndex != ctx.SourceLodIndex || entry.renderer == null) continue;
                var node = entry.renderer.transform;
                if (node.IsChildOf(root)) parts.Add((node.parent, MeshNaming.GroupKey(node.name), node.name));
            }
            return parts;
        }

        // A collision mesh made by hand is the part's when it has the part's name and stands beside it; one that
        // stands beside no part of its name (at the model's root, say) is every such part's.
        internal static bool IsHandMade(List<(Transform parent, string key)> hand, HashSet<(Transform parent, string key)> places, string key, Transform parent)
        {
            foreach (var made in hand)
                if (IsHandMadeOf(made, places, key, parent)) return true;
            return false;
        }

        internal static bool IsHandMadeOf((Transform parent, string key) made, HashSet<(Transform parent, string key)> places, string key, Transform parent) =>
            made.key == key && (made.parent == parent || !places.Contains((made.parent, key)));

        static string GroupKeyOf(Source source) =>
            MeshNaming.GroupKey(source.entry.renderer != null ? source.entry.renderer.name : source.meshName);

        // A mesh's bounds as a box along the model's axes.
        static Bounds InModel(Bounds bounds, Matrix4x4 toModel)
        {
            var result = new Bounds(toModel.MultiplyPoint3x4(bounds.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
            {
                var offset = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                result.Encapsulate(toModel.MultiplyPoint3x4(bounds.center + Vector3.Scale(bounds.extents, offset)));
            }
            return result;
        }

        // The entries of the part a source is the source LOD's mesh of, on every LOD: its neighbours of the same name.
        IEnumerable<MeshEntry> LodEntries(Source source)
        {
            var renderer = source.entry.renderer;
            if (renderer == null || ctx.MeshEntries == null) yield break;
            string key = MeshNaming.GroupKey(renderer.name);
            foreach (var entry in ctx.MeshEntries)
                if (entry.include && entry.renderer != null && entry.renderer.transform.parent == renderer.transform.parent &&
                    MeshNaming.GroupKey(entry.renderer.name) == key)
                    yield return entry;
        }

        // One past the last level the part has a mesh on: with LOD0 and LOD2 (LOD1 left out in Setup) LOD2 can be
        // chosen, and LOD1 says at the read that the part has no mesh there.
        int LodLevels(Source source)
        {
            int last = 0;
            foreach (var entry in LodEntries(source)) last = Mathf.Max(last, entry.lodIndex);
            return last + 1;
        }

        // The colliders the plan comes to, as the tree words them: the row each mesh row goes to, and how many go to each.
        void ReadJoins()
        {
            joinedInto.Clear();
            hostOf.Clear();
            var meshRows = new List<string>();
            foreach (var row in partRows) if (row.mesh) meshRows.Add(row.path);
            foreach (var part in CollisionPlan.Parts(plan, meshRows))
            {
                joinedInto[part.host] = part.members.Count;
                foreach (string member in part.members) hostOf[member] = part.host;
            }
        }

        // A change of the plan from a control: made after the event that drew it, so what is drawn in one pass
        // is of one plan (a method with more settings would ask for controls the layout pass never saw).
        void Change(Action edit) => Later(() =>
        {
            edit();
            PlanChanged();
        });

        // After every change of the plan: rows that set nothing leave it, the joins are read again, the results marked.
        void PlanChanged()
        {
            CollisionPlan.Tidy(plan);
            ReadJoins();
            madeOutOfDate = madePlan != null && JsonUtility.ToJson(plan) != madePlan;
            Repaint();
        }

        // Another model, or other meshes on this one: the elements found are of the meshes before.
        void ForgetElements()
        {
            elementsOf.Clear();
            openElements.Clear();
        }

        void ForgetParts()
        {
            madeByRow.Clear();
            clearedSources.Clear();
            replacedHandMade.Clear();
            handMadeReport.Clear();
            madePlan = null;
            madeKey = null;
            modelBudget = null;
            foreach (var piece in shownPieces) DestroyCachedMesh(piece.wire);
            shownPieces.Clear();
            madeOutOfDate = false;
        }

        // ── Drawing ──

        void DrawParts()
        {
            // Read between two passes of drawing, never inside one.
            if (partRowsStale && Event.current.type == EventType.Layout) ReadPartRows();
            DrawPartsTree();
            UiSection.Gap();
            DrawPickedRow();
        }

        void DrawPartsTree() => UiSection.Draw("Parts", () =>
        {
            EditorGUI.BeginChangeCheck();
            int target = UiFields.Popup("Body",
                "Static: the model stands still, so a part may collide as a mesh that is not convex (a proxy, a wrap, a LOD). " +
                "Dynamic: the model moves (a Rigidbody), and physics collides only convex shapes on it: a hull or a primitive per part.",
                (int)plan.target, TargetOptions);
            if (EditorGUI.EndChangeCheck()) Change(() => plan.target = (CollisionPlan.Target)target);
            EditorGUI.BeginChangeCheck();
            int limit = UiFields.IntSlider("Model Max Triangles",
                "Most triangles of the model's collider over all the parts made here, 0 for no limit. Over it the parts made as a proxy are loosened, " +
                "a small step of tolerance at a time and up to 1.75×, the part that gives the most triangles for the distance it adds first; the result says which and how far. " +
                "A hull, a compound, a wrap and a LOD count as they are, a collision mesh kept as made by hand is not counted. A limit the model cannot meet is said, never forced.",
                plan.maxTriangles, 0, 8192);
            if (EditorGUI.EndChangeCheck()) Change(() => plan.maxTriangles = limit);

            shownRows.Clear();
            int hiddenBelow = int.MaxValue;
            foreach (var row in partRows)
            {
                if (row.depth > hiddenBelow) continue;
                hiddenBelow = int.MaxValue;
                if (row.element >= 0 && !openElements.Contains(row.meshRow)) continue;
                shownRows.Add(row);
                if (row.holds && foldedRows.Contains(row.path)) hiddenBelow = row.depth;
            }
            float height = Mathf.Min(shownRows.Count * UiTheme.RowHeight + UiTheme.RowGap, UiTheme.StackedListHeight);
            partsScroll = EditorGUILayout.BeginScrollView(partsScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(height));
            UiList.InView(partsScroll.y, height, shownRows.Count, out int first, out int last);
            GUILayout.Space(first * UiTheme.RowHeight);
            string hoverBefore = hoverRow;
            if (Event.current.type == EventType.MouseMove) hoverRow = null;
            bool focused = EditorWindow.focusedWindow is UvToolHub;
            for (int r = first; r < last; r++) DrawPartRow(shownRows[r], focused);
            GUILayout.Space((shownRows.Count - last) * UiTheme.RowHeight);
            EditorGUILayout.EndScrollView();
            PartsKeys(height);
            if (hoverRow != hoverBefore) Repaint();
            if (madeOutOfDate) UiStatus.Note(PreviewShown
                ? "The plan changed since the last Generate: the rows and the views show the preview of the plan as it is, the result below is of the plan before."
                : "The plan changed since the last Generate: the result below is of the plan before.");
            else if (PreviewShown && madePlan != null)
                UiStatus.Note("The model changed since the last Generate: the rows and the views show the preview of the model as it is, the result below is of the model before.");
        }, "The model's nodes that hold a mesh of the source LOD, the model itself first. After each name: how its collider is made, " +
           "and after Generate what it came to. A name in bold sets something itself; the rest it takes from the row above. " +
           "Pick a row to set its method and settings below. The eye at the left hides a node in the Scene view. " +
           "A mesh's elements (the pieces of its surface that touch nowhere) stand under its row once they were found: Find Elements on the mesh's row. " +
           "Keys as in the Hierarchy: Up / Down pick the row above or below, Left / Right close or open it, Home / End the first and the last, F frames its object.");

        const string PartsKeysName = "Collision.Parts";

        // The tree's keys, read after its rows were drawn: the picked row moves as in the Hierarchy, F frames the row's object.
        void PartsKeys(float viewHeight)
        {
            var key = UiKeys.Read(PartsKeysName);
            if (key == UiKey.None) return;
            int at = shownRows.FindIndex(r => r.path == pickedRow);
            if (key == UiKey.Frame)
            {
                var shown = at >= 0 ? shownRows[at].shown : null;
                if (shown == null) return;
                Later(() =>
                {
                    Selection.activeGameObject = shown;
                    SceneView.lastActiveSceneView?.FrameSelected();
                });
                UiKeys.Use(PartsKeysName);
                return;
            }
            if (!UiKeys.Moves(key) && key != UiKey.Left && key != UiKey.Right) return;

            var rows = new List<UiTreeRow>(shownRows.Count);
            foreach (var row in shownRows)
            {
                // A row folds the nodes under it, or (a mesh with no node below it) its elements.
                bool holds = row.holds || row.elements > 0;
                bool open = row.holds ? !foldedRows.Contains(row.path) : openElements.Contains(row.path);
                rows.Add(new UiTreeRow(row.depth, holds, open));
            }
            var move = UiKeys.Tree(key, at, rows, UiKeys.Page(viewHeight));
            if (move.fold >= 0)
            {
                var row = shownRows[move.fold];
                string path = row.path;
                bool open = move.open;
                if (row.holds)
                {
                    if (open) foldedRows.Remove(path);
                    else foldedRows.Add(path);
                }
                else Later(() => ShowElements(path, open));
            }
            else if (move.pick >= 0 && move.pick != at)
            {
                string path = shownRows[move.pick].path;
                UiKeys.Reveal(ref partsScroll, viewHeight, move.pick);
                // The picked row's settings are drawn under the tree in this same pass: picked after it.
                Later(() =>
                {
                    pickedRow = path;
                    Repaint();
                    SceneView.RepaintAll();
                });
            }
            UiKeys.Use(PartsKeysName);
            Repaint();
        }

        void DrawPartRow(PartRow row, bool focused)
        {
            var rect = GUILayoutUtility.GetRect(0f, UiTheme.RowHeight, GUILayout.ExpandWidth(true));
            var parts = UiTree.Layout(rect, row.depth);
            var e = Event.current;
            if (e.type == EventType.MouseMove && rect.Contains(e.mousePosition)) hoverRow = row.path;
            bool hovered = hoverRow == row.path, picked = pickedRow == row.path;
            UiTree.Band(parts, picked, hovered, focused);

            if (UiTree.Eye(parts.eye, UiTree.VisibilityOf(row.shown), hovered))
            {
                UiTree.ToggleHidden(row.shown, e.alt);
                Repaint();
            }
            if (row.holds)
            {
                bool open = !foldedRows.Contains(row.path);
                bool now = UiTree.Foldout(parts.fold, open);
                if (now && !open) foldedRows.Remove(row.path);
                else if (!now && open) foldedRows.Add(row.path);
            }
            else if (row.elements > 0)
            {
                // A mesh with no node below it folds its elements; one with nodes below shows them from its settings.
                bool open = openElements.Contains(row.path);
                bool now = UiTree.Foldout(parts.fold, open);
                string path = row.path;
                if (now != open) Later(() => ShowElements(path, now));
            }

            var resolved = CollisionPlan.Resolve(plan, row.path);
            string icon = row.depth == 0 ? "PrefabModel Icon" : row.element >= 0 ? "Mesh Icon" : row.mesh ? "MeshFilter Icon" : "GameObject Icon";
            UiTree.Label(parts, UiTree.Icon(icon), new GUIContent(row.name, RowTooltip(row)),
                "  " + (row.element >= 0 ? ElementNote(row, resolved) : RowNote(row, resolved)), picked, focused, resolved.own != CollisionPlan.Sets.None);

            if (e.type == EventType.MouseDown && e.button == 0 && parts.band.Contains(e.mousePosition))
            {
                UiKeys.Claim(PartsKeysName);
                // The picked row's settings are drawn under the tree in this same pass: picked after it.
                string path = row.path;
                Later(() =>
                {
                    pickedRow = path;
                    Repaint();
                    // A picked element is shown on the model.
                    SceneView.RepaintAll();
                });
                e.Use();
            }
        }

        void ShowElements(string meshRow, bool show)
        {
            if (show) openElements.Add(meshRow);
            else openElements.Remove(meshRow);
            Repaint();
        }

        // After an element's name: whether it goes with its mesh or is a part of its own, and what that came to.
        string ElementNote(PartRow row, CollisionPlan.Resolved resolved)
        {
            string size = row.triangles > 0 ? $"{row.triangles} tris, " : "";
            if (!CollisionPlan.IsApart(plan, row.meshRow, row.element)) return size + "with its mesh";
            string note = size + CollisionReport.Method(resolved.method);
            if (!CameTo(row.path, out var node)) return note;
            return note + ": " + Made(node);
        }

        // After a row's name: its method, where its geometry goes, and what the last generation made of it.
        string RowNote(PartRow row, CollisionPlan.Resolved resolved)
        {
            string method = CollisionReport.Method(resolved.method);
            if (resolved.method == CollisionPlan.Method.Join && row.path.Length > 0)
            {
                if (!row.mesh) return "joined above";
                hostOf.TryGetValue(row.path, out string host);
                return "joined into " + (string.IsNullOrEmpty(host) ? "the model" : CollisionHierarchyAnalyzer.NodeName(host));
            }
            joinedInto.TryGetValue(row.path, out int members);
            // A row with no mesh of its own and none joined into it makes nothing: it only passes its settings down.
            if (members == 0) return resolved.own != CollisionPlan.Sets.None ? method + " below" : "";
            string note = method;
            if (members > 1) note += $", {members} meshes";
            if (row.mesh && resolved.apart && (CollisionPlan.Uses(resolved.method) & CollisionPlan.Sets.Elements) != 0) note += ", elements apart";
            if (!CameTo(row.path, out var node)) return note;
            return note + ": " + Made(node);
        }

        // What a row's part came to: by the result while it is of the plan as it stands, else by the preview made of the plan.
        bool CameTo(string row, out CollisionReport.Node node)
        {
            if (PreviewShown) return preview.byRow.TryGetValue(row, out node);
            node = null;
            return !madeOutOfDate && madeByRow.TryGetValue(row, out node);
        }

        // What a part came to, in a few words.
        static string Made(CollisionReport.Node node)
        {
            switch (node.built)
            {
                case CollisionReport.Built.Failed: return "not built";
                case CollisionReport.Built.Kept: return "hand-made kept";
                case CollisionReport.Built.None: return "no collider";
                case CollisionReport.Built.Apart: return $"{node.apart} elements as parts";
                case CollisionReport.Built.Proxy: return $"proxy, {node.resultTriangles} tris";
                case CollisionReport.Built.Wrap: return $"wrap, {node.resultTriangles} tris";
                case CollisionReport.Built.Compound: return $"{node.boxes + node.hulls} convex shapes, {node.resultTriangles} tris";
                case CollisionReport.Built.Lod: return $"LOD{node.lod}, {node.resultTriangles} tris";
                case CollisionReport.Built.Shape: return $"{node.shape}, {node.resultTriangles} tris";
                default: return $"{node.resultTriangles} tris";
            }
        }

        static string RowTooltip(PartRow row)
        {
            if (row.element >= 0)
                return "An element of the mesh: a piece of its surface that touches no other. It goes into its mesh's part unless its row names a method, " +
                       "or the mesh's row takes its elements apart; then it is a part of its own. Picked, its box is drawn on the model." +
                       (row.triangles > 0 ? FormattableString.Invariant($" {row.triangles} triangles, {row.facts.sizeShare:0.#%} of the model's size.") : " Not found on the mesh yet: Find Elements on the mesh's row.");
            if (!row.mesh) return row.depth == 0 ? "The model: what it sets, every part takes unless the part sets its own." : "A group: what it sets, the parts below it take.";
            string words = "A part with a mesh.";
            if (row.facts.handMade) words += " The model holds a collision mesh made by hand for it.";
            if (row.facts.lods > 1) words += $" {row.facts.lods} LOD levels.";
            return words;
        }

        // The picked row's method and the settings its method reads. A change is the row's own from then on.
        void DrawPickedRow()
        {
            var row = partRows.Find(r => r.path == pickedRow) ?? (partRows.Count > 0 ? partRows[0] : null);
            if (row == null) return;
            if (row.element >= 0)
            {
                DrawPickedElement(row);
                return;
            }
            bool model = row.path.Length == 0;
            UiSection.Draw(model ? "Model: " + row.name : row.name, () =>
            {
                var resolved = CollisionPlan.Resolve(plan, row.path);
                DrawMethod(row, model, resolved);
                // The settings of the method the row comes to; Join's and None's rows have none.
                var uses = CollisionPlan.Uses(resolved.method, plan.target);
                DrawSettings(row, resolved, uses);
                if ((uses & CollisionPlan.Sets.Elements) != 0)
                    Setting(row, resolved.apart ? 1 : 0, value => UiFields.Popup("Elements",
                        "A mesh's elements are the pieces of its surface that touch nowhere: a chair's seat, each leg, each bolt. " +
                        "Together: the mesh is one part. Each on Its Own: every element is a part of its own, made by this row's method " +
                        "(Hull: a hull per element, the compound collider of a prop that moves; Auto: a small element gets none, one a convex shape follows is that shape). " +
                        "An element's own row can name another method, or put it back with its mesh. The colliders of one mesh are kept together: as hulls when all are convex, else as one mesh.",
                        value, ElementsOptions), (choice, value) => choice.elements = value + 1);
                if (row.mesh) DrawElementsButton(row);
                DrawRowState(row, model, resolved);
            }, model ? "What the model sets, every part takes unless the part sets its own."
                : "What this row sets, it and the rows below it take; the rest comes from the row above.", "Collision.PickedRow");
        }

        // Find the mesh's elements, or list and fold them once they were found.
        void DrawElementsButton(PartRow row)
        {
            string path = row.path;
            if (!elementsOf.TryGetValue(path, out var list))
            {
                if (UiActions.Button("Find Elements",
                        "Find the mesh's elements and list them under its row, so one can be given its own method or left out. " +
                        "Generate finds them itself wherever the plan takes elements apart.", UiRole.Neutral, JobBlockedBy))
                    Later(() =>
                    {
                        var job = FindElementsJob(path);
                        if (job != null) Run(job);
                    });
                return;
            }
            if (list.count <= 1 && row.elements <= 1)
            {
                UiStatus.Note("The mesh is one element.");
                return;
            }
            bool open = openElements.Contains(path);
            if (UiActions.Button(open ? "Hide Elements" : $"Show Elements ({list.count})",
                    open ? "Fold the mesh's elements away in the tree. What their rows set stays." : "List the mesh's elements under its row."))
                Later(() => ShowElements(path, !open));
        }

        // An element's row: with its mesh, or a part of its own by a method, with that method's settings.
        void DrawPickedElement(PartRow row)
        {
            var meshRow = partRows.Find(r => r.path == row.meshRow);
            UiSection.Draw((meshRow != null ? meshRow.name + " ▸ " : "") + row.name, () =>
            {
                var resolved = CollisionPlan.Resolve(plan, row.path);
                var mesh = CollisionPlan.Resolve(plan, row.meshRow);
                bool meshApart = mesh.apart && mesh.method != CollisionPlan.Method.Join;
                var own = CollisionPlan.Find(plan, row.path);
                var current = own != null ? own.method : CollisionPlan.Method.Inherit;
                // With its mesh is what an element is unless the mesh takes its elements apart: Join says it only there.
                var methods = meshApart ? ElementMethods : ElementMethods.Where(method => method != CollisionPlan.Method.Join).ToArray();
                if (!meshApart && current == CollisionPlan.Method.Join) current = CollisionPlan.Method.Inherit;
                string[] names = Array.ConvertAll(methods, method =>
                    method == CollisionPlan.Method.Inherit ? meshApart ? $"As Its Mesh ({CollisionReport.Method(mesh.method)})" : "With Its Mesh"
                    : method == CollisionPlan.Method.Join ? "With Its Mesh" : CollisionReport.Method(method));
                EditorGUI.BeginChangeCheck();
                int chosen = UiFields.Popup("Method",
                    "With Its Mesh: the element goes into its mesh's part. A method: the element is a part of its own, made by it " +
                    "(None: it gets no collider, and is left out of its mesh's). " + MethodTooltip, Mathf.Max(0, Array.IndexOf(methods, current)), names);
                if (EditorGUI.EndChangeCheck())
                {
                    var method = methods[chosen];
                    Change(() => CollisionPlan.Edit(plan, row.path).method = method);
                }
                bool apart = CollisionPlan.IsApart(plan, row.meshRow, row.element);
                if (apart) DrawSettings(row, resolved, CollisionPlan.Uses(resolved.method, plan.target));
                DrawElementState(row, meshRow, resolved, apart);
            }, "An element of the mesh: with its mesh unless it names a method, or the mesh's row takes its elements apart.", "Collision.PickedElement");
        }

        void DrawElementState(PartRow row, PartRow meshRow, CollisionPlan.Resolved resolved, bool apart)
        {
            if (resolved.own != CollisionPlan.Sets.None)
            {
                UiStatus.Note("Set on this row: " + OwnWords(resolved.own) + ".");
                if (UiActions.Button("Reset to Its Mesh's", "Drop everything this row sets: the element is as its mesh's row says again."))
                    Change(() => CollisionPlan.Reset(plan, row.path));
            }
            if (row.triangles == 0)
                UiStatus.Note("The plan has a row for this element, but the mesh's elements were not found yet: Find Elements on the mesh's row shows which it is.");
            if (!apart)
            {
                UiStatus.Note("It goes into its mesh's part. Name a method to make it a part of its own.");
                return;
            }
            // Its mesh's part decides first: one kept as its hand-made mesh, or made of another LOD, is not taken apart.
            if (meshRow != null)
            {
                hostOf.TryGetValue(meshRow.path, out string host);
                var whole = CollisionPlan.Decide(CollisionPlan.HostSettings(plan, host ?? meshRow.path), plan.target, meshRow.facts);
                if (whole.method == CollisionPlan.Method.Keep && whole.blocked == null)
                {
                    UiStatus.Line(UiState.Warning, "Its mesh keeps the collision mesh made by hand, which is the whole mesh's: its elements are not made. Name another method on the mesh's row.");
                    return;
                }
                if (whole.method == CollisionPlan.Method.Lod)
                {
                    UiStatus.Line(UiState.Warning, "Its mesh is made of another LOD level, whose elements are not these: its elements are not made. Name another method on the mesh's row.");
                    return;
                }
            }
            if (resolved.method == CollisionPlan.Method.Auto)
            {
                if (row.facts.sizeShare < resolved.minDetail)
                    UiStatus.Note(FormattableString.Invariant($"Auto gives it no collider: it is {row.facts.sizeShare:0.#%} of the model's size, under Ignore Parts Under."));
                return;
            }
            string blocked = CollisionPlan.Decide(resolved, plan.target, row.facts).blocked;
            if (blocked != null) UiStatus.Line(UiState.Warning, blocked);
            else if (resolved.method == CollisionPlan.Method.Wrap && !WrapAvailable)
                UiStatus.Line(UiState.Warning, WrapUnavailable);
            if (row.facts.handMade && blocked == null && resolved.method != CollisionPlan.Method.Keep)
                UiStatus.Note(resolved.method == CollisionPlan.Method.None
                    ? "None makes no collider for it, and the collision mesh made by hand that is in the model leaves the FBX with the save, once every part it is of has a collider made or is None."
                    : "The collision mesh made by hand that is in the model leaves the FBX with the save, once every part it is of has a collider made or is None.");
        }

        // The settings a method reads, each at what the row comes to.
        void DrawSettings(PartRow row, CollisionPlan.Resolved resolved, CollisionPlan.Sets uses)
        {
            if ((uses & CollisionPlan.Sets.Tolerance) != 0)
                Setting(row, resolved.tolerance * 100f, value => UiFields.Slider("Tolerance (%)",
                    "How far the collider may stand from the part, as a percentage of the part's size (its bounds diagonal: 2% is 4 cm on 2 m). It decides the triangles: smaller follows the part closer with more of them. Auto takes a part for convex when its hull stands no farther than this.",
                    value, .25f, 10f), (choice, value) => choice.tolerance = value / 100f);
            if ((uses & CollisionPlan.Sets.MinDetail) != 0)
                Setting(row, resolved.minDetail * 100f, value => UiFields.Slider("Ignore Parts Under (%)",
                    "Auto: a part smaller than this percentage of the model's size gets no collider. Proxy, Wrap and Compound: a separate piece of the part smaller than this percentage of the part's size is left out: a bolt, a handle, a wire. 0 keeps everything.",
                    value, 0f, 25f), (choice, value) => choice.minDetail = value / 100f);
            if ((uses & CollisionPlan.Sets.MaxShapes) != 0)
                Setting(row, resolved.maxShapes, value => UiFields.IntSlider("Max Shapes",
                    "Compound: most convex shapes of the part. Each element starts as a shape of its own; while there are more, the two that one shape follows closest are joined, beyond the tolerance where it takes that, and the result says how far. 1 is one hull of the whole part.",
                    value, 1, 32), (choice, value) => choice.maxShapes = value);
            if ((uses & CollisionPlan.Sets.Resolution) != 0)
                Setting(row, resolved.resolution, value => UiFields.IntSlider("Wrap Cells",
                    "Cells of the grid along the part's longest side. A gap narrower than a cell is closed and a piece thinner than one is thickened or lost; more cells follow the part closer and take longer (64: seconds, 128: several times that).",
                    value, CollisionWrap.MinResolution, CollisionWrap.MaxResolution), (choice, value) => choice.resolution = value);
            if ((uses & CollisionPlan.Sets.Primitive) != 0)
                Setting(row, Mathf.Max(0, (int)resolved.primitive - 1), value => UiFields.Popup("Shape",
                    "Closest: the one of a box, a capsule and a sphere that stands closest to the part (a box unless a round shape is clearly closer). Box, Capsule, Sphere: that one. Each holds the whole part.",
                    value, PrimitiveOptions), (choice, value) => choice.primitive = value + 1);
            if ((uses & CollisionPlan.Sets.Lod) != 0)
                Setting(row, resolved.lod, value => UiFields.IntSlider("LOD",
                    "Which of the part's LOD levels is its collider, as it is: every triangle of that mesh.",
                    value, 0, Mathf.Max(1, (row.mesh ? row.facts.lods : 8) - 1)), (choice, value) => choice.lod = value);
            if ((uses & (CollisionPlan.Sets.MaxVertices | CollisionPlan.Sets.MaxTriangles)) != 0) DrawRowTuning(row, resolved, uses);
        }

        void DrawMethod(PartRow row, bool model, CollisionPlan.Resolved resolved)
        {
            var own = CollisionPlan.Find(plan, row.path);
            var current = own != null ? own.method : CollisionPlan.Method.Inherit;
            var methods = model ? ModelMethods : RowMethods;
            string[] names = ModelMethodNames;
            if (model)
            {
                // The model's row has no row above: as above is Auto.
                if (current == CollisionPlan.Method.Inherit || current == CollisionPlan.Method.Join) current = CollisionPlan.Method.Auto;
            }
            else
            {
                var above = CollisionPlan.Resolve(plan, CollisionPlan.Above(row.path));
                names = Array.ConvertAll(RowMethods, method => method == CollisionPlan.Method.Inherit
                    ? $"As Above ({CollisionReport.Method(above.method)})" : CollisionReport.Method(method));
            }
            EditorGUI.BeginChangeCheck();
            int chosen = UiFields.Popup("Method", MethodTooltip, Mathf.Max(0, Array.IndexOf(methods, current)), names);
            if (!EditorGUI.EndChangeCheck()) return;
            var method = model && methods[chosen] == CollisionPlan.Method.Auto ? CollisionPlan.Method.Inherit : methods[chosen];
            Change(() => CollisionPlan.Edit(plan, row.path).method = method);
        }

        // One setting of the picked row: drawn at what the row comes to; a change makes it the row's own.
        void Setting<T>(PartRow row, T value, Func<T, T> draw, Action<CollisionPlan.Choice, T> set)
        {
            EditorGUI.BeginChangeCheck();
            T now = draw(value);
            if (!EditorGUI.EndChangeCheck()) return;
            Change(() => set(CollisionPlan.Edit(plan, row.path), now));
        }

        void DrawRowTuning(PartRow row, CollisionPlan.Resolved resolved, CollisionPlan.Sets uses)
        {
            const CollisionPlan.Sets tuned = CollisionPlan.Sets.MaxVertices | CollisionPlan.Sets.MaxTriangles;
            void Reset() => Change(() =>
            {
                var own = CollisionPlan.Find(plan, row.path);
                if (own == null) return;
                own.maxVertices = -1;
                own.maxTriangles = -1;
            });
            if (!UiSection.Tuning("Collision.PartTuning", (resolved.own & tuned) == 0, Reset)) return;
            if ((uses & CollisionPlan.Sets.MaxVertices) != 0)
                Setting(row, resolved.maxVertices, value => UiFields.IntSlider("Corners per Hull",
                    "Most corners of a convex shape that is not a box. A round part gets more faces with more corners; a box always has 8.",
                    value, 6, 64), (choice, value) => choice.maxVertices = value);
            if ((uses & CollisionPlan.Sets.MaxTriangles) != 0)
                Setting(row, resolved.maxTriangles, value => UiFields.IntSlider("Max Triangles",
                    "Proxy: most triangles of the part's collider, 0 for no limit. Over it the tolerance is raised, up to 2.25×, and the result says how far; a part that still needs more keeps them, and the result says so.",
                    value, 0, 4096), (choice, value) => choice.maxTriangles = value);
        }

        // Under the settings: what the row sets itself, with the way back; what stands against its method; what Auto will do.
        void DrawRowState(PartRow row, bool model, CollisionPlan.Resolved resolved)
        {
            if (resolved.own != CollisionPlan.Sets.None)
            {
                UiStatus.Note((model ? "Changed from the defaults: " : "Set on this row: ") + OwnWords(resolved.own) + ".");
                if (UiActions.Button(model ? "Defaults" : "Reset to As Above",
                    model ? "Give the model's row its defaults again: Auto at 2%. The rows below keep what they set."
                        : "Drop everything this row sets: it is as the row above again."))
                    Change(() => CollisionPlan.Reset(plan, row.path));
            }
            if (!row.mesh)
            {
                // A group names the method of the parts below it: what stands against it on every one of them is said here too.
                if (plan.target == CollisionPlan.Target.Dynamic && CollisionPlan.IsMesh(resolved.method))
                    UiStatus.Line(UiState.Warning, CollisionPlan.Decide(resolved, plan.target, new CollisionPlan.Facts { handMade = true, lods = int.MaxValue }).blocked);
                return;
            }
            if (resolved.method == CollisionPlan.Method.Auto)
            {
                if (row.facts.handMade)
                    UiStatus.Note("Auto keeps the collision mesh made by hand that is in the model. Name a method to make another in its place: the one made by hand then leaves the FBX with the save.");
                else if (row.facts.sizeShare < resolved.minDetail)
                    UiStatus.Note(FormattableString.Invariant($"Auto gives it no collider: it is {row.facts.sizeShare:0.#%} of the model's size, under Ignore Parts Under."));
                return;
            }
            string blocked = CollisionPlan.Decide(resolved, plan.target, row.facts).blocked;
            if (blocked != null) UiStatus.Line(UiState.Warning, blocked);
            else if (resolved.method == CollisionPlan.Method.Wrap && !WrapAvailable)
                UiStatus.Line(UiState.Warning, WrapUnavailable);
        }

        static string OwnWords(CollisionPlan.Sets own)
        {
            var words = new List<string>();
            if ((own & CollisionPlan.Sets.Method) != 0) words.Add("method");
            if ((own & CollisionPlan.Sets.Tolerance) != 0) words.Add("tolerance");
            if ((own & CollisionPlan.Sets.MinDetail) != 0) words.Add("ignore parts under");
            if ((own & CollisionPlan.Sets.Resolution) != 0) words.Add("wrap cells");
            if ((own & CollisionPlan.Sets.Primitive) != 0) words.Add("shape");
            if ((own & CollisionPlan.Sets.Lod) != 0) words.Add("LOD");
            if ((own & CollisionPlan.Sets.MaxVertices) != 0) words.Add("corners per hull");
            if ((own & CollisionPlan.Sets.MaxTriangles) != 0) words.Add("max triangles");
            if ((own & CollisionPlan.Sets.Elements) != 0) words.Add("elements");
            if ((own & CollisionPlan.Sets.MaxShapes) != 0) words.Add("max shapes");
            return string.Join(", ", words);
        }

        // A wrap fills the part into a grid with the voxel remesh: a project that turned that library off has none.
        static bool WrapAvailable => !MeshLabProjectSettings.Instance.disabledLibraryIds.Contains(MeshLabLibraries.Remesh);
        const string WrapUnavailable = "Wrap needs the Remesh library, which is turned off in Project Settings ▸ Mesh Lab";

        // ── Generate ──

        /// <summary>
        /// The colliders the plan makes, one source each: its geometry is the meshes joined into it, in the frame of
        /// the first one's node, where its collider is kept. Main thread: reads the hierarchy, no mesh data.
        /// </summary>
        List<Source> PartSources(out float modelSize)
        {
            var root = ctx.LodGroup.transform;
            var meshes = SourceMeshes();
            var facts = ReadFacts(root, meshes);
            modelSize = ModelSize(root, meshes);
            var byRow = new Dictionary<string, List<Source>>(StringComparer.Ordinal);
            var rows = new List<string>();
            foreach (var mesh in meshes)
            {
                string row = RowPath(root, mesh);
                if (!byRow.TryGetValue(row, out var list))
                {
                    byRow[row] = list = new List<Source>();
                    rows.Add(row);
                }
                list.Add(mesh);
            }

            bool wrap = WrapAvailable;
            var parts = new List<Source>();
            foreach (var part in CollisionPlan.Parts(plan, rows))
            {
                var first = byRow[part.members[0]][0];
                var frame = NodeOf(root, first) ?? root;
                var settings = CollisionPlan.HostSettings(plan, part.host);
                var source = new Source
                {
                    entry = first.entry, mesh = first.mesh, meshName = first.meshName, path = PartName(root, part.host),
                    host = part.host, row = settings, members = new List<PartMember>(),
                };
                source.node = new CollisionReport.Node { path = source.path, mesh = first.meshName };
                var known = new CollisionPlan.Facts { handMade = true, lods = int.MaxValue, hullAir = -1 };
                var size = new Bounds();
                foreach (string member in part.members)
                    foreach (var piece in byRow[member])
                    {
                        var made = MemberOf(root, piece, member, frame);
                        // Another level's mesh lies in its own renderer's frame, which need not be the source level's.
                        if (settings.method == CollisionPlan.Method.Lod)
                        {
                            var from = made.node != null ? made.node : frame;
                            made.mesh = LodMesh(piece, settings.lod, ref from);
                            made.toPart = frame.worldToLocalMatrix * from.localToWorldMatrix;
                            made.mirrored = made.toPart.determinant < 0;
                        }
                        var bounds = InModel(piece.mesh.bounds, made.toModel);
                        if (source.members.Count > 0) size.Encapsulate(bounds);
                        else size = bounds;
                        source.members.Add(made);
                        // A joined part has a hand-made mesh when every mesh of it has, and the LOD levels all of them have.
                        var its = facts[member];
                        known.handMade &= its.handMade;
                        known.lods = Mathf.Min(known.lods, its.lods);
                        // Each mesh row's share was measured against the model: the part's is its own box against the same.
                        known.sizeShare = its.sizeShare > 0 ? its.sizeShare : known.sizeShare;
                    }
                if (part.members.Count > 1) known.sizeShare = modelSize > 0 ? size.size.magnitude / modelSize : 1f;
                source.facts = known;
                // Every reason but the hull's is known before a mesh is read: a part Auto leaves alone is not read at all.
                source.decision = CollisionPlan.Decide(settings, plan.target, known);
                if (source.decision.method == CollisionPlan.Method.Wrap && source.decision.blocked == null && !wrap)
                    source.decision.blocked = WrapUnavailable;
                // A part kept as its hand-made mesh, or made of another level's mesh, is not taken apart: the
                // elements are the source level's, and the hand-made mesh is the whole mesh's.
                bool whole = source.decision.method == CollisionPlan.Method.Keep || source.decision.method == CollisionPlan.Method.Lod;
                foreach (var made in source.members) made.elements = !whole && CollisionPlan.LooksAtElements(plan, made.row);
                parts.Add(source);
            }
            return parts;
        }

        // A source mesh as a member of a part whose frame is the given node's.
        static PartMember MemberOf(Transform root, Source piece, string row, Transform frame)
        {
            var own = NodeOf(root, piece);
            var node = own != null ? own : frame;
            var toPart = frame.worldToLocalMatrix * node.localToWorldMatrix;
            return new PartMember
            {
                mesh = piece.mesh, sourceMesh = piece.mesh, entry = piece.entry, name = piece.meshName, node = own, row = row,
                path = PartName(root, row), toPart = toPart, mirrored = toPart.determinant < 0,
                toModel = root.worldToLocalMatrix * node.localToWorldMatrix,
            };
        }

        // The model's size: the diagonal of the box of its source meshes along its own axes.
        static float ModelSize(Transform root, List<Source> meshes)
        {
            var model = new Bounds();
            bool any = false;
            foreach (var mesh in meshes)
            {
                var node = NodeOf(root, mesh);
                var bounds = InModel(mesh.mesh.bounds, node != null ? root.worldToLocalMatrix * node.localToWorldMatrix : Matrix4x4.identity);
                if (any) model.Encapsulate(bounds);
                else model = bounds;
                any = true;
            }
            return model.size.magnitude;
        }

        // A part as the result names it: the names of the nodes down to its row, the model's own for the model's row.
        static string PartName(Transform root, string host)
        {
            if (string.IsNullOrEmpty(host)) return root.name;
            if (host[0] == '~') return Uri.UnescapeDataString(host.Substring(1));
            return string.Join("/", host.Split('/').Select(Readable));
        }

        // A step of a path as a name: the node's, with its number among the nodes of that name where it is not the first.
        static string Readable(string step)
        {
            string name = CollisionHierarchyAnalyzer.NodeName(step);
            int ordinal = step.LastIndexOf('[');
            return ordinal < 0 || step.EndsWith("[0]", StringComparison.Ordinal) ? name : name + step.Substring(ordinal);
        }

        // The mesh of the part a source belongs to on another LOD level, with the node it lies on, or null.
        Mesh LodMesh(Source source, int level, ref Transform node)
        {
            foreach (var entry in LodEntries(source))
            {
                if (entry.lodIndex != level) continue;
                node = entry.renderer.transform;
                return entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh;
            }
            return null;
        }

        // Whether a part's collider is made: not one left alone, kept as its hand-made mesh, or with no collider.
        static bool IsBuilt(Source part) =>
            part.decision.blocked == null && part.decision.method != CollisionPlan.Method.Keep && part.decision.method != CollisionPlan.Method.None;

        // Main thread: a mesh a step, each in its own frame. A part that is not built is read all the same where
        // the plan may make its meshes' elements parts of their own.
        static IEnumerator<float> ReadParts(List<Source> parts)
        {
            int total = Mathf.Max(1, parts.Sum(part => part.members.Count)), done = 0;
            foreach (var part in parts)
            {
                bool built = IsBuilt(part);
                foreach (var member in part.members)
                {
                    if (part.error == null && (built || member.elements)) part.error = ReadMember(member, part.row.lod);
                    yield return ++done / (float)total;
                }
            }
        }

        // A member's mesh into plain arrays, or why it cannot be read.
        static string ReadMember(PartMember member, int lod)
        {
            if (member.mesh == null) return $"{member.name} has no mesh on LOD{lod}";
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                readable = MeshAccess.Readable(member.mesh, out isCopy);
                if (!CollisionMeshBuilder.ValidateSource(readable, out string error)) return error;
                CollisionMeshBuilder.ExtractMeshData(readable, out member.positions, out member.indices);
                return null;
            }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        // Worker: plain arrays only. First each part is put together of its meshes, the elements the plan makes
        // parts of their own taken out of them as sources of their own, after their part; then every one is
        // built. A part is one piece of work; its build looks at the cancel between its steps. wrap: whether
        // the Remesh library is on, read on the main thread.
        // Returns what the model's triangle limit came to, null with no limit.
        static CollisionBudget.Result BuildParts(List<Source> parts, CollisionPlan.Model plan, CollisionPlan.Target target, float modelSize, bool wrap, UiJobWorker worker)
        {
            // One build at a time: a preview given up may still be inside a part (the shell's native call does not
            // look at the cancel) when Generate, or the next preview, starts.
            bool mine = false;
            try
            {
                while (!mine)
                {
                    worker.ThrowIfCancelled();
                    System.Threading.Monitor.TryEnter(BuildGate, 50, ref mine);
                }
                return BuildPartsInTurn(parts, plan, target, modelSize, wrap, worker);
            }
            finally
            {
                if (mine) System.Threading.Monitor.Exit(BuildGate);
            }
        }

        static readonly object BuildGate = new object();

        /// <summary>What a part's build came to, kept by the part's key: its results are read from then on, never changed.</summary>
        sealed class BuiltPart
        {
            float hullAir;
            CollisionPlan.Decision decision;
            CollisionProxy.Result proxy;
            CollisionConvex.Result shape;
            CollisionWrap.Result wrap;
            CollisionCompound.Result compound;
            Vector3[] madePositions;
            int[] madeIndices;

            internal static BuiltPart Of(Source part) => new BuiltPart
            {
                hullAir = part.facts.hullAir, decision = part.decision, proxy = part.proxy, shape = part.shape, wrap = part.wrap,
                compound = part.compound, madePositions = part.madePositions, madeIndices = part.madeIndices,
            };

            internal void GiveTo(Source part)
            {
                part.facts.hullAir = hullAir;
                part.decision = decision;
                part.proxy = proxy;
                part.shape = shape;
                part.wrap = wrap;
                part.compound = compound;
                part.madePositions = madePositions;
                part.madeIndices = madeIndices;
            }
        }

        /// <summary>What the model's triangle limit came to over parts of these keys: the proxies it loosened, in the parts' order.</summary>
        sealed class FittedModel
        {
            internal CollisionBudget.Result result;
            internal CollisionProxy.Result[] loosened;
        }

        // The parts built since the window opened, by what each was made of: a part whose geometry and settings
        // stand as they were is not made again, by Generate or by the preview. Of every model: a key is the
        // geometry itself.
        static readonly CollisionPartCache<BuiltPart> BuiltParts = new CollisionPartCache<BuiltPart>();
        static readonly CollisionPartCache<FittedModel> FittedModels = new CollisionPartCache<FittedModel>();
        // A proxy part's builds at each step of its tolerance (CollisionBudget.Part.steps) by the part's key: another
        // limit for the model asks for the same steps, so the slider is moved without a build.
        static readonly CollisionPartCache<CollisionProxy.Result[]> LoosenedParts = new CollisionPartCache<CollisionProxy.Result[]>();

        /// <summary>How many parts were built, and how many taken as built before: what a test reads.</summary>
        internal static int PartsBuilt => BuiltParts.Misses;
        internal static int PartsReused => BuiltParts.Hits;

        /// <summary>Every part is built anew from now on: a test that counts the builds starts with none kept.</summary>
        internal static void ForgetBuiltParts()
        {
            BuiltParts.Clear();
            FittedModels.Clear();
            LoosenedParts.Clear();
        }

        static CollisionBudget.Result BuildPartsInTurn(List<Source> parts, CollisionPlan.Model plan, CollisionPlan.Target target, float modelSize, bool wrap, UiJobWorker worker)
        {
            var all = new List<Source>();
            var numbered = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var part in parts)
            {
                worker.ThrowIfCancelled();
                all.Add(part);
                if (part.error == null) PutTogether(part, plan, target, modelSize, wrap, numbered, all);
                worker.Alive();
            }
            // In the parts' order: each part's key, and the parts built before taken from the cache. A part with the
            // same key as one earlier in this run waits for it (the cache gives it that part's build, as it did when
            // the parts were built one after another).
            var toBuild = new List<int>();
            var waiting = new List<int>();
            var firstOfKey = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < all.Count; i++)
            {
                worker.ThrowIfCancelled();
                var part = all[i];
                if (part.error != null || part.positions == null || part.apartWhole || !IsBuilt(part)) continue;
                part.key = CollisionPartKey.Of(part.positions, part.indices, part.row, target, part.facts, part.decision.method);
                if (!firstOfKey.Add(part.key)) { waiting.Add(i); continue; }
                if (BuiltParts.TryGet(part.key, out var before)) before.GiveTo(part);
                else toBuild.Add(i);
            }
            BuildAll(all, toBuild, target, worker);
            // In order again: what was built goes into the cache, then the parts that wait for it take it.
            foreach (int i in toBuild) BuiltParts.Put(all[i].key, BuiltPart.Of(all[i]));
            foreach (int i in waiting)
                if (BuiltParts.TryGet(all[i].key, out var built)) built.GiveTo(all[i]);
            var budget = plan.maxTriangles > 0 ? FitModel(all, plan.maxTriangles, worker) : null;
            BuiltParts.EndRun();
            FittedModels.EndRun();
            LoosenedParts.EndRun();
            parts.Clear();
            parts.AddRange(all);
            worker.Report(1f);
            return budget;
        }

        /// <summary>
        /// The parts at <paramref name="indices"/> built on the cores, each on its own: every generator is pure data
        /// over its part, so a part comes out as it would one after another. A wrap goes through the native voxel
        /// remesh, which is not known to be safe from two threads and holds a large grid, so the wraps are built one
        /// at a time after the rest. A core is left to the editor. Progress is the parts done and the share of each in flight.
        /// </summary>
        static void BuildAll(List<Source> all, List<int> indices, CollisionPlan.Target target, UiJobWorker worker)
        {
            if (indices.Count == 0) { worker.Report(1f); return; }
            var shares = new float[indices.Count];
            var gate = new object();
            void Progress(int slot, float done)
            {
                float sum = 0;
                lock (gate)
                {
                    shares[slot] = Mathf.Clamp01(done);
                    foreach (float share in shares) sum += share;
                }
                worker.Report(sum / shares.Length, all[indices[slot]].path);
            }
            void Build(int slot)
            {
                worker.ThrowIfCancelled();
                BuildPart(all[indices[slot]], target, worker, done => Progress(slot, done));
                Progress(slot, 1f);
            }
            // Every part is built beside the others, the wraps started first: theirs are the longest builds. Their
            // voxel fill, native and over a large grid, takes one wrap at a time (CollisionWrap's own gate); the rest
            // of a wrap runs beside the other parts.
            var together = new List<int>();
            for (int slot = 0; slot < indices.Count; slot++)
                if (all[indices[slot]].decision.method == CollisionPlan.Method.Wrap) together.Add(slot);
            for (int slot = 0; slot < indices.Count; slot++)
                if (all[indices[slot]].decision.method != CollisionPlan.Method.Wrap) together.Add(slot);
            var options = new ParallelOptions
            {
                CancellationToken = worker.Token,
                MaxDegreeOfParallelism = Mathf.Max(1, Environment.ProcessorCount - 1),
            };
            try
            {
                if (together.Count == 1) Build(together[0]);
                else if (together.Count > 1) Parallel.ForEach(Partitioner.Create(together, EnumerablePartitionerOptions.NoBuffering), options, Build);
            }
            catch (AggregateException failed)
            {
                // The first cause as it was thrown: a cancel stays a cancel, a stall a stall.
                var inner = failed.Flatten().InnerExceptions;
                Exception cause = null;
                foreach (var e in inner) if (e is OperationCanceledException) { cause = e; break; }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cause ?? inner[0]).Throw();
            }
        }

        // The model's triangle limit over the parts as they were built: the proxies loosened for it are the parts' now.
        static CollisionBudget.Result FitModel(List<Source> all, int limit, UiJobWorker worker)
        {
            var counted = new List<CollisionBudget.Part>();
            var of = new List<Source>();
            foreach (var part in all)
            {
                if (part.error != null || part.positions == null || part.apartWhole || !IsBuilt(part)) continue;
                var one = new CollisionBudget.Part();
                switch (part.decision.method)
                {
                    case CollisionPlan.Method.Proxy:
                        if (part.proxy == null || !part.proxy.ok) continue;
                        one.positions = part.positions;
                        one.indices = part.indices;
                        one.settings = CollisionPlan.Proxy(part.row);
                        one.proxy = part.proxy;
                        if (LoosenedParts.TryGet(part.key, out var steps)) one.steps = steps;
                        break;
                    case CollisionPlan.Method.Lod:
                        one.triangles = part.indices.Length / 3;
                        break;
                    case CollisionPlan.Method.Wrap:
                    case CollisionPlan.Method.Compound:
                        if (part.madeIndices == null) continue;
                        one.triangles = part.madeIndices.Length / 3;
                        break;
                    default:
                        if (part.shape == null || !part.shape.ok) continue;
                        one.triangles = part.shape.triangles;
                        break;
                }
                counted.Add(one);
                of.Add(part);
            }
            // The same parts under the same limit come to the same: the fit makes a proxy several times over, the longest of a generation.
            var key = new System.Text.StringBuilder().Append(limit);
            foreach (var part in of) key.Append('|').Append(part.key);
            string fitKey = key.ToString();
            if (!FittedModels.TryGet(fitKey, out var fitted))
            {
                fitted = new FittedModel { loosened = new CollisionProxy.Result[counted.Count] };
                fitted.result = CollisionBudget.Fit(limit, counted, worker.Token, done => worker.Report(done, "the model's triangle limit"));
                for (int i = 0; i < counted.Count; i++)
                {
                    if (counted[i].loosened) fitted.loosened[i] = counted[i].proxy;
                    if (counted[i].steps != null) LoosenedParts.Put(of[i].key, counted[i].steps);
                }
                FittedModels.Put(fitKey, fitted);
            }
            for (int i = 0; i < of.Count; i++)
            {
                var loosened = fitted.loosened[i];
                if (loosened == null) continue;
                of[i].proxy = loosened;
                of[i].madePositions = loosened.positions;
                of[i].madeIndices = loosened.indices;
                of[i].node.modelLimit = limit;
            }
            return fitted.result;
        }

        // A part's geometry in its frame: its meshes, without the elements that are parts of their own.
        static void PutTogether(Source part, CollisionPlan.Model plan, CollisionPlan.Target target, float modelSize, bool wrap,
            Dictionary<string, int> numbered, List<Source> all)
        {
            bool built = IsBuilt(part);
            var positions = new List<Vector3>();
            var indices = new List<int>();
            int apartCount = 0;
            // Whether anything with a surface is left for the part itself.
            bool rest = false;
            foreach (var member in part.members)
            {
                if (member.positions == null) continue;
                bool[] apart = null;
                if (member.elements)
                {
                    member.found = CollisionElements.Find(member.positions, member.indices);
                    // Meshes of one row (unusual) number their elements on from each other.
                    numbered.TryGetValue(member.row, out member.firstElement);
                    numbered[member.row] = member.firstElement + member.found.count;
                    var ofRow = CollisionPlan.Apart(plan, member.row, member.firstElement + member.found.count);
                    apart = new bool[member.found.count];
                    Array.Copy(ofRow, member.firstElement, apart, 0, apart.Length);
                    for (int e = 0; e < apart.Length; e++)
                    {
                        // Faces without area are no part: they stay with their mesh, whose own build passes them by.
                        bool surface = member.found.HasSurface(e);
                        if (!surface) apart[e] = false;
                        else if (!apart[e]) rest = true;
                        if (!apart[e]) continue;
                        all.Add(ElementSource(member, e, plan, target, modelSize, wrap));
                        apartCount++;
                    }
                }
                else rest = true;
                if (built) CollisionElements.AddRest(member.positions, member.indices, member.found, apart, member.toPart, member.mirrored, positions, indices);
            }
            part.node.apart = apartCount;
            if (!built) return;
            part.positions = positions.ToArray();
            part.indices = indices.ToArray();
            // Nothing is left of it: every element with a surface went its own way.
            part.apartWhole = !rest && apartCount > 0;
        }

        // One element of a mesh as a source of its own, in its mesh's frame, where its collider is kept.
        static Source ElementSource(PartMember member, int element, CollisionPlan.Model plan, CollisionPlan.Target target, float modelSize, bool wrap)
        {
            int number = member.firstElement + element;
            string row = CollisionPlan.Element(member.row, number);
            var settings = CollisionPlan.Resolve(plan, row);
            var facts = new CollisionPlan.Facts
            {
                element = true, lods = 1, hullAir = -1,
                sizeShare = modelSize > 0 ? SizeInModel(member.found.min[element], member.found.max[element], member.toModel) / modelSize : 1f,
            };
            string path = member.path + " ▸ element " + (number + 1);
            var source = new Source
            {
                entry = member.entry, mesh = member.sourceMesh, meshName = member.name, path = path, host = row, row = settings,
                members = new List<PartMember> { member }, owner = member, element = true, facts = facts,
                decision = CollisionPlan.Decide(settings, target, facts),
                node = new CollisionReport.Node { path = path, mesh = member.name },
            };
            // As on a mesh's row: a wrap is not built where the project turned its library off (read on the main thread).
            if (source.decision.method == CollisionPlan.Method.Wrap && source.decision.blocked == null && !wrap)
                source.decision.blocked = WrapUnavailable;
            if (IsBuilt(source))
                CollisionElements.Take(member.positions, member.indices, member.found, element, out source.positions, out source.indices);
            return source;
        }

        // A box's size (its diagonal) along the model's axes.
        static float SizeInModel(Vector3 min, Vector3 max, Matrix4x4 toModel)
        {
            Vector3 low = Vector3.zero, high = Vector3.zero;
            for (int corner = 0; corner < 8; corner++)
            {
                var point = toModel.MultiplyPoint3x4(new Vector3((corner & 1) != 0 ? max.x : min.x, (corner & 2) != 0 ? max.y : min.y, (corner & 4) != 0 ? max.z : min.z));
                low = corner == 0 ? point : Vector3.Min(low, point);
                high = corner == 0 ? point : Vector3.Max(high, point);
            }
            return (high - low).magnitude;
        }

        static void BuildPart(Source part, CollisionPlan.Target target, UiJobWorker worker, Action<float> progress)
        {
            if (part.apartWhole) return;
            CollisionConvex.Result hull = null;
            if (part.row.method == CollisionPlan.Method.Auto)
            {
                // Auto's last question, the one that needs the mesh: does a convex shape follow the part.
                hull = CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Hull), worker.Token);
                part.facts.hullAir = hull.ok && hull.diagonal > 0 ? hull.air / hull.diagonal : -1;
                part.decision = CollisionPlan.Decide(part.row, target, part.facts);
            }
            switch (part.decision.method)
            {
                case CollisionPlan.Method.Proxy:
                    part.proxy = CollisionProxy.Build(part.positions, part.indices, CollisionPlan.Proxy(part.row), worker.Token, progress);
                    if (!part.proxy.ok) break;
                    part.madePositions = part.proxy.positions;
                    part.madeIndices = part.proxy.indices;
                    break;
                case CollisionPlan.Method.Wrap:
                    part.wrap = CollisionWrap.Build(part.positions, part.indices, CollisionPlan.Wrap(part.row), worker.Token, progress);
                    if (!part.wrap.ok) break;
                    part.madePositions = part.wrap.positions;
                    part.madeIndices = part.wrap.indices;
                    break;
                case CollisionPlan.Method.Compound:
                    part.compound = CollisionCompound.Build(part.positions, part.indices, CollisionPlan.Compound(part.row), worker.Token, progress);
                    if (!part.compound.ok) break;
                    Together(part.compound.shapes, out part.madePositions, out part.madeIndices);
                    break;
                case CollisionPlan.Method.Hull:
                    part.shape = hull ?? CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Hull), worker.Token);
                    break;
                case CollisionPlan.Method.Primitive:
                    part.shape = CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Primitive), worker.Token);
                    break;
            }
        }

        // A compound's shapes as one mesh, for the fit.
        static void Together(List<CollisionShapes.Shape> shapes, out Vector3[] positions, out int[] indices)
        {
            var points = new List<Vector3>();
            var faces = new List<int>();
            foreach (var shape in shapes)
            {
                int offset = points.Count;
                points.AddRange(shape.positions);
                foreach (int index in shape.indices) faces.Add(index + offset);
            }
            positions = points.ToArray();
            indices = faces.ToArray();
        }

        /// <summary>A collider made: the source it was made as, its geometry in the frame of the mesh it is kept on, and whether it is convex.</summary>
        sealed class Piece
        {
            internal Source part;
            internal Vector3[] positions;
            internal int[] indices;
            internal bool convex;
        }

        /// <summary>A collider as the views draw it by its method: one piece's edges as pairs of points, in the frame of the mesh it is kept on.</summary>
        sealed class Shown
        {
            internal Transform source;
            internal CollisionPlan.Method method;
            internal Vector3[] lines;
            // The same edges as a mesh of lines, made when the 3D view first draws the piece: the view keeps its ribbons by this mesh.
            internal Mesh wire;
        }

        // What the last generation made, piece by piece; empty in the modes that make no parts.
        readonly List<Shown> shownPieces = new List<Shown>();
        /// <summary>The method of each piece the views draw, in the order they were made.</summary>
        internal List<CollisionPlan.Method> ShownMethods => PiecesShown.ConvertAll(piece => piece.method);

        // A piece's edges as pairs of points. Plain data, any thread.
        static Vector3[] EdgesOf(Piece piece)
        {
            var edges = MeshViewport3D.EdgeIndices(new[] { piece.indices }, new[] { MeshTopology.Triangles }, System.Threading.CancellationToken.None);
            var lines = new Vector3[edges.Count];
            for (int i = 0; i < lines.Length; i++) lines[i] = piece.positions[edges[i]];
            return lines;
        }

        // Main thread: the node a part's collider is kept on, in whose frame its pieces lie.
        static Transform PlaceOf(Source part)
        {
            var renderer = part.entry?.renderer;
            return renderer != null ? renderer.transform : null;
        }

        // The pieces in the Scene view, each in its method's colour. False when the result is not one of parts.
        bool DrawPiecesInScene()
        {
            var pieces = PiecesShown;
            // A preview that makes nothing is drawn as nothing: the result of the plan before is not drawn in its place.
            if (pieces.Count == 0) return PreviewShown;
            foreach (var piece in pieces)
                using (new Handles.DrawingScope(CollisionPalette.Of(piece.method),
                           piece.source != null ? piece.source.localToWorldMatrix : ctx.LodGroup.transform.localToWorldMatrix))
                    Handles.DrawLines(piece.lines);
            return true;
        }

        bool DrawPiecesIn3D(MeshViewport3D view)
        {
            var pieces = PiecesShown;
            if (pieces.Count == 0) return PreviewShown;
            for (int i = 0; i < pieces.Count; i++)
                view.DrawLineMesh(ShownWire(i), ctx.PreviewMatrix(pieces[i].source), CollisionPalette.Of(pieces[i].method));
            return true;
        }

        /// <summary>A piece's edges as the mesh of lines the 3D view draws: made once, the same until the result, or the preview, is given up.</summary>
        internal Mesh ShownWire(int index)
        {
            var piece = PiecesShown[index];
            if (!piece.wire) piece.wire = WireOf(piece.lines);
            return piece.wire;
        }

        // Pairs of points as a mesh of lines: the 3D view builds a piece's ribbons once for it, not on every repaint.
        static Mesh WireOf(Vector3[] lines)
        {
            var indices = new int[lines.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            var wire = new Mesh { name = "CollisionPiece_Wire", hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            wire.vertices = lines;
            wire.SetIndices(indices, MeshTopology.Lines, 0);
            return wire;
        }

        // The key to the views' colours: the methods the pieces drawn have a collider of.
        void DrawMethodKey()
        {
            var pieces = PiecesShown;
            if (pieces.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (var method in CollisionPalette.Made)
                    if (pieces.Exists(piece => piece.method == method))
                        UiStatus.Swatch(CollisionPalette.Of(method), CollisionReport.Method(method), CollisionPalette.Says(method), true);
                GUILayout.FlexibleSpace();
            }
        }

        // Main thread: each part's collider, its lines in the log and the report; then the colliders of each source
        // mesh as the meshes the sidecar and the FBX keep.
        static IEnumerator<float> MakeParts(List<Source> parts, List<Mesh> made, List<GeneratedCollisionInfo> infos, List<Shown> shown)
        {
            var pieces = new List<Piece>();
            for (int i = 0; i < parts.Count; i++)
            {
                ReportPart(parts[i], pieces, false);
                yield return (i + 1f) / (parts.Count + 1);
            }
            KeepTogether(pieces, made, infos);
            // Each piece's edges, for the views that colour a collider by its method.
            foreach (var piece in pieces)
            {
                shown.Add(new Shown { source = PlaceOf(piece.part), method = piece.part.decision.method, lines = EdgesOf(piece) });
                yield return 1f;
            }
            yield return 1f;
        }

        // What a part came to, into its node, and the pieces of its collider. Plain data: the preview calls it on
        // its worker, quiet, with nothing to the log; Generate on the main thread, with the part's lines in it.
        static void ReportPart(Source part, List<Piece> pieces, bool quiet)
        {
            var node = part.node;
            node.sourceTriangles = part.indices != null ? part.indices.Length / 3 : 0;
            node.members = part.element ? 1 : part.members.Count;
            node.why = part.decision.why;
            string error = part.error ?? part.decision.blocked ?? (part.apartWhole ? null : MadeError(part));
            if (error != null)
            {
                node.built = CollisionReport.Built.Failed;
                node.error = error;
                if (!quiet) UvtLog.Warn($"Collision for {part.path} was not built: {error}");
            }
            else if (part.apartWhole) node.built = CollisionReport.Built.Apart;
            else MakePart(part, pieces, quiet);
        }

        // The mesh a source's collider is kept on: an element's own mesh, a part's first.
        static PartMember Owner(Source part) => part.owner ?? part.members[0];

        // The colliders made of one source mesh (what was made of the mesh itself, and of the elements taken out of
        // it) are one result: hulls when every one is convex, else one mesh that is not, which a model that stands
        // still collides with as well.
        static void KeepTogether(List<Piece> pieces, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            var byOwner = new Dictionary<PartMember, List<Piece>>();
            var owners = new List<PartMember>();
            foreach (var piece in pieces)
            {
                var owner = Owner(piece.part);
                if (!byOwner.TryGetValue(owner, out var list))
                {
                    byOwner[owner] = list = new List<Piece>();
                    owners.Add(owner);
                }
                list.Add(piece);
            }
            foreach (var owner in owners)
            {
                var list = byOwner[owner];
                var first = list[0].part;
                bool hulls = list.All(piece => piece.convex);
                string name = first.mesh.name + "_collision";
                if (hulls)
                    foreach (var piece in list) made.Add(CollisionMeshBuilder.CreateMesh(name, piece.positions, piece.indices));
                else
                {
                    var positions = new List<Vector3>();
                    var indices = new List<int>();
                    foreach (var piece in list)
                    {
                        int offset = positions.Count;
                        positions.AddRange(piece.positions);
                        foreach (int index in piece.indices) indices.Add(index + offset);
                        piece.part.node.inOneMesh = piece.convex;
                    }
                    made.Add(CollisionMeshBuilder.CreateMesh(name, positions.ToArray(), indices.ToArray()));
                }
                infos.Add(new GeneratedCollisionInfo
                {
                    meshName = first.meshName,
                    // A compound is several pieces of one part: a part is counted once.
                    sourceTriCount = list.Select(piece => piece.part).Distinct().Sum(part => part.node.sourceTriangles),
                    resultTriCount = list.Sum(piece => piece.indices.Length / 3),
                    hullCount = hulls ? list.Count : 1,
                    hierarchyPath = first.element ? owner.path : first.path,
                    sourceTransform = first.entry.renderer != null ? first.entry.renderer.transform : null,
                    kept = hulls ? CollisionMode.ConvexDecomposition : CollisionMode.Simplified,
                });
            }
        }

        // Why a part that was to be built has no result, or null.
        static string MadeError(Source part)
        {
            switch (part.decision.method)
            {
                case CollisionPlan.Method.Proxy: return part.proxy == null ? "The proxy was not built" : part.proxy.ok ? null : part.proxy.error ?? "No result";
                case CollisionPlan.Method.Wrap: return part.wrap == null ? "The wrap was not built" : part.wrap.ok ? null : part.wrap.error ?? "No result";
                case CollisionPlan.Method.Compound: return part.compound == null ? "The compound was not built" : part.compound.ok ? null : part.compound.error ?? "No result";
                case CollisionPlan.Method.Hull:
                case CollisionPlan.Method.Primitive: return part.shape == null ? "The shape was not fitted" : part.shape.ok ? null : part.shape.error ?? "No result";
                case CollisionPlan.Method.Lod: return part.positions == null ? "The LOD was not read" : null;
                default: return null;
            }
        }

        // A part's collider, added to the pieces (a compound's shapes each a piece, nothing for a part that has
        // none), and what the report says of it.
        static void MakePart(Source part, List<Piece> pieces, bool quiet)
        {
            var node = part.node;
            var piece = new Piece { part = part };
            switch (part.decision.method)
            {
                case CollisionPlan.Method.Keep:
                    node.built = CollisionReport.Built.Kept;
                    return;
                case CollisionPlan.Method.None:
                    node.built = CollisionReport.Built.None;
                    return;
                case CollisionPlan.Method.Compound:
                {
                    var result = part.compound;
                    var settings = CollisionPlan.Compound(part.row);
                    node.built = CollisionReport.Built.Compound;
                    node.boxes = result.boxes;
                    node.hulls = result.hulls;
                    node.leftOutParts = result.leftOut;
                    node.hiddenParts = result.absorbed;
                    node.tolerance = result.tolerance;
                    node.joinedAt = result.joinedAt;
                    node.shapeLimit = settings.maxShapes;
                    node.ignoredUnder = result.diagonal * settings.minDetail;
                    node.resultTriangles = result.triangles;
                    foreach (var shape in result.shapes)
                        pieces.Add(new Piece { part = part, positions = shape.positions, indices = shape.indices, convex = true });
                    if (!quiet) UvtLog.Info($"Collision compound for {part.path}: {result.boxes} boxes, {result.hulls} hulls from {result.elements} elements; " +
                                $"{result.absorbed} inside another, {result.leftOut} small ones left out.");
                    return;
                }
                case CollisionPlan.Method.Proxy:
                {
                    var result = part.proxy;
                    var settings = CollisionPlan.Proxy(part.row);
                    node.built = CollisionReport.Built.Proxy;
                    node.boxes = result.boxes;
                    node.hulls = result.hulls;
                    node.surfaces = result.surfaces;
                    node.leftOutParts = result.leftOut;
                    node.hiddenParts = result.absorbed;
                    node.tolerance = result.tolerance;
                    node.raisedTo = result.raisedTo;
                    // The tolerance in model units is the setting times the part's size.
                    node.ignoredUnder = result.tolerance / settings.tolerance * settings.minDetail;
                    node.triangleLimit = settings.maxTriangles;
                    node.overLimit = result.overLimit;
                    node.resultTriangles = result.triangles;
                    piece.positions = result.positions;
                    piece.indices = result.indices;
                    if (!quiet) UvtLog.Info($"Collision proxy for {part.path}: {result.boxes} boxes, {result.hulls} hulls, {result.surfaces} surfaces " +
                                $"from {result.elements} elements; {result.absorbed} inside another, {result.leftOut} small parts left out.");
                    break;
                }
                case CollisionPlan.Method.Wrap:
                {
                    var result = part.wrap;
                    node.built = CollisionReport.Built.Wrap;
                    node.pieces = result.pieces;
                    node.leftOutParts = result.leftOut;
                    node.cell = result.cell;
                    node.tolerance = result.tolerance;
                    node.resultTriangles = result.triangles;
                    piece.positions = result.positions;
                    piece.indices = result.indices;
                    if (!quiet) UvtLog.Info($"Collision wrap for {part.path}: {result.pieces} pieces on cells of {result.cell:0.####} units, {result.voxelTriangles} → {result.triangles} triangles; {result.leftOut} small pieces left out.");
                    break;
                }
                case CollisionPlan.Method.Lod:
                    node.built = CollisionReport.Built.Lod;
                    node.lod = part.row.lod;
                    node.resultTriangles = part.indices.Length / 3;
                    piece.positions = part.positions;
                    piece.indices = part.indices;
                    break;
                default:
                {
                    var result = part.shape;
                    node.built = CollisionReport.Built.Shape;
                    node.shape = result.kind.ToString().ToLowerInvariant();
                    node.corners = result.positions.Length;
                    node.air = result.air;
                    node.size = result.diagonal;
                    node.resultTriangles = result.triangles;
                    piece.positions = result.positions;
                    piece.indices = result.indices;
                    piece.convex = true;
                    if (!quiet) UvtLog.Info($"Collision shape for {part.path}: {CollisionReport.Shape(node)}, up to {result.air:0.####} units from the part.");
                    break;
                }
            }
            pieces.Add(piece);
        }

        // The generation is done and its result taken: what each row came to, the plan it was made by, the
        // elements it found, and the sources that have no collider of their own now.
        void RememberParts(List<Source> parts, string planned, float modelSize)
        {
            madePlan = planned;
            madeOutOfDate = JsonUtility.ToJson(plan) != planned;
            // The meshes a collider is kept on: a part's first, and each one an element of was made a part.
            var owners = new HashSet<PartMember>();
            // The meshes something of which was not built: what was saved for them stays, a failure is no None.
            var failed = new HashSet<PartMember>();
            foreach (var part in parts)
            {
                if (CollisionReport.Failed(part.node)) failed.Add(Owner(part));
                else if (!CollisionReport.Empty(part.node)) owners.Add(Owner(part));
            }
            foreach (var part in parts)
            {
                madeByRow[part.host] = part.node;
                if (part.element) continue;
                foreach (var row in part.members.Where(member => member.found != null).Select(member => member.row).Distinct())
                    RememberElements(row, part.members.FindAll(member => member.row == row && member.found != null), modelSize);
                // A part not built, or left with its hand-made mesh, keeps what was saved for its meshes.
                if (CollisionReport.Failed(part.node) || part.node.built == CollisionReport.Built.Kept) continue;
                // The other meshes joined into a part have no collider of their own any more, and a part with no
                // collider has none on any, unless one was made of a mesh's own elements.
                foreach (var member in part.members)
                    if (member.node != null && !owners.Contains(member) && !failed.Contains(member)) clearedSources.Add((member.node, member.name));
            }
            RememberHandMade(parts);
            partRowsStale = true;
        }

        // The collision meshes made by hand a part of which has a collider made now or is named None. One whose
        // every part has one or is None leaves the file with the next save: None says the part has no collision,
        // the one made by hand neither. One that is also the collision of a part that keeps it, came to no
        // collider of its own, was not built or is left out of the generation stays, and the result says so.
        // A mesh is done with its hand-made mesh when every piece of it is: its own part, and each of the
        // elements taken out of it.
        void RememberHandMade(List<Source> parts)
        {
            if (ctx?.LodGroup == null) return;
            var root = ctx.LodGroup.transform;
            var made = new HashSet<PartMember>();
            // The meshes of a part named None: what was made by hand for them leaves as for a part made.
            var none = new HashSet<PartMember>();
            var held = new Dictionary<PartMember, string>();
            var members = new List<PartMember>();
            foreach (var part in parts)
            {
                // An element's collider is its mesh's; a part's is every mesh's that went into it.
                var its = part.element ? new List<PartMember> { Owner(part) } : part.members;
                string holds = CollisionReport.Failed(part.node) ? "was not built"
                    : part.node.built == CollisionReport.Built.Kept ? "keeps it"
                    : null;
                // Named None, on its row or one above: Auto's None for a part too small is no word on what was made by hand.
                bool named = holds == null && part.node.built == CollisionReport.Built.None && part.row.method == CollisionPlan.Method.None;
                if (holds == null && part.node.built == CollisionReport.Built.None && !named)
                    holds = part.element ? "has an element with no collider" : "has no collider";
                foreach (var member in its)
                {
                    if (!part.element && !members.Contains(member)) members.Add(member);
                    if (holds != null) { if (!held.ContainsKey(member)) held[member] = holds; }
                    else if (named) none.Add(member);
                    else if (!CollisionReport.Empty(part.node)) made.Add(member);
                }
            }
            var leftOut = LeftOutParts(root);
            var places = new HashSet<(Transform parent, string key)>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in members)
            {
                keys.Add(KeyOf(member));
                places.Add((ParentOf(member), KeyOf(member)));
            }
            foreach (var part in leftOut)
            {
                keys.Add(part.key);
                places.Add((part.parent, part.key));
            }
            foreach (var hand in HandMadeUnder(root))
            {
                // One named after no part is the whole model's.
                bool whole = !keys.Contains(hand.key);
                bool Its(string key, Transform parent) => whole || IsHandMadeOf((hand.parent, hand.key), places, key, parent);
                var its = members.FindAll(member => Its(KeyOf(member), ParentOf(member)));
                bool Done(PartMember member) => made.Contains(member) || none.Contains(member);
                if (!its.Exists(Done)) continue;
                var words = new CollisionReport.HandMade { name = hand.node.name };
                var other = its.Find(member => !Done(member) || held.ContainsKey(member));
                int outside = leftOut.FindIndex(part => Its(part.key, part.parent));
                if (other != null)
                {
                    words.stays = true;
                    words.part = other.path;
                    words.why = held.TryGetValue(other, out string why) ? why : "has no collider";
                }
                else if (outside >= 0)
                {
                    words.stays = true;
                    words.part = leftOut[outside].name;
                    words.why = "is left out of the generation";
                }
                else if ((words.holds = OtherUnder(hand.node, hand.key, out words.holdsCollision)) != null) words.stays = true;
                else
                {
                    var mesh = its[0].entry?.fbxMesh;
                    replacedHandMade.Add((hand.node, hand.node.name, mesh != null ? AssetDatabase.GetAssetPath(mesh) : null));
                }
                handMadeReport.Add(words);
            }
        }

        static string KeyOf(PartMember member) =>
            MeshNaming.GroupKey(member.entry?.renderer != null ? member.entry.renderer.name : member.name);

        static Transform ParentOf(PartMember member) => member.node != null ? member.node.parent : null;

        // The first node under a collision object that would leave the file with it and is not its to take: one
        // that is no collision node, or the collision of another name (another part's, standing under this one).
        internal static string OtherUnder(Transform node, string key, out bool collision)
        {
            collision = false;
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!MeshNaming.IsCollision(child.name)) return child.name;
                if (!string.Equals(MeshNaming.GroupKey(child.name), key, StringComparison.Ordinal))
                {
                    collision = true;
                    return child.name;
                }
                string below = OtherUnder(child, key, out collision);
                if (below != null) return below;
            }
            return null;
        }

        // A row's elements as its meshes' were found, for the tree.
        void RememberElements(string row, List<PartMember> members, float modelSize)
        {
            var list = new ElementList { node = members[0].node };
            var triangles = new List<int>();
            var min = new List<Vector3>();
            var max = new List<Vector3>();
            var share = new List<float>();
            foreach (var member in members)
                for (int e = 0; e < member.found.count; e++)
                {
                    triangles.Add(member.found.triangles[e]);
                    min.Add(member.found.min[e]);
                    max.Add(member.found.max[e]);
                    share.Add(modelSize > 0 ? SizeInModel(member.found.min[e], member.found.max[e], member.toModel) / modelSize : 1f);
                }
            list.count = triangles.Count;
            list.triangles = triangles.ToArray();
            list.min = min.ToArray();
            list.max = max.ToArray();
            list.share = share.ToArray();
            elementsOf[row] = list;
        }

        // ── Find Elements ──

        /// <summary>
        /// A job that finds the elements of the mesh on a row, so the tree can list them: the mesh read on the main
        /// thread, its elements found on the worker. Null where the row holds no mesh.
        /// </summary>
        internal UiJob FindElementsJob(string row)
        {
            if (ctx?.LodGroup == null) return null;
            var root = ctx.LodGroup.transform;
            var meshes = SourceMeshes();
            var members = new List<PartMember>();
            foreach (var mesh in meshes)
                if (RowPath(root, mesh) == row) members.Add(MemberOf(root, mesh, row, NodeOf(root, mesh) ?? root));
            if (members.Count == 0) return null;
            float modelSize = ModelSize(root, meshes);
            string error = null;
            var job = new UiJob("Find elements");
            job.InSlices("Reading the mesh", () => ReadElements(members, failed => error = failed))
               .OnWorker("Finding the elements", worker =>
               {
                   foreach (var member in members)
                   {
                       worker.ThrowIfCancelled();
                       if (member.positions != null) member.found = CollisionElements.Find(member.positions, member.indices);
                   }
               });
            job.Then((outcome, failure) =>
            {
                if (outcome == UiJobOutcome.Failed) UvtLog.Error("Finding the elements failed: " + failure);
                if (outcome != UiJobOutcome.Done) return;
                if (error != null || members.Any(member => member.found == null))
                {
                    UvtLog.Warn($"The elements of {members[0].name} were not found: {error ?? "the mesh was not read"}");
                    return;
                }
                RememberElements(row, members, modelSize);
                openElements.Add(row);
                partRowsStale = true;
                Repaint();
            });
            return job;
        }

        static IEnumerator<float> ReadElements(List<PartMember> members, Action<string> failed)
        {
            for (int i = 0; i < members.Count; i++)
            {
                string error = ReadMember(members[i], 0);
                if (error != null) failed(error);
                yield return (i + 1f) / members.Count;
            }
        }

        // The picked element's box, where its elements were found: what "Element 7" is, on the model.
        bool PickedElement(out ElementList list, out int element)
        {
            list = null;
            element = -1;
            return mode == CollisionMode.Parts && CollisionPlan.IsElement(pickedRow, out string meshRow, out element) &&
                   elementsOf.TryGetValue(meshRow, out list) && element < list.count;
        }

        void DrawPickedElementInScene()
        {
            if (!PickedElement(out var list, out int element)) return;
            var matrix = list.node != null ? list.node.localToWorldMatrix : ctx.LodGroup.transform.localToWorldMatrix;
            using (new Handles.DrawingScope(UiTheme.TreePicked(true), matrix))
                Handles.DrawWireCube((list.min[element] + list.max[element]) * .5f, list.max[element] - list.min[element]);
        }

        readonly List<Vector3> elementBox = new List<Vector3>(24);

        void DrawPickedElementIn3D(MeshViewport3D view)
        {
            if (!PickedElement(out var list, out int element)) return;
            Vector3 min = list.min[element], max = list.max[element];
            elementBox.Clear();
            // The box's twelve edges: from each corner along each axis it is the low end of.
            for (int corner = 0; corner < 8; corner++)
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((corner & (1 << axis)) != 0) continue;
                    int far = corner | (1 << axis);
                    elementBox.Add(new Vector3((corner & 1) != 0 ? max.x : min.x, (corner & 2) != 0 ? max.y : min.y, (corner & 4) != 0 ? max.z : min.z));
                    elementBox.Add(new Vector3((far & 1) != 0 ? max.x : min.x, (far & 2) != 0 ? max.y : min.y, (far & 4) != 0 ? max.z : min.z));
                }
            view.DrawLines(elementBox, ctx.PreviewMatrix(list.node), UiTheme.TreePicked(true));
        }

        /// <summary>How each result of the last generation is kept, in their order: a hull, or one mesh that is not convex.</summary>
        internal List<bool> ResultsKeptAsHulls =>
            lastResults.ConvertAll(result => (result.kept ?? generatedMode) == CollisionMode.ConvexDecomposition);

        /// <summary>What the last generation made of the part on a row, or null.</summary>
        internal CollisionReport.Node MadeOn(string row) => madeByRow.TryGetValue(row ?? "", out var node) ? node : null;

        /// <summary>How many elements the last look at the mesh on a row found, or 0.</summary>
        internal int ElementsFound(string row) => elementsOf.TryGetValue(row ?? "", out var list) ? list.count : 0;

        // The sources of this file the plan gives no collider of their own, by their place in the file.
        /// <summary>How many sources the last generation leaves with no collider of their own: their saved collision goes with the next save.</summary>
        internal int ClearedSources => clearedSources.Count;

        /// <summary>The collision meshes made by hand that leave the file with the next save, by name.</summary>
        internal List<string> ReplacedHandMade => replacedHandMade.ConvertAll(made => made.name);

        /// <summary>What the last generation says of each collision mesh made by hand a part of which has a collider made.</summary>
        internal IReadOnlyList<CollisionReport.HandMade> HandMadeReport => handMadeReport;

        // Whether the last generation leaves something to save though it made no mesh: saved collision to take
        // away, or a mesh made by hand to take out of the file.
        bool HasRemovals => clearedSources.Exists(cleared => cleared.node != null) || replacedHandMade.Exists(made => made.node != null);

        // The files the last generation only takes something out of.
        IEnumerable<string> RemovalFiles()
        {
            foreach (var (node, _) in clearedSources)
            {
                if (node == null) continue;
                var entry = ctx.MeshEntries.FirstOrDefault(e => e.include && e.lodIndex == ctx.SourceLodIndex && e.renderer != null && e.renderer.transform == node);
                string fbx = entry?.fbxMesh != null ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
                if (SidecarStore.IsFbxPath(fbx)) yield return fbx;
            }
            foreach (var (node, _, fbx) in replacedHandMade)
                if (node != null && SidecarStore.IsFbxPath(fbx)) yield return fbx;
        }

        // The meshes made by hand that leave this file, by their place below the imported root.
        void CollectReplacedHandMade(PreparedCollisionSidecar prepared)
        {
            foreach (var (node, name, fbx) in replacedHandMade)
            {
                if (node == null || !string.Equals(fbx, prepared.fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
                string path = HandMadePath(prepared.model, prepared.fbxPath, node);
                if (path != null) prepared.handMade.Add(path);
                else UvtLog.Warn($"[Collision] '{name}', made by hand, was not found in the imported FBX at its place in the scene; it stays in the file.");
            }
        }

        // A collision object's path below the imported root of its FBX: its own in the import, or for a model put
        // together by hand its place under the model where the import has a collision node of its name there.
        string HandMadePath(GameObject model, string fbxPath, Transform node)
        {
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(node);
            if (original != null && AssetDatabase.GetAssetPath(original) == fbxPath)
                return CollisionHierarchyAnalyzer.RelativePath(original.root, original);
            if (model == null) return null;
            string candidate = CollisionHierarchyAnalyzer.RelativePath(ctx.LodGroup.transform, node);
            var found = CollisionHierarchyAnalyzer.Find(model.transform, candidate);
            return found != null && found != model.transform && found.name == node.name ? candidate : null;
        }

        void CollectCleared(PreparedCollisionSidecar prepared)
        {
            foreach (var (node, meshName) in clearedSources)
            {
                if (node == null) continue;
                var entry = ctx.MeshEntries.FirstOrDefault(e => e.include && e.lodIndex == ctx.SourceLodIndex && e.renderer != null && e.renderer.transform == node);
                string fbx = entry?.fbxMesh != null ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
                if (!string.Equals(fbx, prepared.fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (TryResolveSidecarPath(prepared.model, prepared.fbxPath, node, meshName, out string path))
                    prepared.cleared.Add((path, meshName));
            }
        }
    }
}
