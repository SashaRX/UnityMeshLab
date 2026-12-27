// FbxModelScale.cs — bakes the scale a prefab (or a scene) gives a model into the model's FBX
// (reStruct's Bake Scale on the root): the meshes' points and the nodes' translations grow by that
// scale, and the prefab that held the model scaled holds it at the model's own scale, what it added
// to the model (child objects, colliders, a LODGroup) resized to stand as before. Where scenes or
// prefabs built on the holder set the model's scale again, each such scale is divided by the one
// baked; a size set on the model's own LODGroup grows with the model. Nothing changes on screen.
// Refused where anything else uses the model in a way the new size would change.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>
        /// Bakes the scale the scene instance <paramref name="instance"/> of the model at <paramref name="modelPath"/>
        /// shows into the FBX: every mesh's points and every node's translation below the root grow by it, and the
        /// prefab or scene holding the model at that scale holds it at the model's own scale again, what it added to
        /// the model, and a size it set on the model's own LODGroup, resized with it. A scale set again by a level above
        /// the holder (the scene, a prefab nesting the holder's) stays on that level divided by the one baked, in every
        /// scene and prefab that sets it, so each instance shows the model as before; where the holder shows the model at
        /// its own scale, the scale baked is the one set closest to it and the holder takes its inverse. Refused for a
        /// baked scale that differs along its axes, a model used anywhere else (another prefab or scene, or a mesh of it
        /// shown elsewhere), a scene or prefab that places a node of the model or adds to it outside the holder, skinned
        /// meshes, sidecar data, and a holder whose additions could not be resized (a MeshCollider with a mesh of its own).
        /// </summary>
        internal static Outcome BakeModelScale(string modelPath, Transform instance)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            var timings = new PlanTimings();
            outcome.refusal = ModelRefusal(modelPath, null);
            timings.Lap("the model's file and its binary users");
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            timings.Lap("open scenes and Prefab Mode");
            Holder holder = null;
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                outcome.refusal = ModelScaleRefusal(plan, instance, out holder, timings);
            }
            timings.Report(modelPath);
            if (!outcome.Done) return outcome;
            KeepEveryNode(plan);
            plan.modelScale = holder.factor;
            plan.inputs = $"holder {holder.file} {(holder.scene ? holder.sceneObject.ToString() : holder.path)} {holder.scale.x:R},{holder.scale.y:R},{holder.scale.z:R} {holder.factor:R}";
            // After the write and its import (also when a job runs the write in its stages): the holder takes the model's own scale.
            plan.afterImport = () =>
            {
                int before = outcome.warnings.Count;
                // The open scenes without unsaved changes now: the holder's save updates their instances, which leaves
                // them changed; they are saved after the levels above the holder are divided.
                var clean = OpenScenes().Where(s => !s.isDirty).Select(s => s.SessionId()).ToList();
                List<string> rescaled;
                try { Rescale(holder, outcome.warnings); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
                {
                    // The levels above the holder that set the model's scale again are divided all the same: right
                    // whatever becomes of the holder.
                    rescaled = RescaleAbove(modelPath, holder, outcome.warnings, clean);
                    outcome.rebound.AddRange(rescaled.Where(f => !outcome.rebound.Contains(f)).ToList());
                    // The FBX is written already: the bake is reported as failed, with what is left to do by hand.
                    outcome.refusal = $"the FBX is scaled by {holder.factor:0.####}, but '{holder.file}' could not be set back to the model's own scale ({ex.Message}): set its scale to ({holder.scale.x:G9}, {holder.scale.y:G9}, {holder.scale.z:G9}) by hand, and resize what it added"
                        + (rescaled.Count > 0 ? $"; the scale set again above it was divided by {holder.factor:0.####} in {string.Join(", ", rescaled)}" : "");
                    UvtLog.Error($"[FBX Rename] '{modelPath}': {outcome.refusal}");
                    return;
                }
                // The levels above the holder that set the model's scale again keep it, divided by the one baked.
                rescaled = RescaleAbove(modelPath, holder, outcome.warnings, clean);
                outcome.rebound.AddRange(rescaled.Prepend(holder.file).Where(f => !outcome.rebound.Contains(f)).ToList());
                foreach (string warning in outcome.warnings.Skip(before)) UvtLog.Warn($"[FBX Rename] '{modelPath}': {warning}");
                var imported = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var own = imported != null ? imported.transform.localScale : holder.scale;
                string holds = Vector3.Distance(holder.scale, own) <= 1e-5f * Math.Max(1, own.magnitude)
                    ? "its own scale" : $"({holder.scale.x:G6}, {holder.scale.y:G6}, {holder.scale.z:G6})";
                UvtLog.Info($"[FBX Rename] '{modelPath}': the scale {holder.factor:0.####} set in '{holder.bakedFrom}' baked in; '{holder.file}' holds it at {holds}"
                    + (rescaled.Count > 0 ? $"; the scale set again in {rescaled.Count} scene/prefab file(s) divided by it: {string.Join(", ", rescaled.Take(5))}" : ""));
            };
            return Run(plan, outcome);
        }

        // Where the model is held: the file that places it (a prefab asset or the instance's scene), the model's instance
        // root in it (by its path below the prefab's root; the scene object itself in a scene), the factor baked, the scale
        // the holder takes after the bake, and the file whose scale is baked (the holder's, or a level above it).
        sealed class Holder
        {
            internal string file;
            internal bool scene;
            internal GlobalObjectId sceneObject;
            internal string path;
            internal float factor;
            internal Vector3 scale;
            internal string bakedFrom;
        }

        // Where the instance holds the model scaled, or why it cannot be baked from there. The picked instance comes
        // through levels (the scene, the prefabs it nests, the prefab placing the model), and each may set the model's
        // scale again. The scale baked is the one set closest to the model, the level every use of the model's holder
        // shares; each level then holds its own scale divided by it (the holder its own scale where the baked one is
        // its), so every instance, at any level and in any file, shows the model as before.
        static string HolderOf(GameObject model, Transform instance, out Holder holder)
        {
            holder = null;
            if (instance == null) return "pick an instance of the model in a scene";
            if (model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0) return "the model has skinned meshes, whose bones and bind poses would need the scale too";
            // The instance and each prefab level it comes through, down to the model's root.
            var chain = new List<Transform> { instance };
            for (var at = PrefabUtility.GetCorrespondingObjectFromSource(instance); at != null; at = PrefabUtility.GetCorrespondingObjectFromSource(at))
                chain.Add(at);
            if (chain[chain.Count - 1] != model.transform) return "the picked object is not an instance of the model's root";
            var own = model.transform.localScale;
            if (Math.Abs(own.x) < 1e-9f || Math.Abs(own.y) < 1e-9f || Math.Abs(own.z) < 1e-9f) return "the model's root is scaled to zero in the FBX";
            var held = chain[chain.Count - 2];
            // The level closest to the model that sets a scale of its own.
            Transform setter = null;
            for (int i = chain.Count - 2; i >= 0 && setter == null; i--)
                if (Vector3.Distance(chain[i].localScale, own) > 1e-5f * Math.Max(1, own.magnitude)) setter = chain[i];
            if (setter == null) return "the model is shown at its own scale: nothing to bake";
            var scale = setter.localScale;
            float factor = scale.x / own.x;
            if (factor <= 0 || Math.Abs(scale.y / own.y - factor) > 1e-5f * factor || Math.Abs(scale.z / own.z - factor) > 1e-5f * factor)
                return $"'{FileOf(setter)}' scales the model ({scale.x:0.####}, {scale.y:0.####}, {scale.z:0.####}) differently along its axes or mirrored; only one scale for all three can be baked";
            if (Math.Abs(factor - 1) < 1e-6f) return "the model is shown at its own scale: nothing to bake";
            holder = new Holder { file = FileOf(held), scene = chain.Count == 2, factor = factor, scale = held.localScale / factor, bakedFrom = FileOf(setter) };
            if (setter == held) holder.scale = own;
            if (holder.scene) holder.sceneObject = GlobalObjectId.GetGlobalObjectIdSlow(held);
            else holder.path = CollisionHierarchyAnalyzer.RelativePath(held.root, held);
            return null;
        }

        // The IDs the checks of the files using the model look for: the model's root, its nodes, and every object of it but its meshes.
        sealed class ModelIds
        {
            internal string guid;
            internal List<long> root, nodes, everything;

            internal static ModelIds Of(string modelPath, GameObject model) => new ModelIds
            {
                guid = AssetDatabase.AssetPathToGUID(modelPath),
                root = Ids(new UnityEngine.Object[] { model.transform }),
                nodes = Ids(model.GetComponentsInChildren<Transform>(true).Where(t => t != model.transform).Cast<UnityEngine.Object>()),
                everything = Ids(model.GetComponentsInChildren<Transform>(true).SelectMany(t => Objects(t).Select(o => o.obj)).Where(o => !(o is Mesh))),
            };
        }

        // What the files that use the model say of it, worked out of the project's text files (no Unity object: a
        // staged bake reads it on a worker).
        sealed class UsersSay
        {
            internal List<string> users, placed, added, downstream;

            internal static UsersSay Read(Holder holder, ModelIds ids, string holderGuid, List<long> watched)
            {
                string file = holder.file;
                return new UsersSay
                {
                    users = FileIdRebind.DirectUsers(ids.guid).Where(f => f != file).ToList(),
                    placed = FileIdRebind.PlacementOverrides(ids.guid, ids.nodes),
                    added = FileIdRebind.AddedTo(ids.guid, ids.everything).Where(f => f != file).ToList(),
                    downstream = holder.scene || holderGuid == null ? new List<string>() : FileIdRebind.References(holderGuid, watched),
                };
            }
        }

        /// <summary>
        /// What a staged <see cref="BakeModelScale"/> of the instance reads ahead of its plan: the holder's file walked a
        /// few ms a step on the main thread (a level prefab holds tens of thousands of objects), then the scenes and prefabs
        /// that use the model read on a worker. The plan takes them while nothing changed since; else it reads them itself.
        /// </summary>
        internal static IAhead BakeModelScaleAhead(string modelPath, Transform instance) => new ModelScaleAhead(modelPath, instance);

        sealed class ModelScaleAhead : IAhead
        {
            readonly string modelPath;
            readonly Transform instance;
            Holder holder;
            ModelIds ids;
            HolderWalk walk;
            string holderGuid;
            int changes = -1;
            int version = -1;
            UsersSay say;

            internal ModelScaleAhead(string modelPath, Transform instance)
            {
                this.modelPath = modelPath;
                this.instance = instance;
            }

            public IEnumerator<float> Gather()
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                // Refused: the plan says why by itself.
                if (model == null || instance == null || HolderOf(model, instance, out holder) != null) yield break;
                int at = current?.changes ?? 0;
                ids = ModelIds.Of(modelPath, model);
                holderGuid = holder.scene ? null : AssetDatabase.AssetPathToGUID(holder.file);
                yield return 0.1f;
                walk = new HolderWalk(holder, model);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (walk.Step(clock, WalkStepSeconds))
                {
                    yield return 0.1f + 0.9f * walk.Progress;
                    clock.Restart();
                }
                if (current != null && current.changes == at) changes = at;
            }

            public void Scan(FileIdRebind.ProjectFiles files, System.Threading.CancellationToken token)
            {
                if (changes < 0 || files == null || !files.Covers(ids.guid) || (holderGuid != null && !files.Covers(holderGuid))) return;
                token.ThrowIfCancellationRequested();
                version = files.Version;
                say = UsersSay.Read(holder, ids, holderGuid, walk.watchedIds);
            }

            // What was read ahead for this plan, while no object changed and no user was saved since.
            internal static ModelScaleAhead For(string modelPath, Transform instance, Holder holder)
            {
                var project = current;
                if (!(project?.ahead is ModelScaleAhead ahead) || ahead.modelPath != modelPath || ahead.instance != instance) return null;
                if (ahead.holder == null || ahead.walk == null || ahead.changes < 0 || ahead.changes != project.changes) return null;
                if (ahead.holder.file != holder.file || ahead.holder.path != holder.path || ahead.holder.factor != holder.factor) return null;
                return ahead;
            }

            internal string HolderWhy => walk.why;

            internal List<long> Watched => walk.watchedIds;

            internal UsersSay Say => say != null && current?.files != null && current.files.Version == version ? say : null;
        }

        static string ModelScaleRefusal(Plan plan, Transform instance, out Holder holder, PlanTimings timings)
        {
            string why = HolderOf(plan.model, instance, out holder);
            if (why != null) return why;
            if (SidecarStore.KeptFor(SidecarStore.Load(plan.modelPath)) is string kept) return kept;
            timings.Lap("the holder and the sidecar");
            SaveAssets();
            timings.Lap("saving the assets");
            var ahead = ModelScaleAhead.For(plan.modelPath, instance, holder);
            string holderWhy;
            List<long> watched;
            if (ahead != null)
            {
                holderWhy = ahead.HolderWhy;
                watched = ahead.Watched;
            }
            else
            {
                // Nothing read ahead (a plan outside a staged change, or an object changed since): the holder in one walk.
                var walk = new HolderWalk(holder, plan.model);
                walk.Step(null, 0);
                holderWhy = walk.why;
                watched = walk.watchedIds;
            }
            timings.Lap(ahead != null ? "the holder (read ahead)" : "walking the holder");
            var said = ahead?.Say;
            var say = said ?? UsersSay.Read(holder, ModelIds.Of(plan.modelPath, plan.model),
                holder.scene ? null : AssetDatabase.AssetPathToGUID(holder.file), watched);
            timings.Lap(said != null ? "the files using the model (read ahead)" : "reading the files using the model");
            if (say.users.Count > 0)
                return $"{say.users.Count} other scene/prefab file(s) use the model or its meshes ({string.Join(", ", say.users.Take(3))}): it would grow there. Bake where it is used once";
            if (say.placed.Count > 0)
                return $"{say.placed.Count} scene/prefab file(s) place a node of the model themselves ({string.Join(", ", say.placed.Take(3))}): those values would not grow with it. Revert them first";
            if (say.added.Count > 0)
                return $"{say.added.Count} scene/prefab file(s) add to the model outside '{holder.file}' ({string.Join(", ", say.added.Take(3))}): what they add would not be resized. Remove those first";
            string foreign = ForeignMeshRefusal(instance, plan.modelPath);
            timings.Lap("meshes of other files");
            return foreign ?? holderWhy
                ?? (say.downstream.Count > 0
                    ? $"{say.downstream.Count} scene/prefab file(s) set or refer to what '{holder.file}' added to the model, or to the model's meshes there, ({string.Join(", ", say.downstream.Take(3))}): those values would not be resized. Revert them first"
                    : null);
        }

        // The picked instance shows what every level sets: a node of the model that shows or collides with a mesh
        // of another file would shrink with the instance while its mesh stays the size it is.
        static string ForeignMeshRefusal(Transform instance, string modelPath)
        {
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
            {
                // Only the model's own components: what a level added is resized with its object, or refused by the holder's check.
                bool Own(Component c) => AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(c)) == modelPath;
                var filter = t.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null && Own(filter)
                    && AssetDatabase.GetAssetPath(filter.sharedMesh) != modelPath)
                    return $"'{t.name}' shows the mesh '{filter.sharedMesh.name}' of another file, which would not grow with the model. Revert that override first";
                foreach (var collider in t.GetComponents<MeshCollider>())
                    if (collider.sharedMesh != null && Own(collider)
                        && AssetDatabase.GetAssetPath(collider.sharedMesh) != modelPath)
                        return $"'{t.name}' collides with the mesh '{collider.sharedMesh.name}' of another file, which would not grow with the model. Revert that override first";
            }
            return null;
        }

        // How long each check of a plan took on the main thread: logged when the plan held the editor longer than a step
        // should (the job's watchdog names the stage, this the check in it).
        sealed class PlanTimings
        {
            readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            readonly List<(string what, double ms)> laps = new List<(string, double)>();
            double last;
            readonly string what;

            internal PlanTimings(string what = "Bake Scale") { this.what = what; }

            internal void Lap(string what)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                laps.Add((what, now - last));
                last = now;
            }

            internal void Report(string modelPath)
            {
                if (clock.Elapsed.TotalMilliseconds < 50) return;
                UvtLog.Info($"[reStruct] {what} of '{System.IO.Path.GetFileName(modelPath)}': its checks took {clock.Elapsed.TotalMilliseconds:0} ms: "
                    + string.Join(", ", laps.Where(l => l.ms >= 1).OrderByDescending(l => l.ms).Select(l => $"{l.what} {l.ms:0} ms")));
            }
        }

        static List<long> Ids(IEnumerable<UnityEngine.Object> objects)
        {
            var ids = new List<long>();
            foreach (var obj in objects)
                if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids.Add(id);
            return ids;
        }

        static string FileOf(Transform t)
        {
            string path = AssetDatabase.GetAssetPath(t);
            return string.IsNullOrEmpty(path) ? t.gameObject.scene.path : path;
        }


        // The holder's file checked object by object, so a staged bake can stop between objects: the held instance must be
        // the model's only use in it (another would grow with the file, nothing set back), and what the holder added to it
        // must be resizable (a MeshCollider or MeshFilter with a mesh of its own would not grow). For a prefab it also
        // gathers the IDs of what the holder added and of the model's MeshFilters and MeshColliders there, which a scene or
        // prefab built on the holder must not set or refer to: those values would not be resized with them.
        // Walks the prefab asset as loaded, not its contents opened (a level prefab took seconds to open).
        sealed class HolderWalk
        {
            readonly Holder holder;
            readonly GameObject model;
            readonly string modelPath;
            readonly Transform root;
            // Each object to look at, with where it stands: outside the held instance, in it, or in an object the holder added to it.
            readonly Stack<(Transform t, int where)> pending = new Stack<(Transform, int)>();
            readonly List<Component> components = new List<Component>();
            int seen;
            internal string why;
            internal readonly List<long> watchedIds = new List<long>();

            const int Outside = 0, Inside = 1, InAdded = 2;

            internal HolderWalk(Holder holder, GameObject model)
            {
                this.holder = holder;
                this.model = model;
                modelPath = AssetDatabase.GetAssetPath(model);
                IEnumerable<GameObject> roots;
                if (holder.scene)
                {
                    root = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(holder.sceneObject) as Transform;
                    roots = root != null ? root.gameObject.scene.GetRootGameObjects() : Array.Empty<GameObject>();
                }
                else
                {
                    var asset = AssetDatabase.LoadAssetAtPath<GameObject>(holder.file);
                    root = asset != null ? CollisionHierarchyAnalyzer.Find(asset.transform, holder.path) : null;
                    roots = asset != null ? new[] { asset } : Array.Empty<GameObject>();
                }
                if (root == null)
                {
                    why = $"the scaled instance was not found again in '{holder.file}'";
                    return;
                }
                foreach (var r in roots) pending.Push((r.transform, Outside));
            }

            internal float Progress => seen == 0 ? 0f : Math.Min(0.99f, seen / (float)(seen + pending.Count + 1));

            // Walks until a refusal is found, the walk is over (false), or clock passed seconds (true: more to walk).
            // Without a clock it walks to the end.
            internal bool Step(System.Diagnostics.Stopwatch clock, double seconds)
            {
                while (pending.Count > 0 && why == null)
                {
                    var (t, where) = pending.Pop();
                    if (t == null) continue;
                    if (where == Outside && t == root) where = Inside;
                    else if (where == Inside && PrefabUtility.IsAddedGameObjectOverride(t.gameObject)) where = InAdded;
                    for (int c = t.childCount - 1; c >= 0; c--) pending.Push((t.GetChild(c), where));
                    why = where == Outside ? LookOutside(t) : LookInside(t, where == InAdded);
                    seen++;
                    if (clock != null && clock.Elapsed.TotalSeconds > seconds) return pending.Count > 0 && why == null;
                }
                return false;
            }

            bool ShowsModelMesh(Transform t)
            {
                var filter = t.GetComponent<MeshFilter>();
                return (filter != null && AssetDatabase.GetAssetPath(filter.sharedMesh) == modelPath)
                    || t.GetComponents<MeshCollider>().Any(c => AssetDatabase.GetAssetPath(c.sharedMesh) == modelPath);
            }

            string LookOutside(Transform t)
            {
                if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(t) == model.transform)
                    return $"'{holder.file}' holds the model a second time ('{t.name}'), which would grow with the file; bake where it is held once";
                if (ShowsModelMesh(t))
                    return $"'{t.name}' in '{holder.file}' shows a mesh of the model outside its instance; it would grow there";
                return null;
            }

            string LookInside(Transform t, bool added)
            {
                if (added && ShowsModelMesh(t))
                    return $"'{t.name}', added in '{holder.file}', shows a mesh of the model: it would grow twice (with the file and with its resized object)";
                t.GetComponents(components);
                foreach (var component in components)
                {
                    if (component == null) continue;
                    bool addedHere = !(component is Transform) && PrefabUtility.IsAddedComponentOverride(component);
                    if (component is MeshCollider collider && addedHere && collider.sharedMesh != null
                        && AssetDatabase.GetAssetPath(collider.sharedMesh) != modelPath)
                        return $"'{collider.name}' has a MeshCollider with the mesh '{collider.sharedMesh.name}', which is not the model's and would not grow";
                    // A MeshFilter the holder added on a node of the model shows its mesh in the node's space, which shrinks.
                    if (component is MeshFilter filter && addedHere && !added && filter.sharedMesh != null
                        && AssetDatabase.GetAssetPath(filter.sharedMesh) != modelPath)
                        return $"'{filter.name}' has a MeshFilter added in '{holder.file}' with the mesh '{filter.sharedMesh.name}', which is not the model's and would not grow";
                    if (holder.scene) continue;
                    if (added || addedHere
                        || ((component is MeshFilter || component is MeshCollider)
                            && AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(component)) == modelPath))
                        Watch(component);
                }
                if (added && !holder.scene) Watch(t.gameObject);
                return null;
            }

            void Watch(UnityEngine.Object obj)
            {
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) watchedIds.Add(id);
            }
        }

        // Runs edit on the holder's instance root of the model, with the root objects of the holder's file;
        // saves the holder when edit says it changed it.
        static void WithHolder(Holder holder, Func<Transform, GameObject[], bool> edit)
        {
            if (holder.scene)
            {
                // Found again by its ID: the reimport and the rebind may have reloaded the scene since the check.
                var held = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(holder.sceneObject) as Transform
                    ?? throw new InvalidOperationException($"the scaled instance was not found again in '{holder.file}'");
                if (edit(held, held.gameObject.scene.GetRootGameObjects()))
                {
                    EditorSceneManager.MarkSceneDirty(held.gameObject.scene);
                    FileBackup.Keep(held.gameObject.scene.path);
                    if (!EditorSceneManager.SaveScene(held.gameObject.scene))
                        throw new InvalidOperationException($"the scene '{holder.file}' could not be saved");
                }
                return;
            }
            var contents = PrefabUtility.LoadPrefabContents(holder.file);
            try
            {
                var root = CollisionHierarchyAnalyzer.Find(contents.transform, holder.path);
                if (root == null) throw new InvalidOperationException($"'{holder.path}' was not found in '{holder.file}'");
                if (edit(root, new[] { contents }))
                {
                    FileBackup.Keep(holder.file);
                    var asset = PrefabUtility.SaveAsPrefabAsset(contents, holder.file, out bool saved);
                    FileIdRebind.ReferenceIndex.Saved();
                    if (asset == null || !saved) throw new InvalidOperationException($"the prefab '{holder.file}' could not be saved");
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        // The holder holds the model at its own scale; what it added grows by the factor, standing where it stood.
        static void Rescale(Holder holder, List<string> warnings)
        {
            float k = holder.factor;
            WithHolder(holder, (root, _) =>
            {
                if (holder.scene) Undo.RecordObject(root, "Bake Scale");
                root.localScale = holder.scale;
                // The instance's scale is an override of the model's: recorded, or the reload would bring the old one back.
                PrefabUtility.RecordPrefabInstancePropertyModifications(root);
                RescaleBelow(root, k, warnings, holder.scene);
                return true;
            });
        }

        // Every scale of the model's root that a scene or prefab built on the holder sets again (the picked scene, a
        // prefab nesting the holder's, a variant, another scene) divided by the factor: the model grew by it. The size
        // such a file sets on a LODGroup of the model is multiplied by it: a length in the model's own space. A file not
        // open is rewritten in its text, whole or not at all, and imported; an open scene is changed on its objects with
        // Undo and saved, so it is not reloaded and keeps its undo history.
        static List<string> RescaleAbove(string modelPath, Holder holder, List<string> warnings, ICollection<int> clean)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (model == null || holder.scene) return new List<string>();
            var open = OpenScenes();
            var skip = new HashSet<string>(open.Select(s => s.path), StringComparer.OrdinalIgnoreCase) { holder.file };
            string guid = AssetDatabase.AssetPathToGUID(modelPath);
            var written = FileIdRebind.DivideScaleOverrides(guid, Ids(new UnityEngine.Object[] { model.transform }), holder.factor, skip, warnings);
            var groups = Ids(model.GetComponentsInChildren<LODGroup>(true));
            if (groups.Count > 0) written = written.Union(FileIdRebind.GrowLodGroupOverrides(guid, groups, holder.factor, skip, warnings)).ToList();
            ImportRewritten(written, warnings);
            foreach (var scene in open)
            {
                bool changed = RescaleInScene(scene, model.transform, holder.factor);
                // A scene clean before the bake and changed by it alone (its instances updated by the holder's save) is saved too.
                if (!changed && !(scene.isDirty && clean.Contains(scene.SessionId()))) continue;
                EditorSceneManager.MarkSceneDirty(scene);
                FileBackup.Keep(scene.path);
                if (!EditorSceneManager.SaveScene(scene))
                    warnings.Add($"the scene '{scene.path}' could not be saved: save it, or its instances show the model grown by {holder.factor:0.####}");
                else if (changed) written.Add(scene.path);
            }
            return written;
        }

        // The scenes open with a file of their own.
        static List<Scene> OpenScenes()
        {
            var open = new List<Scene>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && !string.IsNullOrEmpty(scene.path)) open.Add(scene);
            }
            return open;
        }

        // In an open scene, each instance of the model whose scale, or the size of whose own LODGroup, the scene sets itself;
        // answers whether one changed.
        static bool RescaleInScene(Scene scene, Transform modelRoot, float factor)
        {
            bool changed = false;
            string modelPath = AssetDatabase.GetAssetPath(modelRoot);
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!PrefabUtility.IsPartOfPrefabInstance(t) || PrefabUtility.GetCorrespondingObjectFromOriginalSource(t) != modelRoot) continue;
                    changed |= DivideSetScale(t, factor);
                    foreach (var group in t.GetComponentsInChildren<LODGroup>(true))
                        if (AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(group)) == modelPath)
                            changed |= GrowSetSize(group, factor, true);
                }
            return changed;
        }

        // The properties of an instance's component that the file holding the instance sets itself.
        static HashSet<string> SetHere(Component component)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(component);
            var mods = PrefabUtility.GetPropertyModifications(component.gameObject);
            return source == null || mods == null ? new HashSet<string>()
                : new HashSet<string>(mods.Where(m => m.target == source).Select(m => m.propertyPath));
        }

        // The scale divided by the factor on the axes set here (the others follow the prefab, set already); whether one is.
        static bool DivideSetScale(Transform t, float factor)
        {
            var set = SetHere(t);
            bool x = set.Contains("m_LocalScale.x"), y = set.Contains("m_LocalScale.y"), z = set.Contains("m_LocalScale.z");
            if (!(x || y || z)) return false;
            Undo.RecordObject(t, "Bake Scale");
            var scale = t.localScale;
            t.localScale = new Vector3(x ? scale.x / factor : scale.x, y ? scale.y / factor : scale.y, z ? scale.z / factor : scale.z);
            PrefabUtility.RecordPrefabInstancePropertyModifications(t);
            return true;
        }

        // The size and the reference point of a LODGroup that comes from the model: what is set here stays as it was over
        // the import and grows by the factor, the rest is the import's, which grew with the file; whether anything is set.
        static bool GrowSetSize(LODGroup group, float factor, bool undo)
        {
            var set = SetHere(group);
            bool size = set.Contains("m_Size");
            bool x = set.Contains("m_LocalReferencePoint.x"), y = set.Contains("m_LocalReferencePoint.y"), z = set.Contains("m_LocalReferencePoint.z");
            if (!(size || x || y || z)) return false;
            if (undo) Undo.RecordObject(group, "Bake Scale");
            if (size) group.size *= factor;
            var point = group.localReferencePoint;
            group.localReferencePoint = new Vector3(x ? point.x * factor : point.x, y ? point.y * factor : point.y, z ? point.z * factor : point.z);
            PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            return true;
        }

        static void RescaleBelow(Transform node, float k, List<string> warnings, bool undo)
        {
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null || component is Transform) continue;
                if (PrefabUtility.IsAddedComponentOverride(component)) RescaleComponent(component, k, warnings, undo);
                else if (component is LODGroup group) GrowSetSize(group, k, undo);
            }
            foreach (Transform child in node)
            {
                if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject))
                {
                    // An added object stands in its parent's space, which shrinks by the factor: it grows back, its children with it.
                    if (undo) Undo.RecordObject(child, "Bake Scale");
                    child.localPosition *= k;
                    child.localScale *= k;
                    // An added prefab instance keeps its values as overrides: recorded, or the reload would bring the old ones back.
                    if (PrefabUtility.IsPartOfPrefabInstance(child)) PrefabUtility.RecordPrefabInstancePropertyModifications(child);
                    continue;
                }
                RescaleBelow(child, k, warnings, undo);
            }
        }

        static void RescaleComponent(Component component, float k, List<string> warnings, bool undo)
        {
            if (undo) Undo.RecordObject(component, "Bake Scale");
            switch (component)
            {
                case BoxCollider box: box.center *= k; box.size *= k; break;
                case SphereCollider sphere: sphere.center *= k; sphere.radius *= k; break;
                case CapsuleCollider capsule: capsule.center *= k; capsule.radius *= k; capsule.height *= k; break;
                case LODGroup group: group.localReferencePoint *= k; group.size *= k; break;
                case MeshCollider _: break; // the model's own mesh, which grows with the file
                default:
                    warnings.Add($"'{component.name}': its {component.GetType().Name} keeps its values; check any size or distance in it");
                    break;
            }
        }

        // Every node's translation below the root and every mesh's points grow by the plan's factor: the model as it
        // was, scaled about its root. One factor for all three axes commutes with every turn and scale in between.
        static void ScaleModel(FbxNode root, Plan plan)
        {
            double k = plan.modelScale;
            const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
            var meshes = new HashSet<FbxMesh>();
            // The import's root is the model's root object: its own translation is where the model stands, kept;
            // its mesh and everything below grow.
            var pending = new Stack<FbxNode>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                string name = node.GetName();
                if (!Zero(node.GetRotationOffset(pivot)) || !Zero(node.GetRotationPivot(pivot)) || !Zero(node.GetScalingOffset(pivot)) || !Zero(node.GetScalingPivot(pivot)))
                    throw new FbxStructureRefusalException($"'{name}' has pivots or offsets, which the scale would move");
                if (FbxStructureEdit.HasTransformCurves(node))
                    throw new FbxStructureRefusalException($"'{name}' has transform curves, whose positions would not grow");
                if (node != root)
                {
                    var t = node.LclTranslation.Get();
                    node.LclTranslation.Set(new FbxDouble3(t.X * k, t.Y * k, t.Z * k));
                }
                var g = node.GetGeometricTranslation(pivot);
                node.SetGeometricTranslation(pivot, new FbxVector4(g.X * k, g.Y * k, g.Z * k, g.W));
                var mesh = node.GetMesh();
                if (mesh != null && meshes.Add(mesh))
                {
                    if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed");
                    for (int i = 0; i < mesh.GetControlPointsCount(); i++)
                    {
                        var p = mesh.GetControlPointAt(i);
                        mesh.SetControlPointAt(new FbxVector4(p.X * k, p.Y * k, p.Z * k, p.W), i);
                    }
                }
                for (int i = 0; i < node.GetChildCount(); i++) pending.Push(node.GetChild(i));
            }
            plan.removedWords = $"the model scaled by {k:0.####} in the file";
        }

        static bool Zero(FbxVector4 v) => Math.Abs(v.X) < 1e-12 && Math.Abs(v.Y) < 1e-12 && Math.Abs(v.Z) < 1e-12;
    }
}
#endif
