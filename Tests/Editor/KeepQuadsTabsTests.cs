// KeepQuadsTabsTests.cs — a model imported with Keep Quads in the tabs that read a mesh: each gives what it gives for
// the same model imported as triangles, and LOD Gen makes one surface of a material's quads and its triangles.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class KeepQuadsTabsTests
    {
        const int Sides = 24, Rings = 12, VisibilityLayer = 31;
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        /// <summary>
        /// A closed barrel around y as Unity imports it with Keep Quads: its side is a submesh of quads, its two caps are
        /// fans of triangles in another, both of one material and sharing the vertices of the rims.
        /// </summary>
        Mesh Barrel()
        {
            var points = new List<Vector3>();
            var uv = new List<Vector2>();
            for (int r = 0; r <= Rings; r++)
                for (int s = 0; s < Sides; s++)
                {
                    float y = (float)r / Rings, angle = 2 * Mathf.PI * s / Sides, wide = .5f + .15f * Mathf.Sin(y * Mathf.PI);
                    points.Add(new Vector3(Mathf.Cos(angle) * wide, y, Mathf.Sin(angle) * wide));
                    uv.Add(new Vector2((float)s / Sides, y));
                }
            int bottom = points.Count, top = bottom + 1;
            points.Add(Vector3.zero); uv.Add(Vector2.zero);
            points.Add(Vector3.up); uv.Add(Vector2.one);
            var quads = new List<int>();
            var caps = new List<int>();
            for (int s = 0; s < Sides; s++)
            {
                int next = (s + 1) % Sides;
                for (int r = 0; r < Rings; r++)
                    quads.AddRange(new[] { r * Sides + s, (r + 1) * Sides + s, (r + 1) * Sides + next, r * Sides + next });
                caps.AddRange(new[] { bottom, s, next, top, Rings * Sides + next, Rings * Sides + s });
            }
            var mesh = new Mesh { name = "Barrel", vertices = points.ToArray(), uv = uv.ToArray(), subMeshCount = 2 };
            mesh.SetIndices(quads.ToArray(), MeshTopology.Quads, 0);
            mesh.SetIndices(caps.ToArray(), MeshTopology.Triangles, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            owned.Add(mesh);
            return mesh;
        }

        /// <summary>The mesh as the import without Keep Quads has it: the same vertices, each quad its two triangles.</summary>
        Mesh AsTriangles(Mesh mesh)
        {
            var twin = Object.Instantiate(mesh);
            twin.name = mesh.name;
            for (int s = 0; s < mesh.subMeshCount; s++) twin.SetTriangles(mesh.GetTriangles(s), s);
            owned.Add(twin);
            return twin;
        }

        [Test]
        public void SimplifiedCollisionIsTheOneOfTheTriangles()
        {
            var mesh = Barrel();
            var settings = CollisionSimplifier.Settings.Default;
            var quads = CollisionMeshBuilder.BuildSimplified(mesh, settings);
            owned.Add(quads.mesh);
            var triangles = CollisionMeshBuilder.BuildSimplified(AsTriangles(mesh), settings);
            owned.Add(triangles.mesh);
            Assert.IsTrue(quads.ok, quads.error);
            Assert.AreEqual(2 * Sides * Rings + 2 * Sides, quads.sourceTriCount, "a quad is two triangles");
            CollectionAssert.AreEqual(triangles.mesh.vertices, quads.mesh.vertices);
            CollectionAssert.AreEqual(triangles.mesh.triangles, quads.mesh.triangles);
        }

        [Test]
        public void ConvexHullsAreTheOnesOfTheTriangles()
        {
            var mesh = Barrel();
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.resolution = 10000;
            var quads = CollisionMeshBuilder.BuildConvexDecomposition(mesh, settings);
            owned.AddRange(quads.hulls);
            var triangles = CollisionMeshBuilder.BuildConvexDecomposition(AsTriangles(mesh), settings);
            owned.AddRange(triangles.hulls);
            Assert.IsTrue(quads.ok, quads.error);
            CollectionAssert.AreEqual(triangles.hulls.Select(h => h.vertexCount), quads.hulls.Select(h => h.vertexCount));
        }

        [TestCase(AOBakeType.AmbientOcclusion)]
        [TestCase(AOBakeType.Thickness)]
        public void VertexAoIsTheOneOfTheTriangles(AOBakeType type)
        {
            var mesh = Barrel();
            var twin = AsTriangles(mesh);
            var settings = new VertexAOSettings
            {
                sampleCount = 32, maxRadius = 2f, intensity = 1f, groundPlane = true, groundOffset = .01f, cosineWeighted = true, bakeType = type, useGPU = false,
            };
            var quads = VertexAOBaker.BakeMultiMesh(new List<(Mesh, Matrix4x4)> { (mesh, Matrix4x4.identity) }, settings)[mesh];
            var triangles = VertexAOBaker.BakeMultiMesh(new List<(Mesh, Matrix4x4)> { (twin, Matrix4x4.identity) }, settings)[twin];
            Assert.AreEqual(mesh.vertexCount, quads.Length);
            for (int v = 0; v < quads.Length; v++) Assert.AreEqual(triangles[v], quads[v], 1e-5f, "vertex " + v);
        }

        [Test]
        public void VertexColorsReadEveryFace()
        {
            var mesh = Barrel();
            var quads = VertexPaintMesh.Read(mesh, Matrix4x4.identity);
            var triangles = VertexPaintMesh.Read(AsTriangles(mesh), Matrix4x4.identity);
            Assert.AreEqual(2, quads.submeshTriangles.Length);
            for (int s = 0; s < 2; s++) CollectionAssert.AreEqual(triangles.submeshTriangles[s], quads.submeshTriangles[s]);
        }

        [Test]
        public void ThePrepareChecksFindWhatTheyFindOnTheTriangles()
        {
            var mesh = Barrel();
            // A quad with two of its corners on one point (a triangle in truth), and an open side.
            var indices = mesh.GetIndices(0);
            indices[1] = indices[0];
            mesh.SetIndices(indices.Take(indices.Length - 4).ToArray(), MeshTopology.Quads, 0);
            CollectionAssert.AreEqual(Findings(AsTriangles(mesh)), Findings(mesh));
            Assert.IsNotEmpty(Findings(mesh));

            static List<string> Findings(Mesh checkedMesh)
            {
                var report = new PrepareReport("Assets/Barrel.fbx");
                MeshValidation.Check(checkedMesh, "'Barrel'", false, ModelRequirements.Default, report);
                return report.Lines.Select(l => $"{l.level} {l.check}: {l.message}").ToList();
            }
        }

        [Test]
        public void VisibilityReadsEveryFace()
        {
            var mesh = Barrel();
            var origin = new Vector3(-2600f, 50f, 700f);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            owned.Add(cube);
            cube.layer = VisibilityLayer;
            cube.transform.position = origin;
            var material = cube.GetComponent<MeshRenderer>().sharedMaterial;
            cube.GetComponent<MeshRenderer>().sharedMaterials = new[] { material, material };
            var settings = new VisibilitySettings { layers = 1 << VisibilityLayer, terrainOccludes = false };
            var walking = new VisibilityWalking
            {
                vertices = new[] { origin + new Vector3(-4, 0, -4), origin + new Vector3(4, 0, -4), origin + new Vector3(4, 0, 4), origin + new Vector3(-4, 0, 4) },
                indices = new[] { 0, 2, 1, 0, 3, 2 },
                key = VisibilityWalking.Key(settings),
            };
            foreach (var shown in new[] { mesh, AsTriangles(mesh) })
            {
                cube.GetComponent<MeshFilter>().sharedMesh = shown;
                var scene = VisibilityScene.Capture(settings, walking, out string error);
                Assert.IsNotNull(scene, error);
                Assert.AreEqual(2 * Sides * Rings + 2 * Sides, scene.targets.Single().triangleCount, shown.GetTopology(0).ToString());
            }
        }

        [Test]
        public void ALevelIsOneSurface_AndMadeAgainStaysInItsMaterials()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var mesh = Barrel();
            var root = new GameObject("SM_Barrel");
            owned.Add(root);
            var child = new GameObject("Barrel_LOD0");
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var wood = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Wood" };
            owned.Add(wood);
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { wood, wood };
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);

            var made = LodPipelineOps.Generate(context, 1, new LodPipelineOps.Options { count = 1, ratios = new[] { .5f }, core = LodPipelineOps.CoreOptions.Default });
            Assert.IsTrue(made.ok, made.error);
            AssertWhole(LevelOf(context));

            var job = LodPipelineOps.RegenerateLevelJob(context.LodGroup, 1, .3f, LodPipelineOps.CoreOptions.Default, null, out string error);
            Assert.IsNull(error);
            // The level as a save without its second slot would have left it.
            LevelOf(context).sharedMaterials = new[] { wood };
            Assert.AreEqual(UiJobOutcome.Done, LodCoreGenerateTests.RunToEnd(job));
            AssertWhole(LevelOf(context));

            static MeshRenderer LevelOf(UvToolContext of) => (MeshRenderer)of.LodGroup.GetLODs()[1].renderers.Single();

            void AssertWhole(MeshRenderer level)
            {
                var made1 = level.GetComponent<MeshFilter>().sharedMesh;
                if (!owned.Contains(made1)) owned.Add(made1);
                Assert.Less(MeshFaces.TriangleCount(made1), MeshFaces.TriangleCount(mesh));
                Assert.AreEqual(made1.subMeshCount, level.sharedMaterials.Length, "every submesh is drawn");
                Assert.IsTrue(level.sharedMaterials.All(m => m == wood));
                // The barrel is closed: where the caps were a material apart from the side, each would keep its own rim.
                var edges = new Dictionary<(Vector3, Vector3), int>();
                var points = made1.vertices;
                var triangles = made1.triangles;
                for (int i = 0; i < triangles.Length; i++)
                {
                    Vector3 a = points[triangles[i]], b = points[triangles[i - i % 3 + (i + 1) % 3]];
                    edges.TryGetValue((a, b), out int there);
                    edges[(a, b)] = there + 1;
                }
                foreach (var (a, b) in edges.Keys) Assert.IsTrue(edges.ContainsKey((b, a)), $"an open edge at {a}");
            }
        }
    }
}
