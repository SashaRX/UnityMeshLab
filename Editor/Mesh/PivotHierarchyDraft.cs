// PivotHierarchyDraft.cs — the Pivot tab's edits of a model's hierarchy before they reach the FBX:
// names, parents and new empty nodes, held as a tree beside the model's own, and turned into the
// steps that write them (empty nodes, moves with temporary names where needed, then final renames), each step naming
// its nodes by their paths in the file as the steps before it leave it. Pure data: no Unity object.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotHierarchyDraft
    {
        /// <summary>A node of the edited tree.</summary>
        internal sealed class Item
        {
            public int id;
            /// <summary>The model's node it is (an index of the nodes it was built from); -1 for a new empty node.</summary>
            public int source = -1;
            public string name;
            /// <summary>Its parent's id; -1 for the root.</summary>
            public int parent = -1;
            public readonly List<int> children = new List<int>();
            public bool hasMesh;
            /// <summary>A node of the model taken out of the tree (Delete): it leaves the file with Apply.</summary>
            public bool deleted;
        }

        internal enum StepKind { AddEmpty, Move, Remove, Rename }

        /// <summary>One edit of the FBX document: paths as <see cref="CollisionHierarchyAnalyzer.RelativePath"/> writes them, at the time of the step.</summary>
        internal sealed class Step
        {
            public StepKind kind;
            /// <summary>The moved node (Move) or the removed one (Remove); empty otherwise.</summary>
            public string path;
            /// <summary>The parent the node goes under (AddEmpty, Move); "." for the root.</summary>
            public string parentPath;
            /// <summary>The new empty node's name (AddEmpty).</summary>
            public string name;
            /// <summary>The renamed nodes and their new names (Rename).</summary>
            public readonly List<(string path, string name)> renames = new List<(string, string)>();

            public override string ToString() => kind switch
            {
                StepKind.AddEmpty => $"add empty '{name}' under '{parentPath}'",
                StepKind.Move => $"move '{path}' under '{parentPath}'",
                StepKind.Remove => $"remove '{path}'",
                _ => "rename " + string.Join(", ", renames.Select(r => $"'{r.path}' -> '{r.name}'")),
            };
        }

        readonly List<Item> items = new List<Item>();
        // The model's tree as it was built: each source node's parent (a source index) and name.
        readonly List<(string name, int parent)> original = new List<(string, int)>();

        internal IReadOnlyList<Item> Items => items;
        internal Item Root => items[0];

        /// <summary>
        /// The tree of <paramref name="nodes"/> (each with the index of its parent among them, -1 for the root,
        /// parents before children, children in their order).
        /// </summary>
        internal PivotHierarchyDraft(IReadOnlyList<(string name, int parent, bool hasMesh)> nodes)
        {
            if (nodes == null || nodes.Count == 0 || nodes[0].parent != -1)
                throw new ArgumentException("a hierarchy starts with its root");
            for (int i = 0; i < nodes.Count; i++)
            {
                var (name, parent, hasMesh) = nodes[i];
                if (i > 0 && (parent < 0 || parent >= i)) throw new ArgumentException("a node's parent comes before it");
                original.Add((name, parent));
                items.Add(new Item { id = i, source = i, name = name, parent = parent, hasMesh = hasMesh });
                if (parent >= 0) items[parent].children.Add(i);
            }
        }

        /// <summary>Why <paramref name="name"/> cannot name a node; null when it can.</summary>
        internal static string NameProblem(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "a name cannot be empty";
            if (name.Trim() != name) return $"'{name}' begins or ends with a space";
            if (name.IndexOf('/') >= 0) return $"'{name}' holds '/', which Unity reads as a path";
            if (name.Any(char.IsControl)) return $"'{name}' holds a control character";
            return null;
        }

        /// <summary>How many nodes differ from the model's: renamed, moved or new.</summary>
        internal int ChangeCount => items.Count(i => i.deleted || (Live(i) && (i.source < 0 || IsRenamed(i) || IsMoved(i))));
        internal int DeletedCount => items.Count(i => i.deleted);
        // A node still in the tree: the root, or one with a parent (a removed empty node has none).
        static bool Live(Item item) => item.id == 0 || item.parent >= 0;
        internal bool Changed => ChangeCount > 0;
        internal static bool IsNew(Item item) => item.source < 0;
        internal bool IsRenamed(Item item) => item.source >= 0 && item.name != original[item.source].name;
        internal bool IsMoved(Item item) => item.source > 0 && SourceOf(item.parent) != original[item.source].parent;

        int SourceOf(int id) => id < 0 ? -1 : items[id].source < 0 ? -2 - id : items[id].source;

        /// <summary>Whether <paramref name="id"/> is <paramref name="ancestor"/> or below it.</summary>
        internal bool Below(int id, int ancestor)
        {
            for (; id >= 0; id = items[id].parent)
                if (id == ancestor) return true;
            return false;
        }

        /// <summary>Gives <paramref name="id"/> a new name; the refusal, or null when done.</summary>
        internal string Rename(int id, string name)
        {
            if (id <= 0 || id >= items.Count || items[id].parent < 0) return "the model's root takes the file's name; rename the file instead";
            string problem = NameProblem(name);
            if (problem != null) return problem;
            var item = items[id];
            if (item.name == name) return null;
            if (SiblingNamed(item.parent, name, id)) return $"'{items[item.parent].name}' has a child named '{name}' already";
            item.name = name;
            return null;
        }

        /// <summary>Puts <paramref name="id"/> under <paramref name="parent"/>, last; the refusal, or null when done.</summary>
        internal string Move(int id, int parent)
        {
            string problem = MoveProblem(id, parent);
            if (problem != null) return problem;
            var item = items[id];
            if (item.parent == parent) return null;
            items[item.parent].children.Remove(id);
            items[parent].children.Add(id);
            item.parent = parent;
            return null;
        }

        /// <summary>Why <paramref name="id"/> cannot go under <paramref name="parent"/>; null when it can (or is there already).</summary>
        internal string MoveProblem(int id, int parent)
        {
            if (id <= 0 || id >= items.Count || items[id].parent < 0) return "the model's root has no parent in the file";
            if (parent < 0 || parent >= items.Count || (parent > 0 && items[parent].parent < 0)) return "no such node";
            var item = items[id];
            if (item.parent == parent) return null;
            if (Below(parent, id)) return $"'{item.name}' cannot go under '{items[parent].name}', which is below it";
            if (SiblingNamed(parent, item.name, id)) return $"'{items[parent].name}' has a child named '{item.name}' already";
            return null;
        }

        /// <summary>A new empty node under <paramref name="parent"/>, named after "Empty" unless taken; its id.</summary>
        internal int AddEmpty(int parent, string name = "Empty")
        {
            if (parent < 0 || parent >= items.Count) throw new ArgumentOutOfRangeException(nameof(parent));
            string unique = name;
            int n = 0;
            while (SiblingNamed(parent, unique, -1))
            {
                n++;
                unique = $"{name} {n}";
            }
            var item = new Item { id = items.Count, name = unique, parent = parent };
            items.Add(item);
            items[parent].children.Add(item.id);
            return item.id;
        }

        /// <summary>
        /// Takes back a new empty node: its children go to its parent, where it stood. The refusal, or null when done.
        /// </summary>
        internal string Remove(int id)
        {
            if (id <= 0 || id >= items.Count || items[id].parent < 0) return "no such node";
            var item = items[id];
            if (item.source >= 0) return $"'{item.name}' is a node of the model: only a new empty node can be taken back";
            var parent = items[item.parent];
            foreach (int child in item.children)
                if (SiblingNamed(parent.id, items[child].name, id)) return $"'{parent.name}' has a child named '{items[child].name}' already";
            int at = parent.children.IndexOf(id);
            parent.children.RemoveAt(at);
            parent.children.InsertRange(at, item.children);
            foreach (int child in item.children) items[child].parent = parent.id;
            item.children.Clear();
            item.parent = -1;
            item.name = null;
            return null;
        }

        /// <summary>
        /// Takes <paramref name="id"/> out of the tree: with everything below it, or, with
        /// <paramref name="keepChildren"/>, giving its children to its parent, after its own children (where a move puts them in the file). A node of the
        /// model leaves the file with Apply; a new empty node is simply gone, and gives back the nodes of the model put into
        /// it: a group taken back must not take them out of the file. The refusal, or null when done.
        /// </summary>
        internal string Delete(int id, bool keepChildren)
        {
            if (id <= 0 || id >= items.Count || items[id].parent < 0) return "the model's root stands for the file: it cannot be deleted";
            var item = items[id];
            if (IsNew(item) && HoldsModelNodes(id)) return Remove(id);
            var parent = items[item.parent];
            if (keepChildren)
            {
                var given = new HashSet<string>(StringComparer.Ordinal);
                foreach (int child in item.children)
                {
                    if (SiblingNamed(parent.id, items[child].name, id)) return $"'{parent.name}' has a child named '{items[child].name}' already";
                    // The children given to the parent must not share a name among themselves either: the file would hold two.
                    if (!given.Add(items[child].name)) return $"'{item.name}' has two children named '{items[child].name}'; rename one first";
                }
            }
            parent.children.Remove(id);
            if (keepChildren)
            {
                // After the parent's own children, as a move writes them into the file.
                parent.children.AddRange(item.children);
                foreach (int child in item.children) items[child].parent = parent.id;
                item.children.Clear();
            }
            Detach(item);
            return null;
        }

        // A node and all below it leave the tree: a node of the model is marked deleted, a new one is gone.
        void Detach(Item item)
        {
            foreach (int child in item.children) Detach(items[child]);
            item.children.Clear();
            item.parent = -1;
            item.deleted = item.source >= 0;
            if (item.source < 0) item.name = null;
        }

        /// <summary>Whether a node of the model stands below <paramref name="id"/>.</summary>
        internal bool HoldsModelNodes(int id) => Walk(id).Any(w => w.item.id != id && w.item.source >= 0);

        // ── What was deleted, and back again ──

        /// <summary>
        /// The deleted nodes of the model whose parent in the model is still there, each with how many deleted nodes come
        /// back with it (<see cref="Restore"/>), itself counted; in the model's order.
        /// </summary>
        internal List<(Item item, int count)> Deleted()
        {
            // A parent stands before its children: each deleted node counts for the topmost deleted one it hung below.
            var top = new int[original.Count];
            var counts = new int[original.Count];
            for (int source = 1; source < original.Count; source++)
            {
                if (!items[source].deleted) continue;
                int parent = original[source].parent;
                top[source] = items[parent].deleted ? top[parent] : source;
                counts[top[source]]++;
            }
            var found = new List<(Item, int)>();
            for (int source = 1; source < original.Count; source++)
                if (counts[source] > 0) found.Add((items[source], counts[source]));
            return found;
        }

        // The node and the deleted nodes that hung below it in the model, a parent before its children (a source node's id is its source).
        List<int> DeletedWith(int source)
        {
            var with = new List<int> { source };
            var held = new HashSet<int> { source };
            for (int below = source + 1; below < original.Count; below++)
                if (items[below].deleted && held.Contains(original[below].parent) && held.Add(below)) with.Add(below);
            return with;
        }

        /// <summary>
        /// Puts a deleted node of the model back under its parent in the model, with the deleted nodes that hung below it
        /// there; the names given to them stay. The refusal, or null when done.
        /// </summary>
        internal string Restore(int id)
        {
            if (id <= 0 || id >= original.Count || !items[id].deleted) return "no such deleted node";
            if (items[original[id].parent].deleted) return $"'{items[id].name}' stood in '{items[original[id].parent].name}', which is deleted too: restore that one";
            var with = DeletedWith(id);
            foreach (int source in with)
                if (TakenMeanwhile(source))
                    return $"'{items[original[source].parent].name}' has a child named '{items[source].name}' already: rename it first";
            foreach (int source in with)
            {
                var item = items[source];
                item.deleted = false;
                item.parent = original[source].parent;
                var siblings = items[item.parent].children;
                // Before the first of its old siblings that came after it, where it stood; last when there is none.
                int at = siblings.FindIndex(s => s > source && s < original.Count && original[s].parent == item.parent);
                siblings.Insert(at < 0 ? siblings.Count : at, source);
            }
            return null;
        }

        // Whether a node now stands where the deleted one did under its name. Two children of one name in the model itself
        // are as the file has them: the one brings the other back beside it.
        bool TakenMeanwhile(int source)
        {
            bool ownName = items[source].name == original[source].name;
            return items[original[source].parent].children.Any(c => items[c].name == items[source].name
                && !(ownName && c < original.Count && original[c].parent == original[source].parent && original[c].name == items[c].name));
        }

        // ── The draft as data: kept over a change of model and a recompile, and one edit back ──

        /// <summary>The draft as plain fields: what <see cref="Load"/> builds it from again over the same model's nodes.</summary>
        [Serializable]
        internal sealed class Saved
        {
            /// <summary>Per node, by its id: its name (empty for one taken back) and whether it is deleted.</summary>
            public List<string> names = new List<string>();
            public List<bool> deleted = new List<bool>();
            /// <summary>The nodes in the tree, a parent before its children and children in their order: each one's id and its parent's.</summary>
            public List<int> order = new List<int>();
            public List<int> parents = new List<int>();
        }

        internal Saved Save()
        {
            var saved = new Saved();
            foreach (var item in items)
            {
                saved.names.Add(item.name ?? "");
                saved.deleted.Add(item.deleted);
            }
            foreach (var (item, _) in Walk())
            {
                saved.order.Add(item.id);
                saved.parents.Add(item.parent);
            }
            return saved;
        }

        /// <summary>
        /// The draft <paramref name="saved"/> holds, over the nodes it was made for; null when it does not fit them (another
        /// tree, a damaged record): it is then as if there had been none.
        /// </summary>
        internal static PivotHierarchyDraft Load(IReadOnlyList<(string name, int parent, bool hasMesh)> nodes, Saved saved)
        {
            if (saved == null || saved.names == null || saved.deleted == null || saved.order == null || saved.parents == null) return null;
            int count = saved.names.Count;
            if (count < nodes.Count || saved.deleted.Count != count || saved.order.Count != saved.parents.Count
                || saved.order.Count == 0 || saved.order[0] != 0) return null;
            var draft = new PivotHierarchyDraft(nodes);
            for (int id = nodes.Count; id < count; id++) draft.items.Add(new Item { id = id });
            foreach (var item in draft.items)
            {
                item.children.Clear();
                item.parent = -1;
                item.name = saved.names[item.id];
                item.deleted = saved.deleted[item.id];
            }
            var placed = new HashSet<int> { 0 };
            for (int i = 1; i < saved.order.Count; i++)
            {
                int id = saved.order[i], parent = saved.parents[i];
                if (id <= 0 || id >= count || !placed.Contains(parent) || !placed.Add(id)) return null;
                draft.items[id].parent = parent;
                draft.items[parent].children.Add(id);
            }
            // Each node of the model is in the tree or deleted, never both or neither.
            return draft.items.Take(nodes.Count).All(i => placed.Contains(i.id) != i.deleted) ? draft : null;
        }

        bool SiblingNamed(int parent, string name, int except) =>
            items[parent].children.Any(c => c != except && items[c].name == name);

        /// <summary>The live nodes in tree order (pre-order from the root), with their depth.</summary>
        internal IEnumerable<(Item item, int depth)> Walk() => Walk(0);

        /// <summary>A node and the live nodes below it in tree order, the depth counted from it.</summary>
        internal IEnumerable<(Item item, int depth)> Walk(int from)
        {
            var stack = new Stack<(int id, int depth)>();
            stack.Push((from, 0));
            while (stack.Count > 0)
            {
                var (id, depth) = stack.Pop();
                yield return (items[id], depth);
                var children = items[id].children;
                for (int c = children.Count - 1; c >= 0; c--) stack.Push((children[c], depth + 1));
            }
        }

        /// <summary>
        /// The logical edits that turn the model's hierarchy into this one, in order: every new empty node (parents
        /// first), then every move (as the tree is walked, so no node goes under one still below it), then the
        /// removals (the topmost deleted node of each subtree), then the final names in one step. Before a move,
        /// a name that those later edits will free is replaced by a unique temporary name, so no add or move creates
        /// duplicate siblings. Temporary names exist only within the single FBX transaction.
        /// <paramref name="refusal"/> is always null today: every edit of the draft (Rename, Delete, Move) refuses
        /// what could not be written as it is made (AddEmpty takes a free name), so a draft always has its steps. The write
        /// still reads it, for a check that cannot be made before the steps are planned. Every step goes over the tree for
        /// its paths: ask for them on a press, never while drawing.
        /// </summary>
        internal List<Step> Steps(out string refusal)
        {
            refusal = null;
            return new StepPlan(this).Build();
        }

        sealed class StepPlan
        {
            readonly PivotHierarchyDraft draft;
            readonly List<Item> live;
            readonly List<Step> steps = new List<Step>();
            // The file as the steps leave it: nodes by key (source index, or -2 - id for a new one).
            readonly Dictionary<int, (string name, int parent, List<int> children)> sim = new Dictionary<int, (string, int, List<int>)>();
            readonly HashSet<string> reservedNames;
            int nextTemporaryName;

            internal StepPlan(PivotHierarchyDraft draft)
            {
                this.draft = draft;
                live = draft.Walk().Select(w => w.item).ToList();
                reservedNames = new HashSet<string>(draft.original.Select(n => n.name).Concat(live.Select(n => n.name)), StringComparer.Ordinal);
                for (int i = 0; i < draft.original.Count; i++)
                    sim[i] = (draft.original[i].name, draft.original[i].parent, new List<int>());
                for (int i = 1; i < draft.original.Count; i++) sim[draft.original[i].parent].children.Add(i);
            }

            internal List<Step> Build()
            {
                foreach (var item in live.Where(i => i.source < 0)) Add(item);
                foreach (var item in live.Where(i => i.source > 0)) Move(item);
                RemoveDeleted();
                RenameFinal();
                return steps;
            }

            string PathOf(int key)
            {
                if (key == 0) return ".";
                var parts = new List<string>();
                for (int at = key; at != 0; at = sim[at].parent)
                {
                    var (name, parent, _) = sim[at];
                    int ordinal = 0;
                    foreach (int sibling in sim[parent].children)
                    {
                        if (sibling == at) break;
                        if (sim[sibling].name == name) ordinal++;
                    }
                    parts.Add(CollisionHierarchyAnalyzer.PathPart(name, ordinal));
                }
                parts.Reverse();
                return string.Join("/", parts);
            }

            bool HasName(int parent, string name) => sim[parent].children.Any(c => sim[c].name == name);

            string TemporaryName()
            {
                string name;
                do { name = "__MeshLabHierarchy_" + nextTemporaryName++; }
                while (!reservedNames.Add(name));
                return name;
            }

            void Add(Item item)
            {
                int key = draft.SourceOf(item.id), parent = draft.SourceOf(item.parent);
                string name = HasName(parent, item.name) ? TemporaryName() : item.name;
                steps.Add(new Step { kind = StepKind.AddEmpty, parentPath = PathOf(parent), name = name });
                sim[key] = (name, parent, new List<int>());
                sim[parent].children.Add(key);
            }

            void Move(Item item)
            {
                int key = item.source, parent = draft.SourceOf(item.parent);
                if (sim[key].parent == parent) return;
                if (HasName(parent, sim[key].name))
                {
                    string name = TemporaryName();
                    var rename = new Step { kind = StepKind.Rename };
                    rename.renames.Add((PathOf(key), name));
                    steps.Add(rename);
                    sim[key] = (name, sim[key].parent, sim[key].children);
                }
                steps.Add(new Step { kind = StepKind.Move, path = PathOf(key), parentPath = PathOf(parent) });
                sim[sim[key].parent].children.Remove(key);
                sim[parent].children.Add(key);
                sim[key] = (sim[key].name, parent, sim[key].children);
            }

            void RemoveDeleted()
            {
                // A deleted node leaves the file with all below it there: one step for the topmost of each.
                var deleted = new HashSet<int>(draft.items.Where(i => i.deleted).Select(i => i.source));
                foreach (int key in deleted.OrderBy(k => k))
                {
                    if (HasDeletedAncestor(key, deleted)) continue;
                    steps.Add(new Step { kind = StepKind.Remove, path = PathOf(key) });
                    sim[sim[key].parent].children.Remove(key);
                }
            }

            bool HasDeletedAncestor(int key, HashSet<int> deleted)
            {
                for (int at = sim[key].parent; at > 0; at = sim[at].parent)
                    if (deleted.Contains(at)) return true;
                return false;
            }

            void RenameFinal()
            {
                var rename = new Step { kind = StepKind.Rename };
                foreach (var item in live.Where(i => i.id > 0))
                {
                    int key = draft.SourceOf(item.id);
                    if (sim[key].name != item.name) rename.renames.Add((PathOf(key), item.name));
                }
                if (rename.renames.Count > 0) steps.Add(rename);
            }
        }
    }
}
