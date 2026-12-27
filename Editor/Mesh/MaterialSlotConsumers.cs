// MaterialSlotConsumers.cs — the renderers with materials of their own on a model's meshes, in the loaded
// scenes and in the prefab assets that use the model, kept drawn as they were when a save gives a mesh other
// submeshes than it had.
//
// A model imported with Keep Quads has the quads and the triangles of one material in two submeshes. A save
// that writes the first triangle of a material (a lightmap seam along a quad's diagonal cuts that quad, a merge
// takes a triangle in) gives the mesh a submesh more, one that takes the last triangle out a submesh less. The
// model's own objects follow, their materials coming with the import. A renderer with a list of its own (an
// unpacked object, a prefab made by hand) stays a slot short, its new triangles not drawn, and an instance's
// override of a slot stands on another submesh.
//
// Capture, before the write: each mesh's submeshes with the material the model gives them, and the renderers
// that show a working copy with submeshes of its own, whose materials are for those. PrefabSteps, after the write
// and its import: where a mesh's submeshes changed, each new one is found among the old ones by its material (by
// its faces where two submeshes have one material), and the renderers in the prefab assets take the material they
// had there, a base before the prefabs built on it. FitScenes, once the save has released the working copies it
// wrote: the same for the loaded scenes, with Undo. A renderer that still shows a copy then keeps its materials:
// they are for what it shows. Until then the relink of the save gives these renderers the meshes alone (Follows,
// asked by FbxExport.ShowImported): a list moved twice would stand on the wrong faces.
//
// Nothing moves without Keep Quads, where a mesh's submeshes are the file's slots, nor while a mesh has as many submeshes
// of the same kinds as before: a save that gives the slots other materials leaves each slot its faces. Where neither
// materials nor faces tell (two slots of the file under one material, no face where it was) and the mesh has no submesh
// more, the lists stay as they are: they are long enough, and a guess could take a material away.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class MaterialSlotConsumers : IDisposable
    {
        /// <summary>A mesh's submeshes: each one's topology, with the material drawn on it as a key that outlives an import.</summary>
        internal sealed class Layout
        {
            readonly (string material, MeshTopology topology)[] slots;

            /// <summary>Per submesh, where each of its triangles is; read only where the materials do not tell the submeshes apart.</summary>
            internal Vector3[][] faces;

            internal Layout(params (string material, MeshTopology topology)[] slots) => this.slots = slots;

            internal int Count => slots.Length;

            internal string Material(int slot) => slots[slot].material;

            internal MeshTopology Topology(int slot) => slots[slot].topology;

            /// <summary>The submeshes by the file's slot: the quads and the triangles of one material are one.</summary>
            internal List<List<int>> Parts()
            {
                var parts = new List<List<int>>();
                for (int s = 0; s < slots.Length; s++)
                {
                    var slot = slots[s];
                    var part = MeshFaces.Is(slot.topology) ? parts.Find(p => p.Count == 1 && slots[p[0]].material == slot.material
                        && MeshFaces.Is(slots[p[0]].topology) && slots[p[0]].topology != slot.topology) : null;
                    if (part != null) part.Add(s); else parts.Add(new List<int> { s });
                }
                return parts;
            }

            /// <summary>Whether two submeshes have one material, so that it does not say which one a submesh was.</summary>
            internal bool Ambiguous => slots.Select(slot => slot.material).Distinct().Count() < slots.Length;

            /// <summary>As many submeshes, each of quads or of triangles like the other's: what a save leaves that gives the slots other materials alone.</summary>
            internal bool SameShape(Layout other) => slots.Select(slot => slot.topology).SequenceEqual(other.slots.Select(slot => slot.topology));

            /// <summary>How many slots of the file have the <paramref name="material"/>, the quads and the triangles under it taken for one.</summary>
            internal int SlotsOf(string material) => Parts().Count(part => Material(part[0]) == material);
        }

        /// <summary>The submeshes a mesh had against the ones it has now.</summary>
        internal sealed class Change
        {
            readonly Layout from;
            readonly int[] map;

            internal Change(Layout from, Layout to)
            {
                this.from = from;
                map = ByMaterial(from, to);
                var seen = from.faces != null && to.faces != null ? ByFaces(from.faces, to.faces, map) : new bool[to.Count];
                // Without the model's materials (no name) the quads of one slot and the triangles of another look like one.
                Guessed = Enumerable.Range(0, to.Count).Any(s => !seen[s]
                    && Enumerable.Range(0, from.Count).Count(b => from.Material(b) == to.Material(s)) > 1
                    && (to.Material(s).Length == 0 || from.SlotsOf(to.Material(s)) != to.SlotsOf(to.Material(s))));
                TakesApart = !map.Contains(-1) && map.Distinct().Count() == from.Count
                    && Enumerable.Range(0, to.Count).Select(s => (map[s], to.Topology(s))).Distinct().Count() == to.Count;
            }

            /// <summary>
            /// A submesh has a material that several had, not as many slots of the file have it now, and none of its faces is
            /// where one was: which of them it is cannot be told.
            /// </summary>
            internal readonly bool Guessed;

            /// <summary>Each old submesh is there, whole or as its quads and its triangles, and nothing else is.</summary>
            internal readonly bool TakesApart;

            /// <summary>The submeshes stand as they stood: a list of materials fits as it is.</summary>
            internal bool None => map.Length == from.Count && !map.Where((was, now) => was != now).Any();

            /// <summary>
            /// The slot the faces of <paramref name="slot"/> had, -1 for faces the mesh did not have. A slot past the
            /// submeshes (its material is drawn over the last one again) is as far past them as it was.
            /// </summary>
            internal int Before(int slot) => slot < map.Length ? map[slot] : slot - map.Length + from.Count;

            /// <summary>How long a list of <paramref name="materials"/> slots is now: one for each submesh, and those past them.</summary>
            internal int Length(int materials) => Math.Max(map.Length, materials - from.Count + map.Length);

            /// <summary>
            /// A renderer's own list, made for the old submeshes, on the new ones; the <paramref name="model"/>'s material
            /// where it had none. A list that was a slot short gives the slot what it has on the other faces of its material.
            /// </summary>
            internal T[] Moved<T>(IReadOnlyList<T> own, IReadOnlyList<T> model)
            {
                var moved = new T[Length(own.Count)];
                List<List<int>> parts = null;
                for (int s = 0; s < moved.Length; s++)
                {
                    int was = Before(s);
                    if (was >= own.Count && was < from.Count) was = (parts ??= from.Parts()).Find(p => p.Contains(was))[0];
                    moved[s] = was >= 0 && was < own.Count ? own[was] : s < model.Count ? model[s] : default;
                }
                return moved;
            }

            // Each part of the new submeshes is the old part of its material, the second of a material the second one,
            // and a submesh of it the one of its topology, else the part's only one. A part under a material the mesh did
            // not have takes a part that is left over.
            static int[] ByMaterial(Layout from, Layout to)
            {
                var (before, after) = (from.Parts(), to.Parts());
                var pairs = new List<int>[after.Count];
                for (int p = 0; p < after.Count; p++)
                {
                    string material = to.Material(after[p][0]);
                    int nth = after.Take(p).Count(other => to.Material(other[0]) == material);
                    var same = before.FindAll(b => from.Material(b[0]) == material);
                    if (same.Count > 0) pairs[p] = same[Math.Min(nth, same.Count - 1)];
                }
                var left = new Queue<List<int>>(before.Where(b => !pairs.Contains(b)));
                for (int p = 0; p < pairs.Length && left.Count > 0; p++) pairs[p] ??= left.Dequeue();
                var map = new int[to.Count];
                for (int p = 0; p < after.Count; p++)
                    foreach (int slot in after[p])
                        map[slot] = pairs[p] == null ? -1 : pairs[p][Math.Max(0, pairs[p].FindIndex(b => from.Topology(b) == to.Topology(slot)))];
                return map;
            }

            // A submesh is the old one that has the most faces where its faces stand; the one its material says unless
            // another has more. Faces in one place (the two sides of a sheet) stand for each of their submeshes. Returns
            // which submeshes have a face where one was.
            static bool[] ByFaces(Vector3[][] from, Vector3[][] to, int[] map)
            {
                var slotsAt = new Dictionary<Vector3, List<int>>(ExactVector3Comparer.Instance);
                for (int s = 0; s < from.Length; s++)
                    foreach (var face in from[s])
                    {
                        if (!slotsAt.TryGetValue(face, out var there)) slotsAt[face] = there = new List<int>(1);
                        if (!there.Contains(s)) there.Add(s);
                    }
                var seen = new bool[to.Length];
                for (int s = 0; s < to.Length; s++)
                {
                    var votes = new int[from.Length];
                    foreach (var face in to[s])
                        if (slotsAt.TryGetValue(face, out var there))
                            foreach (int was in there) votes[was]++;
                    for (int was = 0; was < votes.Length; was++)
                        if (votes[was] > (map[s] < 0 ? 0 : votes[map[s]])) map[s] = was;
                    seen[s] = votes.Any(n => n > 0);
                }
                return seen;
            }
        }

        // A mesh of the file as it was before the write.
        sealed class Known
        {
            public Mesh mesh;
            public string name;
            public long id;
            public Layout layout;
            public Material[] materials;
        }

        // A mesh of the file as it is now, with the materials the model gives it.
        sealed class Now
        {
            public Mesh mesh;
            public long id;
            public Layout layout;
            public Material[] materials;
        }

        // A mesh whose submeshes the save changed: from the old ones to the new, and the other way.
        sealed class Changed
        {
            public Known was;
            public Now now;
            public Change change, back;
        }

        readonly string fbxPath;
        readonly List<Known> meshes = new List<Known>();
        // Renderers that show a working copy with other submeshes than the file's mesh, their materials made for those.
        readonly Dictionary<Renderer, (Known mesh, Mesh copy, Layout layout)> shown = new Dictionary<Renderer, (Known, Mesh, Layout)>();
        // Renderers whose mesh is of no file (a generated level, written by the save or left out of it), with that mesh:
        // their materials are for it, also where the file has one of its name.
        readonly Dictionary<Renderer, Mesh> added = new Dictionary<Renderer, Mesh>();
        readonly List<Changed> changes = new List<Changed>();
        // The lists the renderers of the prefabs had before they were given the new slots, by their asset's GUID and ID there:
        // what is built on them and shows another mesh keeps those.
        readonly Dictionary<(string guid, long id), Material[]> lists = new Dictionary<(string, long), Material[]>();
        IReadOnlyDictionary<string, string> renames;
        // The saves under way, from their capture until the scenes' objects have their materials.
        static readonly List<MaterialSlotConsumers> following = new List<MaterialSlotConsumers>();
        bool kept;

        /// <summary>Whether the model is imported with Keep Quads: without it a mesh's submeshes are the file's slots, whatever its polygons.</summary>
        internal readonly bool keepsQuads;

        MaterialSlotConsumers(string fbxPath)
        {
            this.fbxPath = fbxPath;
            keepsQuads = KeepsQuads(fbxPath);
        }

        static bool KeepsQuads(string fbxPath) => AssetImporter.GetAtPath(fbxPath) is ModelImporter { keepQuads: true };

        /// <summary>
        /// The submeshes of the meshes in <paramref name="fbxPath"/> before a save of <paramref name="saved"/> writes it.
        /// <paramref name="plan"/> tells the materials the save gives the file's slots, and the names it gives its meshes;
        /// <paramref name="model"/> what the save leaves out of the model it works on, whose relink reaches all of it.
        /// </summary>
        internal static MaterialSlotConsumers Capture(string fbxPath, IEnumerable<MeshEntry> saved, FbxStructurePlan plan = null, IEnumerable<MeshEntry> model = null)
        {
            var consumers = new MaterialSlotConsumers(fbxPath) { renames = plan?.nodeRenames?.MeshNames };
            consumers.CaptureFile(plan);
            // What the objects show instead of the file's meshes; null for a mesh the file has not (a generated level).
            var copies = new Dictionary<Mesh, Known>();
            foreach (var entry in saved) consumers.CaptureEntry(entry, copies, leftOut: false);
            foreach (var entry in model ?? Array.Empty<MeshEntry>()) consumers.CaptureEntry(entry, copies, leftOut: true);
            // A duplicated object shares a scene edit or a level, and is given the file's mesh with it.
            foreach (var (copy, filters) in LodGroupUtility.FiltersShowing(copies.Keys)) consumers.CaptureDuplicates(copy, copies[copy], filters);
            following.Add(consumers);
            return consumers;
        }

        void CaptureFile(FbxStructurePlan plan)
        {
            foreach (var (mesh, renderer, nodes) in ShownMeshes(fbxPath))
            {
                var materials = FileMaterials(fbxPath, renderer);
                // The slots the save gives another material are found under it after the import. An object named unlike its
                // node (renamed, a hand-made prefab's) is the mesh's only one, as the write has it.
                var edit = plan?.materials.Find(e => e.meshName == mesh.name && (nodes == 1 || e.nodeName == renderer.name));
                for (int s = 0; edit != null && s < Math.Min(materials.Length, edit.materials.Length); s++) materials[s] = edit.materials[s];
                meshes.Add(new Known { mesh = mesh, name = mesh.name, id = IdOf(mesh), layout = LayoutOf(mesh, materials), materials = renderer.sharedMaterials });
            }
        }

        void CaptureEntry(MeshEntry entry, Dictionary<Mesh, Known> copies, bool leftOut)
        {
            if (entry?.renderer == null) return;
            var copy = FbxStructureWrite.RendererMesh(entry.renderer);
            var file = entry.fbxMesh == null ? null : meshes.Find(known => known.mesh == entry.fbxMesh);
            if (file == null)
            {
                if (entry.fbxMesh != null && FbxExport.OfAnotherModel(entry.fbxMesh, fbxPath)) return;
                added[entry.renderer] = copy;
                if (copy != null && !EditorUtility.IsPersistent(copy)) copies[copy] = null;
                return;
            }
            // A copy with as many submeshes as the file's mesh has them in the file's order.
            if (leftOut || copy == null || copy == entry.fbxMesh || copy.subMeshCount == file.layout.Count) return;
            CaptureCopy(entry.renderer, copy, file);
            copies[copy] = file;
        }

        void CaptureDuplicates(Mesh copy, Known file, IEnumerable<MeshFilter> filters)
        {
            foreach (var filter in filters)
            {
                if (!filter.TryGetComponent<Renderer>(out var other)) continue;
                if (file == null) added[other] = copy;
                else if (!shown.ContainsKey(other)) CaptureCopy(other, copy, file);
            }
        }

        void CaptureCopy(Renderer renderer, Mesh copy, Known file)
        {
            var own = PreviewMaterials.Original(renderer, forAssetWrite: true);
            // One with fewer (an edit that joined some, or was kept while the file's mesh got more) can still have the file's list.
            if (copy.subMeshCount < file.layout.Count && own.Length >= file.layout.Count) return;
            shown[renderer] = (file, copy, LayoutOf(copy, own));
        }

        /// <summary>
        /// Whether a save under way gives <paramref name="renderer"/>, which showed <paramref name="before"/>, its materials
        /// for the <paramref name="mesh"/> of <paramref name="fbxPath"/> it is shown now: its relink then leaves them as they
        /// are. Only what <see cref="FitScenes"/> comes to: not an object that showed a generated level, nor one of a prefab
        /// open in Prefab Mode or a preview scene, nor any without Keep Quads.
        /// </summary>
        internal static bool Follows(string fbxPath, Renderer renderer, Mesh before, Mesh mesh)
            => following.Exists(save => string.Equals(save.fbxPath, fbxPath, StringComparison.OrdinalIgnoreCase)
                && save.meshes.Exists(known => save.NameNow(known) == mesh.name) && save.ComesTo(renderer, before)) && KeepsQuads(fbxPath);

        bool ComesTo(Renderer renderer, Mesh before)
        {
            // An object of a generated level duplicated since the capture.
            if (before != null && added.ContainsValue(before)) added[renderer] = before;
            return !added.ContainsKey(renderer) && (shown.ContainsKey(renderer) || !EditorSceneManager.IsPreviewScene(renderer.gameObject.scene));
        }

        /// <summary>The save goes on past the call that captured: it follows until <see cref="Release"/>.</summary>
        internal void Keep() => kept = true;

        internal void Release() => following.Remove(this);

        public void Dispose()
        {
            if (!kept) Release();
        }

        /// <summary>
        /// The rest of the capture, a mesh a step: where the faces of each submesh stand, for the meshes with two submeshes
        /// of one material and the working copies, whose renderers may have been given any. Only a model imported with Keep
        /// Quads needs it (<see cref="keepsQuads"/>), and one whose file is about to be rebuilt, which turns it on.
        /// </summary>
        internal IEnumerator<float> FaceSteps()
        {
            foreach (var copies in shown.Values.GroupBy(at => at.copy).ToList())
            {
                if (copies.Key == null || copies.First().layout.faces != null) continue;
                var faces = FacesOf(copies.Key);
                foreach (var at in copies) at.layout.faces = faces;
                yield return 0f;
            }
            foreach (var mesh in meshes)
            {
                if (!mesh.layout.Ambiguous || mesh.layout.faces != null || mesh.mesh == null) continue;
                mesh.layout.faces = FacesOf(mesh.mesh);
                yield return 0f;
            }
        }

        /// <summary>The names a rebuild of the file gave its meshes, in place of the ones the plan of a save gives them.</summary>
        internal void RenamedBy(IReadOnlyDictionary<string, string> meshNames) => renames = meshNames;

        /// <summary>
        /// After the write and its import: finds the meshes whose submeshes changed, and gives the renderers in the prefab
        /// assets that use the model the materials they had on the same faces, a prefab a step: yields the share done. Over
        /// at once when no mesh changed. The scenes' objects follow in <see cref="FitScenes"/>.
        /// </summary>
        internal IEnumerator<float> PrefabSteps()
        {
            // A rebuild may have turned it on.
            if (!keepsQuads && !KeepsQuads(fbxPath)) yield break;
            var file = ReadFile();
            foreach (var mesh in meshes)
            {
                var now = Find(mesh, file);
                if (now == null || now.layout.SameShape(mesh.layout)) continue;
                if (mesh.layout.faces != null)
                {
                    now.layout.faces = FacesOf(now.mesh);
                    yield return 0f;
                }
                var change = new Change(mesh.layout, now.layout);
                if (change.Guessed && now.layout.Count <= mesh.layout.Count) continue;
                if (!change.None) changes.Add(new Changed { was = mesh, now = now, change = change, back = new Change(now.layout, mesh.layout) });
            }
            if (changes.Count == 0) yield break;
            var users = new List<string>();
            using (var walk = CollisionConsumers.DependentPrefabs(fbxPath, users))
                while (walk.MoveNext()) yield return .5f * walk.Current;
            var changed = ByMesh();
            int prefabs = 0;
            for (int i = 0; i < users.Count; i++)
            {
                if (FitPrefab(users[i], changed)) prefabs++;
                yield return .5f + .5f * (i + 1) / users.Count;
            }
            if (prefabs > 0) UvtLog.Info($"[FBX Export] {FileName} has other submeshes than before the save: {prefabs} prefab asset(s) keep their materials on the same faces.");
        }

        /// <summary>
        /// After <see cref="PrefabSteps"/>, once the save has given the objects of the loaded scenes the meshes they are to
        /// show: the ones that show a mesh of the file whose submeshes are not those their materials were made for take them
        /// over, in one Undo step.
        /// </summary>
        internal void FitScenes()
        {
            var fits = new List<(Renderer renderer, Changed own, Changed inherited)>();
            if (shown.Count > 0)
            {
                var file = ReadFile();
                foreach (var (renderer, (mesh, _, copy)) in shown)
                {
                    var now = renderer != null && copy.faces != null ? Find(mesh, file) : null;
                    if (now == null || FbxStructureWrite.RendererMesh(renderer) != now.mesh || now.layout.SameShape(copy)) continue;
                    now.layout.faces ??= FacesOf(now.mesh);
                    var change = new Change(copy, now.layout);
                    if (!change.None) fits.Add((renderer, new Changed { was = mesh, now = now, change = change }, null));
                }
            }
            if (changes.Count > 0)
            {
                var changed = ByMesh();
                foreach (var root in CollisionConsumers.LoadedSceneRoots())
                    fits.AddRange(Users(root, changed).Where(use => !shown.ContainsKey(use.renderer) && !Relinked(use.renderer, use.own)));
            }
            int objects = 0;
            foreach (var (renderer, own, inherited) in fits)
            {
                if (!Fit(renderer, own, inherited, undo: true)) continue;
                objects++;
                if (renderer.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(renderer.gameObject.scene);
            }
            if (objects > 0) UvtLog.Info($"[FBX Export] {FileName} has other submeshes than before the save: {objects} scene object(s) keep their materials on the same faces.");
        }

        // One that showed no mesh of the file, and was given one by the relink, with the model's materials.
        bool Relinked(Renderer renderer, Changed own)
            => added.TryGetValue(renderer, out var level) && (own != null || FbxStructureWrite.RendererMesh(renderer) != level);

        string FileName => $"'{System.IO.Path.GetFileName(fbxPath)}'";

        List<Now> ReadFile() => ShownMeshes(fbxPath).Select(at => new Now
        {
            mesh = at.mesh, id = IdOf(at.mesh), materials = at.renderer.sharedMaterials, layout = LayoutOf(at.mesh, FileMaterials(fbxPath, at.renderer)),
        }).ToList();

        string NameNow(Known mesh) => renames != null && renames.TryGetValue(mesh.name, out string given) ? given : mesh.name;

        Now Find(Known mesh, List<Now> file)
        {
            string name = NameNow(mesh);
            var named = file.FindAll(m => m.mesh.name == name);
            return named.Count == 1 ? named[0] : named.Find(m => m.id == mesh.id);
        }

        // By the meshes as they are now: an import since the last look may have made them again.
        Dictionary<Mesh, Changed> ByMesh()
        {
            var file = ReadFile();
            var changed = new Dictionary<Mesh, Changed>();
            foreach (var mesh in changes)
            {
                var now = Find(mesh.was, file);
                if (now == null) continue;
                mesh.now = now;
                changed[now.mesh] = mesh;
            }
            return changed;
        }

        // The renderers under root that show a changed mesh (own), and the ones that show another mesh but have their
        // materials from a prefab's renderer that shows a changed one (inherited): the slots it was given are not theirs.
        static IEnumerable<(Renderer renderer, Changed own, Changed inherited)> Users(GameObject root, Dictionary<Mesh, Changed> changed)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = FbxStructureWrite.RendererMesh(renderer);
                if (mesh == null) continue;
                changed.TryGetValue(mesh, out var own);
                Changed inherited = null;
                var source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
                var sources = source != null ? FbxStructureWrite.RendererMesh(source) : null;
                // A working copy stands in for the prefab's mesh, and goes; a scene edit the save did not write stays.
                if (sources != null && sources != mesh && (EditorUtility.IsPersistent(mesh)
                        || renderer.TryGetComponent<MeshFilter>(out var filter) && SceneEditRegistry.KeepsRenderer(filter, mesh)))
                    changed.TryGetValue(sources, out inherited);
                if (own != null || inherited != null) yield return (renderer, own, inherited);
            }
        }

        // The asset as it is loaded tells whether anything in it shows one of the meshes: only then is it opened.
        bool FitPrefab(string prefab, Dictionary<Mesh, Changed> changed)
        {
            try
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                if (asset == null || !Users(asset, changed).Any()) return false;
                if (CollisionConsumers.EditedInPrefabMode(prefab))
                {
                    UvtLog.Warn($"[FBX Export] '{prefab}' is open in Prefab Mode with changes that are not saved, and is left as it is: the written FBX has other submeshes, check its material slots.");
                    return false;
                }
                return CollisionConsumers.WithContents(prefab, contents => FitUsers(contents, asset, changed));
            }
            // The FBX is written: a prefab that cannot be opened is said, and the save goes on.
            catch (Exception ex)
            {
                UvtLog.Warn($"[FBX Export] '{prefab}': its materials could not follow the submeshes of the written FBX ({ex.Message}); check its material slots.");
                return false;
            }
        }

        bool FitUsers(GameObject contents, GameObject asset, Dictionary<Mesh, Changed> changed)
        {
            bool any = false;
            // The contents are a copy of the asset, object by object.
            var (copies, assets) = (contents.GetComponentsInChildren<Renderer>(true), asset.GetComponentsInChildren<Renderer>(true));
            foreach (var (renderer, own, inherited) in Users(contents, changed))
                any |= Fit(renderer, own, inherited, undo: false, copies.Length == assets.Length ? assets[Array.IndexOf(copies, renderer)] : null);
            return any;
        }

        static (string, long) AssetId(Renderer renderer)
            => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(renderer, out string guid, out long id) ? (guid, id) : (null, 0);

        // asset: the renderer in the prefab's asset that this one of its contents is.
        bool Fit(Renderer renderer, Changed own, Changed inherited, bool undo, Renderer asset = null)
        {
            var materials = PreviewMaterials.Original(renderer, forAssetWrite: true);
            // A renderer without a slot draws nothing, and goes on so.
            if (materials.Length == 0) return false;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
            // An instance's renderer follows its prefab's, which has the new slots already (the model itself, or a prefab
            // this pass went through before): only the slots it overrides move.
            bool follows = own != null && source != null && FbxStructureWrite.RendererMesh(source) == own.now.mesh;
            Dictionary<int, Material> overridden = null;
            int size = -1;
            if (follows || inherited != null) overridden = Overrides(renderer, source, out size);
            if (inherited != null) materials = AsBefore(materials, source, overridden, size, inherited);
            if (own != null && asset != null) lists[AssetId(asset)] = follows ? AsBefore(materials, source, overridden, size, own) : materials;
            if (follows)
            {
                if (overridden.Count == 0 && size < 0) return false;
                materials = MovedOverrides(overridden, size, source.sharedMaterials, own.change, own.now);
            }
            else if (own != null) materials = own.change.Moved(materials, own.now.materials);
            if (undo) Undo.RecordObject(renderer, MeshStructureConsumers.UndoLabel);
            bool given = Give(renderer, materials);
            // Also where the list is right as it is: a slot that holds the prefab's material by an override does not follow it.
            bool dropped = follows && DropLeftOverrides(renderer, source, materials.Length, slot => overridden.ContainsKey(own.change.Before(slot)));
            return given || dropped;
        }

        static bool Give(Renderer renderer, Material[] materials)
        {
            if (materials.SequenceEqual(renderer.sharedMaterials)) return false;
            renderer.sharedMaterials = materials;
            if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            return true;
        }

        // The materials an instance had before its prefab's list was given the new slots of the mesh the prefab shows: the
        // prefab's old ones, with the slots the instance overrides.
        Material[] AsBefore(Material[] materials, Renderer source, Dictionary<int, Material> overridden, int size, Changed inherited)
        {
            Material[] before;
            if (lists.TryGetValue(AssetId(source), out var list)) before = (Material[])list.Clone();
            else
            {
                var prefabs = source.sharedMaterials;
                var (was, now) = (inherited.was.layout.Count, inherited.now.layout.Count);
                // A prefab this pass could not write still has its old list.
                if (now > was ? prefabs.Length < now : now < was && prefabs.Length >= was) return materials;
                // The model's own objects: a slot the mesh lost has the material it had.
                before = inherited.back.Moved(prefabs, inherited.was.materials);
            }
            if (size >= 0) Array.Resize(ref before, size);
            foreach (var (slot, material) in overridden)
                if (slot < before.Length) before[slot] = material;
            return before;
        }

        // The instance's materials: its prefab's, with each slot it overrides where that slot's faces are now.
        static Material[] MovedOverrides(Dictionary<int, Material> overridden, int size, Material[] inherited, Change change, Now now)
        {
            var materials = new Material[size >= 0 ? change.Length(size) : Math.Max(inherited.Length, change.Length(0))];
            for (int s = 0; s < materials.Length; s++)
                materials[s] = overridden.TryGetValue(change.Before(s), out var material) ? material
                    : s < inherited.Length ? inherited[s] : s < now.materials.Length ? now.materials[s] : null;
            return materials;
        }

        // The slots the instance gives a material of its own (none among them), and the length it gives the list, else -1.
        static Dictionary<int, Material> Overrides(Renderer renderer, Renderer source, out int size)
        {
            size = -1;
            var overridden = new Dictionary<int, Material>();
            var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(renderer);
            var modifications = instance != null ? PrefabUtility.GetPropertyModifications(instance) : null;
            foreach (var m in modifications ?? Array.Empty<PropertyModification>())
            {
                if (m.target != source) continue;
                if (MeshStructureConsumers.TryMaterialSlot(m.propertyPath, out int slot)) overridden[slot] = m.objectReference as Material;
                else if (m.propertyPath == "m_Materials.Array.size" && int.TryParse(m.value, out int length)) size = length;
            }
            return overridden;
        }

        // An override left where the slot's faces are no longer: it would hold a slot that follows the prefab otherwise.
        static bool DropLeftOverrides(Renderer renderer, Renderer source, int slots, Func<int, bool> overridden)
        {
            var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(renderer);
            var modifications = instance != null ? PrefabUtility.GetPropertyModifications(instance) : null;
            if (modifications == null) return false;
            var inherited = source.sharedMaterials;
            // A slot past the prefab's own has nothing to follow.
            bool Left(PropertyModification m) => m.target == source && MeshStructureConsumers.TryMaterialSlot(m.propertyPath, out int slot)
                && (slot >= slots || slot < inherited.Length && !overridden(slot));
            var kept = modifications.Where(m => !Left(m)).ToArray();
            if (kept.Length == modifications.Length) return false;
            PrefabUtility.SetPropertyModifications(instance, kept);
            return true;
        }

        // Each mesh the model shows, with the first of its renderers that shows it and how many do.
        static IEnumerable<(Mesh mesh, Renderer renderer, int nodes)> ShownMeshes(string fbxPath)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var renderers = model != null ? model.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>();
            return renderers.GroupBy(FbxStructureWrite.RendererMesh).Where(by => by.Key != null).Select(by => (by.Key, by.First(), by.Count()));
        }

        // What the model gives a renderer; no materials where it imports none: its slots then all show the default one.
        static Material[] FileMaterials(string fbxPath, Renderer renderer)
            => FbxStructureWrite.ImportsMaterials(fbxPath) ? renderer.sharedMaterials : Array.Empty<Material>();

        /// <summary>
        /// The materials <paramref name="own"/> of a renderer that shows a working copy, on the submeshes the
        /// <paramref name="file"/>'s mesh has: a copy kept through a save of channels has the submeshes the mesh had before
        /// it. As they are where they are enough for the mesh, or more than quads and triangles came apart.
        /// </summary>
        internal static Material[] OnFile(Mesh copy, Material[] own, Mesh file, Material[] model)
        {
            if (copy == null || copy == file || own.Length >= file.subMeshCount || copy.subMeshCount == file.subMeshCount) return own;
            var (from, to) = (LayoutOf(copy, own), LayoutOf(file, model));
            (from.faces, to.faces) = (FacesOf(copy), FacesOf(file));
            var change = new Change(from, to);
            return change.TakesApart ? change.Moved(own, model) : own;
        }

        /// <summary>As <see cref="OnFile(Mesh, Material[], Mesh, Material[])"/>, the model's own materials read from the file's asset.</summary>
        internal static Material[] OnFile(Mesh copy, Material[] own, Mesh file)
        {
            string path = AssetDatabase.GetAssetPath(file);
            var shown = ShownMeshes(path).FirstOrDefault(at => at.mesh == file).renderer;
            return OnFile(copy, own, file, shown != null ? FileMaterials(path, shown) : Array.Empty<Material>());
        }

        static long IdOf(Mesh mesh) => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string _, out long id) ? id : 0;

        static Layout LayoutOf(Mesh mesh, IReadOnlyList<Material> materials)
            => new Layout(Enumerable.Range(0, mesh.subMeshCount).Select(s => (Key(s < materials.Count ? materials[s] : null), mesh.GetTopology(s))).ToArray());

        // An imported material is another object after the import: its asset names it.
        static string Key(Material material)
            => material == null ? "" : AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long id) ? guid + ":" + id
                : "#" + material.GetInstanceID();

        // Per submesh, the middle of each triangle's bounds (the same for both halves of a quad that lies along the axes,
        // which are of one submesh); null when the mesh gives no data, and its materials alone then tell.
        static Vector3[][] FacesOf(Mesh mesh)
        {
            Mesh copy = null;
            try
            {
                copy = MeshAccess.ReadableCopy(mesh);
                var vertices = copy.vertices;
                return Enumerable.Range(0, copy.subMeshCount).Select(s =>
                {
                    var triangles = MeshFaces.Triangles(copy, s);
                    var middles = new Vector3[triangles.Length / 3];
                    for (int f = 0; f < middles.Length; f++)
                    {
                        var (a, b, c) = (vertices[triangles[f * 3]], vertices[triangles[f * 3 + 1]], vertices[triangles[f * 3 + 2]]);
                        middles[f] = (Vector3.Min(a, Vector3.Min(b, c)) + Vector3.Max(a, Vector3.Max(b, c))) * .5f;
                    }
                    return middles;
                }).ToArray();
            }
            catch (InvalidOperationException) { return null; }
            finally { if (copy != null) UnityEngine.Object.DestroyImmediate(copy); }
        }
    }
}
#endif
