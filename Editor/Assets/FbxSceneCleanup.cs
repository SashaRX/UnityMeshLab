// FbxSceneCleanup.cs — the scene of a model's FBX cleaned of what a game model does not take:
// cameras and lights, hidden objects, empty dummies, animation takes, and the media the file
// carries inside it (embedded textures). Prepare's Fix step makes it (the recipe's Scene Cleanup).
//
// The edit is made on the file's own records (FbxPolygonSplitFile.ApplyScene): nothing is
// re-exported, every record that stays is copied byte for byte, so the meshes keep their
// polygons and values and the objects that stay keep their places, and so their IDs in Unity
// (an object's ID comes from its place in the hierarchy). An object goes with everything under
// it, and only when all of that goes too; it stays, and the report says why, when:
// - an animation that stays in the file moves it or changes its camera or light (its curves would go with it);
// - a skin is bound to it or a bind pose holds it (a bone), or another object of the file uses it;
// - a scene or a prefab saved as text refers to it, overrides it or adds to it (FileIdRebind),
//   a file saved as binary uses the model (it cannot be read), or an open scene is unsaved;
// - its going would leave a single object at the top of the file, which Unity would then make
//   the model's root (every object's ID would change), or none at all.
// The animation stays while a saved file refers to one of the model's clips, or while a file saved
// as binary uses the model. An embedded medium loses its content only when its map stands as a
// file with the embedded image's very bytes where the FBX names it or beside the model: it keeps its
// file name, and a material that used it finds the map there; a map found nowhere stays embedded, as
// its only copy.
// The write is planned again on the main thread once the edit is staged (the project and the open
// scenes as they are then), and it takes the model's place only over the bytes the plan was read
// from, with every map that stands for a removed image still holding that image's bytes.
// Only a binary FBX is read; an ASCII one is left as it is.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>What <see cref="FbxSceneCleanup"/> takes out of a model's FBX.</summary>
    [Flags]
    internal enum FbxSceneFaults
    {
        None = 0,
        /// <summary>Cameras and lights, with nothing under them that stays.</summary>
        CamerasAndLights = 1,
        /// <summary>Objects the file hides (Visibility 0 or Show off), with everything under them.</summary>
        HiddenObjects = 2,
        /// <summary>Dummies (Nulls) with nothing under them that stays.</summary>
        EmptyDummies = 4,
        /// <summary>The animation takes, with their layers and curves.</summary>
        Animation = 8,
        /// <summary>The content of the media the file carries inside it; their file names stay.</summary>
        EmbeddedMedia = 16,
        All = CamerasAndLights | HiddenObjects | EmptyDummies | Animation | EmbeddedMedia,
    }

    /// <summary>A scene cleanup worked out: the edit, what it takes out and what it leaves, with the reasons.</summary>
    internal sealed class FbxScenePlan
    {
        public readonly FbxSceneEdit edit = new FbxSceneEdit();
        /// <summary>What goes: the subject, the check and the words.</summary>
        public readonly List<(string subject, string check, string message)> removed = new List<(string, string, string)>();
        /// <summary>What stays although its check would take it out, and why.</summary>
        public readonly List<(string subject, string check, string message)> kept = new List<(string, string, string)>();
        /// <summary>Why the file is not cleaned at all; null when it may be.</summary>
        public string refusal;
        /// <summary>The file as its scene was read (<see cref="FbxSceneGraph.source"/>); the write refuses a file changed since.</summary>
        public (long length, long written) source;
        /// <summary>The SHA-256 of the bytes the scene was read from (<see cref="FbxSceneGraph.contentHash"/>); null when unknown.</summary>
        public byte[] sourceHash;
        /// <summary>The scene the plan was made of and what it was asked to take out: the write plans again from them.</summary>
        public FbxSceneGraph graph;
        public FbxSceneFaults faults;
        public bool Changes => refusal == null && edit.Changes;
    }

    internal static class FbxSceneCleanup
    {
        internal const string CamerasCheck = "Cameras and lights";
        internal const string HiddenCheck = "Hidden objects";
        internal const string DummiesCheck = "Empty dummies";
        internal const string AnimationCheck = "Animation";
        internal const string MediaCheck = "Embedded media";

        static FbxSceneFaults FaultOf(FbxSceneNode node, FbxSceneFaults faults)
        {
            if ((faults & FbxSceneFaults.CamerasAndLights) != 0 && node.IsCameraOrLight) return FbxSceneFaults.CamerasAndLights;
            if ((faults & FbxSceneFaults.HiddenObjects) != 0 && node.hidden) return FbxSceneFaults.HiddenObjects;
            if ((faults & FbxSceneFaults.EmptyDummies) != 0 && node.IsDummy) return FbxSceneFaults.EmptyDummies;
            return FbxSceneFaults.None;
        }

        static string CheckOf(FbxSceneFaults fault)
            => fault == FbxSceneFaults.CamerasAndLights ? CamerasCheck : fault == FbxSceneFaults.HiddenObjects ? HiddenCheck : DummiesCheck;

        /// <summary>
        /// The cleanup of <paramref name="graph"/> for <paramref name="faults"/>. Pure: safe on a worker.
        /// <paramref name="keep"/> says why an object about to go (with everything under it) must stay, null when it may go;
        /// <paramref name="topCollapses"/>: one object left at the top of the file would become the model's root
        /// (the importer's Preserve Hierarchy off); <paramref name="animationKeep"/> says why the animation must stay.
        /// <paramref name="model"/> names the file in the words.
        /// </summary>
        internal static FbxScenePlan Plan(FbxSceneGraph graph, FbxSceneFaults faults, string model,
            Func<FbxSceneNode, string> keep = null, bool topCollapses = true, string animationKeep = null,
            Func<FbxSceneMedium, string> mediaKeep = null)
        {
            var plan = new FbxScenePlan();
            // What moves in an animation goes only together with the animation.
            bool keepAnimation = (faults & FbxSceneFaults.Animation) == 0 || graph.animationStacks == 0 || animationKeep != null;
            var blocked = new Dictionary<long, string>();
            var asked = new HashSet<long>();
            HashSet<long> going;
            while (true)
            {
                going = new HashSet<long>(graph.nodes.Where(n => FaultOf(n, faults) != FbxSceneFaults.None
                    && !(keepAnimation && n.animated) && !n.bound && !n.usedElsewhere && !blocked.ContainsKey(n.id)).Select(n => n.id));
                // An object goes only with everything under it, and only when every object that uses it goes too.
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    foreach (var node in graph.nodes)
                    {
                        if (!going.Contains(node.id)) continue;
                        if (node.children.All(going.Contains) && node.users.All(u => u == node.id || going.Contains(u))) continue;
                        going.Remove(node.id);
                        changed = true;
                    }
                }
                bool again = false;
                if (keep != null)
                    foreach (var node in graph.nodes)
                    {
                        if (!going.Contains(node.id) || (node.parent != 0 && going.Contains(node.parent)) || !asked.Add(node.id)) continue;
                        string reason = keep(node);
                        if (reason == null) continue;
                        blocked[node.id] = reason;
                        again = true;
                    }
                if (again) continue;
                var tops = graph.nodes.Where(n => n.parent == 0).ToList();
                int left = tops.Count(t => !going.Contains(t.id));
                if (tops.Any(t => going.Contains(t.id)) && (left == 0 || (topCollapses && tops.Count > 1 && left == 1)))
                {
                    string reason = left == 0 ? "nothing would be left in the file"
                        : "one object would be left at the top of the file, and Unity would make it the model's root: the ID of every object would change";
                    foreach (var top in tops.Where(t => going.Contains(t.id))) blocked[top.id] = reason;
                    continue;
                }
                break;
            }

            foreach (var node in graph.nodes)
            {
                var fault = FaultOf(node, faults);
                if (fault == FbxSceneFaults.None) continue;
                string subject = $"'{node.name}'";
                if (going.Contains(node.id))
                {
                    if (node.parent != 0 && going.Contains(node.parent)) continue;
                    plan.edit.models.UnionWith(graph.Subtree(node).Select(n => n.id));
                    int under = graph.Subtree(node).Count() - 1;
                    plan.removed.Add((subject, CheckOf(fault),
                        "removed" + (under > 0 ? $" with the {MeshValidation.Plural(under, "object", "objects")} under it" : "") + $", from '{model}'"));
                    continue;
                }
                string why = blocked.TryGetValue(node.id, out string reason) ? reason : WhyItStays(node, fault, going, keepAnimation);
                if (why != null) plan.kept.Add((subject, CheckOf(fault), "left in the file: " + why));
            }

            if ((faults & FbxSceneFaults.Animation) != 0 && graph.animationStacks > 0)
            {
                string takes = MeshValidation.Plural(graph.animationStacks, "animation take", "animation takes");
                if (animationKeep != null) plan.kept.Add(($"'{model}'", AnimationCheck, $"{takes} left in the file: {animationKeep}"));
                else
                {
                    plan.edit.animation = true;
                    plan.removed.Add(($"'{model}'", AnimationCheck,
                        $"{takes} removed ({MeshValidation.Plural(graph.animationCurves, "curve", "curves")})"));
                }
            }
            if ((faults & FbxSceneFaults.EmbeddedMedia) != 0)
                foreach (var medium in graph.embedded)
                {
                    string why = mediaKeep?.Invoke(medium);
                    if (why != null)
                    {
                        plan.kept.Add(($"'{medium.name}'", MediaCheck, $"left embedded in '{model}': {why}"));
                        continue;
                    }
                    plan.edit.media.Add(medium.id);
                    plan.removed.Add(($"'{medium.name}'", MediaCheck,
                        $"the copy embedded in '{model}' removed; a material that used it finds the map as a file"));
                }
            return plan;
        }

        // Why an object that a check would take out stays; null when there is nothing to say.
        static string WhyItStays(FbxSceneNode node, FbxSceneFaults fault, HashSet<long> going, bool keepAnimation)
        {
            if (keepAnimation && node.animated) return "an animation that stays in the file moves it";
            if (node.bound) return "a skin is bound to it, or a bind pose holds it";
            if (node.usedElsewhere) return "another object of the file uses it";
            if (node.users.Any(u => u != node.id && !going.Contains(u))) return "an object that stays uses it (a constraint, a look-at target)";
            // A dummy holding what stays is no empty dummy.
            if (fault == FbxSceneFaults.EmptyDummies) return null;
            return fault == FbxSceneFaults.HiddenObjects ? "objects that are shown are under it: hide them too, or show it" : "objects that stay are under it";
        }

        /// <summary>The scene of the FBX at <paramref name="fullPath"/>; null for an ASCII FBX. Pure: safe on a worker.</summary>
        internal static FbxSceneGraph Read(string fullPath)
        {
            if (!FbxPolygonSplitFile.IsBinaryFbx(fullPath)) return null;
            var graph = FbxPolygonSplitFile.ReadScene(fullPath);
            // The embedded images' copies on disk compared here, off the main thread.
            string folder = Path.GetDirectoryName(fullPath);
            foreach (var medium in graph.embedded)
            {
                // Stamped before the compare: a change while it reads shows as a changed stamp.
                var stamp = MapStamps(medium, folder);
                medium.mapFile = MapFile(medium, folder);
                if (medium.mapFile != null && stamp.TryGetValue(medium.mapFile, out var before)) medium.mapStamp = before;
                else medium.mapFile = null;
            }
            return graph;
        }

        /// <summary>
        /// The cleanup of the model at <paramref name="assetPath"/>, whose scene is <paramref name="graph"/> (null: the file
        /// is ASCII), with what Unity and the project hold of it (references, the importer, open scenes). Main thread.
        /// <paramref name="saveFirst"/> (an Apply) saves the project's changed assets first, so what an unsaved asset now
        /// refers to is read from its file too; a preview saves nothing and may miss such a use.
        /// </summary>
        internal static FbxScenePlan PlanFor(string assetPath, FbxSceneGraph graph, FbxSceneFaults faults, bool saveFirst = false)
        {
            if (graph != null && saveFirst) AssetDatabase.SaveAssets();
            if (graph == null)
                return new FbxScenePlan { refusal = $"'{assetPath}' is an ASCII FBX: its scene is cleaned only in a binary one" };
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
            string full = AssetFilePath.Physical(assetPath);
            string refusal = FbxGeometryCleanup.ReadOnlyReason(assetPath, package?.source,
                File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0);
            var plan = Plan(graph, faults, assetPath, UnityKeep(assetPath, graph, faults),
                !((AssetImporter.GetAtPath(assetPath) as ModelImporter)?.preserveHierarchy ?? false),
                (faults & FbxSceneFaults.Animation) != 0 && graph.animationStacks > 0 ? AnimationKeep(assetPath) : null,
                medium => MediaKeep(assetPath, medium));
            if (refusal != null && plan.edit.Changes) plan.refusal = refusal;
            plan.source = graph.source;
            plan.sourceHash = graph.contentHash;
            plan.graph = graph;
            plan.faults = faults;
            return plan;
        }

        /// <summary>
        /// The names of the model's meshes <paramref name="plan"/> takes out with their objects, as the model is imported now:
        /// every mesh an object it takes out (or one under it) shows or collides with, but none an object that stays shows
        /// too. A path that names several objects (siblings of one name) is not counted: which of them goes cannot be told.
        /// What a Preview leaves out of the mesh fixes, as Apply finds after its write. Main thread.
        /// </summary>
        internal static HashSet<string> MeshesTakenOut(string assetPath, FbxScenePlan plan)
        {
            var gone = new HashSet<string>(StringComparer.Ordinal);
            if (plan?.graph == null || !plan.Changes || plan.edit.models.Count == 0) return gone;
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (root == null) return gone;
            bool collapsed = Collapsed(assetPath, plan.graph);
            var going = new HashSet<Transform>();
            foreach (var node in plan.graph.nodes)
            {
                if (!plan.edit.models.Contains(node.id) || (node.parent != 0 && plan.edit.models.Contains(node.parent))) continue;
                var tops = Transforms(root, plan.graph.PathOf(node), collapsed);
                if (tops.Count == 1) going.UnionWith(tops[0].GetComponentsInChildren<Transform>(true));
            }
            var kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                foreach (var mesh in MeshesOf(t))
                    (going.Contains(t) ? gone : kept).Add(mesh.name);
            gone.ExceptWith(kept);
            return gone;
        }

        static IEnumerable<Mesh> MeshesOf(Transform t)
        {
            if (t.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null) yield return filter.sharedMesh;
            if (t.TryGetComponent<SkinnedMeshRenderer>(out var skinned) && skinned.sharedMesh != null) yield return skinned.sharedMesh;
            foreach (var collider in t.GetComponents<MeshCollider>())
                if (collider.sharedMesh != null) yield return collider.sharedMesh;
        }

        // Whether Unity makes the file's one top object the model's root (Preserve Hierarchy off): its path then starts
        // below it.
        static bool Collapsed(string assetPath, FbxSceneGraph graph)
            => !((AssetImporter.GetAtPath(assetPath) as ModelImporter)?.preserveHierarchy ?? false) && graph.nodes.Count(n => n.parent == 0) == 1;

        // Why an object of the model must stay: what the project or the editor holds of it or under it.
        static Func<FbxSceneNode, string> UnityKeep(string assetPath, FbxSceneGraph graph, FbxSceneFaults faults)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (root == null) return _ => "the model is not imported, so what refers to its objects cannot be read";
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            bool collapsed = Collapsed(assetPath, graph);
            List<string> binary = null;
            bool? anyReference = null;
            string unsaved = null;
            bool unsavedRead = false, sidecarRead = false;
            Uv2DataAsset sidecar = null;
            return node =>
            {
                if (!unsavedRead) { unsaved = UnsavedSceneUsing(assetPath); unsavedRead = true; }
                if (unsaved != null) return $"the open scene '{unsaved}' has unsaved changes and holds the model or shows one of its meshes or materials: save it first";
                binary ??= FileIdRebind.BinaryDependents(assetPath);
                if (binary.Count > 0)
                    return $"{binary.Count} file(s) saved as binary use the model ({string.Join(", ", binary.Take(3))}), and what they refer to cannot be read";
                if (!sidecarRead) { sidecar = SidecarStore.Load(assetPath); sidecarRead = true; }
                if (sidecar != null)
                {
                    var meshes = new HashSet<string>(Transforms(root, graph.PathOf(node), collapsed)
                        .SelectMany(t => t.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh)
                            .Concat(t.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r => r.sharedMesh)))
                        .Where(m => m != null).Select(m => m.name), StringComparer.Ordinal);
                    if (SidecarStore.KeptFor(sidecar, meshes) is string kept) return kept;
                }
                // One look over the project for every object a check would take out; only when one is used, a look per object.
                anyReference ??= FileIdRebind.References(guid, graph.nodes.Where(n => FaultOf(n, faults) != FbxSceneFaults.None)
                    .SelectMany(n => Ids(Transforms(root, graph.PathOf(n), collapsed), guid))).Count > 0;
                if (anyReference == false) return null;
                var ids = Ids(Transforms(root, graph.PathOf(node), collapsed), guid).ToList();
                if (ids.Count == 0) return null;
                var files = FileIdRebind.References(guid, ids);
                return files.Count == 0 ? null
                    : $"{files.Count} scene/prefab file(s) refer to it or to what is under it, override it or add to it ({string.Join(", ", files.Take(3))})";
            };
        }

        // An open scene (or the prefab being edited) with unsaved changes that uses the model: an instance of it or of an
        // asset using it, or a component referring to one of its meshes, materials or other objects (the node rename's
        // scene walk, every serialized reference): what it does with them is in no file yet.
        static string UnsavedSceneUsing(string assetPath)
        {
            // Read ahead a few ms a step (ReadScenesAhead) and still standing: no object changed, the same scenes unsaved.
            if (string.Equals(ahead.assetPath, assetPath, StringComparison.Ordinal) && ahead.changes == objectChanges
                && ahead.unsaved == UnsavedSet())
                return ahead.scene;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var scene = UnsavedScenes().FirstOrDefault(s => FbxNodeRename.SceneUses(s, assetPath));
#else
            // Without the FBX package there is no scene walk: any unsaved scene may use the model.
            var scene = UnsavedScenes().FirstOrDefault();
#endif
            if (!scene.IsValid()) return null;
            return string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;
        }

        // What the open scenes with unsaved changes were read to hold, ahead of a plan: the model's path, the scene that
        // uses it (null: none does), the object changes counted then and the unsaved scenes then.
        static (string assetPath, string scene, int changes, string unsaved) ahead;
        // The editor's object changes counted since the first read ahead (an instance dragged in, a mesh put on a filter).
        static int objectChanges;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        static bool watching;

        static void ObjectsChanged(ref ObjectChangeEventStream stream) => objectChanges++;
#endif

        static string UnsavedSet() => string.Join(",", UnsavedScenes().Select(s => s.handle));

        static string NameOf(Scene scene) => string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;

        /// <summary>
        /// The open scenes with unsaved changes (and the prefab being edited) read for the model at
        /// <paramref name="assetPath"/> a few ms a step (FbxNodeRename's scene walk), so the plan that follows in the same
        /// step finds the answer instead of walking every scene in one call. The answer holds only while no object changes
        /// and the same scenes stand unsaved; an object changed during the read leaves no answer, and the plan walks the
        /// scenes itself. Main thread, inside a job's sliced step.
        /// </summary>
        internal static IEnumerator<float> ReadScenesAhead(string assetPath)
        {
            ahead = default;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!watching)
            {
                watching = true;
                ObjectChangeEvents.changesPublished += ObjectsChanged;
            }
            int before = objectChanges;
            string unsaved = UnsavedSet();
            var scenes = UnsavedScenes().ToList();
            string found = null;
            for (int i = 0; i < scenes.Count && found == null; i++)
            {
                bool? holds = null;
                using var walk = FbxNodeRename.SceneUsesSteps(scenes[i], assetPath, h => holds = h);
                while (true)
                {
                    // Never resumed after an edit: the walk can hold a SerializedObject between slices.
                    if (objectChanges != before) yield break;
                    if (!walk.MoveNext()) break;
                    yield return (i + walk.Current) / scenes.Count;
                }
                // A scene gone meanwhile counts as one that uses the model; the unsaved set below drops the answer anyway.
                if (holds != false) found = NameOf(scenes[i]);
            }
            if (objectChanges == before && UnsavedSet() == unsaved) ahead = (assetPath, found, before, unsaved);
#else
            yield break;
#endif
        }

        // The open scenes and the prefab being edited that have unsaved changes.
        static IEnumerable<Scene> UnsavedScenes()
        {
            var scenes = new List<Scene>();
            for (int i = 0; i < SceneManager.sceneCount; i++) scenes.Add(SceneManager.GetSceneAt(i));
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) scenes.Add(stage.scene);
            return scenes.Where(scene => scene.isLoaded && scene.isDirty);
        }

        // An open scene or the prefab being edited, with unsaved changes, whose Animation or Animator components play one
        // of the model's clips.
        static string UnsavedSceneUsingClips(string assetPath)
        {
            var clips = new HashSet<AnimationClip>(AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<AnimationClip>());
            if (clips.Count == 0) return null;
            foreach (var scene in UnsavedScenes())
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var animation in root.GetComponentsInChildren<Animation>(true))
                        if (clips.Contains(animation.clip) || AnimationUtility.GetAnimationClips(animation.gameObject).Any(clips.Contains))
                            return string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;
                    foreach (var animator in root.GetComponentsInChildren<Animator>(true))
                        if (animator.runtimeAnimatorController != null && animator.runtimeAnimatorController.animationClips.Any(clips.Contains))
                            return string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;
                }
            }
            return null;
        }

        // The model's objects at a path of the file's names: under the model's root, or the root itself where the file's
        // one object at the top is the root. Every object of that name where several share it.
        internal static List<Transform> Transforms(GameObject root, List<string> path, bool collapsed)
        {
            var level = new List<Transform> { root.transform };
            for (int i = collapsed ? 1 : 0; i < path.Count; i++)
                level = level.SelectMany(t => t.Cast<Transform>().Where(c => c.name == path[i])).ToList();
            return level;
        }

        // The IDs of the objects, everything under them, their components, and the meshes, the model's own materials and
        // its textures they show (a material only they hold in the file goes with them, and the textures under it).
        static IEnumerable<long> Ids(IEnumerable<Transform> tops, string modelGuid)
        {
            foreach (var top in tops)
                foreach (var t in top.GetComponentsInChildren<Transform>(true))
                {
                    var objects = new List<Object> { t.gameObject };
                    objects.AddRange(t.GetComponents<Component>());
                    if (t.TryGetComponent<MeshFilter>(out var filter)) objects.Add(filter.sharedMesh);
                    if (t.TryGetComponent<SkinnedMeshRenderer>(out var skinned)) objects.Add(skinned.sharedMesh);
                    if (t.TryGetComponent<Renderer>(out var renderer))
                        foreach (var material in renderer.sharedMaterials)
                        {
                            if (material == null) continue;
                            objects.Add(material);
                            // The textures the model made of the file's embedded images go with the material records too.
                            foreach (string property in material.GetTexturePropertyNames())
                                if (material.GetTexture(property) is Texture texture) objects.Add(texture);
                        }
                    foreach (var obj in objects)
                        if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string owner, out long id) && owner == modelGuid) yield return id;
                }
        }

        /// <summary>Whether a medium's map stands as a file with the embedded image's bytes: where the FBX names it
        /// relative to the model, or beside it.</summary>
        internal static bool MapFound(FbxSceneMedium medium, string modelFolder) => MapFile(medium, modelFolder) != null;

        /// <summary>The first file where the FBX names the medium's map relative to the model, or beside it, that holds the
        /// embedded image byte for byte (a map of that name with other pixels is no copy of it, and an image whose bytes
        /// were not hashed has none); null when none does. Reads the files: on a worker where it can be.</summary>
        internal static string MapFile(FbxSceneMedium medium, string modelFolder)
        {
            foreach (string path in MapCandidates(medium, modelFolder))
            {
                try
                {
                    if (HoldsImage(path, medium)) return path;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException) { /* an unreadable or malformed path is no candidate */ }
            }
            return null;
        }

        // Whether the file at path holds the embedded image byte for byte. A medium whose image was not hashed (its bytes
        // unknown) has no copy: a file of its name alone is no proof, and the embedded image stays.
        static bool HoldsImage(string path, FbxSceneMedium medium)
        {
            if (medium.contentHash == null || !File.Exists(path) || new FileInfo(path).Length != medium.contentLength) return false;
            return FbxPolygonSplitFile.ContentHashOf(path).SequenceEqual(medium.contentHash);
        }

        static Dictionary<string, (long, long)> MapStamps(FbxSceneMedium medium, string modelFolder)
        {
            var stamps = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in MapCandidates(medium, modelFolder))
                try { stamps[path] = FbxPolygonSplitFile.SourceFingerprint(path); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException) { /* an unreadable or malformed path is no candidate */ }
            return stamps;
        }

        static List<string> MapCandidates(FbxSceneMedium medium, string modelFolder)
        {
            string Local(string name) => string.IsNullOrEmpty(name) ? null : name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            string relative = Local(medium.relative);
            var candidates = new List<string>();
            try
            {
                // Not the absolute path the FBX keeps: a file outside the project is no map Unity finds.
                if (relative != null && !Path.IsPathRooted(relative)) candidates.Add(Path.GetFullPath(Path.Combine(modelFolder, relative)));
                if (!string.IsNullOrEmpty(medium.name)) candidates.Add(Path.Combine(modelFolder, medium.name));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { /* an unreadable or malformed path is no candidate */ }
            return candidates;
        }

        /// <summary>The project path ("Assets/…" or "Packages/…") of a file Unity has imported, or null for a file outside
        /// the project's Assets and Packages folders or one the AssetDatabase does not hold. Main thread.</summary>
        internal static string ImportedAssetPath(string file)
        {
            try
            {
                string full = Path.GetFullPath(file);
                string project = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
                foreach (string root in new[] { "Assets", "Packages" })
                {
                    string folder = Path.Combine(project, root) + Path.DirectorySeparatorChar;
                    if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
                    string asset = root + "/" + full.Substring(folder.Length).Replace('\\', '/');
                    return string.IsNullOrEmpty(UnityEditor.AssetDatabase.AssetPathToGUID(asset, UnityEditor.AssetPathToGUIDOptions.OnlyExistingAssets)) ? null : asset;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { /* an unreadable or malformed path is no candidate */ }
            return null;
        }

        // Why an embedded image must stay: no file holds its bytes (Read compared them; the file unchanged since),
        // or the project refers to the texture Unity made of it inside the model (the map's file has another ID).
        static string MediaKeep(string assetPath, FbxSceneMedium medium)
        {
            bool found;
            try { found = medium.mapFile != null && FbxPolygonSplitFile.SourceFingerprint(medium.mapFile) == medium.mapStamp; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { found = false; }
            if (!found)
                return "no file with its image stands where the FBX names it or beside the model (or it changed since it was compared), so this is its only copy: put the map in the project first";
            // A file outside Assets/ (or the project's Packages/), or one Unity has not imported, is no texture the model can take.
            if (ImportedAssetPath(medium.mapFile) == null)
                return $"its image's file '{medium.mapFile}' is no asset Unity has imported (outside Assets/ or not imported yet), so this is its only copy Unity reads: put the map under Assets/ first";
            // An unsaved scene may use the texture Unity made of it: no file says so yet.
            string unsaved = UnsavedSceneUsing(assetPath);
            if (unsaved != null) return $"the open scene '{unsaved}' has unsaved changes and uses the model, maybe its texture: save it first";
            var binary = FileIdRebind.BinaryDependents(assetPath);
            if (binary.Count > 0)
                return $"{binary.Count} file(s) saved as binary use the model ({string.Join(", ", binary.Take(3))}), and whether they use its texture cannot be read";
            string stem = Path.GetFileNameWithoutExtension(medium.name);
            var ids = new List<long>();
            foreach (var texture in AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<Texture>())
                if (string.Equals(texture.name, stem, StringComparison.OrdinalIgnoreCase)
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out _, out long id)) ids.Add(id);
            if (ids.Count == 0) return null;
            var files = FileIdRebind.References(AssetDatabase.AssetPathToGUID(assetPath), ids);
            return files.Count == 0 ? null
                : $"{files.Count} file(s) use the texture the model holds of it ({string.Join(", ", files.Take(3))}), which would be lost";
        }

        static string AnimationKeep(string assetPath)
        {
            string unsaved = UnsavedSceneUsing(assetPath) ?? UnsavedSceneUsingClips(assetPath);
            if (unsaved != null) return $"the open scene '{unsaved}' has unsaved changes and holds the model or plays its clips: save it first";
            // What a file saved as binary refers to cannot be read: its use of the clips is not known.
            var binary = FileIdRebind.BinaryDependents(assetPath);
            if (binary.Count > 0)
                return $"{binary.Count} file(s) saved as binary use the model ({string.Join(", ", binary.Take(3))}), and whether they use its clips cannot be read";
            var ids = new List<long>();
            foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<AnimationClip>())
                if (!clip.name.StartsWith("__preview__", StringComparison.Ordinal)
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out _, out long id)) ids.Add(id);
            if (ids.Count == 0) return null;
            var files = FileIdRebind.References(AssetDatabase.AssetPathToGUID(assetPath), ids);
            return files.Count == 0 ? null : $"{files.Count} file(s) use its clips ({string.Join(", ", files.Take(3))})";
        }

        /// <summary>
        /// Writes <paramref name="plan"/> into the model's FBX, whole or not at all, then imports it; hands the outcome to
        /// <paramref name="done"/>. The edited file is made in a scratch file (on a worker inside a job's sliced step,
        /// <paramref name="sliced"/>, else in this call) and only takes the model's place on the main thread after it:
        /// a job stopped meanwhile leaves the model as it was. Before it does, the model's file and the maps that stand for
        /// the removed images are read again whole (<see cref="Verify"/>), then the cleanup is planned again from what the
        /// project and the open scenes hold (<see cref="StillAllowed"/>), right before the swap, which looks at every file
        /// read once more (<see cref="ChangedSince"/>): a reference made meanwhile, another save of the file or a changed
        /// map throws, the file as it was. An error of the edit is thrown (the file as it was).
        /// </summary>
        internal static IEnumerator<float> WriteSteps(string assetPath, FbxScenePlan plan, Action<FbxWriteOutcome> done, bool sliced)
        {
            if (plan == null || !plan.Changes) { done(FbxWriteOutcome.Unchanged); yield break; }
            string full = AssetFilePath.Physical(assetPath);
            var edit = plan.edit;
            byte[] expected = plan.sourceHash;
            string staged = null;
            try
            {
                if (sliced)
                {
                    using var wait = UiJob.Wait("Cleaning the FBX scene", _ => { WhileStaging?.Invoke(assetPath); return Stage(full, edit, expected); },
                        s => staged = s, .5f, Discard);
                    while (wait.MoveNext()) yield return wait.Current;
                }
                else staged = Stage(full, edit, expected);
                AfterStage?.Invoke(assetPath);

                // The editor stayed open while the worker staged: the open scenes are read ahead, the file and the maps read
                // again whole on a worker, then the plan is made again from what the project and the open scenes hold, with
                // no yield from the end of the check to the swap.
                if (sliced)
                {
                    using var scenes = ReadScenesAhead(assetPath);
                    while (scenes.MoveNext()) yield return .55f + .2f * scenes.Current;
                }
                (List<(string path, (long, long) stamp)> read, string changed) verified = default;
                if (sliced)
                {
                    using var wait = UiJob.Wait("Checking the FBX", _ => Verify(full, plan), r => verified = r, .9f);
                    while (wait.MoveNext()) yield return wait.Current;
                }
                else verified = Verify(full, plan);
                if (verified.changed != null) throw new IOException($"'{assetPath}': {verified.changed}; nothing was written: run Fix again");

                string late = StillAllowed(assetPath, plan);
                if (late != null) throw new IOException($"'{assetPath}': {late} since its scene cleanup was planned; nothing was written: run Fix again");

                WholeFile.Write(full, temporary =>
                {
                    File.Copy(staged, temporary, true);
                    // The file and the maps were checked a moment ago (on a worker): a save from elsewhere since then changes
                    // a length or write time, looked at once the copy is made, the last thing before the swap (WholeFile drops
                    // the copy on a throw).
                    if (ChangedSince(verified.read) is string saved)
                        throw new IOException($"'{assetPath}': '{saved}' was saved by something else while its scene was being cleaned: run Fix again");
                });
            }
            finally { Discard(staged); }
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            foreach (var (subject, check, message) in plan.removed) UvtLog.Info($"[FBX Scene Cleanup] {check}: {subject} {message}");
            done(FbxWriteOutcome.Written);
        }

        /// <summary>Tests: called once the edit is staged, before the file is checked and the write planned again.</summary>
        internal static Action<string> AfterStage { get; set; }

        /// <summary>Tests: called on the worker of a sliced write before it stages the edit.</summary>
        internal static Action<string> WhileStaging { get; set; }

        /// <summary>
        /// The first of <paramref name="read"/>'s files (as <see cref="Verify"/> answered them) whose length or write time is
        /// not what it was then; null when none changed. Cheap: no file is read.
        /// </summary>
        internal static string ChangedSince(List<(string path, (long, long) stamp)> read)
            => read.Where(f => FbxPolygonSplitFile.SourceFingerprint(f.path) != f.stamp).Select(f => Path.GetFileName(f.path)).FirstOrDefault();

        /// <summary>
        /// Why the staged edit of <paramref name="plan"/> may no longer be written, planned again now from its scene with what
        /// the project and the open scenes hold (references saved meanwhile, a scene changed to use the model, a map changed
        /// or gone); null when the plan now takes out at least what the edit does. Saves nothing: what was changed and not
        /// saved since the plan is seen only in the open scenes and the prefab being edited, which are walked as they stand.
        /// Main thread.
        /// </summary>
        internal static string StillAllowed(string assetPath, FbxScenePlan plan)
        {
            // A plan made without its scene (by hand): the open scenes alone can be looked at again.
            if (plan.graph == null) return ChangedSinceThePlan(assetPath, plan.edit);
            var fresh = PlanFor(assetPath, plan.graph, plan.faults);
            return Narrowed(plan, fresh);
        }

        /// <summary>
        /// What <paramref name="staged"/>'s edit takes out that <paramref name="fresh"/> (the same scene planned later) keeps,
        /// with the reason it gives; null when the fresh plan takes out all of it (or more: the edit stays the smaller one).
        /// Pure: safe on a worker.
        /// </summary>
        internal static string Narrowed(FbxScenePlan staged, FbxScenePlan fresh)
        {
            if (fresh.refusal != null) return fresh.refusal;
            string Kept(string subject, string check)
                => fresh.kept.Where(k => k.subject == subject && (check == null || k.check == check)).Select(k => k.message).FirstOrDefault();
            foreach (long id in staged.edit.models)
            {
                if (fresh.edit.models.Contains(id)) continue;
                var node = staged.graph?.Node(id);
                if (node == null) return "an object it took out now stays";
                // The reason stands on the object, or on the one above it that the plan now keeps.
                for (var at = node; at != null; at = at.parent == 0 ? null : staged.graph.Node(at.parent))
                    if (Kept($"'{at.name}'", null) is string why) return $"'{node.name}' now stays ({why})";
                return $"'{node.name}' now stays";
            }
            if (staged.edit.animation && !fresh.edit.animation)
                return "the animation now stays ("
                    + (fresh.kept.Where(k => k.check == AnimationCheck).Select(k => k.message).FirstOrDefault() ?? "a file uses its clips") + ")";
            foreach (long id in staged.edit.media)
            {
                if (fresh.edit.media.Contains(id)) continue;
                var medium = staged.graph?.embedded.FirstOrDefault(m => m.id == id);
                string name = medium?.name ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return $"the embedded '{name}' now stays ({Kept($"'{name}'", MediaCheck) ?? "its map is no copy of it any more"})";
            }
            return null;
        }

        /// <summary>
        /// The model's file read again whole: its SHA-256 against the bytes the plan was read from, and each map that stands
        /// for an image the edit takes out against that image's bytes. Answers each file read with its length and write time
        /// as they were before it was read (the swap looks at them again, <see cref="ChangedSince"/>) and what changed, null
        /// when nothing did. Pure: safe on a worker.
        /// </summary>
        internal static (List<(string path, (long, long) stamp)> read, string changed) Verify(string full, FbxScenePlan plan)
        {
            var read = new List<(string path, (long, long) stamp)>();
            var before = FbxPolygonSplitFile.SourceFingerprint(full);
            read.Add((full, before));
            if (before.length < 0) return (read, "the file is gone");
            if (plan.sourceHash != null && !FbxPolygonSplitFile.ContentHashOf(full).SequenceEqual(plan.sourceHash))
                return (read, "it was saved by something else since its scene was read");
            if (FbxPolygonSplitFile.SourceFingerprint(full) != before) return (read, "it was saved by something else while it was checked");
            foreach (var medium in plan.graph?.embedded ?? new List<FbxSceneMedium>())
            {
                if (!plan.edit.media.Contains(medium.id)) continue;
                string gone = $"the map '{medium.mapFile ?? medium.name}' that stands for its embedded '{medium.name}' changed or is gone";
                if (medium.mapFile == null) return (read, gone);
                bool holds;
                try
                {
                    var stamp = FbxPolygonSplitFile.SourceFingerprint(medium.mapFile);
                    holds = stamp.length >= 0 && HoldsImage(medium.mapFile, medium) && FbxPolygonSplitFile.SourceFingerprint(medium.mapFile) == stamp;
                    read.Add((medium.mapFile, stamp));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { holds = false; }
                if (!holds) return (read, gone);
            }
            return (read, null);
        }

        // An open scene with unsaved changes that uses the model (or plays its clips): the plan kept every object, image and
        // the animation while such a scene did, so one now, with something to take out, is a change made since.
        static string ChangedSinceThePlan(string assetPath, FbxSceneEdit edit)
        {
            if (!edit.Changes) return null;
            string scene = UnsavedSceneUsing(assetPath) ?? (edit.animation ? UnsavedSceneUsingClips(assetPath) : null);
            return scene == null ? null : $"the open scene '{scene}' was changed to use the model";
        }

        // The file read and edited whole into a scratch file of its own; the model's file is not touched. Pure: safe on a worker.
        // Only over the bytes the plan was read from (expected): another file under the same name throws.
        static string Stage(string full, FbxSceneEdit edit, byte[] expected)
        {
            string staged = Path.Combine(Path.GetTempPath(), "meshlab-scene-" + Guid.NewGuid().ToString("N") + ".fbx");
            try { FbxPolygonSplitFile.ApplyScene(full, staged, edit, expected); }
            catch { Discard(staged); throw; }
            return staged;
        }

        static void Discard(string staged)
        {
            try { if (staged != null && File.Exists(staged)) File.Delete(staged); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { UvtLog.Verbose($"[FBX Scene Cleanup] scratch '{staged}' left: {ex.Message}"); }
        }
    }
}
