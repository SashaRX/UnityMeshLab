// ModelFacts.cs — what a model is made of, for the command model.inspect: read from the imported model (or an object of
// the scene) as it stands, a renderer a step, so that a whole level given by its root does not hold the editor. Facts
// alone, no judgement: model.validate judges.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelFacts
    {
        // The rows of a list; the rest is counted.
        const int Rows = 100;

        internal static void Inspect(CommandRun run)
        {
            string name = run.Arguments.Text(PrepareAnswers.Model).Trim();
            GameObject root;
            string path = null;
            if (name.StartsWith(CommandTargets.ScenePrefix, StringComparison.OrdinalIgnoreCase))
            {
                root = CommandTargets.InScenes(name.Substring(CommandTargets.ScenePrefix.Length), CommandTargets.AnotherName, out string problem);
                if (root == null) throw new CommandRefusedException(problem);
            }
            else
            {
                path = CommandTargets.ProjectPath(name);
                if (path == null) throw new CommandRefusedException($"There is no asset at '{name}': models.find lists the models.");
                root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (root == null) throw new CommandRefusedException($"'{path}' is neither a model nor a prefab.");
            }
            var target = path != null ? PrepareTarget.ForAsset(path) : PrepareTarget.ForSceneObject(root);
            if (target == null) throw new CommandRefusedException($"'{path}' is neither a model nor a prefab.");
            var facts = new Dictionary<string, object>();
            run.StartJob(new UiJob("Agent: Inspect a Model").InSlices("Reading the model", () => Steps(root, target, facts)),
                outcome =>
                {
                    if (outcome == UiJobOutcome.Done) run.Answer($"{facts["triangles_of_the_first_level"]} triangles in the first level, {MeshValidation.Plural((int)facts["mesh_count"], "mesh", "meshes")} in all.", facts, brief: () => PrepareAnswers.Cut(facts));
                });
        }

        static IEnumerator<float> Steps(GameObject root, PrepareTarget target, Dictionary<string, object> facts)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var groups = root.GetComponentsInChildren<LODGroup>(true);
            var levels = LevelOf(groups);
            facts[PrepareAnswers.Model] = PrepareAnswers.NameOf(target);
            string model = target.ModelPath;
            if (model != null && model != target.AssetPath) facts["made_from"] = model;
            facts["nodes"] = root.GetComponentsInChildren<Transform>(true).Length;
            yield return 0f;

            var meshes = new List<object>();
            var collision = new List<object>();
            var collides = new HashSet<Mesh>();
            var materials = new SortedSet<(string name, string file)>();
            var drawn = new SortedDictionary<int, (long triangles, Bounds box)>();
            var upright = Upright(root);
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                var mesh = MeshOf(renderer);
                if (mesh != null && MeshNaming.IsCollision(renderer.name))
                {
                    collision.Add(Row(root, renderer.transform, mesh));
                    collides.Add(mesh);
                }
                else if (mesh != null)
                {
                    int level = levels.TryGetValue(renderer, out int at) ? at : Math.Max(0, MeshNaming.LodIndex(renderer.name));
                    var row = Row(root, renderer.transform, mesh);
                    row["lod"] = level;
                    meshes.Add(row);
                    var box = Around(upright * renderer.transform.localToWorldMatrix, mesh.bounds);
                    if (drawn.TryGetValue(level, out var before)) box.Encapsulate(before.box);
                    drawn[level] = (before.triangles + (long)row["triangles"], box);
                }
                foreach (var material in renderer.sharedMaterials)
                    materials.Add(material == null ? ("(none)", "") : (material.name, AssetDatabase.GetAssetPath(material)));
                yield return (i + 1f) / renderers.Length;
            }
            AddColliderMeshes(root, collision, collides);

            facts["mesh_count"] = meshes.Count;
            // A file can hold one level alone (SM_Chair_LOD1.fbx): the first there is.
            int first = drawn.Count == 0 ? 0 : drawn.Keys.First();
            facts["triangles_of_the_first_level"] = drawn.Count == 0 ? 0 : drawn[first].triangles;
            if (first > 0) facts["first_level"] = first;
            if (drawn.Count > 0) facts["size"] = Size(drawn[first].box.size);
            AddRows(facts, "meshes", meshes);
            AddRows(facts, "lod_groups", groups.Select(group => (object)Of(root, group)).ToList());
            AddRows(facts, "collision_meshes", collision);
            facts["colliders"] = root.GetComponentsInChildren<Collider>(true).GroupBy(c => c.GetType().Name).ToDictionary(g => g.Key, g => (object)g.Count());
            facts["materials"] = materials.Select(m => (object)new Dictionary<string, object> { ["material"] = m.name, ["file"] = m.file.Length == 0 ? null : m.file }).ToList();
            yield return 1f;
            if (model == null) yield break;
            facts["import_settings"] = ImportSettings(model);
            facts["mesh_lab"] = OfMeshLab(model, target);
        }

        // The collision meshes that are not drawn: nodes named so that hold a mesh alone, and what the colliders use (a prepared
        // prefab has its collision there and no renderer for it).
        static void AddColliderMeshes(GameObject root, List<object> collision, HashSet<Mesh> listed)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null && MeshNaming.IsCollision(filter.name) && !filter.TryGetComponent<Renderer>(out _) && listed.Add(filter.sharedMesh))
                    collision.Add(Row(root, filter.transform, filter.sharedMesh));
            foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
            {
                if (collider.sharedMesh == null || !listed.Add(collider.sharedMesh)) continue;
                var row = Row(root, collider.transform, collider.sharedMesh);
                row["convex"] = collider.convex;
                collision.Add(row);
            }
        }

        // From the world to the axes the model stands in when it is put into a scene, y up, in metres: a file's own root can
        // carry a scale, and a turn too (an export whose up was z). An object of a scene is measured as its model stands, not
        // as it was turned there.
        static Matrix4x4 Upright(GameObject root)
        {
            var stands = root.transform.rotation;
            if (root.scene.IsValid() && !EditorUtility.IsPersistent(root))
            {
                // Of a part of a model too: how it stands in its file, with the turn of the nodes over it.
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root);
                stands = source != null ? source.transform.rotation : Quaternion.identity;
            }
            return Matrix4x4.TRS(Vector3.zero, stands, root.transform.lossyScale) * root.transform.worldToLocalMatrix;
        }

        // In a mesh's own units a scale can be negative (a mirrored object); a length is not.
        static Dictionary<string, object> Size(Vector3 size) => new Dictionary<string, object>
        {
            ["x"] = Round(Math.Abs(size.x)), ["y"] = Round(Math.Abs(size.y)), ["z"] = Round(Math.Abs(size.z)),
        };

        static void AddRows(Dictionary<string, object> facts, string name, List<object> rows)
        {
            facts[name] = rows.Count <= Rows ? rows : rows.GetRange(0, Rows);
            if (rows.Count > Rows) facts[name + PrepareAnswers.LeftOut] = rows.Count - Rows;
        }

        // A node's path under the root, as the hierarchy shows it.
        static string Under(GameObject root, Transform node)
        {
            if (node == root.transform) return "(root)";
            var names = new List<string>();
            for (var t = node; t != null && t != root.transform; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            return renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
        }

        static Dictionary<string, object> Row(GameObject root, Transform node, Mesh mesh)
        {
            var row = new Dictionary<string, object>
            {
                ["node"] = Under(root, node),
                ["mesh"] = mesh.name,
                ["triangles"] = MeshValidation.TriangleCount(mesh),
                ["vertices"] = mesh.vertexCount,
                ["submeshes"] = mesh.subMeshCount,
                ["uv_channels"] = Enumerable.Range(0, 8).Where(c => mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + c)).ToList(),
            };
            if (mesh.HasVertexAttribute(VertexAttribute.Color)) row["vertex_colours"] = true;
            if (mesh.blendShapeCount > 0) row["blend_shapes"] = mesh.blendShapeCount;
            return row;
        }

        // The level of each renderer a LOD group holds; the lowest where several do.
        static Dictionary<Renderer, int> LevelOf(IEnumerable<LODGroup> groups)
        {
            var levels = new Dictionary<Renderer, int>();
            foreach (var group in groups)
            {
                var lods = group.GetLODs();
                for (int i = lods.Length - 1; i >= 0; i--)
                    foreach (var renderer in lods[i].renderers ?? Array.Empty<Renderer>())
                        if (renderer != null) levels[renderer] = i;
            }
            return levels;
        }

        static Dictionary<string, object> Of(GameObject root, LODGroup group) => new Dictionary<string, object>
        {
            ["node"] = Under(root, group.transform),
            ["levels"] = group.GetLODs().Select(lod => (object)new Dictionary<string, object>
            {
                ["until_screen_height_percent"] = Round(lod.screenRelativeTransitionHeight * 100f),
                ["renderers"] = lod.renderers?.Count(r => r != null) ?? 0,
            }).ToList(),
        };

        // A mesh's box in other axes: the box around its eight turned corners.
        static Bounds Around(Matrix4x4 to, Bounds box)
        {
            var bounds = new Bounds(to.MultiplyPoint3x4(box.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                bounds.Encapsulate(to.MultiplyPoint3x4(box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))));
            return bounds;
        }

        static double Round(float value) => Math.Round(value, 4);

        static Dictionary<string, object> ImportSettings(string model)
        {
            var importer = AssetImporter.GetAtPath(model) as ModelImporter;
            var told = new Dictionary<string, object> { ["file_kilobytes"] = File.Exists(model) ? new FileInfo(model).Length / 1024 : 0 };
            if (importer == null) return told;
            told["scale_factor"] = importer.globalScale;
            told["convert_units"] = importer.useFileScale;
            told["read_write"] = importer.isReadable;
            told["generate_lightmap_uvs"] = importer.generateSecondaryUV;
            told["weld_vertices"] = importer.weldVertices;
            told["mesh_compression"] = importer.meshCompression;
            told["normals"] = importer.importNormals;
            told["preserve_hierarchy"] = importer.preserveHierarchy;
            told["animation_type"] = importer.animationType;
            return told;
        }

        static Dictionary<string, object> OfMeshLab(string model, PrepareTarget target)
        {
            var chain = PrepareRunner.Chain(target);
            string sidecar = SidecarStore.PathFor(model), prefab = PrefabStep.VariantPath(model);
            var told = new Dictionary<string, object>
            {
                ["recipe"] = chain.Recipe?.name,
                ["why"] = chain.Match,
                ["has_lods"] = ModelLods.Has(model, out _),
                ["has_lightmap_uv_made_here"] = ModelUv2.Has(model),
                ["has_collision"] = ModelCollision.Has(model, out _),
            };
            if (File.Exists(sidecar)) told["kept_beside_the_fbx"] = sidecar;
            // Another file of the name stops the Prefab step: it is no prefab of this model.
            if (File.Exists(prefab)) told[PrefabOutput.IsVariantOf(prefab, model) ? "prefab" : "in_the_prefabs_place"] = prefab;
            return told;
        }
    }
}
