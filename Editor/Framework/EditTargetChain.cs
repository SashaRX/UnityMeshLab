// EditTargetChain.cs — what a selected object is made of, level by level: the object in its
// scene (with the overrides it holds), the prefab variants it comes through, the base prefab
// and the model file. An operation of a tab changes one of these levels; the chain is what the
// hub shows above a tab, so the user sees which level a change goes to before it is made.
//
// The chain is read from the prefab links Unity keeps (an instance's source, a variant's base),
// never from names: a prefab built by hand around a model, whose root is no instance of it,
// ends at the model its meshes come from instead.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The level of a selected object an operation changes.</summary>
    internal enum EditLevel
    {
        /// <summary>The object in its scene: on a prefab instance, its overrides.</summary>
        Instance,
        /// <summary>A prefab asset: a variant or the base prefab.</summary>
        Prefab,
        /// <summary>The model file (FBX) the meshes come from.</summary>
        Model,
    }

    /// <summary>One level of an <see cref="EditTargetChain"/>.</summary>
    internal sealed class EditTargetLink
    {
        internal EditTargetLink(EditLevel level, GameObject root, string assetPath)
        {
            Level = level; Root = root; AssetPath = assetPath;
        }

        internal EditLevel Level { get; }

        /// <summary>The scene object for the instance level; the asset's root for a prefab or a model.</summary>
        internal GameObject Root { get; }

        /// <summary>The asset's path; null for the instance level.</summary>
        internal string AssetPath { get; }

        /// <summary>A prefab variant (its base is the next link).</summary>
        internal bool Variant { get; set; }

        /// <summary>The instance level of an object that is a prefab instance (it holds overrides); false for a plain scene object.</summary>
        internal bool PrefabInstance { get; set; }

        /// <summary>The prefab open in Prefab Mode that the selection is part of: its contents are edited there, the asset is saved by the stage.</summary>
        internal bool OpenInPrefabMode { get; set; }

        /// <summary>The model found from the meshes the object renders, not from a prefab link (a prefab built around a model).</summary>
        internal bool FromMeshes { get; set; }

        /// <summary>
        /// The instance level's overrides: changed values, added and removed components and objects; 0 elsewhere;
        /// <see cref="NotCounted"/> while they are counted (<see cref="EditTargetOverrideCount"/>).
        /// </summary>
        internal int Overrides { get; set; }

        /// <summary>The overrides of an instance not counted yet: its words leave the number out.</summary>
        internal const int NotCounted = -1;

        /// <summary>The overrides of an instance that could not be counted: its words leave the number out, and it is
        /// not counted again (a new read of the chain, after a change of the scene's objects, tries again).</summary>
        internal const int CountFailed = -2;

        /// <summary>The overrides of an instance too large to count without holding the editor (EditTargetOverrideCount):
        /// its words leave the number out, and it is not counted again.</summary>
        internal const int TooLarge = -3;

        /// <summary>The level in a word or two: "Scene object", "Prefab instance", "Variant", "Prefab", "Model".</summary>
        internal string Kind
        {
            get
            {
                switch (Level)
                {
                    case EditLevel.Instance: return PrefabInstance ? "Prefab instance" : "Scene object";
                    case EditLevel.Prefab: return Variant ? "Variant" : "Prefab";
                    default: return "Model";
                }
            }
        }

        /// <summary>The scene object's name, or the asset's file name.</summary>
        internal string Name => AssetPath != null ? Path.GetFileName(AssetPath) : Root != null ? Root.name : "";
    }

    /// <summary>
    /// The levels of a selected object, from the one closest to it: the object in its scene, the
    /// prefab variants it comes through (nearest first), the base prefab, the model. A level that
    /// does not exist is left out: a plain scene object has no prefab, a prefab asset selected in
    /// the Project window no instance, a prefab of meshes saved as assets no model.
    /// </summary>
    internal sealed class EditTargetChain
    {
        internal static readonly EditTargetChain Empty = new EditTargetChain(null, new List<EditTargetLink>());

        EditTargetChain(GameObject selected, List<EditTargetLink> links, GameObject shown = null)
        {
            Selected = selected; Links = links; Shown = shown;
        }

        /// <summary>A chain of the given levels (tests, and a caller that read them itself).</summary>
        internal static EditTargetChain Of(GameObject selected, IEnumerable<EditTargetLink> links)
            => new EditTargetChain(selected, links.ToList());

        /// <summary>The object the chain was read for.</summary>
        internal GameObject Selected { get; }

        /// <summary>
        /// The object whose hierarchy the chain was read from (the nearest prefab instance root, the prefab's contents,
        /// the asset's root): a change under it may change the chain (<see cref="EditTargetChanges"/>). Null for a chain
        /// not read by <see cref="Resolve"/>.
        /// </summary>
        internal GameObject Shown { get; }

        /// <summary>The levels, from the instance to the model.</summary>
        internal IReadOnlyList<EditTargetLink> Links { get; }

        internal bool IsEmpty => Links.Count == 0;

        /// <summary>The object in its scene; null for an asset or a prefab open in Prefab Mode.</summary>
        internal EditTargetLink Instance => Links.FirstOrDefault(l => l.Level == EditLevel.Instance);

        /// <summary>The prefab closest to the selection: the variant it is an instance of, or the base prefab; null when none.</summary>
        internal EditTargetLink NearestPrefab => Links.FirstOrDefault(l => l.Level == EditLevel.Prefab);

        /// <summary>The base prefab: the last prefab level, not a variant; null when the chain has only variants of a model or no prefab.</summary>
        internal EditTargetLink BasePrefab => Links.LastOrDefault(l => l.Level == EditLevel.Prefab && !l.Variant);

        /// <summary>The model files the meshes come from: one through a prefab link, or every model the object's meshes come from.</summary>
        internal IEnumerable<EditTargetLink> Models => Links.Where(l => l.Level == EditLevel.Model);

        /// <summary>The first level of <paramref name="level"/>, null when the chain has none.</summary>
        internal EditTargetLink First(EditLevel level) => Links.FirstOrDefault(l => l.Level == level);

        /// <summary>The chain on one line: "Barrier (Prefab instance, 2 overrides) → Barrier_Red.prefab → Barrier.prefab → Barrier.fbx".</summary>
        internal string Summary => string.Join(" → ", Links.Select(Describe));

        /// <summary>The chain by its names alone, for a line that has to fit a column: "Barrier → Barrier_Red.prefab → Barrier.fbx".</summary>
        internal string Names => string.Join(" → ", Links.Select(l => l.Name));

        /// <summary>A level as the summary words it: the name, and for the instance its kind and overrides.</summary>
        internal static string Describe(EditTargetLink link)
        {
            if (link.Level != EditLevel.Instance) return link.Name;
            if (!link.PrefabInstance) return $"{link.Name} (Scene object)";
            return $"{link.Name} ({InstanceWords(link.Overrides)})";
        }

        static string InstanceWords(int overrides) => overrides switch
        {
            EditTargetLink.NotCounted or EditTargetLink.CountFailed or EditTargetLink.TooLarge or 0 => "Prefab instance",
            1 => "Prefab instance, 1 override",
            _ => $"Prefab instance, {overrides} overrides",
        };

        /// <summary>
        /// The chain of <paramref name="selected"/>: a scene object (its nearest prefab instance's
        /// root when it is part of one), an object of a prefab open in Prefab Mode, or a prefab or
        /// model asset (any object inside it stands for the asset).
        /// </summary>
        internal static EditTargetChain Resolve(GameObject selected) => Resolve(selected, true);

        /// <summary>
        /// <see cref="Resolve(GameObject)"/>; without <paramref name="countOverrides"/> the instance's overrides are left
        /// <see cref="EditTargetLink.NotCounted"/>: on a large instance counting them takes many reads of its record, which
        /// the hub makes a part an editor tick (<see cref="OverrideCounts"/>), never in a frame of the window.
        /// </summary>
        internal static EditTargetChain Resolve(GameObject selected, bool countOverrides)
        {
            if (selected == null) return Empty;
            var links = new List<EditTargetLink>();
            var stage = PrefabStageUtility.GetPrefabStage(selected);
            GameObject shown;
            if (stage != null)
            {
                WalkAssets(AssetDatabase.LoadAssetAtPath<GameObject>(stage.assetPath), links);
                if (links.Count > 0) links[0].OpenInPrefabMode = true;
                shown = stage.prefabContentsRoot;
            }
            else if (EditorUtility.IsPersistent(selected))
            {
                shown = selected.transform.root.gameObject;
                WalkAssets(shown, links);
            }
            else shown = AddInstance(selected, links, countOverrides);
            AddRenderedModels(shown, links);
            return new EditTargetChain(selected, links, shown);
        }

        /// <summary>The scene level of <paramref name="selected"/> and the assets behind it; returns the object it stands for (its nearest instance root).</summary>
        static GameObject AddInstance(GameObject selected, List<EditTargetLink> links, bool countOverrides)
        {
            var instanceRoot = PrefabUtility.GetNearestPrefabInstanceRoot(selected);
            var shown = instanceRoot != null ? instanceRoot : selected;
            links.Add(new EditTargetLink(EditLevel.Instance, shown, null)
            {
                PrefabInstance = instanceRoot != null,
                Overrides = OverridesOf(instanceRoot, countOverrides),
            });
            if (instanceRoot != null)
            {
                var source = PrefabUtility.GetCorrespondingObjectFromSource(instanceRoot);
                WalkAssets(source != null ? source.transform.root.gameObject : null, links);
            }
            return shown;
        }

        static int OverridesOf(GameObject instanceRoot, bool count)
        {
            if (instanceRoot == null) return 0;
            return count ? OverrideCounts(instanceRoot).Sum() : EditTargetLink.NotCounted;
        }

        /// <summary>
        /// The models <paramref name="shown"/> renders that the prefab links did not name: read from the
        /// hierarchy as it stands (an instance's or a variant's mesh overrides and added objects included),
        /// a scene copy of a mesh standing for the model mesh it was made from.
        /// </summary>
        static void AddRenderedModels(GameObject shown, List<EditTargetLink> links)
        {
            var named = new HashSet<string>(links.Where(l => l.Level == EditLevel.Model).Select(l => l.AssetPath), StringComparer.OrdinalIgnoreCase);
            foreach (string path in ModelsRenderedBy(shown))
                if (named.Add(path))
                    links.Add(new EditTargetLink(EditLevel.Model, AssetDatabase.LoadAssetAtPath<GameObject>(path), path) { FromMeshes = true });
        }

        /// <summary>
        /// The asset levels from <paramref name="asset"/> on: each variant, then its base, until a
        /// prefab that is no variant or a model. A link that comes back (a broken variant) ends the walk.
        /// </summary>
        static void WalkAssets(GameObject asset, List<EditTargetLink> links)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (asset != null)
            {
                string path = AssetDatabase.GetAssetPath(asset);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) return;
                switch (PrefabUtility.GetPrefabAssetType(asset))
                {
                    case PrefabAssetType.Model:
                        links.Add(new EditTargetLink(EditLevel.Model, asset, path));
                        return;
                    case PrefabAssetType.Variant:
                        links.Add(new EditTargetLink(EditLevel.Prefab, asset, path) { Variant = true });
                        var source = PrefabUtility.GetCorrespondingObjectFromSource(asset);
                        asset = source != null ? source.transform.root.gameObject : null;
                        break;
                    case PrefabAssetType.Regular:
                        links.Add(new EditTargetLink(EditLevel.Prefab, asset, path));
                        return;
                    default:
                        return;
                }
            }
        }

        /// <summary>
        /// The overrides an instance holds, in parts whose sum is the count: the objects with changed values (a
        /// default override such as the root's place left out), the added and removed components and objects. Read
        /// from the instance's own record of what it changes (its PrefabInstance) and a walk of its objects, never by Unity's override calls:
        /// those compare every object of the instance with its prefab, one call that cannot be split and held the
        /// editor for seconds on a large instance (Unity's Hold on over EditTargetOverrideCount.Step). Each part
        /// reads for at most about <see cref="UiJob.SliceSeconds"/>, so a tick of the editor that asks for one stays short.
        /// </summary>
        internal static IEnumerable<int> OverrideCounts(GameObject instanceRoot)
        {
            var handle = instanceRoot != null ? PrefabUtility.GetPrefabInstanceHandle(instanceRoot) : null;
            if (handle == null) yield break;
            using var record = new SerializedObject(handle);
            var modification = record.FindProperty("m_Modification");
            if (modification == null) yield break;
            var watch = System.Diagnostics.Stopwatch.StartNew();

            // A nested instance shares its outermost instance's record: only what lies under it counts. The record names
            // the objects of the outermost instance's prefab, so the scope is read from that prefab, under the object
            // the nested root stands for: an object or component removed from the instance is still there.
            HashSet<int> scope = null;
            if (PrefabUtility.GetOutermostPrefabInstanceRoot(instanceRoot) != instanceRoot)
            {
                scope = new HashSet<int>();
                var sourceRoot = PrefabUtility.GetCorrespondingObjectFromSource(instanceRoot);
                var open = new Stack<Transform>();
                if (sourceRoot != null) open.Push(sourceRoot.transform);
                while (open.Count > 0)
                {
                    var transform = open.Pop();
                    scope.Add(transform.gameObject.GetInstanceID());
                    foreach (var component in transform.GetComponents<Component>())
                        if (component != null) scope.Add(component.GetInstanceID());
                    for (int i = 0; i < transform.childCount; i++) open.Push(transform.GetChild(i));
                    if (watch.Elapsed.TotalSeconds > UiJob.SliceSeconds) { yield return 0; watch.Restart(); }
                }
            }

            foreach (string list in new[] { "m_RemovedComponents", "m_RemovedGameObjects" })
            {
                var entries = modification.FindPropertyRelative(list);
                if (entries == null || !entries.isArray) continue;
                if (scope == null) { yield return entries.arraySize; continue; }
                int counted = 0;
                for (int i = 0; i < entries.arraySize; i++)
                {
                    var entry = entries.GetArrayElementAtIndex(i);
                    if (entry.propertyType == SerializedPropertyType.ObjectReference && scope.Contains(entry.objectReferenceInstanceIDValue)) counted++;
                    if (watch.Elapsed.TotalSeconds > UiJob.SliceSeconds) { yield return counted; counted = 0; watch.Restart(); }
                }
                yield return counted;
            }

            // Added objects and components are not all in the record (an added component leaves no entry there):
            // they are found under the instance, one cheap test an object, an added object counted once with
            // everything under it, as Unity's override list shows it.
            var under = new Stack<Transform>();
            under.Push(instanceRoot.transform);
            int adds = 0;
            while (under.Count > 0)
            {
                var transform = under.Pop();
                if (transform != instanceRoot.transform && PrefabUtility.IsAddedGameObjectOverride(transform.gameObject)) adds++;
                else
                {
                    foreach (var component in transform.GetComponents<Component>())
                        if (component != null && PrefabUtility.IsAddedComponentOverride(component)) adds++;
                    for (int i = 0; i < transform.childCount; i++) under.Push(transform.GetChild(i));
                }
                if (watch.Elapsed.TotalSeconds > UiJob.SliceSeconds) { yield return adds; adds = 0; watch.Restart(); }
            }
            yield return adds;
            watch.Restart();

            var modifications = modification.FindPropertyRelative("m_Modifications");
            if (modifications == null || !modifications.isArray) yield break;
            var changed = new HashSet<int>();
            int found = 0;
            for (int i = 0; i < modifications.arraySize; i++)
            {
                var element = modifications.GetArrayElementAtIndex(i);
                var targetProperty = element.FindPropertyRelative("target");
                int target = targetProperty != null ? targetProperty.objectReferenceInstanceIDValue : 0;
                if (target != 0 && !changed.Contains(target) && (scope == null || scope.Contains(target)))
                {
                    var targetObject = targetProperty.objectReferenceValue;
                    string path = element.FindPropertyRelative("propertyPath")?.stringValue;
                    if (targetObject != null && !PrefabUtility.IsDefaultOverride(new PropertyModification { target = targetObject, propertyPath = path }))
                    {
                        changed.Add(target);
                        found++;
                    }
                }
                if (watch.Elapsed.TotalSeconds > UiJob.SliceSeconds)
                {
                    yield return found;
                    found = 0;
                    watch.Restart();
                }
            }
            yield return found;
        }

        /// <summary>The model files whose meshes <paramref name="root"/> renders, in name order; none for meshes saved as assets of their own.</summary>
        static IEnumerable<string> ModelsRenderedBy(GameObject root)
        {
            if (root == null) return Enumerable.Empty<string>();
            return root.GetComponentsInChildren<MeshFilter>(true).Select(ImportedMesh)
                .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(renderer => renderer.sharedMesh))
                .Where(mesh => mesh != null)
                .Select(AssetDatabase.GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The filter's mesh, or for a scene copy of a model's mesh (an edit not saved yet) the mesh it was made from.</summary>
        static Mesh ImportedMesh(MeshFilter filter)
            => SceneEditRegistry.TryGetImported(filter, filter.sharedMesh, out var imported) && imported != null ? imported : filter.sharedMesh;
    }
}
