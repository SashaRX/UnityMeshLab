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
                root = CommandTargets.InScenes(name.Substring(CommandTargets.ScenePrefix.Length), out string problem);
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
                    if (outcome == UiJobOutcome.Done) run.Answer($"{facts["triangles_of_the_first_level"]} triangles in the first level, {MeshValidation.Plural((int)facts["mesh_count"], "mesh", "meshes")} in all.", facts);
                });
        }

        static IEnumerator<float> Steps(GameObject root, PrepareTarget target, Dictionary<string, object> facts)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var levels = LevelOf(root);
            facts[PrepareAnswers.Model] = PrepareAnswers.NameOf(target);
            string model = target.ModelPath;
            if (model != null && model != target.AssetPath) facts["made_from"] = model;
            facts["nodes"] = root.GetComponentsInChildren<Transform>(true).Length;
            yield return 0f;

            var meshes = new List<object>();
            var collision = new List<object>();
            var materials = new SortedDictionary<string, string>(StringComparer.Ordinal);
            long triangles = 0;
            int count = 0;
            Bounds? bounds = null;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                var mesh = MeshOf(renderer);
                if (mesh != null)
                {
                    bool collides = MeshNaming.IsCollision(renderer.name);
                    var row = Row(root, renderer.transform, mesh);
                    if (collides) AddRow(collision, row);
                    else
                    {
                        int level = levels.TryGetValue(renderer, out int at) ? at : Math.Max(0, MeshNaming.LodIndex(renderer.name));
                        row["lod"] = level;
                        count++;
                        AddRow(meshes, row);
                        if (level == 0)
                        {
                            triangles += (long)row["triangles"];
                            var box = InRoot(root.transform, renderer.transform, mesh.bounds);
                            if (bounds.HasValue) { var both = bounds.Value; both.Encapsulate(box); bounds = both; }
                            else bounds = box;
                        }
                    }
                }
                foreach (var material in renderer.sharedMaterials)
                    if (material != null) materials[material.name] = AssetDatabase.GetAssetPath(material);
                    else materials["(none)"] = null;
                yield return (i + 1f) / renderers.Length;
            }

            facts["mesh_count"] = count;
            facts["triangles_of_the_first_level"] = triangles;
            if (bounds.HasValue)
            {
                // As it stands in a scene: a file's own root can carry a scale.
                var size = Vector3.Scale(bounds.Value.size, root.transform.lossyScale);
                facts["size"] = new[] { Round(Math.Abs(size.x)), Round(Math.Abs(size.y)), Round(Math.Abs(size.z)) };
            }
            facts["meshes"] = meshes;
            if (count > meshes.Count) facts["meshes_left_out"] = count - meshes.Count;
            facts["lod_groups"] = Groups(root);
            facts["collision_meshes"] = collision;
            facts["colliders"] = root.GetComponentsInChildren<Collider>(true).GroupBy(c => c.GetType().Name).ToDictionary(g => g.Key, g => (object)g.Count());
            facts["materials"] = new Dictionary<string, object>(materials.ToDictionary(m => m.Key, m => (object)m.Value));
            yield return 1f;
            if (model == null) yield break;
            facts["import_settings"] = ImportSettings(model);
            facts["mesh_lab"] = OfMeshLab(model, target);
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

        static void AddRow(List<object> rows, object row)
        {
            if (rows.Count < Rows) rows.Add(row);
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            return renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
        }

        static Dictionary<string, object> Row(GameObject root, Transform node, Mesh mesh)
        {
            long corners = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
                if (mesh.GetTopology(i) == MeshTopology.Triangles) corners += mesh.GetIndexCount(i);
            var row = new Dictionary<string, object>
            {
                ["node"] = Under(root, node),
                ["mesh"] = mesh.name,
                ["triangles"] = corners / 3,
                ["vertices"] = mesh.vertexCount,
                ["submeshes"] = mesh.subMeshCount,
                ["uv_channels"] = Enumerable.Range(0, 8).Where(c => mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + c)).ToList(),
            };
            if (mesh.HasVertexAttribute(VertexAttribute.Color)) row["vertex_colours"] = true;
            if (mesh.blendShapeCount > 0) row["blend_shapes"] = mesh.blendShapeCount;
            return row;
        }

        // The level of each renderer a LOD group holds; the lowest where several do.
        static Dictionary<Renderer, int> LevelOf(GameObject root)
        {
            var levels = new Dictionary<Renderer, int>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                for (int i = lods.Length - 1; i >= 0; i--)
                    foreach (var renderer in lods[i].renderers ?? Array.Empty<Renderer>())
                        if (renderer != null) levels[renderer] = i;
            }
            return levels;
        }

        static List<object> Groups(GameObject root)
            => root.GetComponentsInChildren<LODGroup>(true).Take(Rows).Select(group => (object)new Dictionary<string, object>
            {
                ["node"] = Under(root, group.transform),
                ["levels"] = group.GetLODs().Select(lod => (object)new Dictionary<string, object>
                {
                    ["until_screen_height_percent"] = Round(lod.screenRelativeTransitionHeight * 100f),
                    ["renderers"] = lod.renderers?.Count(r => r != null) ?? 0,
                }).ToList(),
            }).ToList();

        // A mesh's box as the root sees it: the box around its eight turned corners.
        static Bounds InRoot(Transform root, Transform node, Bounds box)
        {
            var toRoot = root.worldToLocalMatrix * node.localToWorldMatrix;
            var bounds = new Bounds(toRoot.MultiplyPoint3x4(box.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                bounds.Encapsulate(toRoot.MultiplyPoint3x4(box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))));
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
            if (File.Exists(prefab)) told["prefab"] = prefab;
            return told;
        }
    }
}
