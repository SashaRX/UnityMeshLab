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

        /// <summary>The instance level's overrides: changed values, added and removed components and objects; 0 elsewhere.</summary>
        internal int Overrides { get; set; }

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

        EditTargetChain(GameObject selected, List<EditTargetLink> links)
        {
            Selected = selected; Links = links;
        }

        /// <summary>A chain of the given levels (tests, and a caller that read them itself).</summary>
        internal static EditTargetChain Of(GameObject selected, IEnumerable<EditTargetLink> links)
            => new EditTargetChain(selected, links.ToList());

        /// <summary>The object the chain was read for.</summary>
        internal GameObject Selected { get; }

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

        /// <summary>A level as the summary words it: the name, and for the instance its kind and overrides.</summary>
        internal static string Describe(EditTargetLink link)
        {
            if (link.Level != EditLevel.Instance) return link.Name;
            string kind = link.PrefabInstance ? link.Overrides switch
            {
                0 => "Prefab instance",
                1 => "Prefab instance, 1 override",
                _ => $"Prefab instance, {link.Overrides} overrides",
            } : "Scene object";
            return $"{link.Name} ({kind})";
        }

        /// <summary>
        /// The chain of <paramref name="selected"/>: a scene object (its nearest prefab instance's
        /// root when it is part of one), an object of a prefab open in Prefab Mode, or a prefab or
        /// model asset (any object inside it stands for the asset).
        /// </summary>
        internal static EditTargetChain Resolve(GameObject selected)
        {
            if (selected == null) return Empty;
            var links = new List<EditTargetLink>();
            var stage = PrefabStageUtility.GetPrefabStage(selected);
            if (stage != null)
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(stage.assetPath);
                WalkAssets(asset, links);
                if (links.Count > 0) links[0].OpenInPrefabMode = true;
            }
            else if (EditorUtility.IsPersistent(selected))
                WalkAssets(selected.transform.root.gameObject, links);
            else
            {
                var instanceRoot = PrefabUtility.GetNearestPrefabInstanceRoot(selected);
                var instance = new EditTargetLink(EditLevel.Instance, instanceRoot != null ? instanceRoot : selected, null)
                {
                    PrefabInstance = instanceRoot != null,
                    Overrides = instanceRoot != null ? CountOverrides(instanceRoot) : 0,
                };
                links.Add(instance);
                if (instanceRoot != null)
                {
                    var source = PrefabUtility.GetCorrespondingObjectFromSource(instanceRoot);
                    WalkAssets(source != null ? source.transform.root.gameObject : null, links);
                }
            }
            if (!links.Any(l => l.Level == EditLevel.Model))
                foreach (string path in ModelsRenderedBy(links.Count > 0 ? links[links.Count - 1].Root : selected))
                    links.Add(new EditTargetLink(EditLevel.Model, AssetDatabase.LoadAssetAtPath<GameObject>(path), path) { FromMeshes = true });
            return new EditTargetChain(selected, links);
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

        /// <summary>The overrides an instance holds: changed objects, added and removed components, added objects.</summary>
        static int CountOverrides(GameObject instanceRoot)
        {
            int count = PrefabUtility.GetObjectOverrides(instanceRoot, false).Count;
            count += PrefabUtility.GetAddedComponents(instanceRoot).Count;
            count += PrefabUtility.GetRemovedComponents(instanceRoot).Count;
            count += PrefabUtility.GetAddedGameObjects(instanceRoot).Count;
            return count;
        }

        /// <summary>The model files whose meshes <paramref name="root"/> renders, in name order; none for meshes saved as assets of their own.</summary>
        static IEnumerable<string> ModelsRenderedBy(GameObject root)
        {
            if (root == null) return Enumerable.Empty<string>();
            return root.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh)
                .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(renderer => renderer.sharedMesh))
                .Where(mesh => mesh != null)
                .Select(AssetDatabase.GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
