// CollisionMeshTool.Parts.cs — the Collision tab's Per Part way: the model as a tree of its parts.
// A row per node of the model's hierarchy that holds a mesh of the level collision is made from (the model itself
// first), each with the method it is made by; the picked row's settings under the tree. A row sets
// only what it wants different from the row above (CollisionPlan): what it sets is marked and can be
// given back. Generate makes each part by its row: the meshes joined into it read in slices, the
// part built on the job's worker (or taken as the live preview built it, CollisionMeshTool.Preview.cs;
// a part whose geometry and settings stand as they were is never built twice), its mesh made at the end. Under a mesh's row stand its elements
// (CollisionElements; "pieces" to the user), once they were found: an element goes with its mesh unless its row names a
// method or the mesh's row takes its elements apart, when it is a part of its own; the colliders
// made of one source mesh are kept together, as hulls when all are convex, else as one mesh.
// The collision meshes the model has already are read with the rows: the ones Mesh Lab saved are made again, one
// made by hand is kept by Auto and said over Generate where the save would replace it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal sealed partial class CollisionMeshTool
    {
        // ── The plan ──

        /// <summary>What each row of the model asks for. The model's own row is the empty path.</summary>
        internal CollisionPlan.Model plan = new CollisionPlan.Model();
        // The model the plan is of (its FBX, or for a model in no FBX its object in the scene, ScenePlan; null before
        // the first read), and the plans of the other models seen since the window opened.
        string planModel;
        const string ScenePlan = "scene:";
        // Whether that model has a file its plan can be kept by.
        bool PlanHasFile => SidecarStore.IsFbxPath(planModel);
        // Whether that model has a sidecar, which takes the plan at the save whatever Sidecar UV2 Mode says. Read with the rows.
        bool planHasSidecar;
        readonly Dictionary<string, CollisionPlan.Model> sessionPlans = new Dictionary<string, CollisionPlan.Model>(StringComparer.OrdinalIgnoreCase);
        // The plan the last generation was made by, as text: saved with its collision, and what the rows'
        // results are compared against. Null with no result of this mode.
        string madePlan;
        // The same of a result of One Surface or Convex Pieces: the plan says only which way it was made then.
        string madeWay;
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

        // Mesh Lab's own collision of the same parts made from another level: it leaves the file with the next save, or
        // a model made again from LOD1 would hold two.
        readonly List<(Transform node, string meshName)> otherLevels = new List<(Transform node, string meshName)>();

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

        /// <summary>A mesh's elements as the last look at it found them: a generation that took them apart, or Find Pieces.</summary>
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
        // Counts the reads of the joins: what was found by one of them is found again after the next.
        int joinsRead;
        readonly HashSet<string> foldedRows = new HashSet<string>(StringComparer.Ordinal);
        bool partRowsStale = true;
        // The level the rows were read of.
        int rowsLevel = -1;
        string pickedRow = "", hoverRow;
        // The rows the user looks for, by a part of the name.
        string rowSearch = "";
        // Rows from which a list is worth a search field.
        const int SearchedRows = 12;
        Vector2 partsScroll;

        /// <summary>A mesh that goes into a part, and its node's placement in the part's frame.</summary>
        sealed class PartMember
        {
            internal Mesh mesh;
            internal string name;
            // Its node under the model, or null for a mesh with none, and metres in a unit of that node's frame.
            internal Transform node;
            internal float metres;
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

        static readonly string[] TargetOptions = { "Stands Still", "Moves" };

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
        // An element has no LOD and no collision mesh of its own in the model, and is one piece, which a compound makes one shape of
        // as a hull does; Join is to go with its mesh, offered where the mesh takes its elements apart.
        static readonly CollisionPlan.Method[] ElementMethods =
        {
            CollisionPlan.Method.Inherit, CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Hull,
            CollisionPlan.Method.Primitive, CollisionPlan.Method.None, CollisionPlan.Method.Join,
        };
        static readonly string[] ElementsOptions = { "Together", "Each on Its Own" };

        // In the order of CollisionConvex.Want after Hull.
        static readonly string[] PrimitiveOptions = { "Closest", "Box", "Capsule", "Sphere" };

        const string OneShapeMethods = "Hull: one convex shape on a few corners, a box where a box follows. Primitive: a box, a capsule or a sphere. ";

        // What a piece's row offers (ElementMethods), and no method it does not.
        const string PieceMethodTooltip =
            "With Its Mesh: the piece goes into its mesh's part. As Its Mesh, where the mesh's row makes each piece on its own: by that row's method. " +
            "Any other method makes the piece a part of its own.\n\n" +
            "Auto: by what the piece is (a small one gets none, one a convex shape follows is that shape, any other a proxy, or a convex shape on a model that moves). " +
            "Proxy: a box or a convex shape where one follows the piece, a simplified surface where none does. " +
            "Wrap: a shell wrapped around the piece. " +
            OneShapeMethods +
            "None: no collider, and the piece is left out of its mesh's.";

        const string MethodTooltip =
            "How the part's collider is made. Auto: by what the part is (a collision mesh already in the model is kept, a small part gets none, " +
            "a part one convex shape follows is that shape, any other a proxy, or a compound on a model that moves). " +
            "Proxy: one mesh of the part's own pieces, none cut: boxes and convex shapes where they follow, simplified surfaces where not. " +
            "Wrap: a shell wrapped around the part, for geometry with no clean pieces: rubble, a ruin, pieces that pass through each other. " +
            "Compound: a few convex shapes of the part's own pieces, none cut: for what moves and is more than one lump. " +
            OneShapeMethods +
            "LOD: one of the part's LOD meshes as it is. Keep Existing: the collision mesh that is in the model stays. None: no collider. " +
            "Join: the part goes into the collider of the row above.";

        // ── Rows ──

        // The rows are of a model and of the level collision is made from, which UV2 Transfer can change too.
        internal void ReadRowsWhenStale()
        {
            if (partRowsStale || rowsLevel != ctx.SourceLodIndex) ReadPartRows();
        }

        // The first of the meshes the collision is made from that is in no FBX, or null: what is made of it has no file to go into.
        string sourceWithNoFile;

        // Read once after the model or its hierarchy changed (an event), not on every repaint.
        void ReadPartRows()
        {
            partRowsStale = false;
            rowsLevel = ctx != null ? ctx.SourceLodIndex : -1;
            partRows.Clear();
            inTheModel.Clear();
            sourceWithNoFile = null;
            var root = ModelObject != null ? ModelObject.transform : null;
            if (root == null) return;
            var sources = SourceMeshes();
            foreach (var source in sources)
                if (sourceWithNoFile == null && FileOf(source.entry) == null) sourceWithNoFile = source.meshName;
            LoadPlan(sources);
            planHasSidecar = PlanHasFile && SidecarStore.Exists(planModel);
            // One walk of the model names every node: the rows ask for hundreds of them.
            var paths = new CollisionHierarchyAnalyzer.Paths();
            var facts = ReadFacts(root, sources, new PartLevels(ctx.MeshEntries), paths);
            ReadInTheModel(root, sources, paths);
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
            AddRows(root, 0, inTree, meshNodes, facts, scene, node => CollisionPlan.Row(paths.Of(root, node)));
            // A source with no node under the model (unusual) is a row of its own under the model's.
            foreach (var source in sources)
                if (NodeOf(root, source) == null)
                {
                    string path = RowPath(root, source, paths);
                    facts.TryGetValue(path, out var known);
                    partRows.Add(new PartRow { path = path, name = source.meshName, depth = 1, mesh = true, facts = known });
                    partRows[0].holds = true;
                }
            AddElementRows();
            if (partRows.All(row => row.path != pickedRow)) pickedRow = "";
            ReadJoins();
            ReadReplaced();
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
                        path = CollisionPlan.Element(row.path, e), name = "Piece " + (e + 1), depth = row.depth + 1, element = e, meshRow = row.path,
                        triangles = found ? known.triangles[e] : 0,
                        facts = new CollisionPlan.Facts { element = true, lods = 1, hullAir = -1, sizeShare = found ? known.share[e] : 1f },
                    });
                }
                row.elements = rows.Count;
                partRows.InsertRange(i + 1, rows);
            }
        }

        void AddRows(Transform node, int depth, HashSet<Transform> inTree, HashSet<Transform> meshNodes,
            Dictionary<string, CollisionPlan.Facts> facts, bool scene, Func<Transform, string> rowOf)
        {
            var row = new PartRow
            {
                path = rowOf(node), name = node.name, depth = depth,
                mesh = meshNodes.Contains(node), shown = scene ? node.gameObject : null,
            };
            facts.TryGetValue(row.path, out row.facts);
            partRows.Add(row);
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!inTree.Contains(child)) continue;
                row.holds = true;
                AddRows(child, depth + 1, inTree, meshNodes, facts, scene, rowOf);
            }
        }

        // The node a source's mesh is on, when it is the model's root or below it.
        static Transform NodeOf(Transform root, Source source)
        {
            var node = source.entry.renderer != null ? source.entry.renderer.transform : null;
            return node != null && node.IsChildOf(root) ? node : null;
        }

        // A source's row: its node's path below the model, or for a source with no node there a name of its own.
        static string RowPath(Transform root, Source source, CollisionHierarchyAnalyzer.Paths paths)
        {
            var node = NodeOf(root, source);
            return node != null ? CollisionPlan.Row(paths.Of(root, node))
                : "~" + Uri.EscapeDataString(source.meshName ?? "");
        }

        // The plan of the model shown: the one it had in this window, else the one saved with its collision, else a new one.
        void LoadPlan(List<Source> sources)
        {
            string model = null;
            foreach (var source in sources)
            {
                string path = source.entry.fbxMesh != null ? AssetDatabase.GetAssetPath(source.entry.fbxMesh) : null;
                if (!SidecarStore.IsFbxPath(path)) continue;
                model = path;
                break;
            }
            // In no FBX: the object itself, which stays when a tool makes its LODGroup anew.
            model ??= ScenePlan + ModelObject.SessionId().ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (model == planModel) return;
            // The plan left behind is written down now if a change of it still waits to be.
            KeepPlan();
            if (planModel != null) sessionPlans[planModel] = plan;
            bool another = planModel != null;
            planModel = model;
            if (!sessionPlans.TryGetValue(model, out plan)) plan = KeptPlan(model);
            // One Surface is the model's: the next one is made its own way, by the usual values.
            if (another || CollisionPlan.IsSurface(plan))
            {
                ResetSimplified();
                TakeSurface();
            }
            pickedRow = "";
            rowSearch = "";
            foldedRows.Clear();
            ForgetElements();
        }

        // What is known of each mesh row before anything is built: the collision mesh the model has for it, the LOD
        // levels it has a mesh on, its share of the model's size.
        Dictionary<string, CollisionPlan.Facts> ReadFacts(Transform root, List<Source> sources, PartLevels levels, CollisionHierarchyAnalyzer.Paths paths)
        {
            var hand = HandMadeUnder(root).ConvertAll(made => (made.parent, made.key));
            var own = OwnUnder(root);
            var files = new Dictionary<string, ImportedModel>(StringComparer.OrdinalIgnoreCase);
            PlacesOf(root, sources, out var places, out var keys);
            // One named after no part is the whole model's: every part has it.
            bool whole = hand.Any(made => !keys.Contains(made.key));

            var sizes = new Dictionary<string, Bounds>(StringComparer.Ordinal);
            var facts = new Dictionary<string, CollisionPlan.Facts>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                string row = RowPath(root, source, paths);
                var node = NodeOf(root, source);
                var bounds = InModel(root, source);
                if (sizes.TryGetValue(row, out var seen)) bounds.Encapsulate(seen);
                sizes[row] = bounds;
                facts.TryGetValue(row, out var known);
                known.handMade = whole || IsHandMade(hand, places, GroupKeyOf(source), node != null ? node.parent : null);
                known.own = HasOwn(source.entry, own, files, paths);
                known.lods = levels.Count(source.entry);
                known.hullAir = -1;
                facts[row] = known;
            }
            // The size PartSources takes a joined part's share of: what the tree says of a small part is what is built.
            float size = ModelSize(root, sources);
            foreach (var pair in sizes)
            {
                var known = facts[pair.Key];
                known.sizeShare = size > 0 ? pair.Value.size.magnitude / size : 1f;
                facts[pair.Key] = known;
            }
            return facts;
        }

        // Where each name is in the model: two parts of one name under different nodes are two parts.
        void PlacesOf(Transform root, List<Source> sources, out HashSet<(Transform parent, string key)> places, out HashSet<string> keys)
        {
            places = new HashSet<(Transform parent, string key)>();
            keys = new HashSet<string>(StringComparer.Ordinal);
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
        }

        // A collision object under the model that Mesh Lab did not save is made by hand: each with the node it stands
        // under and the name it is of. Mesh Lab's own are known by the sidecar, and with none beside the file (the
        // usual case) by the name it gives them.
        List<(Transform node, Transform parent, string key)> HandMadeUnder(Transform root)
        {
            var ours = SavedKeys();
            var hand = new List<(Transform node, Transform parent, string key)>();
            foreach (var go in FindExistingCollisionObjects(root))
                if (!IsOurs(go.name, ours)) hand.Add((go.transform, go.transform.parent, MeshNaming.GroupKey(go.name)));
            return hand;
        }

        // The names of the collision Mesh Lab saved that stands under the model.
        List<string> OwnUnder(Transform root)
        {
            var ours = SavedKeys();
            var own = new List<string>();
            foreach (var go in FindExistingCollisionObjects(root))
                if (IsOurs(go.name, ours)) own.Add(go.name);
            return own;
        }

        List<string> SavedKeys()
        {
            var keys = new List<string>();
            foreach (string fbx in SidecarStore.FbxPaths(ctx.MeshEntries)) keys.AddRange(SidecarStore.CollisionSources(fbx).Keys);
            return keys;
        }

        static bool IsOurs(string node, List<string> keys) =>
            CollisionHierarchyAnalyzer.InstanceMesh(node) != null || keys.Exists(key => MeshNaming.IsCollisionOf(node, key));

        // Whether one of the names is the collision saved for the mesh, on whatever level it is: by the key a save gives it.
        // files: the imported models asked about in the same look, by their FBX.
        bool HasOwn(MeshEntry entry, List<string> own, Dictionary<string, ImportedModel> files, CollisionHierarchyAnalyzer.Paths paths)
        {
            if (own.Count == 0 || entry.fbxMesh == null) return false;
            string fbx = AssetDatabase.GetAssetPath(entry.fbxMesh), name = entry.fbxMesh.name;
            if (!SidecarStore.IsFbxPath(fbx)) return false;
            if (!files.TryGetValue(fbx, out var model)) files[fbx] = model = new ImportedModel(AssetDatabase.LoadAssetAtPath<GameObject>(fbx), ctx.MeshEntries, paths);
            TryResolveSidecarPath(model, fbx, entry.renderer != null ? entry.renderer.transform : null, name, out string path);
            string key = CollisionHierarchyAnalyzer.InstanceKey(name, path);
            return own.Exists(node => MeshNaming.IsCollisionOf(node, key));
        }

        // ── The collision meshes made by hand ──

        /// <summary>A collision mesh made by hand under the model, as of the last look at its rows.</summary>
        sealed class InTheModel
        {
            internal string name;
            // The mesh rows it is the collision of.
            internal readonly List<string> rows = new List<string>();
            // It stays whatever is made: a mesh left out of the generation has it too, or it holds what is not its own.
            internal bool held;
        }

        readonly List<InTheModel> inTheModel = new List<InTheModel>();
        // By the plan, or the way shown, as it stands: the ones the save would take out, with something made in their
        // place or with nothing, and the ones that stay.
        readonly List<InTheModel> replaced = new List<InTheModel>(), takenOut = new List<InTheModel>(), staying = new List<InTheModel>();

        // The models whose collision made by hand stays when One Surface or Convex Pieces makes collision; Per Part
        // says it on the rows (Keep Existing).
        readonly List<string> keepExistingOf = new List<string>();
        bool KeepsExisting => keepExistingOf.Contains(planModel ?? "");

        /// <summary>Their names, and the picked row: what a test reads.</summary>
        internal List<string> LeavingWithTheSave() => replaced.Concat(takenOut).Select(one => one.name).ToList();
        internal List<string> TakenOutForNothing => takenOut.ConvertAll(one => one.name);
        internal List<string> StayingInTheFile => staying.ConvertAll(one => one.name);
        internal string PickedRow => pickedRow;

        void ReadInTheModel(Transform root, List<Source> sources, CollisionHierarchyAnalyzer.Paths paths)
        {
            var under = HandMadeUnder(root);
            if (under.Count == 0) return;
            PlacesOf(root, sources, out var places, out var keys);
            var leftOut = LeftOutParts(root);
            // Each source's place, read once: a model can have hundreds of parts, and a collision mesh of each.
            var placed = sources.ConvertAll(source =>
            {
                var node = NodeOf(root, source);
                return (source, key: GroupKeyOf(source), parent: node != null ? node.parent : null);
            });
            foreach (var made in under)
            {
                // One named after no part is the whole model's.
                bool whole = !keys.Contains(made.key);
                bool Its(string key, Transform parent) => whole || IsHandMadeOf((made.parent, made.key), places, key, parent);
                var one = new InTheModel { name = made.node.name };
                foreach (var (source, key, parent) in placed)
                {
                    if (!Its(key, parent)) continue;
                    string row = RowPath(root, source, paths);
                    if (!one.rows.Contains(row)) one.rows.Add(row);
                }
                if (one.rows.Count == 0) continue;
                one.held = leftOut.Exists(part => Its(part.key, part.parent)) || OtherUnder(made.node, made.key, out _) != null;
                inTheModel.Add(one);
            }
        }

        // What the next save does with them, before anything is made: a part that then fails to build keeps its own
        // (RememberHandMade), and the result says so.
        void ReadReplaced()
        {
            replaced.Clear();
            takenOut.Clear();
            staying.Clear();
            if (inTheModel.Count == 0) return;
            HashSet<string> none = null;
            var done = mode == CollisionMode.Parts ? RowsDone(out none) : null;
            foreach (var one in inTheModel)
            {
                bool stays = one.held || (done != null ? !one.rows.TrueForAll(done.Contains) : KeepsExisting);
                (stays ? staying : none != null && one.rows.TrueForAll(none.Contains) ? takenOut : replaced).Add(one);
            }
        }

        // The mesh rows the plan makes a collider of, or names None: what is in the model for them leaves with the save.
        // Of these, none: the ones for which nothing is made, not of a piece with a method of its own either.
        HashSet<string> RowsDone(out HashSet<string> none)
        {
            none = new HashSet<string>(StringComparer.Ordinal);
            var facts = new Dictionary<string, CollisionPlan.Facts>(StringComparer.Ordinal);
            var rows = new List<string>();
            foreach (var row in partRows)
            {
                if (!row.mesh) continue;
                facts[row.path] = row.facts;
                rows.Add(row.path);
            }
            var made = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in CollisionPlan.Parts(plan, rows))
            {
                var settings = CollisionPlan.HostSettings(plan, part.host);
                var decision = CollisionPlan.Decide(settings, plan.target, FactsOf(part.members, facts));
                if (decision.blocked != null || decision.method == CollisionPlan.Method.Keep) continue;
                // Auto's None for a part too small is no word on what was made by hand.
                if (decision.method == CollisionPlan.Method.None && settings.method != CollisionPlan.Method.None) continue;
                made.UnionWith(part.members);
                if (decision.method == CollisionPlan.Method.None) none.UnionWith(part.members.Where(member => !MakesAPiece(member)));
            }
            return made;
        }

        // Whether a piece of the mesh on a row is named a method that makes a collider, whatever its mesh is made by.
        bool MakesAPiece(string row) => CollisionPlan.ElementRows(plan, row).Exists(piece =>
        {
            var method = CollisionPlan.Find(plan, CollisionPlan.Element(row, piece)).method;
            return method != CollisionPlan.Method.Inherit && method != CollisionPlan.Method.Join && method != CollisionPlan.Method.None;
        });

        // A part of several meshes has a collision mesh when every one of them has, and the LOD levels all of them have.
        static CollisionPlan.Facts FactsOf(List<string> members, Dictionary<string, CollisionPlan.Facts> facts)
        {
            var known = new CollisionPlan.Facts { handMade = true, own = true, lods = int.MaxValue, hullAir = -1 };
            foreach (string member in members)
            {
                var its = facts[member];
                known.handMade &= its.handMade;
                known.own &= its.own || its.handMade;
                known.lods = Mathf.Min(known.lods, its.lods);
                // Each mesh row's share was measured against the model: one mesh's is the part's.
                if (its.sizeShare > 0) known.sizeShare = its.sizeShare;
            }
            return known;
        }

        static string Names(List<InTheModel> ones) => ones.Count > 3 ? ones.Count + " collision meshes" : string.Join(", ", ones.ConvertAll(one => "'" + one.name + "'"));

        /// <summary>Over Generate: what the save will do with the collision meshes made by hand, and the way to have it otherwise.</summary>
        void DrawReplaced()
        {
            DrawLeaving(replaced, $"Saving replaces {(replaced.Count == 1 ? "it" : "them")}.",
                "The save takes it out of the FBX and puts the one made here in its place.");
            DrawLeaving(takenOut, $"Saving takes {(takenOut.Count == 1 ? "it" : "them")} out of the FBX; nothing is made in {(takenOut.Count == 1 ? "its" : "their")} place (method None).",
                "The method None says that its part has no collision at all, so the save takes this one out of the FBX too.");
            if (staying.Count == 0) return;
            string stays = $"The model has {Names(staying)}. {(staying.Count == 1 ? "It stays" : "They stay")} in the file";
            if (staying.TrueForAll(one => one.held))
            {
                UiStatus.Note(stays + " beside what is made here: a mesh that takes no part in this has it too, or other objects stand under it.");
                return;
            }
            if (mode == CollisionMode.Parts)
            {
                UiStatus.Note(stays + ". To make a new one in its place, press a kind of object, or give its part a method of its own.");
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note(stays + ", and nothing new is made for the meshes it is of.");
                if (UiActions.Row("Replace It", "Make new collision for these meshes too: the save then takes the old one out of the FBX.",
                        UiTheme.RowWideButtonWidth, UiRole.Neutral, JobBlockedBy))
                    Later(() => EditSettings("Replace Existing Collision", () => keepExistingOf.Remove(planModel ?? "")));
            }
        }

        // The collision meshes one save would take out of the file, what comes in their place, and the way to keep them.
        void DrawLeaving(List<InTheModel> ones, string saving, string how)
        {
            if (ones.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, $"The model has {Names(ones)}. {saving}",
                    "A collision mesh that Mesh Lab did not make: an artist's, or another tool's. " + how);
                if (UiActions.Row(ones.Count == 1 ? "Keep It" : "Keep Them",
                        mode == CollisionMode.Parts ? "Sets the method Keep Existing on its parts: it stays in the file, and nothing new is made for them."
                            : "It stays in the file, and nothing new is made for the meshes it is of.", UiTheme.RowWideButtonWidth, UiRole.Neutral, JobBlockedBy))
                    Later(() => KeepExisting(ones));
            }
        }

        /// <summary>Every collision mesh made by hand that the save would take out stays instead.</summary>
        internal void KeepExisting() => KeepExisting(replaced.Concat(takenOut).ToList());

        void KeepExisting(List<InTheModel> ones)
        {
            if (mode != CollisionMode.Parts)
            {
                EditSettings("Keep Existing Collision", () => { if (!KeepsExisting) keepExistingOf.Add(planModel ?? ""); });
                return;
            }
            var rows = new HashSet<string>(StringComparer.Ordinal);
            foreach (var one in ones) rows.UnionWith(one.rows);
            EditPlan("Keep Existing Collision", () =>
            {
                // Of every part: said once, on the model's row. Then on each row that still has a method of its own.
                if (partRows.TrueForAll(row => !row.mesh || rows.Contains(row.path))) CollisionPlan.Edit(plan, "").method = CollisionPlan.Method.Keep;
                foreach (string row in rows)
                    if (CollisionPlan.Resolve(plan, row).method != CollisionPlan.Method.Keep) CollisionPlan.Edit(plan, row).method = CollisionPlan.Method.Keep;
            });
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

        // A source mesh's bounds as a box along the model's axes.
        static Bounds InModel(Transform root, Source source)
        {
            var node = NodeOf(root, source);
            return MeshGeometry.TransformBounds(source.mesh.bounds, node != null ? root.worldToLocalMatrix * node.localToWorldMatrix : Matrix4x4.identity);
        }

        /// <summary>
        /// The model's meshes by the part they are of, on every LOD: neighbours of one name. Read in one walk for one
        /// look at the model and never kept past it: other tabs take meshes in and out, and rename them.
        /// </summary>
        sealed class PartLevels
        {
            readonly Dictionary<(Transform parent, string key), List<MeshEntry>> parts = new Dictionary<(Transform parent, string key), List<MeshEntry>>();

            internal PartLevels(List<MeshEntry> entries)
            {
                if (entries == null) return;
                foreach (var entry in entries)
                {
                    if (!entry.include || entry.renderer == null) continue;
                    var part = PartOf(entry.renderer);
                    if (!parts.TryGetValue(part, out var its)) parts[part] = its = new List<MeshEntry>();
                    its.Add(entry);
                }
            }

            static (Transform parent, string key) PartOf(Renderer renderer) => (renderer.transform.parent, MeshNaming.GroupKey(renderer.name));

            /// <summary>The entries of the part a mesh is of, in the model's order.</summary>
            internal IReadOnlyList<MeshEntry> Of(MeshEntry entry) =>
                entry.renderer != null && parts.TryGetValue(PartOf(entry.renderer), out var its) ? its : (IReadOnlyList<MeshEntry>)Array.Empty<MeshEntry>();

            /// <summary>
            /// One past the last level the part has a mesh on: with LOD0 and LOD2 (LOD1 left out in Setup) LOD2 can be
            /// chosen, and LOD1 says at the read that the part has no mesh there.
            /// </summary>
            internal int Count(MeshEntry entry)
            {
                int last = 0;
                foreach (var its in Of(entry)) last = Mathf.Max(last, its.lodIndex);
                return last + 1;
            }
        }

        // The colliders the plan comes to, as the tree words them: the row each mesh row goes to, and how many go to each.
        void ReadJoins()
        {
            joinsRead++;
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

        // After every change of the plan: rows that set nothing leave it, the joins are read again, the results marked.
        void PlanChanged()
        {
            CollisionPlan.Tidy(plan);
            ReadJoins();
            ReadReplaced();
            madeOutOfDate = madePlan != null && JsonUtility.ToJson(plan) != madePlan;
            LookAtResult();
            Repaint();
            SceneView.RepaintAll();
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
            otherLevels.Clear();
            replacedHandMade.Clear();
            handMadeReport.Clear();
            madePlan = madeWay = null;
            madeKey = null;
            modelBudget = null;
            foreach (var piece in shownPieces) DestroyCachedMesh(piece.wire);
            shownPieces.Clear();
            madeOutOfDate = false;
        }

        // ── Drawing ──

        void DrawParts()
        {
            // The rows drawn are those of the layout pass, whatever a click or a key of this pass changes.
            if (Event.current.type == EventType.Layout) ListRows();
            DrawPartsTree();
            UiSection.Gap();
            DrawPickedRow();
        }

        // Whether the object stands still or moves: what Unity collides with hangs on it, so it stands with the kinds of object.
        void DrawTarget()
        {
            EditorGUI.BeginChangeCheck();
            int target = UiFields.Popup("The Object",
                "Stands Still: it has no Rigidbody, so a part may collide as a mesh of any form (Proxy, Wrap, LOD). " +
                "Moves: it has a Rigidbody. Unity then needs convex shapes: Compound (several), Hull (one) or Primitive (box, capsule, sphere). " +
                "With Auto a part that one convex shape follows gets that shape, and any other a Compound.",
                (int)plan.target, TargetOptions);
            if (EditorGUI.EndChangeCheck()) Change("Collision: The Object " + TargetOptions[target], () => plan.target = (CollisionPlan.Target)target);
        }

        // The rows in view: under an open row, or while the user looks for a name, the ones that have it with the rows above them.
        void ListRows()
        {
            shownRows.Clear();
            if (Searching)
            {
                // From the last to the first: a row stands after the rows above it, each one level less deep.
                int above = 0;
                for (int i = partRows.Count - 1; i >= 0; i--)
                {
                    var row = partRows[i];
                    if (row.element >= 0) continue;
                    if (row.name.IndexOf(rowSearch.Trim(), StringComparison.OrdinalIgnoreCase) < 0 && row.depth >= above) continue;
                    above = row.depth;
                    shownRows.Add(row);
                }
                shownRows.Reverse();
                return;
            }
            int hiddenBelow = int.MaxValue;
            foreach (var row in partRows)
            {
                if (row.depth > hiddenBelow) continue;
                hiddenBelow = int.MaxValue;
                if (row.element >= 0 && !openElements.Contains(row.meshRow)) continue;
                shownRows.Add(row);
                if (row.holds && foldedRows.Contains(row.path)) hiddenBelow = row.depth;
            }
        }

        bool Searching => !string.IsNullOrWhiteSpace(rowSearch);

        // A row found stands open: what is under it is what was looked for.
        bool IsOpen(PartRow row) => Searching || !foldedRows.Contains(row.path);

        float PartsHeight => Mathf.Min(Mathf.Max(1, shownRows.Count) * UiTheme.RowHeight + UiTheme.RowGap, UiTheme.StackedListHeight);

        void DrawPartsTree() => UiSection.Draw("Parts", () =>
        {
            if (partRows.Count >= SearchedRows)
                using (new EditorGUILayout.HorizontalScope()) rowSearch = UiFields.Search(rowSearch);
            float height = PartsHeight;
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
            if (shownRows.Count == 0) UiStatus.Note("No part has this in its name.");
            DrawPlanTuning();
        }, "The model's parts: each object with a mesh, the model itself first. After each name: how its collider is made, and what that came to. " +
           "A name in bold has a method or a setting of its own; the rest it takes from the row above. " +
           "Pick a row to change it below; its collider then keeps its colour on the model and the others fade. An object selected in the Scene view picks its row. " +
           "The eye at the left hides an object in the Scene view. " +
           "A mesh's pieces (what touches nowhere: a chair's seat, each leg, each bolt) stand under its row once they were found: Find Pieces, below. " +
           "Keys as in the Hierarchy: Up / Down pick the row above or below, Left / Right close or open it, Home / End the first and the last, F frames its object.");

        // What rarely changes and is of the whole model, under the tree of its parts.
        void DrawPlanTuning()
        {
            if (!UiSection.Tuning("Collision.PlanTuning", plan.maxTriangles <= 0, () => Change("Reset Collision Triangle Limit", () => plan.maxTriangles = 0))) return;
            EditorGUI.BeginChangeCheck();
            int limit = UiFields.IntSlider("Model Max Triangles",
                "The most triangles of all the colliders made here together, 0 for no limit. Over it the parts made as a proxy are made looser, a little at a time and up to 1.75 times their tolerance, " +
                "first where that saves the most triangles; the result says which and how far. A hull, a compound, a wrap and a LOD count as they are. A limit the model cannot meet is said, never forced.",
                plan.maxTriangles, 0, 8192);
            if (EditorGUI.EndChangeCheck()) Change("Collision Triangle Limit", () => plan.maxTriangles = limit);
        }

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
                bool open = row.holds ? IsOpen(row) : openElements.Contains(row.path);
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
                Later(() => PickRow(path));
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
                bool open = IsOpen(row);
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
                Later(() => PickRow(path));
                e.Use();
            }
        }

        // The picked row is shown on the model too: its colliders in their colour, an element's box.
        void PickRow(string path)
        {
            pickedRow = path;
            Repaint();
            SceneView.RepaintAll();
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
            string size = row.triangles > 0 ? $"{UiNumber.Count(row.triangles)} tris, " : "";
            if (!CollisionPlan.IsApart(plan, row.meshRow, row.element)) return size + "with its mesh";
            string method = CollisionReport.Method(resolved.method), note = size + method;
            if (!CameTo(row.path, out var node)) return note;
            return note + ": " + MadeBy(method, node);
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
            if (members == 0) return resolved.own != CollisionPlan.Sets.None ? "the parts below: " + method : "";
            string note = method;
            if (members > 1) note += $", {members} meshes";
            if (row.mesh && resolved.apart && (CollisionPlan.Uses(resolved.method) & CollisionPlan.Sets.Elements) != 0) note += ", pieces apart";
            if (!CameTo(row.path, out var node)) return note;
            return note + ": " + MadeBy(method, node);
        }

        /// <summary>What a part came to, after the name of its method: the method is not said a second time ("Proxy: 204 tris").</summary>
        internal static string MadeBy(string method, CollisionReport.Node node)
        {
            string made = Made(node);
            return made.StartsWith(method + ", ", StringComparison.OrdinalIgnoreCase) ? made.Substring(method.Length + 2) : made;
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
            string tris = UiNumber.Count(node.resultTriangles) + " tris";
            switch (node.built)
            {
                case CollisionReport.Built.Failed: return "not built";
                case CollisionReport.Built.Kept: return "existing kept";
                case CollisionReport.Built.None: return "no collider";
                case CollisionReport.Built.Apart: return MeshValidation.Plural(node.apart, "piece as a part", "pieces as parts");
                case CollisionReport.Built.Proxy: return "proxy, " + tris;
                case CollisionReport.Built.Wrap: return "wrap, " + tris;
                case CollisionReport.Built.Compound: return MeshValidation.Plural(node.boxes + node.hulls, "convex shape", "convex shapes") + ", " + tris;
                case CollisionReport.Built.Lod: return $"LOD{node.lod}, {tris}";
                case CollisionReport.Built.Shape: return $"{node.shape}, {tris}";
                default: return tris;
            }
        }

        string RowTooltip(PartRow row)
        {
            if (row.element >= 0)
                return "A piece of the mesh: a stretch of its surface that touches no other. It goes into its mesh's part unless its row names a method, " +
                       "or the mesh's row makes each piece on its own; then it is a part of its own. Picked, its box is drawn on the model." +
                       (row.triangles > 0 ? FormattableString.Invariant($" {row.triangles:N0} triangles, {row.facts.sizeShare:0.#%} of the model's size.") : " Not found on the mesh yet: Find Pieces on the mesh's row.");
            if (!row.mesh) return row.depth == 0 ? "The model: what it sets, every part takes unless the part sets its own." : "A group: what it sets, the parts below it take.";
            string words = "A part with a mesh.";
            string existing = ExistingOf(row.path);
            if (existing != null) words += $" The model already has a collision mesh for it: {existing}.";
            else if (row.facts.own) words += " The model has the collision mesh Mesh Lab saved for it.";
            if (row.facts.lods > 1) words += $" {row.facts.lods} LOD levels.";
            return words;
        }

        // The collision mesh made by hand that a mesh row has, by name, or null.
        string ExistingOf(string row)
        {
            var ones = inTheModel.FindAll(one => one.rows.Contains(row));
            return ones.Count > 0 ? Names(ones) : null;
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
                    Setting(row, resolved.apart ? 1 : 0, value => UiFields.Popup("Pieces",
                        "A mesh's pieces are what touches nowhere: a chair's seat, each leg, each bolt. " +
                        "Together: the mesh is one part. Each on Its Own: every piece is a part of its own, made by this row's method " +
                        "(Hull: a hull per piece, for a prop that moves; Auto: a small piece gets none, one a convex shape follows is that shape). " +
                        "A piece's own row can name another method, or put it back with its mesh. The colliders of one mesh are kept together: as hulls when all are convex, else as one mesh.",
                        value, ElementsOptions), (choice, value) => choice.elements = value + 1);
                if (row.mesh) DrawElementsButton(row);
                DrawRowState(row, model, resolved);
            }, model ? "What the model sets, every part takes unless it sets its own."
                : "What this row sets, it and the rows below it take; the rest comes from the row above.", "Collision.PickedRow");
        }

        // Find the mesh's elements, or list and fold them once they were found.
        void DrawElementsButton(PartRow row)
        {
            string path = row.path;
            if (!elementsOf.TryGetValue(path, out var list))
            {
                if (UiActions.Button("Find Pieces",
                        "Find the mesh's pieces and list them under its row, so one can be given its own method or left out. " +
                        "Generate finds them itself wherever they are made each on their own.", UiRole.Neutral, JobBlockedBy))
                    Later(() =>
                    {
                        var job = FindElementsJob(path);
                        if (job != null) Run(job);
                    });
                return;
            }
            if (list.count <= 1 && row.elements <= 1)
            {
                UiStatus.Note("The mesh is one piece.");
                return;
            }
            bool open = openElements.Contains(path);
            if (UiActions.Button(open ? "Hide Pieces" : $"Show Pieces ({list.count})",
                    open ? "Fold the mesh's pieces away in the tree. What their rows set stays." : "List the mesh's pieces under its row."))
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
                int chosen = UiFields.Popup("Method", PieceMethodTooltip, Mathf.Max(0, Array.IndexOf(methods, current)), names);
                if (EditorGUI.EndChangeCheck())
                {
                    var method = methods[chosen];
                    Change("Collision Method of " + row.name, () => CollisionPlan.Edit(plan, row.path).method = method);
                }
                bool apart = CollisionPlan.IsApart(plan, row.meshRow, row.element);
                if (apart) DrawSettings(row, resolved, CollisionPlan.Uses(resolved.method, plan.target));
                DrawElementState(row, meshRow, resolved, apart);
            }, "A piece of the mesh: with its mesh unless it names a method, or the mesh's row makes each piece on its own.", "Collision.PickedElement");
        }

        void DrawElementState(PartRow row, PartRow meshRow, CollisionPlan.Resolved resolved, bool apart)
        {
            if (resolved.own != CollisionPlan.Sets.None)
            {
                UiStatus.Note("Set on this row: " + OwnWords(resolved.own) + ".");
                if (UiActions.Button("Reset to Its Mesh's", "Drop everything this row sets: the piece is as its mesh's row says again."))
                    Change("Reset Collision of " + row.name, () => CollisionPlan.Reset(plan, row.path));
            }
            if (row.triangles == 0)
                UiStatus.Note("This piece has a setting, but the mesh's pieces were not found yet: Find Pieces on the mesh's row shows which it is.");
            if (!apart)
            {
                UiStatus.Note("It goes into its mesh's part. Name a method to make it a part of its own.");
                return;
            }
            // Its mesh's part decides first: one kept as the mesh in the model, or made of another LOD, is not taken apart.
            if (meshRow != null)
            {
                hostOf.TryGetValue(meshRow.path, out string host);
                var whole = CollisionPlan.Decide(CollisionPlan.HostSettings(plan, host ?? meshRow.path), plan.target, meshRow.facts);
                if (whole.method == CollisionPlan.Method.Keep && whole.blocked == null)
                {
                    UiStatus.Line(UiState.Warning, "Its mesh keeps the collision mesh already in the model, which is the whole mesh's: its pieces are not made. Choose another method on the mesh's row.");
                    return;
                }
                if (whole.method == CollisionPlan.Method.Lod)
                {
                    UiStatus.Line(UiState.Warning, "Its mesh is made of another LOD level, whose pieces are not these: its pieces are not made. Choose another method on the mesh's row.");
                    return;
                }
            }
            if (resolved.method == CollisionPlan.Method.Auto)
            {
                if (row.facts.sizeShare < resolved.minDetail)
                    UiStatus.Note(FormattableString.Invariant($"Auto gives it no collider: it is {row.facts.sizeShare:0.#%} of the model's size, and parts under {resolved.minDetail:0.#%} are skipped."));
                return;
            }
            string blocked = CollisionPlan.Decide(resolved, plan.target, row.facts).blocked;
            if (blocked != null) UiStatus.Line(UiState.Warning, blocked);
            else if (resolved.method == CollisionPlan.Method.Wrap && !WrapAvailable)
                UiStatus.Line(UiState.Warning, WrapUnavailable);
        }

        // The settings a method reads, each at what the row comes to.
        void DrawSettings(PartRow row, CollisionPlan.Resolved resolved, CollisionPlan.Sets uses)
        {
            if ((uses & CollisionPlan.Sets.Tolerance) != 0)
                Setting(row, resolved.tolerance * 100f, value => UiFields.Slider("Tolerance (%)",
                    "How far the collider may stand from the part, in percent of the part's size (2% is 4 cm on 2 m). It decides the triangles: smaller follows the part closer, with more of them. Auto gives a part one convex shape when that stands no farther off than this.",
                    value, .25f, 10f), (choice, value) => choice.tolerance = value / 100f);
            if ((uses & CollisionPlan.Sets.MinDetail) != 0)
                Setting(row, resolved.minDetail * 100f, value => resolved.method == CollisionPlan.Method.Auto
                    ? UiFields.Slider("Skip Parts (% of model)",
                        "A part smaller than this, in percent of the model's size, gets no collider. Inside each part, pieces smaller than this, in percent of the part's size, are left out too: a bolt, a handle, a wire. Larger: fewer triangles, more small things without collision. 0 keeps everything.",
                        value, 0f, 25f)
                    : UiFields.Slider("Skip Pieces (% of part)",
                        "Pieces of the part smaller than this, in percent of the part's size, are left out: a bolt, a handle, a wire. Larger: fewer triangles, more small things without collision. 0 keeps everything.",
                        value, 0f, 25f), (choice, value) => choice.minDetail = value / 100f);
            if ((uses & CollisionPlan.Sets.MaxShapes) != 0)
                Setting(row, resolved.maxShapes, value => UiFields.IntSlider("Max Shapes",
                    "The most convex shapes of the part. More follow it closer and cost physics more; for a prop that moves 4 to 8 are usual. Each piece starts as a shape of its own, and while there are too many the two closest are joined; the result says how far that is off. 1 is one hull of the whole part.",
                    value, 1, 32), (choice, value) => choice.maxShapes = value);
            if ((uses & CollisionPlan.Sets.Resolution) != 0)
                Setting(row, resolved.resolution, value => UiFields.IntSlider("Wrap Cells",
                    "How fine the shell is: cells along the part's longest side. A gap narrower than a cell is closed, a piece thinner than one is thickened or lost. More cells follow the part closer and take longer (64: seconds, 128: several times that).",
                    value, CollisionWrap.MinResolution, CollisionWrap.MaxResolution), (choice, value) => choice.resolution = value);
            if ((uses & CollisionPlan.Sets.Primitive) != 0)
                Setting(row, Mathf.Max(0, (int)resolved.primitive - 1), value => UiFields.Popup("Shape",
                    "Closest: the one of a box, a capsule and a sphere that stands closest to the part (a box unless a round shape is clearly closer). Box, Capsule, Sphere: that one. Each holds the whole part.",
                    value, PrimitiveOptions), (choice, value) => choice.primitive = value + 1);
            if ((uses & CollisionPlan.Sets.Lod) != 0)
                Setting(row, resolved.lod, value => UiFields.IntSlider("LOD",
                    "Which of the part's levels is its collider, as it is, with every triangle of that mesh. A higher number is a lighter mesh.",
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
            Change("Collision Method of " + row.name, () => CollisionPlan.Edit(plan, row.path).method = method);
        }

        // One setting of the picked row: drawn at what the row comes to; a change makes it the row's own.
        void Setting<T>(PartRow row, T value, Func<T, T> draw, Action<CollisionPlan.Choice, T> set)
        {
            EditorGUI.BeginChangeCheck();
            T now = draw(value);
            if (!EditorGUI.EndChangeCheck()) return;
            Change("Collision Settings of " + row.name, () => set(CollisionPlan.Edit(plan, row.path), now));
        }

        void DrawRowTuning(PartRow row, CollisionPlan.Resolved resolved, CollisionPlan.Sets uses)
        {
            const CollisionPlan.Sets tuned = CollisionPlan.Sets.MaxVertices | CollisionPlan.Sets.MaxTriangles;
            // On the model's row the kind of object sets both: as the kind set them is no change of the user's, and the way
            // back goes to the kind's values, never past them.
            bool model = row.path.Length == 0;
            void Reset() => Change("Reset Collision Settings of " + row.name, () =>
            {
                if (model)
                {
                    CollisionPresets.TuneAsKind(plan);
                    return;
                }
                var own = CollisionPlan.Find(plan, row.path);
                if (own == null) return;
                own.maxVertices = -1;
                own.maxTriangles = -1;
            });
            bool untouched = model ? CollisionPresets.IsTunedAsKind(plan, uses) : (resolved.own & tuned) == 0;
            if (!UiSection.Tuning("Collision.PartTuning", untouched, Reset)) return;
            if ((uses & CollisionPlan.Sets.MaxVertices) != 0)
                Setting(row, resolved.maxVertices, value => UiFields.IntSlider("Corners per Hull",
                    "The most corners of a convex shape that is not a box. More follow a round part closer, with more triangles; a box always has 8.",
                    value, 6, 64), (choice, value) => choice.maxVertices = value);
            if ((uses & CollisionPlan.Sets.MaxTriangles) != 0)
                Setting(row, resolved.maxTriangles, value => UiFields.IntSlider("Max Triangles",
                    "The most triangles of this part's collider, 0 for no limit. Over it the collider may stand farther off, up to 2.25 times the tolerance, and the result says how far; a part that still needs more keeps them, and the result says so.",
                    value, 0, 4096), (choice, value) => choice.maxTriangles = value);
        }

        // Under the settings: what the row sets itself, with the way back; what stands against its method; what Auto will do.
        void DrawRowState(PartRow row, bool model, CollisionPlan.Resolved resolved)
        {
            if (resolved.own != CollisionPlan.Sets.None)
            {
                UiStatus.Note((model ? "Set for the whole model: " : "Set on this row: ") + OwnWords(resolved.own) + ".");
                if (UiActions.Button(model ? "Reset to Automatic" : "Reset to As Above",
                    model ? "The whole model is made by Auto again, at 2%. The rows below keep what they set."
                        : "Drop everything this row sets: it is as the row above again."))
                    Change("Reset Collision of " + row.name, () => CollisionPlan.Reset(plan, row.path));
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
                    UiStatus.Note($"The model already has a collision mesh ({ExistingOf(row.path)}). Auto keeps it. Choose a method to make a new one in its place.");
                else if (row.facts.sizeShare < resolved.minDetail)
                    UiStatus.Note(FormattableString.Invariant($"Auto gives it no collider: it is {row.facts.sizeShare:0.#%} of the model's size, and parts under {resolved.minDetail:0.#%} are skipped."));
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
            if ((own & CollisionPlan.Sets.MinDetail) != 0) words.Add("what is skipped");
            if ((own & CollisionPlan.Sets.Resolution) != 0) words.Add("wrap cells");
            if ((own & CollisionPlan.Sets.Primitive) != 0) words.Add("shape");
            if ((own & CollisionPlan.Sets.Lod) != 0) words.Add("LOD");
            if ((own & CollisionPlan.Sets.MaxVertices) != 0) words.Add("corners per hull");
            if ((own & CollisionPlan.Sets.MaxTriangles) != 0) words.Add("max triangles");
            if ((own & CollisionPlan.Sets.Elements) != 0) words.Add("pieces");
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
            var root = ModelObject.transform;
            var meshes = SourceMeshes();
            var levels = new PartLevels(ctx.MeshEntries);
            var paths = new CollisionHierarchyAnalyzer.Paths();
            var facts = ReadFacts(root, meshes, levels, paths);
            modelSize = ModelSize(root, meshes);
            var byRow = new Dictionary<string, List<Source>>(StringComparer.Ordinal);
            var rows = new List<string>();
            foreach (var mesh in meshes)
            {
                string row = RowPath(root, mesh, paths);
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
                source.node = new CollisionReport.Node { path = source.path, mesh = first.meshName, metres = Metres(frame) };
                var known = FactsOf(part.members, facts);
                var size = new Bounds();
                foreach (string member in part.members)
                    foreach (var piece in byRow[member])
                    {
                        var made = MemberOf(root, piece, member, frame);
                        // Another level's mesh lies in its own renderer's frame, which need not be the source level's.
                        if (settings.method == CollisionPlan.Method.Lod)
                        {
                            var from = made.node != null ? made.node : frame;
                            made.mesh = LodMesh(levels.Of(piece.entry), settings.lod, ref from);
                            made.toPart = frame.worldToLocalMatrix * from.localToWorldMatrix;
                            made.mirrored = made.toPart.determinant < 0;
                        }
                        var bounds = MeshGeometry.TransformBounds(piece.mesh.bounds, made.toModel);
                        if (source.members.Count > 0) size.Encapsulate(bounds);
                        else size = bounds;
                        source.members.Add(made);
                    }
                // A joined part's share of the model is its own box against the same.
                if (part.members.Count > 1) known.sizeShare = modelSize > 0 ? size.size.magnitude / modelSize : 1f;
                source.facts = known;
                // Every reason but the hull's is known before a mesh is read: a part Auto leaves alone is not read at all.
                source.decision = CollisionPlan.Decide(settings, plan.target, known);
                if (source.decision.method == CollisionPlan.Method.Wrap && source.decision.blocked == null && !wrap)
                    source.decision.blocked = WrapUnavailable;
                // A part kept as the collision mesh in the model, or made of another level's mesh, is not taken apart: the
                // elements are the source level's, and the mesh kept is the whole mesh's.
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
                mesh = piece.mesh, sourceMesh = piece.mesh, entry = piece.entry, name = piece.meshName, node = own, metres = Metres(node), row = row,
                path = PartName(root, row), toPart = toPart, mirrored = toPart.determinant < 0,
                toModel = root.worldToLocalMatrix * node.localToWorldMatrix,
            };
        }

        // Metres in a unit of a node's frame, along its largest axis: a length of the result is said for the model as it stands.
        static float Metres(Transform node)
        {
            var scale = node.lossyScale;
            return Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        // The model's size: the diagonal of the box of its source meshes along its own axes.
        static float ModelSize(Transform root, List<Source> meshes)
        {
            var model = new Bounds();
            bool any = false;
            foreach (var mesh in meshes)
            {
                var bounds = InModel(root, mesh);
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

        // The mesh of a part on another LOD level, with the node it lies on, or null.
        static Mesh LodMesh(IReadOnlyList<MeshEntry> part, int level, ref Transform node)
        {
            foreach (var entry in part)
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
        // the plan may make its meshes' elements parts of their own. kept: the preview's meshes of the runs before.
        static IEnumerator<float> ReadParts(List<Source> parts, MeshesRead kept = null)
        {
            int total = Mathf.Max(1, parts.Sum(part => part.members.Count)), done = 0;
            foreach (var part in parts)
            {
                bool built = IsBuilt(part);
                foreach (var member in part.members)
                {
                    if (part.error == null && (built || member.elements)) part.error = ReadMember(member, part.row.lod, kept);
                    yield return ++done / (float)total;
                }
            }
        }

        // A member's mesh into plain arrays, or why it cannot be read.
        static string ReadMember(PartMember member, int lod, MeshesRead kept = null)
        {
            if (member.mesh == null) return $"{member.name} has no mesh on LOD{lod}";
            return kept != null ? kept.Read(member.mesh, out member.positions, out member.indices)
                : CollisionMeshBuilder.ReadSource(member.mesh, out member.positions, out member.indices);
        }

        // Worker: why collision cannot be made of the meshes read for a part, or null.
        static string MembersError(List<PartMember> members)
        {
            foreach (var member in members)
            {
                string error = member.positions != null ? CollisionMeshBuilder.SourceError(member.positions, member.indices) : null;
                if (error != null) return error;
            }
            return null;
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

        /// <summary>How many parts were built, how many taken as built before, and how many are kept: what a test reads.</summary>
        internal static int PartsBuilt => BuiltParts.Misses;
        internal static int PartsReused => BuiltParts.Hits;
        internal static int PartsKept => BuiltParts.Count;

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
                part.error ??= MembersError(part.members);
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
            CollisionBudget.Result budget;
            try
            {
                BuildAll(all, toBuild, target, worker);
                foreach (int i in waiting)
                    if (BuiltParts.TryGet(all[i].key, out var built)) built.GiveTo(all[i]);
                budget = plan.maxTriangles > 0 ? FitModel(all, plan.maxTriangles, worker) : null;
            }
            // A run cut short keeps parts too, so it counts as one: else a row of them would hold every part of each.
            finally { BuiltParts.EndRun(); }
            FittedModels.EndRun();
            LoosenedParts.EndRun();
            parts.Clear();
            parts.AddRange(all);
            worker.Report(1f);
            return budget;
        }

        /// <summary>
        /// The parts at <paramref name="indices"/> built on the cores, each on its own: every generator is pure data
        /// over its part, so a part comes out as it would one after another. The wraps are started first, being the
        /// longest; only their fill of the native voxel grid, large and not known to be safe from two threads, runs one
        /// at a time (<see cref="CollisionWrap"/> holds the gate). A core is left to the editor. Progress is the parts done
        /// and the share of each in flight.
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
                var part = all[indices[slot]];
                BuildPart(part, target, worker, done => Progress(slot, done));
                // Kept at once: a run cut short after it, by a change of the plan or by Generate, is no reason to build it again.
                BuiltParts.Put(part.key, BuiltPart.Of(part));
                Progress(slot, 1f);
            }
            // Every part is built beside the others, the wraps started first: theirs are the longest builds. Their
            // voxel fill, native and over a large grid, takes one wrap at a time (CollisionWrap's own gate); the rest
            // of a wrap runs beside the other parts.
            var together = Enumerable.Range(0, indices.Count).OrderBy(slot => all[indices[slot]].decision.method == CollisionPlan.Method.Wrap ? 0 : 1).ToList();
            CollisionShapes.EachLong(together, worker.Token, Build);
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
            string path = member.path + " ▸ piece " + (number + 1);
            var source = new Source
            {
                entry = member.entry, mesh = member.sourceMesh, meshName = member.name, path = path, host = row, row = settings,
                members = new List<PartMember> { member }, owner = member, element = true, facts = facts,
                decision = CollisionPlan.Decide(settings, target, facts),
                node = new CollisionReport.Node { path = path, mesh = member.name, metres = member.metres },
            };
            // As on a mesh's row: a wrap is not built where the project turned its library off (read on the main thread).
            if (source.decision.method == CollisionPlan.Method.Wrap && source.decision.blocked == null && !wrap)
                source.decision.blocked = WrapUnavailable;
            if (IsBuilt(source))
                CollisionElements.Take(member.positions, member.indices, member.found, element, out source.positions, out source.indices);
            return source;
        }

        // A box's size (its diagonal) along the model's axes.
        static float SizeInModel(Vector3 min, Vector3 max, Matrix4x4 toModel) =>
            MeshGeometry.TransformBounds(new Bounds((min + max) * .5f, max - min), toModel).size.magnitude;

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
                    Join(part.compound.shapes.Select(shape => (shape.positions, shape.indices)), out part.madePositions, out part.madeIndices);
                    break;
                case CollisionPlan.Method.Hull:
                    part.shape = hull ?? CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Hull), worker.Token);
                    break;
                case CollisionPlan.Method.Primitive:
                    part.shape = CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Primitive), worker.Token);
                    break;
            }
        }

        // Several shapes as one mesh, one after another.
        static void Join(IEnumerable<(Vector3[] positions, int[] indices)> shapes, out Vector3[] positions, out int[] indices)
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
            // The row of the tree it was made on.
            internal string row;
            internal Vector3[] lines;
            // What the edges are of, until the job's worker has worked them out (FindEdges).
            internal Piece piece;
            // The same edges as a mesh of lines, made when the 3D view first draws the piece: the view keeps its ribbons by this mesh.
            internal Mesh wire;
        }

        // What the last generation made, piece by piece; empty in the modes that make no parts.
        readonly List<Shown> shownPieces = new List<Shown>();
        /// <summary>The method of each piece the views draw, in the order they were made.</summary>
        internal List<CollisionPlan.Method> ShownMethods => PiecesShown.ConvertAll(piece => piece.method);

        // A collider's edges as pairs of points. Plain data, any thread.
        static Vector3[] EdgesOf(Vector3[] positions, int[] triangles, System.Threading.CancellationToken cancel)
        {
            var edges = MeshViewport3D.EdgeIndices(new[] { triangles }, new[] { MeshTopology.Triangles }, cancel);
            var lines = new Vector3[edges.Count];
            for (int i = 0; i < lines.Length; i++) lines[i] = positions[edges[i]];
            return lines;
        }

        // Worker: the edges of the pieces made, for the views that colour a collider by its method. A part made of one of
        // its LODs, or a fine shell, has as many as the model itself.
        static void FindEdges(List<Shown> shown, UiJobWorker worker)
        {
            foreach (var one in shown)
            {
                worker.ThrowIfCancelled();
                one.lines = EdgesOf(one.piece.positions, one.piece.indices, worker.Token);
                one.piece = null;
            }
        }

        // Main thread: the node a part's collider is kept on, in whose frame its pieces lie.
        static Transform PlaceOf(Source part)
        {
            var renderer = part.entry?.renderer;
            return renderer != null ? renderer.transform : null;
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
        // mesh as the meshes the sidecar and the FBX keep, a source a step. What the views draw is listed, its edges left
        // to the worker (FindEdges).
        static IEnumerator<float> MakeParts(List<Source> parts, List<Mesh> made, List<GeneratedCollisionInfo> infos, List<Shown> shown)
        {
            var pieces = new List<Piece>();
            for (int i = 0; i < parts.Count; i++)
            {
                ReportPart(parts[i], pieces, false);
                yield return (i + 1f) / (parts.Count + 1) * .5f;
            }
            foreach (var piece in pieces)
                shown.Add(new Shown { source = PlaceOf(piece.part), method = piece.part.decision.method, row = piece.part.host, piece = piece });
            using (var keeping = KeepTogether(pieces, made, infos))
                while (keeping.MoveNext()) yield return .5f + keeping.Current * .5f;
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
        // still collides with as well. A step a source mesh.
        static IEnumerator<float> KeepTogether(List<Piece> pieces, List<Mesh> made, List<GeneratedCollisionInfo> infos)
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
                    foreach (var piece in list) piece.part.node.inOneMesh = piece.convex;
                    Join(list.Select(piece => (piece.positions, piece.indices)), out var positions, out var indices);
                    made.Add(CollisionMeshBuilder.CreateMesh(name, positions, indices));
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
                yield return (float)infos.Count / owners.Count;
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
                    if (!quiet) UvtLog.Info($"Collision compound for {part.path}: {result.boxes} boxes, {result.hulls} hulls from {result.elements} pieces; " +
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
                                $"from {result.elements} pieces; {result.absorbed} inside another, {result.leftOut} small ones left out.");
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
            RememberOtherLevels(parts);
            partRowsStale = true;
        }

        // Mesh Lab's own collision of the parts made now, or left with none, that an earlier generation made from
        // another level: a part has one collision, whatever level it is made of.
        void RememberOtherLevels(List<Source> parts)
        {
            if (ModelObject == null) return;
            var own = OwnUnder(ModelObject.transform);
            if (own.Count == 0) return;
            var levels = new PartLevels(ctx.MeshEntries);
            var files = new Dictionary<string, ImportedModel>(StringComparer.OrdinalIgnoreCase);
            var paths = new CollisionHierarchyAnalyzer.Paths();
            foreach (var part in parts)
            {
                if (part.element || CollisionReport.Failed(part.node) || part.node.built == CollisionReport.Built.Kept) continue;
                foreach (var member in part.members)
                    foreach (var entry in levels.Of(member.entry))
                        if (entry.lodIndex != ctx.SourceLodIndex && entry.fbxMesh != null && HasOwn(entry, own, files, paths))
                            otherLevels.Add((entry.renderer.transform, entry.fbxMesh.name));
            }
        }

        // The collision meshes made by hand a part of which has a collider made now or is named None. One whose
        // every part has one or is None leaves the file with the next save: None says the part has no collision,
        // the one made by hand neither. One that is also the collision of a part that keeps it, came to no
        // collider of its own, was not built or is left out of the generation stays, and the result says so.
        // A mesh is done with its hand-made mesh when every piece of it is: its own part, and each of the
        // elements taken out of it.
        void RememberHandMade(List<Source> parts)
        {
            if (ModelObject == null) return;
            var root = ModelObject.transform;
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
                    holds = part.element ? "has a piece with no collider" : "has no collider";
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
            // Each mesh's place, read once: a model can have hundreds of parts, and a collision mesh of each.
            var placed = members.ConvertAll(member => (member, key: KeyOf(member), parent: ParentOf(member)));
            foreach (var (_, key, parent) in placed)
            {
                keys.Add(key);
                places.Add((parent, key));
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
                var its = placed.FindAll(one => Its(one.key, one.parent)).ConvertAll(one => one.member);
                bool Done(PartMember member) => made.Contains(member) || none.Contains(member);
                if (!its.Exists(Done)) continue;
                var words = new CollisionReport.HandMade { name = hand.node.name, nothingMade = !its.Exists(made.Contains) };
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

        // ── Find Pieces ──

        /// <summary>
        /// A job that finds the elements of the mesh on a row, so the tree can list them: the mesh read on the main
        /// thread, its elements found on the worker. Null where the row holds no mesh.
        /// </summary>
        internal UiJob FindElementsJob(string row)
        {
            if (ModelObject == null) return null;
            var root = ModelObject.transform;
            var meshes = SourceMeshes();
            var members = new List<PartMember>();
            var paths = new CollisionHierarchyAnalyzer.Paths();
            foreach (var mesh in meshes)
                if (RowPath(root, mesh, paths) == row) members.Add(MemberOf(root, mesh, row, NodeOf(root, mesh) ?? root));
            if (members.Count == 0) return null;
            float modelSize = ModelSize(root, meshes);
            string error = null;
            string meshesRead = MeshesKey();
            if (!Busy) jobMeshes = meshesRead;
            var job = new UiJob("Find pieces");
            job.InSlices("Reading the mesh", () => ReadElements(members, failed => error = failed))
               .OnWorker("Finding the pieces", worker =>
               {
                   error ??= MembersError(members);
                   if (error != null) return;
                   foreach (var member in members)
                   {
                       worker.ThrowIfCancelled();
                       if (member.positions != null) member.found = CollisionElements.Find(member.positions, member.indices);
                   }
               });
            job.Then((outcome, failure) =>
            {
                if (outcome == UiJobOutcome.Failed) UvtLog.Error("Finding the mesh's pieces failed: " + failure);
                if (outcome != UiJobOutcome.Done) return;
                if (error != null || members.Any(member => member.found == null))
                {
                    UvtLog.Warn($"The pieces of {members[0].name} were not found: {error ?? "the mesh was not read"}");
                    return;
                }
                // Another model came meanwhile, whose rows these are not.
                if (meshesRead != MeshesKey()) return;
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

        /// <summary>How each result of the last generation is kept, in their order: a hull, or one mesh that is not convex.</summary>
        internal List<bool> ResultsKeptAsHulls =>
            lastResults.ConvertAll(result => (result.kept ?? generatedMode) == CollisionMode.ConvexDecomposition);

        /// <summary>What the last generation made of the part on a row, or null.</summary>
        internal CollisionReport.Node MadeOn(string row) => madeByRow.TryGetValue(row ?? "", out var node) ? node : null;

        /// <summary>How many elements the last look at the mesh on a row found, or 0.</summary>
        internal int ElementsFound(string row) => elementsOf.TryGetValue(row ?? "", out var list) ? list.count : 0;

        /// <summary>How many sources the last generation leaves with no collider of their own: their saved collision goes with the next save.</summary>
        internal int ClearedSources => clearedSources.Count;

        /// <summary>The collision meshes made by hand that leave the file with the next save, by name.</summary>
        internal List<string> ReplacedHandMade => replacedHandMade.ConvertAll(made => made.name);

        /// <summary>What the last generation says of each collision mesh made by hand a part of which has a collider made.</summary>
        internal IReadOnlyList<CollisionReport.HandMade> HandMadeReport => handMadeReport;

        // Whether the last generation leaves something to save though it made no mesh: saved collision to take
        // away, or a mesh made by hand to take out of the file.
        bool HasRemovals => clearedSources.Exists(cleared => cleared.node != null) || otherLevels.Exists(other => other.node != null) || replacedHandMade.Exists(made => made.node != null);

        // The FBX the mesh on a node is of, on whatever level, or null.
        string FbxOf(Transform node)
        {
            var entry = node != null ? ctx.MeshEntries.FirstOrDefault(e => e.include && e.renderer != null && e.renderer.transform == node) : null;
            return FileOf(entry);
        }

        // The files the last generation only takes something out of.
        IEnumerable<string> RemovalFiles()
        {
            foreach (var (node, _) in clearedSources.Concat(otherLevels))
            {
                string fbx = FbxOf(node);
                if (fbx != null) yield return fbx;
            }
            foreach (var (node, _, fbx) in replacedHandMade)
                if (node != null && SidecarStore.IsFbxPath(fbx)) yield return fbx;
        }

        // The meshes made by hand that leave this file, by their place below the imported root.
        void CollectReplacedHandMade(PreparedCollisionSidecar prepared)
        {
            var paths = new CollisionHierarchyAnalyzer.Paths();
            foreach (var (node, name, fbx) in replacedHandMade)
            {
                if (node == null || !string.Equals(fbx, prepared.fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
                string path = HandMadePath(prepared.model, prepared.fbxPath, node, paths);
                if (path != null) prepared.handMade.Add(path);
                else UvtLog.Warn($"[Collision] '{name}' was not found in the imported FBX at its place in the scene; it stays in the file.");
            }
        }

        // A collision object's path below the imported root of its FBX: its own in the import, or for a model put
        // together by hand its place under the model where the import has a collision node of its name there.
        string HandMadePath(GameObject model, string fbxPath, Transform node, CollisionHierarchyAnalyzer.Paths paths)
        {
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(node);
            if (original != null && AssetDatabase.GetAssetPath(original) == fbxPath)
                return paths.Of(original.root, original);
            if (model == null) return null;
            string candidate = paths.Of(ModelObject.transform, node);
            var found = paths.At(model.transform, candidate);
            return found != null && found != model.transform && found.name == node.name ? candidate : null;
        }

        // The sources of this file whose saved collision goes, by their place in the file.
        void CollectCleared(PreparedCollisionSidecar prepared)
        {
            var model = new ImportedModel(prepared.model, ctx.MeshEntries, new CollisionHierarchyAnalyzer.Paths());
            foreach (var (node, meshName) in clearedSources.Concat(otherLevels))
            {
                if (!string.Equals(FbxOf(node), prepared.fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (TryResolveSidecarPath(model, prepared.fbxPath, node, meshName, out string path))
                    prepared.cleared.Add((path, meshName));
            }
        }
    }
}
