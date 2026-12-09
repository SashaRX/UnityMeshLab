// CollisionMeshTool.Parts.cs — the Collision tab's Parts mode: the model as a tree of its parts.
// A row per node of the model's hierarchy that holds a mesh of the source LOD (the model itself
// first), each with the method it is made by; the picked row's settings under the tree. A row sets
// only what it wants different from the row above (CollisionPlan): what it sets is marked and can be
// given back. Generate makes each part by its row: the meshes joined into it read in slices, the
// part built on the job's worker, its mesh made at the end.

using System;
using System.Collections.Generic;
using System.Linq;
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
        bool madeOutOfDate;
        // What the last generation made of each part, by its row, and the meshes it joined into each.
        readonly Dictionary<string, CollisionReport.Node> madeByRow = new Dictionary<string, CollisionReport.Node>(StringComparer.Ordinal);
        // Sources the last generation gave no collider of their own: nothing asked for, or joined into another part.
        readonly List<(Transform node, string meshName)> clearedSources = new List<(Transform node, string meshName)>();

        /// <summary>A row of the tree: a node of the model that holds a mesh of the source LOD, or has one below it.</summary>
        sealed class PartRow
        {
            internal string path, name;
            internal int depth;
            internal bool mesh, holds;
            // The node's object in the scene, for the eye; null for a model that is an asset.
            internal GameObject shown;
            internal CollisionPlan.Facts facts;
        }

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
        }

        static readonly string[] TargetOptions = { "Static", "Dynamic" };

        // The methods a row can name, the model's row first: it has no row above to be as, or to join.
        static readonly CollisionPlan.Method[] ModelMethods =
        {
            CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Hull,
            CollisionPlan.Method.Primitive, CollisionPlan.Method.Lod, CollisionPlan.Method.Keep, CollisionPlan.Method.None,
        };
        static readonly CollisionPlan.Method[] RowMethods =
        {
            CollisionPlan.Method.Inherit, CollisionPlan.Method.Auto, CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Hull,
            CollisionPlan.Method.Primitive, CollisionPlan.Method.Lod, CollisionPlan.Method.Keep, CollisionPlan.Method.None, CollisionPlan.Method.Join,
        };
        static readonly string[] ModelMethodNames = Array.ConvertAll(ModelMethods, CollisionReport.Method);

        // In the order of CollisionConvex.Want after Hull.
        static readonly string[] PrimitiveOptions = { "Closest", "Box", "Capsule", "Sphere" };

        const string MethodTooltip =
            "How the part's collider is made. Auto: by what the part is (a hand-made collision mesh is kept, a part under Ignore Parts Under gets none, " +
            "a part a convex shape follows is that shape, the rest a proxy on a Static model and one hull on a Dynamic one). " +
            "Proxy: one mesh of the part's own elements, none cut: boxes and convex shapes where they follow, simplified surfaces where not. " +
            "Wrap: a shell wrapped around the part on a grid, for geometry with no clean parts: rubble, a ruin, parts that pass through each other. " +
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
            if (partRows.All(row => row.path != pickedRow)) pickedRow = "";
            ReadJoins();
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
        }

        // What is known of each mesh row before anything is built: a collision mesh made by hand, the LOD
        // levels it has a mesh on, its share of the model's size.
        Dictionary<string, CollisionPlan.Facts> ReadFacts(Transform root, List<Source> sources)
        {
            // A collision object under the model that no saved generation of this tab made is made by hand.
            var ours = new List<string>();
            foreach (string fbx in SidecarStore.FbxPaths(ctx.MeshEntries)) ours.AddRange(SidecarStore.CollisionSources(fbx).Keys);
            var hand = new List<(Transform parent, string key)>();
            foreach (var go in FindExistingCollisionObjects(root))
                if (!ours.Any(key => MeshNaming.IsCollisionOf(go.name, key))) hand.Add((go.transform.parent, MeshNaming.GroupKey(go.name)));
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

        // A collision mesh made by hand is the part's when it has the part's name and stands beside it; one that
        // stands beside no part of its name (at the model's root, say) is every such part's.
        internal static bool IsHandMade(List<(Transform parent, string key)> hand, HashSet<(Transform parent, string key)> places, string key, Transform parent)
        {
            foreach (var made in hand)
            {
                if (made.key != key) continue;
                if (made.parent == parent || !places.Contains((made.parent, key))) return true;
            }
            return false;
        }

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

        void ForgetParts()
        {
            madeByRow.Clear();
            clearedSources.Clear();
            madePlan = null;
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

            shownRows.Clear();
            int hiddenBelow = int.MaxValue;
            foreach (var row in partRows)
            {
                if (row.depth > hiddenBelow) continue;
                hiddenBelow = int.MaxValue;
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
            if (hoverRow != hoverBefore) Repaint();
            if (madeOutOfDate) UiStatus.Note("The plan changed since the last Generate: the result below is of the plan before.");
        }, "The model's nodes that hold a mesh of the source LOD, the model itself first. After each name: how its collider is made, " +
           "and after Generate what it came to. A name in bold sets something itself; the rest it takes from the row above. " +
           "Pick a row to set its method and settings below. The eye at the left hides a node in the Scene view.");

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

            var resolved = CollisionPlan.Resolve(plan, row.path);
            UiTree.Label(parts, UiTree.Icon(row.depth == 0 ? "PrefabModel Icon" : row.mesh ? "MeshFilter Icon" : "GameObject Icon"),
                new GUIContent(row.name, RowTooltip(row)), "  " + RowNote(row, resolved), picked, focused, resolved.own != CollisionPlan.Sets.None);

            if (e.type == EventType.MouseDown && e.button == 0 && parts.band.Contains(e.mousePosition))
            {
                // The picked row's settings are drawn under the tree in this same pass: picked after it.
                string path = row.path;
                Later(() =>
                {
                    pickedRow = path;
                    Repaint();
                });
                e.Use();
            }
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
            if (madeOutOfDate || !madeByRow.TryGetValue(row.path, out var node)) return note;
            return note + ": " + Made(node);
        }

        // What a part came to, in a few words.
        static string Made(CollisionReport.Node node)
        {
            switch (node.built)
            {
                case CollisionReport.Built.Failed: return "not built";
                case CollisionReport.Built.Kept: return "hand-made kept";
                case CollisionReport.Built.None: return "no collider";
                case CollisionReport.Built.Proxy: return $"proxy, {node.resultTriangles} tris";
                case CollisionReport.Built.Wrap: return $"wrap, {node.resultTriangles} tris";
                case CollisionReport.Built.Lod: return $"LOD{node.lod}, {node.resultTriangles} tris";
                case CollisionReport.Built.Shape: return $"{node.shape}, {node.resultTriangles} tris";
                default: return $"{node.resultTriangles} tris";
            }
        }

        static string RowTooltip(PartRow row)
        {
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
            bool model = row.path.Length == 0;
            UiSection.Draw(model ? "Model: " + row.name : row.name, () =>
            {
                var resolved = CollisionPlan.Resolve(plan, row.path);
                DrawMethod(row, model, resolved);
                // The settings of the method the row comes to; Join's and None's rows have none.
                var uses = CollisionPlan.Uses(resolved.method);
                if ((uses & CollisionPlan.Sets.Tolerance) != 0)
                    Setting(row, resolved.tolerance * 100f, value => UiFields.Slider("Tolerance (%)",
                        "How far the collider may stand from the part, as a percentage of the part's size (its bounds diagonal: 2% is 4 cm on 2 m). It decides the triangles: smaller follows the part closer with more of them. Auto takes a part for convex when its hull stands no farther than this.",
                        value, .25f, 10f), (choice, value) => choice.tolerance = value / 100f);
                if ((uses & CollisionPlan.Sets.MinDetail) != 0)
                    Setting(row, resolved.minDetail * 100f, value => UiFields.Slider("Ignore Parts Under (%)",
                        "Auto: a part smaller than this percentage of the model's size gets no collider. Proxy and Wrap: a separate piece of the part smaller than this percentage of the part's size is left out: a bolt, a handle, a wire. 0 keeps everything.",
                        value, 0f, 25f), (choice, value) => choice.minDetail = value / 100f);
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
                DrawRowState(row, model, resolved);
            }, model ? "What the model sets, every part takes unless the part sets its own."
                : "What this row sets, it and the rows below it take; the rest comes from the row above.");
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
                    UiStatus.Note("Auto keeps the collision mesh made by hand that is in the model. Name a method to make another; the one made by hand stays in the model beside it until it is removed there.");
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
        List<Source> PartSources()
        {
            var root = ctx.LodGroup.transform;
            var meshes = SourceMeshes();
            var facts = ReadFacts(root, meshes);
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
                        var own = NodeOf(root, piece);
                        var node = own ?? frame;
                        var mesh = piece.mesh;
                        var from = node;
                        // Another level's mesh lies in its own renderer's frame, which need not be the source level's.
                        if (settings.method == CollisionPlan.Method.Lod) mesh = LodMesh(piece, settings.lod, ref from);
                        var toPart = frame.worldToLocalMatrix * from.localToWorldMatrix;
                        var bounds = InModel(piece.mesh.bounds, root.worldToLocalMatrix * node.localToWorldMatrix);
                        if (source.members.Count > 0) size.Encapsulate(bounds);
                        else size = bounds;
                        source.members.Add(new PartMember { mesh = mesh, name = piece.meshName, node = own, toPart = toPart });
                        // A joined part has a hand-made mesh when every mesh of it has, and the LOD levels all of them have.
                        var its = facts[member];
                        known.handMade &= its.handMade;
                        known.lods = Mathf.Min(known.lods, its.lods);
                        // Each mesh row's share was measured against the model: the part's is its own box against the same.
                        known.sizeShare = its.sizeShare > 0 ? its.sizeShare : known.sizeShare;
                    }
                if (part.members.Count > 1) known.sizeShare = ShareOf(size, root, meshes);
                source.facts = known;
                // Every reason but the hull's is known before a mesh is read: a part Auto leaves alone is not read at all.
                source.decision = CollisionPlan.Decide(settings, plan.target, known);
                if (source.decision.method == CollisionPlan.Method.Wrap && source.decision.blocked == null && !wrap)
                    source.decision.blocked = WrapUnavailable;
                parts.Add(source);
            }
            return parts;
        }

        // A joined part's size against the model's.
        float ShareOf(Bounds part, Transform root, List<Source> meshes)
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
            float size = model.size.magnitude;
            return size > 0 ? part.size.magnitude / size : 1f;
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

        // Whether a part's meshes are read: one that gets a collider, and one Auto has yet to measure.
        static bool IsBuilt(Source part) =>
            part.decision.blocked == null && part.decision.method != CollisionPlan.Method.Keep && part.decision.method != CollisionPlan.Method.None;

        // Main thread: a mesh a step, each into its part's frame.
        static IEnumerator<float> ReadParts(List<Source> parts)
        {
            int total = Mathf.Max(1, parts.Sum(part => part.members.Count)), done = 0;
            foreach (var part in parts)
            {
                part.sourceName = part.mesh.name;
                if (!IsBuilt(part))
                {
                    done += part.members.Count;
                    continue;
                }
                var positions = new List<Vector3>();
                var indices = new List<int>();
                foreach (var member in part.members)
                {
                    if (part.error == null) ReadMember(part, member, positions, indices);
                    yield return ++done / (float)total;
                }
                if (part.error != null) continue;
                part.positions = positions.ToArray();
                part.indices = indices.ToArray();
            }
        }

        static void ReadMember(Source part, PartMember member, List<Vector3> positions, List<int> indices)
        {
            if (member.mesh == null)
            {
                part.error = $"{member.name} has no mesh on LOD{part.row.lod}";
                return;
            }
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                readable = MeshAccess.Readable(member.mesh, out isCopy);
                if (!CollisionMeshBuilder.ValidateSource(readable, out part.error)) return;
                CollisionMeshBuilder.ExtractMeshData(readable, out var points, out var triangles);
                int offset = positions.Count;
                bool same = member.toPart.isIdentity;
                foreach (var point in points) positions.Add(same ? point : member.toPart.MultiplyPoint3x4(point));
                // A node mirrored against the part's frame turns its faces inside out: they are turned back.
                bool mirrored = !same && member.toPart.determinant < 0;
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    indices.Add(triangles[i] + offset);
                    indices.Add(triangles[mirrored ? i + 2 : i + 1] + offset);
                    indices.Add(triangles[mirrored ? i + 1 : i + 2] + offset);
                }
            }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        // Worker: plain arrays only. A part is one piece of work; its build looks at the cancel between its steps.
        static void BuildParts(List<Source> parts, CollisionPlan.Target target, UiJobWorker worker)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                worker.ThrowIfCancelled();
                var part = parts[i];
                int index = i;
                worker.Report((float)i / parts.Count, part.path);
                if (part.error != null || part.positions == null) continue;
                Action<float> progress = done => worker.Report((index + done) / parts.Count, part.path);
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
                    case CollisionPlan.Method.Hull:
                        part.shape = hull ?? CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Hull), worker.Token);
                        break;
                    case CollisionPlan.Method.Primitive:
                        part.shape = CollisionConvex.Build(part.positions, part.indices, CollisionPlan.Shape(part.row, CollisionPlan.Method.Primitive), worker.Token);
                        break;
                }
            }
            worker.Report(1f);
        }

        // Main thread: each part's collider as a mesh, its lines in the log and the report.
        static IEnumerator<float> MakeParts(List<Source> parts, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var node = part.node;
                node.sourceTriangles = part.indices != null ? part.indices.Length / 3 : 0;
                node.members = part.members.Count;
                node.why = part.decision.why;
                string error = part.error ?? part.decision.blocked ?? MadeError(part);
                if (error != null)
                {
                    node.built = CollisionReport.Built.Failed;
                    node.error = error;
                    UvtLog.Warn($"Collision for {part.path} was not built: {error}");
                }
                else MakePart(part, made, infos);
                yield return (i + 1f) / parts.Count;
            }
        }

        // Why a part that was to be built has no result, or null.
        static string MadeError(Source part)
        {
            switch (part.decision.method)
            {
                case CollisionPlan.Method.Proxy: return part.proxy == null ? "The proxy was not built" : part.proxy.ok ? null : part.proxy.error ?? "No result";
                case CollisionPlan.Method.Wrap: return part.wrap == null ? "The wrap was not built" : part.wrap.ok ? null : part.wrap.error ?? "No result";
                case CollisionPlan.Method.Hull:
                case CollisionPlan.Method.Primitive: return part.shape == null ? "The shape was not fitted" : part.shape.ok ? null : part.shape.error ?? "No result";
                case CollisionPlan.Method.Lod: return part.positions == null ? "The LOD was not read" : null;
                default: return null;
            }
        }

        static void MakePart(Source part, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            var node = part.node;
            Vector3[] positions;
            int[] indices;
            // One mesh that is not convex, or a hull: as the sidecar and the FBX keep them.
            var kept = CollisionMode.Simplified;
            switch (part.decision.method)
            {
                case CollisionPlan.Method.Keep:
                    node.built = CollisionReport.Built.Kept;
                    return;
                case CollisionPlan.Method.None:
                    node.built = CollisionReport.Built.None;
                    return;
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
                    positions = result.positions;
                    indices = result.indices;
                    UvtLog.Info($"Collision proxy for {part.path}: {result.boxes} boxes, {result.hulls} hulls, {result.surfaces} surfaces " +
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
                    positions = result.positions;
                    indices = result.indices;
                    UvtLog.Info($"Collision wrap for {part.path}: {result.pieces} pieces on cells of {result.cell:0.####} units, {result.voxelTriangles} → {result.triangles} triangles; {result.leftOut} small pieces left out.");
                    break;
                }
                case CollisionPlan.Method.Lod:
                    node.built = CollisionReport.Built.Lod;
                    node.lod = part.row.lod;
                    node.resultTriangles = part.indices.Length / 3;
                    positions = part.positions;
                    indices = part.indices;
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
                    positions = result.positions;
                    indices = result.indices;
                    kept = CollisionMode.ConvexDecomposition;
                    UvtLog.Info($"Collision shape for {part.path}: {CollisionReport.Shape(node)}, up to {result.air:0.####} units from the part.");
                    break;
                }
            }
            made.Add(CollisionMeshBuilder.CreateMesh(part.mesh.name + "_collision", positions, indices));
            infos.Add(new GeneratedCollisionInfo
            {
                meshName = part.meshName,
                sourceTriCount = node.sourceTriangles,
                resultTriCount = node.resultTriangles,
                hullCount = 1,
                hierarchyPath = part.path,
                sourceTransform = part.entry.renderer != null ? part.entry.renderer.transform : null,
                kept = kept,
            });
        }

        // The generation is done and its result taken: what each row came to, the plan it was made by, and the
        // sources that have no collider of their own now.
        void RememberParts(List<Source> parts, string planned)
        {
            madePlan = planned;
            madeOutOfDate = JsonUtility.ToJson(plan) != planned;
            foreach (var part in parts)
            {
                madeByRow[part.host] = part.node;
                // A part not built, or left with its hand-made mesh, keeps what was saved for its meshes.
                if (CollisionReport.Failed(part.node) || part.node.built == CollisionReport.Built.Kept) continue;
                // A built part's collider is kept on its first mesh: the others joined into it have none of their
                // own any more, and a part with no collider has none on any.
                bool built = !CollisionReport.Empty(part.node);
                for (int m = built ? 1 : 0; m < part.members.Count; m++)
                    if (part.members[m].node != null) clearedSources.Add((part.members[m].node, part.members[m].name));
            }
        }

        /// <summary>How each result of the last generation is kept, in their order: a hull, or one mesh that is not convex.</summary>
        internal List<bool> ResultsKeptAsHulls =>
            lastResults.ConvertAll(result => (result.kept ?? generatedMode) == CollisionMode.ConvexDecomposition);

        /// <summary>What the last generation made of the part on a row, or null.</summary>
        internal CollisionReport.Node MadeOn(string row) => madeByRow.TryGetValue(row ?? "", out var node) ? node : null;

        // The sources of this file the plan gives no collider of their own, by their place in the file.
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
