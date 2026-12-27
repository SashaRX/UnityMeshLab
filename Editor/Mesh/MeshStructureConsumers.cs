// MeshStructureConsumers.cs — the objects beyond the edited model that show meshes a Split by
// Material or a Merge Same-Material takes out of the FBX: in the loaded scenes and in the
// prefab assets that use the model (an instance of it, a variant, an unpacked copy saved as a
// prefab), kept bound after the save.
//
// Scan, before the write: every MeshFilter and MeshCollider using a mesh that leaves the file (a
// split node's, a merged-away node's), and every LODGroup holding such a renderer or one of a
// merge's kept mesh, with its slots as object paths. A component that shows the mesh because its
// prefab does (an instance of the model, of a prefab made from it) follows that prefab, which the
// import or this scan's own prefab pass updates. A mesh another node keeps in the file is the
// split or merged-away one only on objects of the leaving node's name. Refused: an object showing
// a merged-away node's mesh where nothing in its scene or prefab shows the node that took its
// faces in, standing to it as the two nodes stand in the model (the faces would be gone there, or
// moved), and a MeshCollider on a merged-away node's mesh (its collision would be lost).
//
// Apply, after the write and its import, prefab assets first (a base before the prefabs built on
// it) so the scenes' instances see them updated: an object that showed a split node's mesh becomes
// the container of the parts, one child per part with the file's mesh, the material it showed on
// that submesh and its renderer settings and static flags; one that showed a merged-away mesh
// loses its renderer and filter (the kept object shows those faces), and goes when nothing else is
// on it. A MeshCollider of a split node's mesh moves onto the parts that took its place (made here,
// or the model's nodes the import put under or beside it), else onto new children of the parts'
// names holding only a collider. Each LODGroup takes the parts where the split renderer was and
// drops the merged-away ones, and its bounds are calculated again. A scene object changes with
// Undo; a prefab asset is saved.
//
// Both have a form in steps for a job (Scanning, Applying: a prefab a step), which the call in one piece runs out.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed class MeshStructureConsumers : IDisposable
    {
        /// <summary>A split written into the file: the node's mesh leaves it, its parts are new meshes of these names.</summary>
        internal sealed class Split
        {
            public string sourceMesh;
            /// <summary>The node taken apart: another node showing its mesh keeps the mesh in the file.</summary>
            public string sourceNode;
            /// <summary>Each part's name and the source's submeshes it holds, in its own submeshes' order (<see cref="MeshSplitRecords.Record.Submeshes"/>).</summary>
            public readonly List<(string name, int[] submeshes)> parts = new List<(string, int[])>();
        }

        // A mesh's role in the save.
        enum Role { None, SplitSource, Absorbed, Kept }

        sealed class Use
        {
            public string path;
            public Role role;
            public int split;
            /// <summary>The mesh the component used, by name.</summary>
            public string mesh;
            /// <summary>-1 for the object's MeshFilter; else which of its MeshColliders.</summary>
            public int collider = -1;
            /// <summary>
            /// An object that shows the split mesh because its prefab does, with its renderer's own
            /// materials and settings: the parts the import gives it take them.
            /// </summary>
            public bool inherited;
            public Material[] materials;
            /// <summary>Which of <see cref="materials"/> the instance overrides (a slot it cleared among them); null: every slot.</summary>
            public bool[] overriddenSlots;
            public Action<Renderer> rendererSettings;
            public bool rendererEnabled = true;
            /// <summary>The object switched off by the instance: its parts are too.</summary>
            public bool active = true;
            /// <summary>The object's own layer, tag and static flags where the instance changed its GameObject: its parts take them.</summary>
            public bool objectSettings;
            public int layer;
            public string tag;
            public StaticEditorFlags staticFlags;
            /// <summary>The renderer's probe anchor inside the root, by path (the scan's prefab contents are gone by then).</summary>
            public string anchorPath;
            /// <summary>Gives a collider the MeshCollider's settings, read at the scan: the import may take its object away.</summary>
            public Action<MeshCollider> settings;
        }

        static Action<MeshCollider> SettingsOf(MeshCollider from)
        {
            bool convex = from.convex, isTrigger = from.isTrigger, enabled = from.enabled;
            var cooking = from.cookingOptions;
            var material = from.sharedMaterial;
#if UNITY_2022_2_OR_NEWER
            // Which layers it touches beyond the layer matrix.
            var includeLayers = from.includeLayers;
            var excludeLayers = from.excludeLayers;
            int layerPriority = from.layerOverridePriority;
            bool providesContacts = from.providesContacts;
#endif
            return to =>
            {
                to.convex = convex;
                to.isTrigger = isTrigger;
                to.cookingOptions = cooking;
                to.sharedMaterial = material;
                to.enabled = enabled;
#if UNITY_2022_2_OR_NEWER
                to.includeLayers = includeLayers;
                to.excludeLayers = excludeLayers;
                to.layerOverridePriority = layerPriority;
                to.providesContacts = providesContacts;
#endif
            };
        }

        sealed class LodSlots
        {
            public string path;
            public List<List<(string path, Role role, int split)>> levels;
        }

        sealed class Root
        {
            public GameObject scene;
            public string prefab;
            public readonly List<Use> uses = new List<Use>();
            public readonly List<LodSlots> lods = new List<LodSlots>();
            public readonly List<string> refusals = new List<string>();
        }

        internal const string UndoLabel = "Keep Objects Bound To The Saved FBX";

        readonly string fbxPath;
        readonly List<Split> splits;
        readonly Dictionary<string, Role> roles = new Dictionary<string, Role>(StringComparer.Ordinal);
        // A split mesh → the splits of it, one per node taken apart (nodes sharing a mesh).
        readonly Dictionary<string, List<int>> splitsOf = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        // A merged-away mesh → for each node of it that leaves, the kept mesh that takes its faces
        // in and where the kept node puts that node in the model (its matrix in the kept node's
        // space; null when the model does not tell). Nodes sharing a mesh can go to different merges.
        readonly Dictionary<string, List<TakenBy>> takenBy = new Dictionary<string, List<TakenBy>>(StringComparer.Ordinal);
        // The kept meshes of the merges, by name: a kept node may share its mesh with a node merged
        // into it, so the mesh's role alone does not tell a kept object.
        readonly HashSet<string> keptMeshes = new HashSet<string>(StringComparer.Ordinal);

        sealed class TakenBy
        {
            public string node, kept;
            public Matrix4x4? place;
        }
        // A mesh that stays in the file (another node shows it too) → the nodes that leave it: only
        // an object of one of those names is the split or merged-away one.
        readonly Dictionary<string, HashSet<string>> onlyNodes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // Such a mesh → the path in the model of a node that keeps it. The import names a mesh
        // several nodes show after the first of them, so with that node gone it comes back under
        // another name, and an object holding it for itself (not through its prefab) loses it.
        readonly Dictionary<string, string> keeperOf = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly List<Root> roots = new List<Root>();
        // The roots of the open scenes that changed since the reading began, until ReadingChanged reads them again.
        readonly HashSet<GameObject> changed = new HashSet<GameObject>();
        // The project's prefabs, watched from the reading on, and those that use the model and are to be read again.
        CollisionConsumers.ProjectPrefabs project;
        readonly HashSet<string> changedPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ChangeWatch watch;

        /// <summary>Why the save must not happen; empty when it may.</summary>
        internal IEnumerable<string> Refusals => roots.SelectMany(root => root.refusals);

        MeshStructureConsumers(string fbxPath, List<Split> splits, IEnumerable<(MeshMergeRecords.Part absorbed, MeshMergeRecords.Part kept)> merges)
        {
            this.fbxPath = fbxPath;
            this.splits = splits;
            var pairs = merges.ToList();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var nodes = model != null ? model.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null).ToList() : new List<MeshFilter>();
            // A mesh another node still shows stays in the file: its consumers keep it.
            bool Stays(string mesh, IEnumerable<string> leaving)
            {
                var keeper = nodes.Find(f => f.sharedMesh.name == mesh && !leaving.Contains(f.name));
                if (keeper != null) keeperOf[mesh] = CollisionHierarchyAnalyzer.RelativePath(model.transform, keeper.transform);
                return keeper != null;
            }
            Transform NodeOf(MeshMergeRecords.Part part) => nodes.Find(f => f.name == part.nodeName && f.sharedMesh.name == part.meshName)?.transform;
            foreach (var (_, kept) in pairs)
            {
                roles[kept.meshName] = Role.Kept;
                keptMeshes.Add(kept.meshName);
            }
            foreach (var (absorbed, kept) in pairs)
            {
                var leaving = pairs.Where(p => p.absorbed.meshName == absorbed.meshName).Select(p => p.absorbed.nodeName).ToList();
                if (Stays(absorbed.meshName, leaving)) onlyNodes[absorbed.meshName] = new HashSet<string>(leaving, StringComparer.Ordinal);
                roles[absorbed.meshName] = Role.Absorbed;
                var (from, to) = (NodeOf(absorbed), NodeOf(kept));
                if (!takenBy.TryGetValue(absorbed.meshName, out var by)) takenBy[absorbed.meshName] = by = new List<TakenBy>();
                by.Add(new TakenBy
                {
                    node = absorbed.nodeName, kept = kept.meshName,
                    place = from != null && to != null ? to.worldToLocalMatrix * from.localToWorldMatrix : (Matrix4x4?)null,
                });
            }
            for (int i = 0; i < splits.Count; i++)
            {
                foreach (var (name, _) in splits[i].parts) roles[name] = Role.Kept;
                roles[splits[i].sourceMesh] = Role.SplitSource;
                if (!splitsOf.TryGetValue(splits[i].sourceMesh, out var of)) splitsOf[splits[i].sourceMesh] = of = new List<int>();
                of.Add(i);
            }
            foreach (var (mesh, of) in splitsOf)
            {
                var leaving = of.Select(i => splits[i].sourceNode).ToList();
                if (Stays(mesh, leaving)) onlyNodes[mesh] = new HashSet<string>(leaving, StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// The consumers of the meshes the save takes out of <paramref name="fbxPath"/>, none read yet:
        /// <see cref="Scanning"/> reads them, before the write. <paramref name="merges"/> pairs each merged-away node with
        /// the kept node that takes it in.
        /// </summary>
        internal static MeshStructureConsumers Begin(string fbxPath, List<Split> splits, IEnumerable<(MeshMergeRecords.Part absorbed, MeshMergeRecords.Part kept)> merges)
            => new MeshStructureConsumers(fbxPath, splits, merges);

        /// <summary>As <see cref="Begin"/>, with the consumers read in this call.</summary>
        internal static MeshStructureConsumers Scan(string fbxPath, List<Split> splits, IEnumerable<(MeshMergeRecords.Part absorbed, MeshMergeRecords.Part kept)> merges)
        {
            var consumers = Begin(fbxPath, splits, merges);
            using (consumers) UiJob.RunToEnd(consumers.Scanning());
            return consumers;
        }

        /// <summary>
        /// Reads the consumers in the steps of a job: a scene root a step, the project's prefabs an asset a step to find
        /// those that use the model, then a prefab that does a step. Yields the share done.
        /// <paramref name="beforeScene"/> runs before each scene root is read: a preview switched on since the last step
        /// would be taken for the object's own mesh and materials.
        /// </summary>
        internal IEnumerator<float> Scanning(Action beforeScene = null)
        {
            if (!roles.Values.Any(r => r == Role.SplitSource || r == Role.Absorbed)) yield break;
            // The editor runs between the steps, here and until the file is written.
            watch ??= new ChangeWatch(changed);
            watch.Start();
            var scenes = CollisionConsumers.LoadedSceneRoots().ToList();
            for (int r = 0; r < scenes.Count; r++)
            {
                beforeScene?.Invoke();
                if (scenes[r] != null) ScanRoot(scenes[r], null);
                yield return .1f * (r + 1) / scenes.Count;
            }
            if (project == null)
            {
                project = new CollisionConsumers.ProjectPrefabs();
                project.WatchProject();
            }
            using (var reading = project.Reading())
                while (reading.MoveNext()) yield return .1f + .6f * reading.Current;
            var prefabs = project.UsersOf(fbxPath);
            for (int p = 0; p < prefabs.Count; p++)
            {
                string prefab = prefabs[p];
                CollisionConsumers.WithContents(prefab, root => { ScanRoot(root, prefab); return false; });
                yield return .7f + .3f * (p + 1) / prefabs.Count;
            }
        }

        /// <summary>
        /// Before each step of the write that follows <see cref="Scanning"/>, in the steps of a job: what changed in the open
        /// scenes and the project's prefabs since is read again (an object made meanwhile may show a mesh the save takes
        /// out). Nothing is left to read once it is over: the write's step follows in the same frame. Then
        /// <see cref="RefusedNow"/> says why the save must not happen. <paramref name="beforeScene"/> as for <see cref="Scanning"/>.
        /// </summary>
        internal IEnumerator<float> ReadingChanged(Action beforeScene = null)
        {
            RefusedNow = null;
            var again = new List<Root>();
            var slice = System.Diagnostics.Stopwatch.StartNew();
            while (changed.Count > 0 || changedPrefabs.Count > 0 || project?.HasChanged == true)
            {
                if (slice.Elapsed.TotalSeconds > UiJob.StepBudgetSeconds / 2)
                {
                    yield return 0f;
                    slice.Restart();
                }
                if (changed.Count > 0) ReadAgain(changed.First(), again, beforeScene);
                else if (project.HasChanged)
                {
                    using var reading = project.Reading();
                    while (reading.MoveNext())
                        if (slice.Elapsed.TotalSeconds > UiJob.StepBudgetSeconds / 2)
                        {
                            yield return 0f;
                            slice.Restart();
                        }
                    var touched = project.TakeReadAgain();
                    roots.RemoveAll(root => root.prefab != null && touched.Contains(root.prefab));
                    changedPrefabs.RemoveWhere(touched.Contains);
                    changedPrefabs.UnionWith(project.UsersOf(fbxPath).Where(touched.Contains));
                }
                else
                {
                    string prefab = changedPrefabs.First();
                    changedPrefabs.Remove(prefab);
                    CollisionConsumers.WithContents(prefab, root => { again.Add(ScanRoot(root, prefab)); return false; });
                }
            }
            var refused = again.Where(roots.Contains).SelectMany(root => root.refusals).ToList();
            if (refused.Count > 0) RefusedNow = string.Join("; ", refused);
        }

        /// <summary>Why the save must not happen, of what the last <see cref="ReadingChanged"/> read; null when it may.</summary>
        internal string RefusedNow { get; private set; }

        // One root of an open scene; one destroyed, or put under another, is read where it is now.
        void ReadAgain(GameObject gone, List<Root> again, Action beforeScene)
        {
            changed.Remove(gone);
            var top = gone != null ? gone.transform.root.gameObject : null;
            changed.Remove(top);
            roots.RemoveAll(root => root.prefab == null && (root.scene == null || root.scene.transform.root.gameObject == top));
            if (top == null) return;
            beforeScene?.Invoke();
            again.Add(ScanRoot(top, null));
        }

        /// <summary>The file is written, or will not be: what changes from here on is not looked at.</summary>
        public void Dispose()
        {
            watch?.Stop();
            project?.Dispose();
            changed.Clear();
        }

        // Whether each mesh met is of the file: a level shows a few meshes many times, and the asset database is asked once a mesh.
        readonly Dictionary<Mesh, bool> ofFile = new Dictionary<Mesh, bool>();

        bool IsFileMesh(Mesh mesh)
        {
            if (mesh == null) return false;
            if (!ofFile.TryGetValue(mesh, out bool known))
            {
                known = string.Equals(AssetDatabase.GetAssetPath(mesh), fbxPath, StringComparison.OrdinalIgnoreCase);
                ofFile.Add(mesh, known);
            }
            return known;
        }

        Role RoleOf(Mesh mesh) => IsFileMesh(mesh) && roles.TryGetValue(mesh.name, out var role) ? role : Role.None;

        // The role of a component's mesh, for that component: of a mesh another node keeps in the
        // file, only an object of a leaving node's name has it.
        Role RoleOf(Component component, Mesh mesh)
        {
            var role = RoleOf(mesh);
            return role != Role.None && onlyNodes.TryGetValue(mesh.name, out var names) && !names.Contains(component.name) ? Role.None : role;
        }

        Role RoleOf(Renderer renderer)
            => renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) ? RoleOf(filter, filter.sharedMesh) : Role.None;

        // An object of a merge's kept mesh that renders it and is not itself a node merged away (one of the same mesh).
        bool ShowsKept(MeshFilter filter)
            => IsFileMesh(filter.sharedMesh) && keptMeshes.Contains(filter.sharedMesh.name) && filter.TryGetComponent<MeshRenderer>(out _)
                && RoleOf(filter, filter.sharedMesh) != Role.Absorbed;

        Root ScanRoot(GameObject gameObject, string prefab)
        {
            var root = new Root { scene = prefab == null ? gameObject : null, prefab = prefab };
            var transform = gameObject.transform;
            string Where(Component c) => prefab == null ? $"'{c.name}'" : $"'{c.name}' in '{prefab}'";
            var shownKept = gameObject.GetComponentsInChildren<MeshFilter>(true).Where(ShowsKept).ToList();
            foreach (var filter in gameObject.GetComponentsInChildren<MeshFilter>(true))
            {
                var role = RoleOf(filter, filter.sharedMesh);
                if (role == Role.None) ScanShared(root, transform, filter, filter.sharedMesh, -1);
                if (role != Role.SplitSource && role != Role.Absorbed) continue;
                if (Inherited(filter, filter.sharedMesh))
                {
                    if (role == Role.SplitSource) ScanInheritedSplit(root, transform, filter, Where);
                    else if (InstanceChanged(filter))
                        root.refusals.Add($"{Where(filter)} changes '{filter.sharedMesh.name}', which the merge takes into {KeptNames(filter)} (its place, object or renderer); the merged faces would lose that change, so revert it first");
                    // The kept node of the same instance may be the one changed (moved, hidden, ...).
                    else if (!TakenIn(filter, shownKept))
                        root.refusals.Add($"{Where(filter)} shows '{filter.sharedMesh.name}', and its {KeptNames(filter)}, which takes those faces in, is changed there (its place, object or renderer); revert that change first");
                    continue;
                }
                if (role == Role.Absorbed && !TakenIn(filter, shownKept))
                    root.refusals.Add($"{Where(filter)} shows '{filter.sharedMesh.name}', which the merge takes out of the file, and nothing beside it shows {KeptNames(filter)}, the node that takes its faces in, where the model has it, shown, drawn alike and with its materials");
                root.uses.Add(new Use { path = PathOf(transform, filter), role = role, split = SplitOf(filter, filter.sharedMesh, role), mesh = filter.sharedMesh.name });
            }
            foreach (var collider in gameObject.GetComponentsInChildren<MeshCollider>(true))
                ScanCollider(root, transform, collider, Where);
            foreach (var skinned in gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                ScanSkinned(root, skinned, Where);
            foreach (var group in gameObject.GetComponentsInChildren<LODGroup>(true))
                ScanLods(root, transform, group);
            if (root.uses.Count > 0 || root.lods.Count > 0 || root.refusals.Count > 0) roots.Add(root);
            return root;
        }

        // An instance's object of the split node whose renderer it changed (materials, settings):
        // the import gives it the parts with the model's, so the change is carried over.
        void ScanInheritedSplit(Root root, Transform transform, MeshFilter filter, Func<Component, string> where)
        {
            // Not carried over: where the instance put the node (the parts take the file's placement).
            // (An instance root's own placement is the instance's, not the node's.)
            if (PrefabUtility.GetOutermostPrefabInstanceRoot(filter) != filter.gameObject && Overridden(filter.transform))
                UvtLog.Warn($"[FBX Export] {where(filter)} places the split node itself; its parts take the model's placement after the save, so place them again there");
            var gameObject = filter.gameObject;
            bool objectOverridden = Overridden(gameObject);
            if (!filter.TryGetComponent<MeshRenderer>(out var renderer))
            {
                // The instance removed the renderer: the parts the import gives it draw nothing either.
                root.uses.Add(new Use
                {
                    path = PathOf(transform, filter), role = Role.SplitSource, split = SplitOf(filter, filter.sharedMesh, Role.SplitSource), mesh = filter.sharedMesh.name,
                    inherited = true, materials = new Material[0], overriddenSlots = new bool[0], rendererSettings = _ => { }, rendererEnabled = false,
                    active = gameObject.activeSelf,
                });
                return;
            }
            if (!Overridden(renderer) && !objectOverridden && gameObject.activeSelf) return;
            var anchor = renderer.probeAnchor;
            root.uses.Add(new Use
            {
                path = PathOf(transform, filter), role = Role.SplitSource, split = SplitOf(filter, filter.sharedMesh, Role.SplitSource), mesh = filter.sharedMesh.name,
                inherited = true, materials = renderer.sharedMaterials, overriddenSlots = OverriddenSlots(renderer), rendererSettings = RendererSettings.Capture(renderer), rendererEnabled = renderer.enabled,
                active = gameObject.activeSelf, anchorPath = anchor != null && anchor.IsChildOf(transform) ? PathOf(transform, anchor) : null,
                objectSettings = objectOverridden, layer = gameObject.layer, tag = gameObject.tag, staticFlags = GameObjectUtility.GetStaticEditorFlags(gameObject),
            });
        }

        // An object of a node that keeps a shared mesh in the file, holding the mesh for itself: it
        // is given the mesh again after the import, which may have renamed it.
        void ScanShared(Root root, Transform transform, Component component, Mesh mesh, int collider)
        {
            if (!IsFileMesh(mesh) || !keeperOf.ContainsKey(mesh.name) || Inherited(component, mesh)) return;
            root.uses.Add(new Use { path = PathOf(transform, component), role = Role.None, mesh = mesh.name, collider = collider });
        }

        // A skinned renderer of a mesh the save takes out cannot be moved onto parts or a kept
        // node (bones, weights): the save is refused unless it follows its prefab.
        void ScanSkinned(Root root, SkinnedMeshRenderer skinned, Func<Component, string> where)
        {
            var role = RoleOf(skinned, skinned.sharedMesh);
            if ((role != Role.SplitSource && role != Role.Absorbed) || Inherited(skinned, skinned.sharedMesh)) return;
            root.refusals.Add($"{where(skinned)} has a SkinnedMeshRenderer using '{skinned.sharedMesh.name}', which the save takes out of the file; skinned objects are not moved to its new meshes, so give it another mesh first");
        }

        // The material slots the renderer's instance overrides (a cleared slot too); a slot it
        // inherits the part takes from the file, so a material the save changed reaches it.
        static bool[] OverriddenSlots(Renderer renderer)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
            var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(renderer);
            var modifications = source != null && instance != null ? PrefabUtility.GetPropertyModifications(instance) : null;
            var overridden = new bool[renderer.sharedMaterials.Length];
            foreach (var m in modifications ?? Array.Empty<PropertyModification>())
                if (m.target == source && TryMaterialSlot(m.propertyPath, out int slot) && slot < overridden.Length) overridden[slot] = true;
            return overridden;
        }

        internal static bool TryMaterialSlot(string propertyPath, out int slot)
        {
            const string prefix = "m_Materials.Array.data[";
            slot = -1;
            if (!propertyPath.StartsWith(prefix, StringComparison.Ordinal) || !propertyPath.EndsWith("]", StringComparison.Ordinal)) return false;
            return int.TryParse(propertyPath.Substring(prefix.Length, propertyPath.Length - prefix.Length - 1), out slot);
        }

        // An instance's own change to a node of the model: its place (not the instance root's own),
        // its object or its renderer.
        static bool InstanceChanged(MeshFilter filter)
        {
            bool root = PrefabUtility.GetOutermostPrefabInstanceRoot(filter) == filter.gameObject;
            return (!root && Overridden(filter.transform)) || Overridden(filter.gameObject)
                || (filter.TryGetComponent<MeshRenderer>(out var renderer) && Overridden(renderer));
        }

        static bool Overridden(UnityEngine.Object target)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(target);
            var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(target);
            var modifications = instance != null ? PrefabUtility.GetPropertyModifications(instance) : null;
            return source != null && modifications != null && Array.Exists(modifications, m => m.target == source);
        }

        void ScanCollider(Root root, Transform transform, MeshCollider collider, Func<Component, string> where)
        {
            var role = RoleOf(collider, collider.sharedMesh);
            if (role == Role.None) ScanShared(root, transform, collider, collider.sharedMesh, Array.IndexOf(collider.GetComponents<MeshCollider>(), collider));
            if (role != Role.SplitSource && role != Role.Absorbed) return;
            if (Inherited(collider, collider.sharedMesh))
            {
                // Not carried over: the instance's own settings of its prefab's collider.
                if (role == Role.SplitSource && Overridden(collider))
                    UvtLog.Warn($"[FBX Export] {where(collider)} changes its prefab's MeshCollider of the split mesh; the colliders on the parts take the prefab's settings after the save, so set them again there");
                return;
            }
            if (role == Role.Absorbed)
            {
                root.refusals.Add($"{where(collider)} has a MeshCollider using '{collider.sharedMesh.name}', which the merge takes out of the file; give it the kept node's mesh first");
                return;
            }
            int index = Array.IndexOf(collider.GetComponents<MeshCollider>(), collider);
            root.uses.Add(new Use
            {
                path = PathOf(transform, collider), role = role, split = SplitOf(collider, collider.sharedMesh, role), collider = index, mesh = collider.sharedMesh.name,
                settings = SettingsOf(collider),
            });
        }

        void ScanLods(Root root, Transform transform, LODGroup group)
        {
            // A renderer under another root has no path here: the group keeps it as it is (a
            // merged-away one stops rendering; a split one's parts are not added, said below).
            foreach (var r in group.GetLODs().SelectMany(lod => lod.renderers ?? new Renderer[0]))
                if (r != null && !r.transform.IsChildOf(transform) && RoleOf(r) == Role.SplitSource)
                    UvtLog.Warn($"[FBX Export] The LODGroup of '{group.name}' holds '{r.name}' from another object; its split parts are not added to the group, so add them there");
            var levels = group.GetLODs().Select(lod => (lod.renderers ?? new Renderer[0]).Where(r => r != null && r.transform.IsChildOf(transform))
                .Select(r => (PathOf(transform, r), RoleOf(r), SplitOf(r)))
                .ToList()).ToList();
            if (levels.Exists(level => level.Exists(slot => slot.Item2 != Role.None)))
                root.lods.Add(new LodSlots { path = PathOf(transform, group), levels = levels });
        }

        // An object of the kept mesh shows the merged-away object's faces where they are: it stands
        // to it as the kept node stands to the merged-away node in the model.
        // An object of a leaving node's name goes to that node's merge; one renamed since, to any
        // merge of its mesh.
        bool TakenIn(MeshFilter absorbed, List<MeshFilter> shownKept)
            => MergesOf(absorbed).Exists(by => shownKept.Exists(kept => kept.sharedMesh.name == by.kept
                && (by.place == null || Close(kept.transform.worldToLocalMatrix * absorbed.transform.localToWorldMatrix, by.place.Value))
                && SameLook(absorbed, kept)));

        // The kept object renders the faces it takes in as the absorbed object did: with a material
        // the absorbed object gave them (every one of its renderer's is among the kept one's), and
        // shown exactly where the absorbed object was (neither hides its faces nor reveals hidden ones),
        // drawn alike (layer, static flags, shadows, probes...: one renderer cannot keep two of them).
        static bool SameLook(MeshFilter absorbed, MeshFilter kept)
        {
            if (!kept.TryGetComponent<MeshRenderer>(out var to)) return true;
            // An absorbed object without a renderer showed nothing: its faces may join only a hidden one.
            if (!absorbed.TryGetComponent<MeshRenderer>(out var from)) return !Shown(to);
            if (Shown(from) != Shown(to) || !RendererSettings.DrawAlike(from, to) || LodLevels(from) != LodLevels(to)) return false;
            var keptMaterials = to.sharedMaterials;
            // Extra slots draw the last submesh again, the faces taken in among them.
            if (kept.sharedMesh != null && keptMaterials.Length > kept.sharedMesh.subMeshCount) return false;
            return from.sharedMaterials.All(m => Array.IndexOf(keptMaterials, m) >= 0);
        }

        // The LOD levels that show the renderer, as a set of bits per LODGroup that lists it (one
        // renderer cannot keep two sets of distances): "" when no group lists it. A group lists
        // renderers anywhere, not only below itself, so every group under the root is asked.
        static string LodLevels(Renderer renderer)
        {
            var levels = new List<string>();
            foreach (var group in renderer.transform.root.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                long bits = 0;
                for (int i = 0; i < lods.Length; i++)
                    if (lods[i].renderers != null && Array.IndexOf(lods[i].renderers, renderer) >= 0) bits |= 1L << i;
                if (bits != 0) levels.Add(group.GetInstanceID() + ":" + bits);
            }
            return string.Join(",", levels);
        }

        // Enabled, on an object switched on up to its root (a prefab asset's objects are in no scene,
        // so activeInHierarchy does not tell).
        static bool Shown(Renderer renderer)
        {
            if (!renderer.enabled) return false;
            for (var t = renderer.transform; t != null; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        List<TakenBy> MergesOf(MeshFilter absorbed)
        {
            var all = takenBy.TryGetValue(absorbed.sharedMesh.name, out var by) ? by : new List<TakenBy>();
            var named = all.FindAll(b => b.node == absorbed.name);
            return named.Count > 0 ? named : all;
        }

        string KeptNames(MeshFilter absorbed)
            => string.Join(" or ", MergesOf(absorbed).Select(b => "'" + b.kept + "'").Distinct());

        static bool Close(Matrix4x4 a, Matrix4x4 b)
        {
            float scale = 1f;
            for (int i = 0; i < 16; i++) scale = Mathf.Max(scale, Mathf.Abs(b[i]));
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > 1e-4f * scale) return false;
            return true;
        }

        static string PathOf(Transform root, Component component) => CollisionHierarchyAnalyzer.RelativePath(root, component.transform);

        // The split a component's mesh is part of: the one of its node's name, else the first of the mesh.
        int SplitOf(Component component, Mesh mesh, Role role)
        {
            if (role != Role.SplitSource) return -1;
            var of = splitsOf[mesh.name];
            int named = of.FindIndex(i => splits[i].sourceNode == component.name);
            return named >= 0 ? of[named] : of[0];
        }

        int SplitOf(Renderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? SplitOf(filter, filter.sharedMesh, RoleOf(renderer)) : -1;
        }

        // The component shows the mesh because its prefab does (the model itself for an instance of
        // it): that prefab is updated by the import or by this pass, and the component follows it.
        static bool Inherited(Component component, Mesh mesh)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(component) || PrefabUtility.IsAddedComponentOverride(component)) return false;
            return PrefabUtility.GetCorrespondingObjectFromSource(component) switch
            {
                MeshFilter f => f.sharedMesh == mesh,
                MeshCollider c => c.sharedMesh == mesh,
                SkinnedMeshRenderer r => r.sharedMesh == mesh,
                _ => false,
            };
        }

        /// <summary>
        /// After the write and its import: binds every scanned object to the file's new meshes and
        /// fixes the LODGroups. Returns how many scene objects and prefab assets changed.
        /// </summary>
        internal (int sceneObjects, int prefabs) Apply()
        {
            UiJob.RunToEnd(Applying());
            return Applied;
        }

        /// <summary>How many scene objects and prefab assets <see cref="Applying"/> changed, once it is over.</summary>
        internal (int sceneObjects, int prefabs) Applied { get; private set; }

        /// <summary>
        /// <see cref="Apply"/> in the steps of a job: a prefab asset a step, then the scenes' objects in one, so that one
        /// Undo takes them back. Yields the share done.
        /// </summary>
        internal IEnumerator<float> Applying()
        {
            Applied = (0, 0);
            if (roots.Count == 0) yield break;
            ofFile.Clear();
            var meshes = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Mesh>().ToList();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            int sceneObjects = 0, prefabs = 0;
            // Prefab assets first: an instance of one in a scene then shows its parts.
            var assets = roots.Where(r => r.prefab != null).ToList();
            for (int p = 0; p < assets.Count; p++)
            {
                var root = assets[p];
                if (CollisionConsumers.WithContents(root.prefab, contents => ApplyRoot(root, contents, meshes, model, false) > 0)) prefabs++;
                yield return (p + 1f) / (assets.Count + 1);
            }
            foreach (var root in roots.Where(r => r.prefab == null && r.scene != null))
            {
                int changed = ApplyRoot(root, root.scene, meshes, model, true);
                if (changed > 0) { sceneObjects += changed; EditorSceneManagerMarkDirty(root.scene.scene); }
            }
            if (sceneObjects + prefabs > 0)
                UvtLog.Info($"[FBX Export] Kept bound to '{System.IO.Path.GetFileName(fbxPath)}': {sceneObjects} scene object(s), {prefabs} prefab asset(s).");
            Applied = (sceneObjects, prefabs);
        }

        static void EditorSceneManagerMarkDirty(Scene scene)
        {
            if (scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
        }

        int ApplyRoot(Root root, GameObject gameObject, List<Mesh> meshes, GameObject model, bool undo)
        {
            var transform = gameObject.transform;
            // A split object's renderer path → the renderers that took its place.
            var replaced = new Dictionary<string, List<Renderer>>(StringComparer.Ordinal);
            int changed = root.uses.Count(use => use.role == Role.None && KeepShared(transform, use, model, undo));
            changed += root.uses.Count(use => use.role != Role.None && use.collider < 0 && ApplyFilter(transform, use, replaced, meshes, model, undo));
            // Last collider first: removing one leaves the indices of those before it as scanned.
            changed += root.uses.Where(use => use.role != Role.None && use.collider >= 0).OrderByDescending(use => use.collider)
                .Count(use => MoveCollider(transform, use, replaced, meshes, undo));
            foreach (var slots in root.lods)
            {
                var groupNode = CollisionHierarchyAnalyzer.Find(transform, slots.path);
                if (groupNode != null && groupNode.TryGetComponent<LODGroup>(out var group) && Rebind(group, slots, transform, replaced, undo)) changed++;
            }
            return changed;
        }

        // An object of a node that keeps a shared mesh: the mesh the keeping node shows now, when
        // the import renamed it and the object lost it.
        bool KeepShared(Transform root, Use use, GameObject model, bool undo)
        {
            var node = CollisionHierarchyAnalyzer.Find(root, use.path);
            var keeper = model != null ? CollisionHierarchyAnalyzer.Find(model.transform, keeperOf[use.mesh]) : null;
            if (node == null || keeper == null || !keeper.TryGetComponent<MeshFilter>(out var kept) || kept.sharedMesh == null) return false;
            var target = Holder(node, use.collider);
            if (target == null || target.Mesh != null) return false;
            if (undo) Undo.RecordObject(target.Owner, UndoLabel);
            target.Mesh = kept.sharedMesh;
            MeshHygieneUtility.RecordOverride(target.Owner);
            return true;
        }

        // The object's MeshFilter (collider -1) or its MeshCollider of that index, as one mesh slot.
        static MeshHolder Holder(Transform node, int collider)
        {
            if (collider < 0) return node.TryGetComponent<MeshFilter>(out var filter) ? new MeshHolder(filter) : null;
            var colliders = node.GetComponents<MeshCollider>();
            return collider < colliders.Length ? new MeshHolder(colliders[collider]) : null;
        }

        sealed class MeshHolder
        {
            readonly MeshFilter filter;
            readonly MeshCollider collider;
            public MeshHolder(MeshFilter filter) => this.filter = filter;
            public MeshHolder(MeshCollider collider) => this.collider = collider;
            public Component Owner => filter != null ? filter : collider;
            public Mesh Mesh
            {
                get => filter != null ? filter.sharedMesh : collider.sharedMesh;
                set { if (filter != null) filter.sharedMesh = value; else collider.sharedMesh = value; }
            }
        }

        // An object that showed a mesh the file no longer has: the split's parts take its place,
        // or a merged-away one stops rendering.
        bool ApplyFilter(Transform root, Use use, Dictionary<string, List<Renderer>> replaced, List<Mesh> meshes, GameObject model, bool undo)
        {
            if (use.inherited) return CarryOverrides(root, use, undo);
            var node = CollisionHierarchyAnalyzer.Find(root, use.path);
            // A mesh another node keeps in the file is still there: the object goes on by its role.
            if (node == null || !node.TryGetComponent<MeshFilter>(out var filter) || (filter.sharedMesh != null && !onlyNodes.ContainsKey(use.mesh))) return false;
            if (use.role == Role.Absorbed)
            {
                RemoveRendering(node.gameObject, undo);
                return true;
            }
            var parts = SplitInto(node, splits[use.split], meshes, model, undo);
            if (parts.Count == 0) return false;
            replaced[use.path] = parts;
            return true;
        }

        // The object becomes the container of the split's parts: one child per part.
        static List<Renderer> SplitInto(Transform node, Split split, List<Mesh> meshes, GameObject model, bool undo)
        {
            var created = new List<Renderer>();
            node.TryGetComponent<MeshRenderer>(out var source);
            var materials = source != null ? source.sharedMaterials : new Material[0];
            var flags = GameObjectUtility.GetStaticEditorFlags(node.gameObject);
            foreach (var (name, submeshes) in split.parts)
            {
                var mesh = FileMesh(meshes, name);
                if (mesh == null) continue;
                var part = NewPart(node, name, flags, undo);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = part.AddComponent<MeshRenderer>();
                if (source != null)
                {
                    RendererSettings.Copy(source, renderer, includeMaterials: false);
                    // A hidden object stays hidden.
                    renderer.enabled = source.enabled;
                }
                // An object without a renderer drew nothing: its parts do not either.
                else renderer.enabled = false;
                // The object's own slots, an empty one too; the model's material only where it has none.
                renderer.sharedMaterials = Enumerable.Range(0, Math.Max(1, mesh.subMeshCount)).Select(slot => SourceSubmesh(submeshes, slot))
                    .Select(submesh => submesh < materials.Length ? materials[submesh] : ModelMaterial(model, name)).ToArray();
                created.Add(renderer);
            }
            if (created.Count > 0) RemoveRendering(node.gameObject, undo, keepObject: true);
            return created;
        }

        // The source's submesh whose material a part's slot takes.
        static int SourceSubmesh(int[] submeshes, int slot) => submeshes[Math.Min(slot, submeshes.Length - 1)];

        // The parts the import gave an instance's split object take the materials and settings its
        // renderer had: each part its submesh's material.
        bool CarryOverrides(Transform root, Use use, bool undo)
        {
            var split = splits[use.split];
            bool changed = false;
            foreach (var renderer in ImportedParts(root, use.path, split))
            {
                int part = split.parts.FindIndex(p => p.name == renderer.name);
                if (part < 0) continue;
                CarryOnto(renderer, use, split.parts[part].submeshes, root, undo);
                changed = true;
            }
            return changed;
        }

        static void CarryOnto(Renderer renderer, Use use, int[] submeshes, Transform root, bool undo)
        {
            if (undo) Undo.RecordObject(renderer, UndoLabel);
            use.rendererSettings(renderer);
            if (use.anchorPath != null) renderer.probeAnchor = CollisionHierarchyAnalyzer.Find(root, use.anchorPath);
            renderer.enabled = use.rendererEnabled;
            var materials = renderer.sharedMaterials;
            if (materials.Length == 0) materials = new Material[1];
            bool carried = false;
            for (int slot = 0; slot < materials.Length; slot++)
            {
                int submesh = SourceSubmesh(submeshes, slot);
                if (!CarriesSlot(use, submesh)) continue;
                materials[slot] = use.materials[submesh];
                carried = true;
            }
            if (carried) renderer.sharedMaterials = materials;
            MeshHygieneUtility.RecordOverride(renderer);
            if (use.objectSettings) CarryObjectSettings(renderer.gameObject, use, undo);
            if (!use.active) SwitchOff(renderer.gameObject, undo);
        }

        // The layer, tag and static flags the instance gave the split node's object.
        static void CarryObjectSettings(GameObject gameObject, Use use, bool undo)
        {
            if (gameObject.layer == use.layer && gameObject.CompareTag(use.tag) && GameObjectUtility.GetStaticEditorFlags(gameObject) == use.staticFlags) return;
            if (undo) Undo.RecordObject(gameObject, UndoLabel);
            gameObject.layer = use.layer;
            gameObject.tag = use.tag;
            GameObjectUtility.SetStaticEditorFlags(gameObject, use.staticFlags);
            MeshHygieneUtility.RecordOverride(gameObject);
        }

        // An overridden slot goes to the part even when the instance cleared it; without a record of
        // overrides, a slot with a material does.
        static bool CarriesSlot(Use use, int submesh)
        {
            if (submesh >= use.materials.Length) return false;
            return use.overriddenSlots != null ? submesh < use.overriddenSlots.Length && use.overriddenSlots[submesh] : use.materials[submesh] != null;
        }

        static void SwitchOff(GameObject gameObject, bool undo)
        {
            if (!gameObject.activeSelf) return;
            if (undo) Undo.RecordObject(gameObject, UndoLabel);
            gameObject.SetActive(false);
            MeshHygieneUtility.RecordOverride(gameObject);
        }

        static Mesh FileMesh(List<Mesh> meshes, string name)
        {
            var found = meshes.Where(m => m.name == name).ToList();
            return found.Count == 1 ? found[0] : null;
        }

        static GameObject NewPart(Transform node, string name, StaticEditorFlags flags, bool undo)
        {
            var part = new GameObject(name);
            if (undo) Undo.RegisterCreatedObjectUndo(part, UndoLabel);
            part.transform.SetParent(node, false);
            part.layer = node.gameObject.layer;
            // A collider's tag is what a collision handler reads: the part answers as the node did.
            part.tag = node.gameObject.tag;
            GameObjectUtility.SetStaticEditorFlags(part, flags);
            return part;
        }

        // A MeshCollider of a split node's mesh: a collider of the same settings on each part that
        // took the node's place (made here, or the model's nodes the import put under or beside
        // it, even where the node itself left the file), else on a new child per part; the
        // emptied collider goes.
        bool MoveCollider(Transform root, Use use, Dictionary<string, List<Renderer>> replaced, List<Mesh> meshes, bool undo)
        {
            var node = CollisionHierarchyAnalyzer.Find(root, use.path);
            var colliders = node != null ? node.GetComponents<MeshCollider>() : new MeshCollider[0];
            var collider = use.collider < colliders.Length ? colliders[use.collider] : null;
            if (collider != null && collider.sharedMesh != null && !onlyNodes.ContainsKey(use.mesh)) return false;
            var split = splits[use.split];
            var shown = replaced.TryGetValue(use.path, out var made) ? made : ImportedParts(root, use.path, split);
            var targets = shown.Where(r => split.parts.Exists(p => p.name == r.name)).Select(r => r.gameObject).ToList();
            if (targets.Count == 0 && node != null)
            {
                var flags = GameObjectUtility.GetStaticEditorFlags(node.gameObject);
                foreach (var (name, _) in split.parts)
                    if (FileMesh(meshes, name) != null) targets.Add(NewPart(node, name, flags, undo));
            }
            if (targets.Count == 0) return false;
            foreach (var target in targets)
            {
                var mesh = FileMesh(meshes, target.name);
                if (mesh == null) continue;
                var moved = undo ? Undo.AddComponent<MeshCollider>(target) : target.AddComponent<MeshCollider>();
                moved.sharedMesh = mesh;
                use.settings(moved);
            }
            if (collider != null) Remove(collider, undo);
            return true;
        }

        static Material ModelMaterial(GameObject model, string name)
            => model != null ? model.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.name == name)?.sharedMaterial : null;

        static void RemoveRendering(GameObject gameObject, bool undo, bool keepObject = false)
        {
            if (gameObject.TryGetComponent<MeshRenderer>(out var renderer)) Remove(renderer, undo);
            if (gameObject.TryGetComponent<MeshFilter>(out var filter)) Remove(filter, undo);
            if (keepObject || gameObject.transform.childCount > 0 || gameObject.GetComponents<Component>().Length > 1) return;
            if (PrefabUtility.IsPartOfPrefabInstance(gameObject)) return;
            if (undo) Undo.DestroyObjectImmediate(gameObject);
            else UnityEngine.Object.DestroyImmediate(gameObject);
        }

        static void Remove(Component component, bool undo)
        {
            // A prefab's own component on its instance cannot go: it is switched off.
            if (PrefabUtility.IsPartOfPrefabInstance(component) && !PrefabUtility.IsAddedComponentOverride(component))
            {
                if (undo) Undo.RecordObject(component, UndoLabel);
                if (component is Renderer renderer) renderer.enabled = false;
                else if (component is Collider collider) collider.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
                return;
            }
            if (undo) Undo.DestroyObjectImmediate(component);
            else UnityEngine.Object.DestroyImmediate(component, true);
        }

        // Each level as scanned: a split renderer gives its place to the parts (made here, or the
        // model's nodes the import put under it or beside it), a merged-away one is dropped, the
        // others stay. Bounds follow the meshes.
        bool Rebind(LODGroup group, LodSlots slots, Transform root, Dictionary<string, List<Renderer>> replaced, bool undo)
        {
            var lods = group.GetLODs();
            bool changed = false;
            for (int level = 0; level < lods.Length && level < slots.levels.Count; level++)
            {
                var renderers = new List<Renderer>();
                foreach (var (path, role, split) in slots.levels[level])
                {
                    if (role == Role.Absorbed) continue;
                    if (role == Role.SplitSource)
                    {
                        renderers.AddRange(replaced.TryGetValue(path, out var made) ? made : ImportedParts(root, path, splits[split]));
                        continue;
                    }
                    var node = CollisionHierarchyAnalyzer.Find(root, path);
                    if (node != null && node.TryGetComponent<Renderer>(out var renderer)) renderers.Add(renderer);
                }
                // Renderers the level held that the scan did not list (none of the save's) stay too.
                foreach (var r in lods[level].renderers ?? new Renderer[0])
                    if (r != null && !renderers.Contains(r) && RoleOf(r) == Role.None && !slots.levels[level].Exists(s => s.path == CollisionHierarchyAnalyzer.RelativePath(root, r.transform)))
                        renderers.Add(r);
                var now = renderers.Distinct().ToArray();
                if (lods[level].renderers != null && now.SequenceEqual(lods[level].renderers)) continue;
                lods[level].renderers = now;
                changed = true;
            }
            if (undo) Undo.RecordObject(group, UndoLabel);
            if (changed) group.SetLODs(lods);
            group.RecalculateBounds();
            MeshHygieneUtility.RecordOverride(group);
            return true;
        }

        // The parts the import placed for a split node of an instance of the model: its children of
        // the parts' names (the node stayed as their container), else its former siblings of them.
        static List<Renderer> ImportedParts(Transform root, string path, Split split)
        {
            var found = new List<Renderer>();
            var node = CollisionHierarchyAnalyzer.Find(root, path);
            int slash = path.LastIndexOf('/');
            var parent = node != null ? node : slash < 0 ? root : CollisionHierarchyAnalyzer.Find(root, path.Substring(0, slash));
            if (parent == null) return found;
            foreach (var (name, _) in split.parts)
            {
                var child = parent.Find(name);
                if (child == null && node != null && node.parent != null) child = node.parent.Find(name);
                if (child != null && child.TryGetComponent<MeshRenderer>(out var renderer)) found.Add(renderer);
            }
            return found;
        }
    }
}
