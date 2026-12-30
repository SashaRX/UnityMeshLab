// FbxChannelWriteTests.cs — the strict FBX channel re-save: pairing FBX corners with
// Unity vertices (FbxCornerMatch), and, with the FBX SDK, editing one layer element
// of a real file while its polygons and other channels come through unchanged.
using System;
using System.Linq;
using NUnit.Framework;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Fbx;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
#endif

namespace SashaRX.MeshLab.Tests
{
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    internal sealed class Bench1035Watch : AssetPostprocessor
    {
        internal static List<string[]> Record;
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from)
            => Record?.Add(imported);
    }
#endif

    public class FbxChannelWriteTests
    {
        static float[] Positions(params (float x, float y)[] points) => points.SelectMany(p => new[] { p.x, p.y, 0f }).ToArray();

        /// <summary>Resolves all quad corners after vertex reordering, triangulation and Unity's mirrored import winding.</summary>
        [Test]
        public void Match_PairsEveryCornerOfAWeldedTriangulatedQuad()
        {
            // Corners of one quad (X mirrored as Unity imports it); the result mesh has the
            // four welded vertices in another order and two triangles against the corner order.
            var corners = Positions((0, 0), (-1, 0), (-1, 1), (0, 1));
            var vertices = Positions((-1, 1), (0, 0), (0, 1), (-1, 0));
            int[] triangles = { 1, 0, 3, 1, 2, 0 };
            var result = FbxCornerMatch.Match(new[] { 4 }, corners, vertices, triangles, new[] { 3, 3 }, null, (a, b) => a == b);
            Assert.AreEqual(0, result.unresolved + result.conflicts + result.missing);
            CollectionAssert.AreEqual(new[] { 1, 3, 0, 2 }, result.cornerToVertex);
        }

        /// <summary>A sliver quad welded shut pairs the corners whose position a neighbouring face still holds.</summary>
        [TestCase(0f, 2)] [TestCase(1e-5f, 0)]
        public void Match_PairsTheCornersOfASliverAWeldClosed(float weldTolerance, int unresolved)
        {
            // The sliver's long sides are 1e-6 apart; the weld kept the vertices of one side
            // (0, 1) for both, and the neighbouring triangle keeps its own at the other side (2, 3).
            var corners = Positions((0, 0), (1e-6f, 0), (1e-6f, 1), (0, 1), (1e-6f, 0), (5, 0), (1e-6f, 1));
            var vertices = Positions((0, 0), (0, 1), (1e-6f, 0), (1e-6f, 1), (5, 0));
            int[] triangles = { 0, 1, 1, 0, 1, 0, 2, 3, 4 };
            var result = FbxCornerMatch.Match(new[] { 4, 3 }, corners, vertices, triangles, new[] { 3, 3, 3 }, null,
                (a, b) => a == b, null, weldTolerance);
            Assert.AreEqual(unresolved, result.unresolved);
            Assert.AreEqual(0, result.conflicts + result.missing);
            CollectionAssert.AreEqual(unresolved == 0 ? new[] { 0, 0, 1, 1, 2, 4, 3 } : new[] { 0, -1, -1, 1, 2, 4, 3 }, result.cornerToVertex);
        }

        /// <summary>Imported winding must not hide different values at a polygon's shared triangle corners.</summary>
        [TestCase(false)] [TestCase(true)]
        public void Match_RefusesAValueSeamInsideAPolygon(bool imported)
        {
            // The quad's diagonal is a seam: corners 0 and 2 get different values from its two triangles.
            var corners = Positions((0, 0), (-1, 0), (-1, 1), (0, 1));
            var vertices = Positions((0, 0), (-1, 0), (-1, 1), (0, 1), (0, 0), (-1, 1));
            int[] triangles = { 0, 2, 1, 4, 3, 5 };
            float[] value = { 0, 1, 2, 3, 9, 8 };
            var result = FbxCornerMatch.Match(new[] { 4 }, corners, vertices, triangles, new[] { 3, 3 }, null,
                (a, b) => value[a] == value[b], imported ? new[] { 0, 2, 1, 0, 3, 2 } : null);
            Assert.AreEqual(2, result.conflicts);
            Assert.AreEqual(-1, result.cornerToVertex[0]);
            Assert.AreEqual(-1, result.cornerToVertex[2]);
            Assert.AreEqual(1, result.cornerToVertex[1]);
            Assert.AreEqual(3, result.cornerToVertex[3]);
        }

        /// <summary>Retains a valid imported triangle that faces against its polygon's aggregate normal.</summary>
        [Test]
        public void Match_ImportedTriangleWindingRetainsFoldedPolygonCorners()
        {
            var positions = Positions((0, 0), (-1, 0), (0, 1), (-.4f, .4f));
            int[] triangles = { 0, 2, 1, 0, 3, 2 };
            var result = FbxCornerMatch.Match(new[] { 4 }, positions, positions, triangles,
                new[] { 3, 3 }, null, (a,b) => a == b, triangles);
            Assert.AreEqual(0, result.unresolved + result.conflicts + result.missing);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, result.cornerToVertex);
        }

        /// <summary>Coincident front and back faces retain their own values with either winding source.</summary>
        [TestCase(false)] [TestCase(true)]
        public void Match_SeparatesDoubleSidedFacesByWinding(bool imported)
        {
            var corners = Positions((0, 0), (-1, 0), (-1, 1), (0, 0), (-1, 1), (-1, 0));
            var vertices = Positions((0, 0), (-1, 0), (-1, 1), (0, 0), (-1, 1), (-1, 0));
            int[] triangles = { 0, 2, 1, 3, 5, 4 };
            float[] value = { 1, 2, 3, 7, 8, 9 };
            var result = FbxCornerMatch.Match(new[] { 3, 3 }, corners, vertices, triangles, new[] { 3, 3 }, null,
                (a, b) => value[a] == value[b], imported ? triangles : null);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 }, result.cornerToVertex);
        }

        /// <summary>Two quads on one another facing the same way (doubled geometry) each take one of the result's copies.</summary>
        [TestCase(false)] [TestCase(true)]
        public void Match_GivesEachCopyOfADoubledPolygonItsOwnFaces(bool doubleSided)
        {
            var quad = Positions((0, 0), (-1, 0), (-1, 1), (0, 1));
            // The second copy starts at another corner; the result has each copy on its own
            // vertices (its own lightmap shell), and optionally one back-facing quad as well.
            var corners = quad.Concat(Positions((-1, 1), (0, 1), (0, 0), (-1, 0))).ToArray();
            var vertices = quad.Concat(quad).Concat(quad).ToArray();
            int[] triangles = { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };
            if (doubleSided) triangles = triangles.Concat(new[] { 8, 9, 10, 8, 10, 11 }).ToArray();
            var result = FbxCornerMatch.Match(new[] { 4, 4 }, corners, vertices, triangles,
                Enumerable.Repeat(3, triangles.Length / 3).ToArray(), null, (a, b) => a == b);
            Assert.AreEqual(0, result.unresolved + result.conflicts + result.missing);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 6, 7, 4, 5 }, result.cornerToVertex);
        }

        [Test]
        public void Match_PairsAFanAroundAPole()
        {
            // 400 triangles sharing one centre vertex; the import welds the ring and reverses
            // the winding. Each polygon finds only its own face, not the 400 around the pole.
            const int n = 400;
            var ring = Enumerable.Range(0, n + 1).Select(i => ((float)Math.Cos(i * 0.01), (float)Math.Sin(i * 0.01))).ToArray();
            var corners = Enumerable.Range(0, n).SelectMany(i => Positions((0, 0), ring[i], ring[i + 1])).ToArray();
            var vertices = Positions(new[] { (0f, 0f) }.Concat(ring).ToArray());
            var triangles = Enumerable.Range(0, n).SelectMany(i => new[] { 0, i + 2, i + 1 }).ToArray();
            var result = FbxCornerMatch.Match(Enumerable.Repeat(3, n).ToArray(), corners, vertices, triangles,
                Enumerable.Repeat(3, n).ToArray(), null, (a, b) => a == b);
            Assert.AreEqual(0, result.unresolved + result.conflicts + result.missing);
            for (int i = 0; i < n; i++)
                CollectionAssert.AreEqual(new[] { 0, i + 1, i + 2 }, result.cornerToVertex.Skip(i * 3).Take(3).ToArray());
        }

        [Test]
        public void Match_CountsCornersTheImportDropped()
        {
            var corners = Positions((0, 0), (-1, 0), (-1, 1));
            corners[6] = float.NaN;
            var result = FbxCornerMatch.Match(new[] { 3 }, corners, Positions((0, 0), (-1, 0)), new int[0], new int[0], null, (a, b) => true);
            Assert.AreEqual(1, result.missing);
            Assert.AreEqual(2, result.unresolved);
            Assert.IsTrue(result.cornerToVertex.All(v => v == -1));
        }

        /// <summary>
        /// A quad of zero area on its neighbour's edge (two corners at each end) neither
        /// conflicts with the neighbour's corners nor refuses its own differing values.
        /// </summary>
        [TestCase(false)] [TestCase(true)]
        public void Match_AZeroAreaPolygonOnAnEdgeNeitherConflictsWithItsNeighbourNorRefuses(bool imported)
        {
            var corners = Positions((0, 0), (-1, 0), (-1, 1), (0, 1), (0, 0), (-1, 0), (-1, 0), (0, 0));
            var vertices = Positions((0, 0), (-1, 0), (-1, 1), (0, 1), (0, 0), (-1, 0), (-1, 0), (0, 0));
            int[] triangles = { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };
            float[] value = { 0, 1, 2, 3, 9, 8, 7, 6 };
            var result = FbxCornerMatch.Match(new[] { 4, 4 }, corners, vertices, triangles, new[] { 3, 3, 3, 3 }, null,
                (a, b) => value[a] == value[b], imported ? triangles : null);
            Assert.AreEqual(0, result.unresolved + result.conflicts + result.missing);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, result.cornerToVertex.Take(4).ToArray());
            Assert.IsTrue(result.cornerToVertex.Skip(4).All(v => v >= 4), "the zero-area quad takes values of its own faces");
            Assert.AreEqual(4, result.zeroAreaChoices);
        }

        [Test]
        public void PolygonSplit_UsesAuditedImportTrianglesAndKeepsNeighbour()
        {
            var plan = FbxPolygonSplit.Plan(new[] { 4, 5 }, new[] { true, false, true, false, false, false, false, false, false },
                new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6, 4, 8, 7 });
            CollectionAssert.AreEqual(new[] { 3, 3, 5 }, plan.sizes);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 7, 8 }, plan.corners);
            CollectionAssert.AreEqual(new[] { 0, 0, 1 }, plan.polygons);
            Assert.AreEqual(1, plan.splitCount);
        }

        [TestCase(new[] { 0, 2, 1 })]
        [TestCase(new[] { 0, 2, 1, 0, 2, 1 })]
        public void PolygonSplit_RefusesIncompleteOrDuplicateTriangulation(int[] triangles)
            => Assert.Throws<InvalidOperationException>(() => FbxPolygonSplit.Plan(new[] { 4 }, new[] { true, false, true, false }, triangles));

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>A negative layer index (a corner Maya leaves without a UV) reads as no value and survives a write of the other corners.</summary>
        [Test]
        public void Layers_ACornerWithANegativeIndexHasNoValueAndKeepsItThroughAWrite()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Source");
            var mesh = FbxMesh.Create(scene, "Triangle");
            mesh.InitControlPoints(3);
            for (int i = 0; i < 3; i++) mesh.SetControlPointAt(new FbxVector4(i == 1 ? 1 : 0, i == 2 ? 1 : 0, 0), i);
            mesh.BeginPolygon(); for (int i = 0; i < 3; i++) mesh.AddPolygon(i); mesh.EndPolygon();
            mesh.CreateLayer();
            var uv = FbxLayerElementUV.Create(mesh, "map1");
            uv.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
            uv.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
            uv.GetDirectArray().Add(new FbxVector2(0.25, 0.5)); uv.GetDirectArray().Add(new FbxVector2(0.75, 0.5));
            foreach (int index in new[] { 0, 1, -1 }) uv.GetIndexArray().Add(index);
            mesh.GetLayer(0).SetUVs(uv, FbxLayerElement.EType.eTextureDiffuse);
            var topology = new FbxLayerChannels.Topology(mesh);

            var read = FbxLayerChannels.ReadUv(uv, topology);
            CollectionAssert.AreEqual(new[] { 0.25, 0.5, 0.75, 0.5 }, read.Take(4));
            Assert.IsTrue(double.IsNaN(read[4]) && double.IsNaN(read[5]), "the corner without an index has no value");

            FbxLayerChannels.WriteUv(mesh, 0, topology, new[] { 0.1, 0.2, 0, 0, 0, 0 }, new[] { true, false, false });
            var written = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[0], topology);
            CollectionAssert.AreEqual(new[] { 0.1, 0.2, 0.75, 0.5 }, written.Take(4));
            Assert.AreEqual(-1, FbxLayerChannels.UvElements(mesh)[0].GetIndexArray().GetAt(2), "an unwritten corner keeps its -1");

            FbxLayerChannels.WriteUv(mesh, 0, topology, new[] { 0.1, 0.2, 0.75, 0.5, 0.3, 0.4 }, new[] { false, false, true });
            CollectionAssert.AreEqual(new[] { 0.3, 0.4 }, FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[0], topology).Skip(4),
                "a written corner takes its value");
        }

        [TestCase(false)] [TestCase(true)]
        public void SplitMaterialSelectionIncludesEveryExpandedCorner(bool keepQuads)
        {
            var tag=new FbxChannelWrite.Tagged {cornerPositions=new float[7*3],
                submeshCorners=new[] {keepQuads?new[] {0,1,2,3}:new[] {0,1,2,0,2,3},new[] {4,5,6}},
                submeshFaceSizes=new[] {keepQuads?4:3,3}};
            var plan=FbxPolygonSplit.Plan(new[] {4,3},new[] {true,false,true,false,false,false,false},tag.TriangleCorners());
            FbxChannelWrite.ExpandTag(tag,plan,7);
            CollectionAssert.AreEquivalent(Enumerable.Range(0,6).ToArray(),tag.submeshCorners[0]);
            CollectionAssert.AreEqual(new[] {6,7,8},tag.submeshCorners[1]);
            Assert.IsTrue(tag.submeshFaceSizes.All(s=>s==3));
            for(int s=0;s<tag.submeshCorners.Length;++s)
                for(int i=0;i<tag.submeshCorners[s].Length;++i)
                    Assert.That(plan.corners[tag.submeshCorners[s][i]],s==0?Is.LessThan(4):Is.GreaterThanOrEqualTo(4));
        }

        string folder;
        MeshLabFbxFormat previousFormat;

        [SetUp]
        public void SetUp()
        {
            var settings = MeshLabProjectSettings.Instance;
            previousFormat = settings.fbxFormat;
            settings.fbxFormat = MeshLabFbxFormat.Binary;
            Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-channel-" + Guid.NewGuid().ToString("N")));
        }

        [TearDown]
        public void TearDown()
        {
            var settings = MeshLabProjectSettings.Instance;
            settings.fbxFormat = previousFormat;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        // Same fixture and timed region on both revisions. Every run starts from the same untouched FBX.
        [Test, Explicit("Run by name in an isolated Unity project")]
        public void Benchmark1035Save()
        {
            const string temp = "Assets/__MeshLabTemp";
            Assert.IsFalse(Directory.Exists(temp) || AssetDatabase.IsValidFolder(temp), "Use an empty scratch project.");
            string results = Path.GetFullPath("Library/MeshLab1035_" + Guid.NewGuid().ToString("N") + ".csv");
            bool cache = FbxImportCache.Enabled;
            var mode = AssetDatabase.ActiveRefreshImportMode;
            var project = EditorSettings.refreshImportMode;
            string source = Path.Combine(folder, "grid.fbx");
            var grid = BenchmarkGrid();
            WriteMeshes(source, ("Grid", grid));
            var bytes = File.ReadAllBytes(source);
            var rows = new List<string> { "unity,batch,project,session,scenario,iteration,ms,passes,tags,baseline,model" };
            try
            {
                FbxImportCache.Enabled = true;
                foreach (string scenario in new[] { "color", "far", "near", "high" })
                for (int iteration = -2; iteration < 20; iteration++)
                {
                    string dir = "Assets/Bench1035_" + Guid.NewGuid().ToString("N");
                    string path = dir + "/car.fbx";
                    Mesh work = null;
                    try
                    {
                        AssetDatabase.CreateFolder("Assets", Path.GetFileName(dir));
                        File.WriteAllBytes(path, bytes);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                        importer.isReadable = true;
                        importer.generateSecondaryUV = importer.swapUVChannels = false;
                        importer.meshCompression = scenario == "high" ? ModelImporterMeshCompression.High : ModelImporterMeshCompression.Off;
                        importer.SaveAndReimport();
                        var model = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                        work = UnityEngine.Object.Instantiate(model);
                        work.colors = Enumerable.Repeat(Color.red, work.vertexCount).ToArray();
                        float dx = scenario == "far" ? .03125f : scenario == "near" ? .001f : 0;
                        if (dx != 0) work.uv2 = work.uv2.Select(v => v + new Vector2(dx, 0)).ToArray();
                        var entries = new[] { new MeshEntry { fbxMesh = model, originalMesh = work } };
                        FbxImportCache.Clear();
                        var passes = new List<string[]>();
                        Bench1035Watch.Record = passes;
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var outcome = FbxChannelWrite.WriteOutcome(path, entries, FbxExportIntent.UV1 | FbxExportIntent.VertexColors, null, null);
                        clock.Stop();
                        Bench1035Watch.Record = null;

                        Assert.AreEqual(FbxWriteOutcome.Written, outcome);
                        Assert.AreEqual(mode, AssetDatabase.ActiveRefreshImportMode);
                        Assert.AreEqual(project, EditorSettings.refreshImportMode);
                        Assert.IsFalse(Directory.Exists(temp) || AssetDatabase.IsValidFolder(temp));
                        var saved = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                        var colors = saved.colors;
                        Assert.AreEqual(saved.vertexCount, colors.Length);
                        Assert.IsTrue(colors.All(c => c.r > .95f && c.g < .05f && c.b < .05f));
                        using var doc = FbxSourceDocument.Load(Path.GetFullPath(path));
                        var mesh = doc.Meshes.Single();
                        var topology = new FbxLayerChannels.Topology(mesh);
                        var sets = FbxLayerChannels.UvElements(mesh);
                        Assert.AreEqual(3, sets.Count);
                        foreach (int ch in new[] { 0, 1, 2 })
                        {
                            var actual = FbxLayerChannels.ReadUv(sets[ch], topology);
                            var expected = grid.uvs[ch];
                            Assert.AreEqual(expected.Length, actual.Length);
                            for (int i = 0; i < expected.Length; i++)
                            {
                                double want = (float)expected[i] + (ch == 1 && i % 2 == 0 ? dx : 0f);
                                if (actual[i] != want) Assert.Fail($"UV{ch} component {i} expected {want:R}, got {actual[i]:R}");
                            }
                        }
                        var paths = passes.SelectMany(p => p).ToArray();
                        int tags = paths.Count(p => p.StartsWith(temp + "/corner_tags_", StringComparison.Ordinal));
                        int baseline = paths.Count(p => p.StartsWith(temp + "/uv1_baseline_", StringComparison.Ordinal));
                        int written = paths.Count(p => p == path);
                        Assert.GreaterOrEqual(tags, 1);
                        Assert.GreaterOrEqual(written, 1);
                        if (iteration >= 0)
                            rows.Add(FormattableString.Invariant($"{Application.unityVersion},{Application.isBatchMode},{project},{mode},{scenario},{iteration},{clock.Elapsed.TotalMilliseconds:F4},{passes.Count},{tags},{baseline},{written}"));
                    }
                    finally
                    {
                        Bench1035Watch.Record = null;
                        if (work != null) UnityEngine.Object.DestroyImmediate(work);
                        Assert.IsTrue(AssetDatabase.DeleteAsset(dir));
                    }
                }
                File.WriteAllLines(results, rows);
                UnityEngine.Debug.Log("MeshLab 1035 CSV " + results);
            }
            finally
            {
                FbxImportCache.Clear();
                FbxImportCache.Enabled = cache;
                AssetDatabase.ActiveRefreshImportMode = mode;
            }
        }

        static FbxMeshData BenchmarkGrid()
        {
            const int n = 64, side = n + 1;
            var indices = Enumerable.Range(0, n * n).SelectMany(i =>
            {
                int a = i + i / n;
                return new[] { a, a + 1, a + side + 1, a + side };
            }).ToArray();
            var grid = new FbxMeshData
            {
                controlPoints = Enumerable.Range(0, side * side).SelectMany(i => new double[] { i % side, i / side, 0 }).ToArray(),
                polygonSizes = Enumerable.Repeat(4, n * n).ToArray(), polygonVertices = indices
            };
            for (int ch = 0; ch < 3; ch++)
            {
                grid.uvNames.Add("map" + (ch + 1));
                grid.uvs.Add(indices.SelectMany(i => new[] { (double)((i % side + ch) / 128f), (double)((i / side + ch) / 128f) }).ToArray());
            }
            return grid;
        }

        // A quad and a pentagon sharing an edge, UV0 per corner with a seam, colours per corner at full precision.
        [TestCase(0)] [TestCase(1)]
        public void LocalSplitIdentifiesDuplicateGeometryNamesByOrdinalAndRestoresNames(int ordinal)
        {
            string path = WriteSource(true);
            using var document = FbxSourceDocument.Load(path);
            var duplicate = FbxMesh.Create(document.Scene, document.Meshes[0].GetName());
            duplicate.InitControlPoints(4);
            duplicate.SetControlPointAt(new FbxVector4(30,0,0), 0);
            duplicate.SetControlPointAt(new FbxVector4(31,0,0), 1);
            duplicate.SetControlPointAt(new FbxVector4(31,1,0), 2);
            duplicate.SetControlPointAt(new FbxVector4(30,1,0), 3);
            duplicate.BeginPolygon(); for (int i = 0; i < 4; ++i) duplicate.AddPolygon(i); duplicate.EndPolygon();
            var node = FbxNode.Create(document.Scene, "OtherPart"); node.SetNodeAttribute(duplicate);
            document.Scene.GetRootNode().AddChild(node); document.Meshes.Add(duplicate);
            var names = document.Meshes.Select(mesh => mesh.GetName()).ToArray();
            int[] sizes = ordinal == 0 ? new[] { 4,5 } : new[] { 4 };
            var conflicts = new bool[sizes.Sum()]; conflicts[0] = true;
            int[] triangles = ordinal == 0 ? new[] { 0,1,2,0,2,3,4,5,6,4,6,7,4,7,8 } : new[] { 0,1,2,0,2,3 };
            var plan = FbxPolygonSplit.Plan(sizes, conflicts, triangles);
            document.SplitPolygons(new Dictionary<int,FbxPolygonSplit> { [ordinal] = plan });
            CollectionAssert.AreEqual(names, document.Meshes.Select(mesh => mesh.GetName()));
            Assert.AreEqual(ordinal == 0 ? 3 : 2, document.Meshes[0].GetPolygonCount());
            Assert.AreEqual(ordinal == 1 ? 2 : 1, document.Meshes[1].GetPolygonCount());
            Assert.AreEqual("Part", document.Scene.GetRootNode().GetChild(0).GetName());
            Assert.AreEqual("OtherPart", document.Scene.GetRootNode().GetChild(1).GetName());
        }

        string WriteSource(bool binary, string version = "FBX201400", bool withCollision = false, bool withMaterial = false,
            string collisionName = "Part_COL", string emptyName = null)
        {
            string path = Path.Combine(folder, "source.fbx");
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Source");
            var mesh = FbxMesh.Create(scene, "PartMesh");
            mesh.InitControlPoints(7);
            double[,] points = { { 0, 0 }, { 10, 0 }, { 10, 10 }, { 0, 10 }, { 20, 0 }, { 25, 8 }, { 18, 14 } };
            for (int i = 0; i < 7; i++) mesh.SetControlPointAt(new FbxVector4(points[i, 0], points[i, 1], 0), i);
            int[][] polygons = { new[] { 0, 1, 2, 3 }, new[] { 1, 4, 5, 6, 2 } };
            foreach (var polygon in polygons)
            {
                mesh.BeginPolygon();
                foreach (int i in polygon) mesh.AddPolygon(i);
                mesh.EndPolygon();
            }
            var node = FbxNode.Create(scene, withMaterial ? "Part_LOD0" : "Part");
            node.SetNodeAttribute(mesh);
            if (withMaterial)
            {
                var modelRoot = FbxNode.Create(scene, "ModelRoot");
                scene.GetRootNode().AddChild(modelRoot);
                modelRoot.AddChild(node);
            }
            else scene.GetRootNode().AddChild(node);
            mesh.CreateLayer();
            var uv = FbxLayerElementUV.Create(mesh, "map1");
            uv.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
            uv.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
            for (int i = 0; i < 7; i++) uv.GetDirectArray().Add(new FbxVector2(i * 0.1 + 1e-9, i * 0.05));
            uv.GetDirectArray().Add(new FbxVector2(0.987654321, 0.123456789));
            foreach (var (polygon, p) in polygons.Select((polygon, p) => (polygon, p)))
                foreach (int i in polygon) uv.GetIndexArray().Add(p == 1 && i == 2 ? 7 : i);
            mesh.GetLayer(0).SetUVs(uv, FbxLayerElement.EType.eTextureDiffuse);
            var colors = FbxLayerElementVertexColor.Create(mesh, "colorSet1");
            colors.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
            colors.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
            for (int c = 0; c < 9; c++) colors.GetDirectArray().Add(new FbxColor(0.123456789 + c * 0.01, 0.5, 0.25, 1));
            mesh.GetLayer(0).SetVertexColors(colors);
            if (withMaterial)
            {
                node.AddMaterial(FbxSurfacePhong.Create(scene, "AuthoredStone"));
                var materials = FbxLayerElementMaterial.Create(mesh, "Materials");
                materials.SetMappingMode(FbxLayerElement.EMappingMode.eAllSame);
                materials.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
                materials.GetIndexArray().Add(0);
                mesh.GetLayer(0).SetMaterials(materials);
            }
            if (withCollision)
            {
                var data = new FbxMeshData {
                    controlPoints = new double[] { 0, 0, 0, 10, 0, 0, 0, 10, 0 },
                    polygonSizes = new[] { 3 }, polygonVertices = new[] { 0, 1, 2 },
                    colors = new double[] { .1, .2, .3, 1, .4, .5, .6, 1, .7, .8, .9, 1 }
                };
                data.uvNames.Add("map1"); data.uvs.Add(new double[] { 0, 0, 1, 0, 0, 1 });
                var collision = FbxNode.Create(scene, collisionName);
                collision.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, collisionName, data));
                scene.GetRootNode().AddChild(collision);
            }
            if (emptyName != null)
            {
                // A node whose geometry has no points or polygons, its UV set and lightmap set
                // empty, as Blender writes an object whose faces were all deleted.
                var empty = FbxMesh.Create(scene, emptyName);
                empty.CreateLayer();
                var emptyUv = FbxLayerElementUV.Create(empty, "UVMap");
                emptyUv.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
                emptyUv.SetReferenceMode(FbxLayerElement.EReferenceMode.eIndexToDirect);
                empty.GetLayer(0).SetUVs(emptyUv, FbxLayerElement.EType.eTextureDiffuse);
                var emptyNode = FbxNode.Create(scene, emptyName);
                emptyNode.SetNodeAttribute(empty);
                scene.GetRootNode().AddChild(emptyNode);
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription(binary ? "FBX binary (*.fbx)" : "FBX ascii (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.SetFileExportVersion(version) && exporter.Export(scene));
            return path;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AWeldRequiresTheSameSharedCornersAfterReordering(bool sameJoin)
        {
            // Both results have five vertices and the same two faces. One shares A across
            // the diagonal, the other shares C instead. Face order and vertex IDs differ.
            var a = Vector3.zero;
            var b = new Vector3(1, 0);
            var c = new Vector3(1, 1);
            var d = new Vector3(0, 1);
            var expected = new[] { a, b, c, c, d };
            var actual = new[] { d, c, a, b, sameJoin ? c : a };
            int[][] wanted = { new[] { 0, 1, 2, 0, 3, 4 } };
            int[][] found = { sameJoin ? new[] { 4, 0, 2, 3, 1, 2 } : new[] { 1, 0, 4, 3, 1, 2 } };
            Assert.AreEqual(sameJoin, FbxStructureWrite.SameWeldConnectivity(expected, wanted, actual, found));
        }

        [Test]
        public void AWeldIsKeptWhereTheImportSplitsOrSharesVerticesItself()
        {
            // The Weld shares A and C across the diagonal; the import holds C twice.
            var a = Vector3.zero;
            var b = new Vector3(1, 0);
            var c = new Vector3(1, 1);
            var d = new Vector3(0, 1);
            var welded = new[] { a, b, c, d };
            var split = new[] { a, b, c, c, d };
            int[][] weldedFaces = { new[] { 0, 1, 2, 0, 2, 3 } };
            int[][] splitFaces = { new[] { 0, 1, 2, 0, 3, 4 } };
            // The two C are one point twice (separate points of the file) unless they differ in a channel.
            Assert.IsFalse(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, split, splitFaces));
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, split, splitFaces, null, (x, y) => false));
            // An import that shares what the result keeps apart has the same corners.
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(split, splitFaces, welded, weldedFaces));
            // A corner with another written value is not the result's corner.
            Assert.IsFalse(FbxStructureWrite.SameWeldConnectivity(split, splitFaces, welded, weldedFaces, (x, y) => x == 3 ? "UV0 differs" : null));
            // A join keeps one of the points it joins: a position within the Weld's reach is the same place.
            var near = new[] { a, b, new Vector3(1.000001f, 1), d };
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, near, weldedFaces));
            Assert.IsFalse(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, new[] { a, b, new Vector3(1.001f, 1), d }, weldedFaces));
            // A triangle without area has no corner values to compare.
            int[][] sliver = { new[] { 0, 1, 1 } };
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(welded, sliver, welded, sliver, (x, y) => "differs", (x, y) => false));
        }

        [Test]
        public void AWeldIsKeptWhereAPolygonHoldsTwoOfItsPoints()
        {
            // The Weld made B and its twin one vertex; a polygon without area holds both, and a
            // polygon cannot hold one point twice, so the file keeps them apart.
            var a = Vector3.zero;
            var b = new Vector3(1, 0);
            var c = new Vector3(1, 1);
            var welded = new[] { a, b, c };
            var apart = new[] { a, b, c, b };
            int[][] weldedFaces = { new[] { 0, 1, 2, 0, 1, 1 } };
            int[][] apartFaces = { new[] { 0, 1, 2, 0, 1, 3 } };
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, apart, apartFaces));
            // Twins that share no triangle are points the file could have joined.
            int[][] unjoined = { new[] { 0, 1, 2, 0, 3, 3 } };
            Assert.IsFalse(FbxStructureWrite.SameWeldConnectivity(welded, weldedFaces, apart, unjoined));
        }

        [Test]
        public void AWeldIsComparedThroughCoincidentFaces()
        {
            // One triangle twice, each copy on its own vertices and with its own values; the
            // import lists the copies the other way round.
            var a = Vector3.zero;
            var b = new Vector3(1, 0);
            var c = new Vector3(1, 1);
            var expected = new[] { a, b, c, a, b, c };
            var actual = new[] { c, b, a, c, b, a };
            int[][] wanted = { new[] { 0, 1, 2, 3, 4, 5 } };
            int[][] found = { new[] { 2, 1, 0, 5, 4, 3 } };
            // Wanted vertices 0-2 take found 3-5 and the reverse.
            Func<int, int, string> crossed = (x, y) => (x < 3) != (y < 3) ? null : "another copy";
            Assert.IsTrue(FbxStructureWrite.SameWeldConnectivity(expected, wanted, actual, found, crossed));
            Assert.IsFalse(FbxStructureWrite.SameWeldConnectivity(expected, wanted, actual, found, (x, y) => "no copy"));
        }

        // Both meshes start as a square with its diagonal split (six control points).
        // The second has either a deformer or one per-point normal the import ignores.
        static void WriteWeldPair(string path, bool deformed)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "WeldPair");
            foreach (string name in new[] { "Writable", "Blocked" })
            {
                var data = new FbxMeshData {
                    controlPoints = new double[] { 0,0,0, 100,0,0, 100,100,0, 0,0,0, 100,100,0, 0,100,0 },
                    polygonSizes = new[] { 3, 3 }, polygonVertices = new[] { 0, 1, 2, 3, 4, 5 }
                };
                var mesh = FbxStructureEdit.CreateMesh(scene, name, data);
                var node = FbxNode.Create(scene, name);
                node.SetNodeAttribute(mesh);
                scene.GetRootNode().AddChild(node);
                if (name != "Blocked") continue;
                if (deformed)
                {
                    var shape = FbxShape.Create(scene, "Raised");
                    shape.InitControlPoints(6);
                    for (int i = 0; i < 6; ++i)
                    {
                        var point = mesh.GetControlPointAt(i);
                        shape.SetControlPointAt(new FbxVector4(point.X, point.Y, 1), i);
                    }
                    var channel = FbxBlendShapeChannel.Create(scene, "Raised");
                    channel.AddTargetShape(shape);
                    var blend = FbxBlendShape.Create(scene, "Blend");
                    blend.AddBlendShapeChannel(channel);
                    mesh.AddDeformer(blend);
                }
                else
                {
                    var normals = FbxLayerElementNormal.Create(mesh, "Normals");
                    normals.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
                    normals.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
                    for (int i = 0; i < 6; ++i)
                        normals.GetDirectArray().Add(new FbxVector4(0, 0, i == 4 ? -1 : 1));
                    FbxLayerChannels.Layer(mesh, 0).SetNormals(normals);
                }
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        public void DocumentSaveReleasesOnlyTheFullyImportedWeld(bool deformed, bool failFirstImport)
        {
            string assetFolder = "Assets/MeshLabWeld_" + Guid.NewGuid().ToString("N");
            string path = assetFolder + "/pair.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            var root = new GameObject("Weld pair");
            var edits = new Dictionary<string, Mesh>();
            var filters = new Dictionary<string, MeshFilter>();
            try
            {
                WriteWeldPair(path, deformed);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true;
                importer.weldVertices = false;
                importer.importNormals = ModelImporterNormals.None;
                importer.importTangents = ModelImporterTangents.None;
                importer.importBlendShapes = false;
                importer.generateSecondaryUV = false;
                importer.materialImportMode = ModelImporterMaterialImportMode.None;
                importer.SaveAndReimport();
                var renderers = new List<Renderer>();
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>())
                {
                    Assert.AreEqual(6, mesh.vertexCount, mesh.name);
                    var go = new GameObject(mesh.name);
                    go.transform.SetParent(root.transform, false);
                    var filter = go.AddComponent<MeshFilter>();
                    filter.sharedMesh = mesh;
                    filters.Add(mesh.name, filter);
                    renderers.Add(go.AddComponent<MeshRenderer>());
                }
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.1f, renderers.ToArray()) });
                var ctx = new UvToolContext();
                ctx.Refresh(group);
                foreach (var entry in ctx.MeshEntries)
                {
                    Assert.IsTrue(MeshHygieneUtility.PrepareWritable(entry, "Weld", out var edit));
                    edits.Add(entry.fbxMesh.name, edit);
                    Assert.IsTrue(Uv0Analyzer.WeldInPlace(edit, WeldMode.ByPosition));
                    Assert.AreEqual(4, edit.vertexCount);
                }

                ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                int saveGroup = Undo.GetCurrentGroup();
                if (failFirstImport)
                {
                    ctx.Assets.DocumentImporter = (_, __) => throw new IOException("Injected Weld reimport failure");
                    UnityEngine.TestTools.LogAssert.Expect(LogType.Error,
                        new System.Text.RegularExpressions.Regex("Injected Weld reimport failure"));
                    ctx.Assets.ExportFbxPublic(true);
                    using (var disk = FbxSourceDocument.Load(Path.GetFullPath(path)))
                        Assert.AreEqual(4, disk.Meshes.Single(m => m.GetName() == "Writable").GetControlPointsCount());
                    foreach (var pair in edits)
                    {
                        Assert.IsTrue(pair.Value);
                        Assert.AreSame(pair.Value, filters[pair.Key].sharedMesh);
                        Assert.AreSame(pair.Value, ctx.MeshEntries.Single(e => e.meshFilter == filters[pair.Key]).sceneEditMesh);
                    }
                    ctx.Assets.DocumentImporter = AssetDatabase.ImportAsset;
                }
                ctx.Assets.ExportFbxPublic(true);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(saveGroup);
                using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
                {
                    Assert.AreEqual(4, saved.Meshes.Single(m => m.GetName() == "Writable").GetControlPointsCount());
                    Assert.AreEqual(deformed ? 6 : 5, saved.Meshes.Single(m => m.GetName() == "Blocked").GetControlPointsCount());
                }

                void CheckBlocked()
                {
                    var edit = edits["Blocked"];
                    Assert.IsTrue(edit);
                    Assert.AreEqual(4, edit.vertexCount);
                    Assert.AreSame(edit, filters["Blocked"].sharedMesh);
                    Assert.AreSame(edit, ctx.MeshEntries.Single(e => e.meshFilter == filters["Blocked"]).sceneEditMesh);
                    Assert.IsTrue(SceneEditRegistry.TryGetImported(filters["Blocked"], edit, out var behind));
                    Assert.AreEqual(deformed ? 6 : 5, behind.vertexCount);
                }
                Assert.IsFalse(edits["Writable"]);
                Assert.AreEqual(4, filters["Writable"].sharedMesh.vertexCount);
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(filters["Writable"].sharedMesh));
                CheckBlocked();
                Undo.PerformUndo();
                Assert.IsTrue(edits["Writable"]);
                Assert.AreEqual(edits["Writable"].SessionId(), filters["Writable"].sharedMesh.SessionId());
                CheckBlocked();
                Undo.PerformRedo();
                Assert.IsFalse(edits["Writable"]);
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(filters["Writable"].sharedMesh));
                CheckBlocked();
                ctx.Refresh(group);
                ctx.Assets.ExportFbxPublic(true);
                CheckBlocked();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                foreach (var edit in edits.Values) if (edit) UnityEngine.Object.DestroyImmediate(edit);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // The UV2 pipeline's Weld leaves a working copy (X_wc) on the entry, not a scene edit. The save that joins the
        // file's points releases that copy itself once the import confirms the Weld: the file is written, and the save
        // must finish (relink, sidecar, "written") instead of taking its own release for a reset of the working meshes.
        [Test]
        public void DocumentSaveOfAWeldedWorkingCopyFinishesAfterReleasingIt()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string assetFolder = "Assets/MeshLabWeldCopy_" + Guid.NewGuid().ToString("N");
            string path = assetFolder + "/pair.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            var root = new GameObject("Weld copy");
            Mesh copy = null;
            var warnings = new List<string>();
            void Listen(string message, string _, LogType type)
            {
                if (type == LogType.Warning || type == LogType.Error) warnings.Add(message);
            }
            try
            {
                WriteWeldPair(path, deformed: false);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true;
                importer.weldVertices = false;
                importer.importNormals = ModelImporterNormals.None;
                importer.importTangents = ModelImporterTangents.None;
                importer.generateSecondaryUV = false;
                importer.materialImportMode = ModelImporterMaterialImportMode.None;
                importer.SaveAndReimport();
                var renderers = new List<Renderer>();
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>())
                {
                    var go = new GameObject(mesh.name);
                    go.transform.SetParent(root.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    renderers.Add(go.AddComponent<MeshRenderer>());
                }
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.1f, renderers.ToArray()) });
                var ctx = new UvToolContext();
                ctx.Refresh(group);
                var entry = ctx.MeshEntries.Single(e => e.fbxMesh.name == "Writable");
                copy = MeshAccess.ReadableCopy(entry.Baseline);
                copy.name = entry.fbxMesh.name + "_wc";
                Assert.IsTrue(Uv0Analyzer.WeldInPlace(copy, WeldMode.ByPosition));
                Assert.AreEqual(4, copy.vertexCount);
                entry.originalMesh = copy;
                entry.wasWelded = true;

                ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
                // As a job, as the hub's Overwrite FBX runs it: past the write Cancel is held, and the steps that follow
                // the written file (the Weld finished, its working copy released, the relink) are steps of their own.
                IReadOnlyList<string> written = null;
                var job = new UiJob("Weld save test").InSlices("Saving FBX", () => ctx.Assets.SaveModelSteps(true, files => written = files));
                Application.logMessageReceived += Listen;
                try
                {
                    Assert.IsTrue(job.Start(pump: false), "The job starts");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (job.IsRunning && clock.ElapsedMilliseconds < 120000)
                    {
                        job.Advance();
                        if (job.IsRunning) System.Threading.Thread.Yield();
                    }
                    Assert.IsFalse(job.IsRunning, "The job ended");
                }
                finally { Application.logMessageReceived -= Listen; }
                CollectionAssert.AreEqual(new[] { path }, written, "The file counts as written.");

                using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
                    Assert.AreEqual(4, saved.Meshes.Single(m => m.GetName() == "Writable").GetControlPointsCount());
                Assert.IsEmpty(warnings.Where(w => w.Contains("released during the save")).ToList(), string.Join("\n", warnings));
                Assert.IsFalse(copy, "The save releases the working copy it wrote.");
                var after = ctx.MeshEntries.Single(e => e.fbxMesh != null && e.fbxMesh.name == "Writable");
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(after.fbxMesh));
                Assert.AreEqual(4, after.fbxMesh.vertexCount, "The context takes the written file's mesh.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        sealed class PreviewMaterialAsset : IDisposable
        {
            readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
            internal readonly string assetFolder = "Assets/MeshLabPreviewMaterials_" + Guid.NewGuid().ToString("N");
            internal string Path => assetFolder + "/source.fbx";
            internal string Output => assetFolder + "/saved.fbx";
            internal MeshEntry entry;

            internal PreviewMaterialAsset(string source)
            {
                try
                {
                    AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
                    File.WriteAllBytes(Path, File.ReadAllBytes(source));
                    AssetDatabase.ImportAsset(Path, ImportAssetOptions.ForceSynchronousImport);
                    var importer = (ModelImporter)AssetImporter.GetAtPath(Path);
                    importer.isReadable = true;
                    importer.generateSecondaryUV = false;
                    importer.meshCompression = ModelImporterMeshCompression.Off;
                    importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                    importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
                    importer.SaveAndReimport();
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Path));
                    owned.Add(instance);
                    var renderer = instance.GetComponentsInChildren<MeshRenderer>(true).Single();
                    var filter = renderer.GetComponent<MeshFilter>();
                    Assert.That(renderer.sharedMaterials.Length, Is.EqualTo(1));
                    Assert.IsTrue(EditorUtility.IsPersistent(renderer.sharedMaterial));
                    var working = Own(UnityEngine.Object.Instantiate(filter.sharedMesh));
                    working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                    entry = new MeshEntry { renderer = renderer, meshFilter = filter,
                        fbxMesh = filter.sharedMesh, originalMesh = working, lodIndex = 0 };
                }
                catch { Dispose(); throw; }
            }

            internal T Own<T>(T value) where T : UnityEngine.Object
            {
                owned.Add(value);
                return value;
            }

            internal Material Override(string name)
            {
                var material = Own(new Material(Shader.Find("Standard")) { name = name });
                AssetDatabase.CreateAsset(material, assetFolder + "/" + name + ".mat");
                return material;
            }

            internal MeshEntry Generated(Material material)
            {
                string name = MeshNaming.StripLod(MeshNaming.StripPipelineSuffixes(entry.fbxMesh.name)) + "_LOD1";
                var mesh = Own(UnityEngine.Object.Instantiate(entry.originalMesh));
                mesh.name = name;
                var go = Own(new GameObject(name));
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                return new MeshEntry { renderer = renderer, meshFilter = filter, originalMesh = mesh, lodIndex = 1 };
            }

            internal static Material Preview(params Renderer[] renderers)
            {
                CheckerTexturePreview.Apply(renderers.Select(r => (r, (Mesh)null)).ToList());
                var preview = renderers[0].sharedMaterial;
                Assert.AreEqual("Hidden/UnityMeshLab/CheckerUV2", preview.shader.name);
                Assert.IsFalse(EditorUtility.IsPersistent(preview));
                Assert.IsTrue(renderers.All(r => r.sharedMaterial == preview));
                return preview;
            }

            internal FbxStructurePlan Plan(params MeshEntry[] additional)
                => FbxStructureWrite.Plan(Path, new[] { entry }.Concat(additional)
                    .Select(e => (e, e.originalMesh)).ToList(), 0);

            public void Dispose()
            {
                try { CheckerTexturePreview.Restore(); }
                finally
                {
                    try
                    {
                        for (int i = owned.Count - 1; i >= 0; --i)
                            if (owned[i] && !EditorUtility.IsPersistent(owned[i])) UnityEngine.Object.DestroyImmediate(owned[i]);
                    }
                    finally { AssetDatabase.DeleteAsset(assetFolder); }
                }
            }
        }

        [TestCase(false, false, false, false)]
        [TestCase(false, false, true, false)]
        [TestCase(false, true, false, false)]
        [TestCase(false, true, true, false)]
        [TestCase(true, false, false, false)]
        [TestCase(true, false, true, false)]
        [TestCase(true, true, false, false)]
        [TestCase(true, true, true, false)]
        [TestCase(false, false, false, true)]
        [TestCase(false, false, true, true)]
        public void Write_TransferredUvSurvivesSaveAndRepeatedImport(bool swap, bool generated, bool variant, bool sidecar)
        {
            string assetFolder = "Assets/MeshLabTransferSave_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(assetFolder));
            Mesh transferred = null;
            Mesh working = null;
            bool previousSidecarMode = PostprocessorDefineManager.IsEnabled();
            try
            {
                string source = assetFolder + "/source.fbx", target = variant ? assetFolder + "/saved.fbx" : source;
                using (var document = FbxSourceDocument.Load(WriteSource(true)))
                {
                    var mesh = document.Meshes[0];
                    var topology = new FbxLayerChannels.Topology(mesh);
                    FbxLayerChannels.WriteUv(mesh, 1, topology,
                        Enumerable.Repeat(0.1, topology.CornerCount * 2).ToArray(),
                        Enumerable.Repeat(true, topology.CornerCount).ToArray());
                    document.Save(Path.GetFullPath(source));
                }
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.swapUVChannels = swap;
                importer.generateSecondaryUV = generated;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single();
                transferred = UnityEngine.Object.Instantiate(imported);
                // A result channel with a different value at each position, independent of
                // vertex numbering and of the importer's generated lightmap UVs.
                transferred.uv2 = transferred.vertices.Select(TransferredUv).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = imported, transferredMesh = transferred };
                MeshUv2Entry sync = null;
                if (sidecar)
                {
                    PostprocessorDefineManager.SetEnabled(true);
                    working = UnityEngine.Object.Instantiate(imported);
                    entry.originalMesh = working;
                    // The hub captures its sidecar before the write, then stores it after
                    // the FBX imports. The next import must replay the same transferred UVs.
                    Assert.IsTrue(SidecarStore.TryBuildEntry(entry, transferred, false, default, out sync));
                }
                var sourceBytes = File.ReadAllBytes(source);
                string sourceGuid = AssetDatabase.AssetPathToGUID(source);

                Assert.IsTrue(FbxChannelWrite.Write(source, new[] { entry }, FbxExportIntent.UV1, target, null));
                if (sync != null) SidecarStore.SaveEntries(target, new[] { sync });
                Assert.AreEqual(sourceGuid, AssetDatabase.AssetPathToGUID(source), "source GUID");
                if (variant) CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(source), "save-as preserves source");
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(target)).generateSecondaryUV);
                for (int pass = 0; pass < 2; pass++)
                {
                    var saved = AssetDatabase.LoadAllAssetsAtPath(target).OfType<Mesh>().Single();
                    Assert.AreEqual(saved.vertexCount, saved.uv2.Length, "written lightmap channel");
                    for (int v = 0; v < saved.vertexCount; v++)
                        Assert.That(Vector2.Distance(TransferredUv(saved.vertices[v]), saved.uv2[v]), Is.LessThan(1e-6f), $"import {pass}, vertex {v}");
                    AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                }
                using var written = FbxSourceDocument.Load(Path.GetFullPath(target));
                CollectionAssert.AreEqual(new[] { 4, 5 }, new FbxLayerChannels.Topology(written.Meshes[0]).polygonSizes,
                    "the transfer save preserves source polygons");
            }
            finally
            {
                if (transferred != null) UnityEngine.Object.DestroyImmediate(transferred);
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                if (sidecar) PostprocessorDefineManager.SetEnabled(previousSidecarMode);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // The UV2 kept beside the FBX reaches the file from a model imported with Read/Write off too: with it unwritten,
        // taking it out of the sidecar next would lose it.
        [Test]
        public void Write_TakesTheUv2KeptBesideTheFbx_WithReadWriteOff()
        {
            string assetFolder = "Assets/MeshLabKeptUv2_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(assetFolder));
            Mesh transferred = null;
            bool previousSidecarMode = PostprocessorDefineManager.IsEnabled();
            try
            {
                string source = assetFolder + "/source.fbx";
                using (var document = FbxSourceDocument.Load(WriteSource(true)))
                {
                    var mesh = document.Meshes[0];
                    var topology = new FbxLayerChannels.Topology(mesh);
                    FbxLayerChannels.WriteUv(mesh, 1, topology,
                        Enumerable.Repeat(0.1, topology.CornerCount * 2).ToArray(),
                        Enumerable.Repeat(true, topology.CornerCount).ToArray());
                    document.Save(Path.GetFullPath(source));
                }
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single();
                transferred = UnityEngine.Object.Instantiate(imported);
                transferred.uv2 = transferred.vertices.Select(TransferredUv).ToArray();
                Assert.IsTrue(SidecarStore.TryBuildEntry(new MeshEntry { fbxMesh = imported, originalMesh = imported, transferredMesh = transferred },
                    transferred, false, default, out var kept));
                PostprocessorDefineManager.SetEnabled(true);
                SidecarStore.SaveEntries(source, new[] { kept });
                importer.isReadable = false;
                importer.SaveAndReimport();

                MeshEntry Untouched()
                {
                    var mesh = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single();
                    Assert.IsFalse(mesh.isReadable, "the model stays imported with Read/Write off");
                    return new MeshEntry { fbxMesh = mesh, originalMesh = mesh };
                }
                Assert.IsTrue(FbxChannelWrite.MayWriteChannels(source, new[] { Untouched() }, FbxExportIntent.UV1), "the file does not have the UV2 yet");
                Assert.IsTrue(FbxChannelWrite.Write(source, new[] { Untouched() }, FbxExportIntent.UV1, source, null));

                // Another UV2 beside the FBX comes in the same mesh object: the save before it is no reason to skip this one.
                kept.uv2 = kept.uv2.Select(uv => uv + Vector2.one * 0.01f).ToArray();
                SidecarStore.SaveEntries(source, new[] { kept });
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Assert.IsTrue(FbxChannelWrite.MayWriteChannels(source, new[] { Untouched() }, FbxExportIntent.UV1), "a new UV2 is a new edit");
                Assert.IsTrue(FbxChannelWrite.Write(source, new[] { Untouched() }, FbxExportIntent.UV1, source, null));

                SidecarStore.ClearUv2Entries(new[] { source });
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var saved = MeshAccess.Readable(Untouched().fbxMesh, out bool isCopy);
                try
                {
                    var vertices = saved.vertices;
                    var uv2 = saved.uv2;
                    Assert.AreEqual(vertices.Length, uv2.Length, "written lightmap channel");
                    for (int v = 0; v < vertices.Length; v++)
                        Assert.That(Vector2.Distance(TransferredUv(vertices[v]) + Vector2.one * 0.01f, uv2[v]), Is.LessThan(1e-5f), $"vertex {v}");
                }
                finally { if (isCopy) UnityEngine.Object.DestroyImmediate(saved); }
            }
            finally
            {
                if (transferred != null) UnityEngine.Object.DestroyImmediate(transferred);
                PostprocessorDefineManager.SetEnabled(previousSidecarMode);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [TestCase(false, false, false)] [TestCase(false, false, true)]
        [TestCase(false, true, false)] [TestCase(false, true, true)]
        [TestCase(true, false, false)] [TestCase(true, false, true)]
        [TestCase(true, true, false)] [TestCase(true, true, true)]
        public void DocumentWriteDetectsTransferGeometryWithoutEnablingReadWrite(bool readable, bool subdivide, bool variant)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var original = asset.entry.originalMesh;
            var faces = Enumerable.Range(0, original.triangles.Length / 3)
                .SelectMany(f => Enumerable.Repeat(f, subdivide && f == 0 ? 3 : 1)).ToArray();
            var barycentrics = new List<Vector3>();
            for (int f = 0; f < original.triangles.Length / 3; ++f) {
                if (subdivide && f == 0) {
                    var center = Vector3.one / 3;
                    barycentrics.AddRange(new[] {Vector3.right, Vector3.up, center,
                        Vector3.up, Vector3.forward, center, Vector3.forward, Vector3.right, center});
                }
                else barycentrics.AddRange(new[] {Vector3.right, Vector3.up, Vector3.forward});
            }
            var positions = original.vertices; var triangles = original.triangles;
            var uv = barycentrics.Select((w, c) => TransferredUv(positions[triangles[faces[c / 3] * 3]] * w.x
                + positions[triangles[faces[c / 3] * 3 + 1]] * w.y + positions[triangles[faces[c / 3] * 3 + 2]] * w.z)).ToArray();
            var working = asset.Own(ReverseUvRefinedMesh.Copy(original, faces, barycentrics.ToArray(), uv));
            asset.entry.transferredMesh = working;
            var snapshot = TransferMeshSnapshot.Capture(working);
            var importer = (ModelImporter)AssetImporter.GetAtPath(asset.Path);
            importer.isReadable = readable;
            importer.SaveAndReimport();
            asset.entry.fbxMesh = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            byte[] source = File.ReadAllBytes(asset.Path);
            string guid = AssetDatabase.AssetPathToGUID(asset.Path);
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            using var plan = FbxStructureWrite.Plan(asset.Path, new List<(MeshEntry, Mesh)> {(asset.entry, working)}, 0);
            Assert.AreEqual(subdivide ? 1 : 0, plan.reshaped.Count, "Read/Write must not hide changed triangles or turn UV-only seams into geometry edits.");
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length, "Geometry comparison owns its temporary readable snapshots.");
            string target = variant ? asset.Output : asset.Path;
            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] {asset.entry.PreviewCopy(working)},
                FbxChannelWrite.Supported, target, null, plan));
            Assert.AreEqual(readable, ((ModelImporter)AssetImporter.GetAtPath(asset.Path)).isReadable);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(asset.Path));
            if (variant) CollectionAssert.AreEqual(source, File.ReadAllBytes(asset.Path));
            using (var document = FbxSourceDocument.Load(System.IO.Path.GetFullPath(target))) {
                var sizes = new FbxLayerChannels.Topology(document.Meshes.Single()).polygonSizes;
                if (subdivide) Assert.IsTrue(sizes.All(n => n == 3));
                else CollectionAssert.AreEqual(new[] {4, 5}, sizes, "UV-only work preserves source polygons.");
            }
            for (int pass = 0; pass < 2; ++pass) {
                var saved = AssetDatabase.LoadAllAssetsAtPath(target).OfType<Mesh>().Single();
                var read = MeshAccess.Readable(saved, out bool owns);
                try {
                    AssertTransferredTriangles(working, read);
                }
                finally {if (owns) UnityEngine.Object.DestroyImmediate(read);}
                AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            }
            CollectionAssert.AreEqual(snapshot, TransferMeshSnapshot.Capture(working));
        }

        // PR #508: unlike the transfer-geometry test above, BOTH the imported mesh and
        // the AO save clone must have Read/Write off. Reuse the PR #504 AO tests' real
        // Apply / SaveEntries / ExportFbx path, with only the computed AO supplied here.
        [TestCase(false, AOTargetChannel.UV2_X)]
        [TestCase(false, AOTargetChannel.VertexColorR)]
        [TestCase(false, AOTargetChannel.VertexColorG)]
        [TestCase(false, AOTargetChannel.VertexColorB)]
        [TestCase(false, AOTargetChannel.VertexColorA)]
        [TestCase(false, AOTargetChannel.VertexColorRGB)]
        [TestCase(true, AOTargetChannel.UV2_X)]
        [TestCase(true, AOTargetChannel.VertexColorR)]
        public void VertexAo_ApplySaveProjectExportReimportPreservesChannels(bool readable, AOTargetChannel channel)
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), readable);
            var originalFile = new VertexAoFileState(asset.Path);
            for (int pass = 0; pass < 2; ++pass)
            {
                var imported = asset.Imported();
                var expected = new VertexAoMeshState(imported);
                // Values depend on an unchanged UV key, not Unity's vertex numbering.
                var values = expected.Values(pass);
                expected.ApplyExpected(channel, values);
                var tool = asset.Tool(channel, values);
                var before = File.ReadAllBytes(asset.Path);

                asset.ApplyAndSaveProject(tool);
                expected.AssertMatches(asset.Imported());
                CollectionAssert.AreEqual(before, File.ReadAllBytes(asset.Path), "Apply / Save Project must not write the FBX.");
                var entry = asset.SaveEntry(tool, channel);
                expected.AssertMatches(entry.originalMesh);
                // The clone equals the clean imported mesh. Only the tool's marks must
                // let it through, including when neither mesh is readable (#507/#508):
                // the entry's, and the one kept on a mesh written in place (VertexChannels).
                entry.writtenChannels = FbxExportIntent.None;
                VertexChannels.ForgetWritten(entry.fbxMesh);
                VertexChannels.ForgetWritten(entry.originalMesh);
                Assert.IsFalse(FbxChannelWrite.HasEdits(entry, AoIntent(channel)));
                entry.writtenChannels = AoIntent(channel);
                asset.AssertCaptured(entry, AoIntent(channel));

                int requests = asset.exportRequests;
                tool.ExportFbx(true);
                Assert.AreEqual(requests + 1, asset.exportRequests, "Exercise the public Save to FBX action.");
                CollectionAssert.AreNotEqual(before, File.ReadAllBytes(asset.Path), "Each different AO result must reach disk.");
                AssertVertexAoFile(originalFile, expected, channel, asset.Path);
                asset.AssertImporterUnchanged();
                expected.AssertMatches(asset.Reimport());
                asset.AssertImporterUnchanged();

                // Same computed values, including colour-byte quantization, must be a
                // disk no-op even though Apply and writtenChannels advertise an edit.
                var repeat = asset.Tool(channel, new VertexAoMeshState(asset.Imported()).Values(pass));
                var savedBytes = File.ReadAllBytes(asset.Path);
                var savedTime = File.GetLastWriteTimeUtc(asset.Path);
                asset.ApplyAndSaveProject(repeat);
                var repeatedEntry = asset.SaveEntry(repeat, channel);
                asset.AssertCaptured(repeatedEntry, AoIntent(channel));
                Assert.AreEqual(FbxWriteOutcome.Unchanged,
                    FbxChannelWrite.WriteOutcome(asset.Path, new[] { repeatedEntry }, AoIntent(channel), null, null));
                repeat.ExportFbx(true);
                CollectionAssert.AreEqual(savedBytes, File.ReadAllBytes(asset.Path), "Identical AO must not rewrite the file.");
                Assert.AreEqual(savedTime, File.GetLastWriteTimeUtc(asset.Path), "No atomic replacement for an unchanged channel.");
                expected.AssertMatches(asset.Reimport());
                asset.AssertImporterUnchanged();
            }
        }

        [TestCase(AOTargetChannel.UV2_X, false)]
        [TestCase(AOTargetChannel.UV2_X, true)]
        [TestCase(AOTargetChannel.VertexColorR, false)]
        [TestCase(AOTargetChannel.VertexColorR, true)]
        public void VertexAo_UnreadableCaptureHonoursOnlyTheRequestedWrittenChannel(AOTargetChannel channel, bool dirty)
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), false);
            var imported = asset.Imported();
            var clone = asset.Own(UnityEngine.Object.Instantiate(imported));
            Assert.IsFalse(clone.isReadable, "A readable clone would not exercise the #508 gate.");
            if (dirty) EditorUtility.SetDirty(imported);
            else EditorUtility.ClearDirty(imported);
            Assert.AreEqual(dirty, EditorUtility.IsDirty(imported));
            var entry = new MeshEntry { fbxMesh = imported, originalMesh = clone };
            var intent = AoIntent(channel);
            var other = intent == FbxExportIntent.UV2 ? FbxExportIntent.VertexColors : FbxExportIntent.UV2;
            var bytes = File.ReadAllBytes(asset.Path);
            var savedTime = File.GetLastWriteTimeUtc(asset.Path);
            string unwanted = asset.assetFolder + "/must-not-exist.fbx";

            foreach (var mark in new[] { FbxExportIntent.None, other })
            {
                entry.writtenChannels = mark;
                Assert.IsFalse(FbxChannelWrite.HasEdits(entry, intent), "Dirty alone or a different channel cannot open the unreadable gate.");
                Assert.AreEqual(FbxWriteOutcome.NotWritten,
                    FbxChannelWrite.WriteOutcome(asset.Path, new[] { entry }, intent, unwanted, null));
                Assert.IsFalse(File.Exists(unwanted));
                Assert.IsFalse(File.Exists(unwanted + ".meta"));
            }
            entry.writtenChannels = intent;
            asset.AssertCaptured(entry, intent);
            Assert.AreEqual(FbxWriteOutcome.Unchanged,
                FbxChannelWrite.WriteOutcome(asset.Path, new[] { entry }, intent, null, null),
                "A marked channel is captured, but the unchanged FBX must not be exported.");
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(asset.Path));
            Assert.AreEqual(savedTime, File.GetLastWriteTimeUtc(asset.Path));
            asset.AssertImporterUnchanged();
        }

        [TestCase(AOTargetChannel.UV2_X)]
        [TestCase(AOTargetChannel.VertexColorR)]
        public void VertexAo_SaveWithoutApplyPreservesUnreadableSource(AOTargetChannel channel)
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), false);
            var before = new VertexAoMeshState(asset.Imported());
            var originalFile = new VertexAoFileState(asset.Path);
            var expected = new VertexAoMeshState(asset.Imported());
            var values = expected.Values(0);
            expected.ApplyExpected(channel, values);
            var tool = asset.Tool(channel, values);
            var entry = asset.SaveEntry(tool, channel);
            expected.AssertMatches(entry.originalMesh);
            before.AssertMatches(asset.Imported());
            Assert.IsFalse(EditorUtility.IsDirty(asset.Imported()), "SaveEntries must not dirty the imported baseline.");
            asset.AssertCaptured(entry, AoIntent(channel));
            tool.ExportFbx(true);
            Assert.AreEqual(1, asset.exportRequests);
            AssertVertexAoFile(originalFile, expected, channel, asset.Path);
            expected.AssertMatches(asset.Reimport());
            asset.AssertImporterUnchanged();
        }

        [TestCase(AOTargetChannel.UV2_X)]
        [TestCase(AOTargetChannel.VertexColorR)]
        public void VertexAo_NoComputedAoDoesNotExportUnreadableImport(AOTargetChannel channel)
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), false);
            var bytes = File.ReadAllBytes(asset.Path);
            var savedTime = File.GetLastWriteTimeUtc(asset.Path);
            var tool = asset.Tool(channel, null);
            Assert.IsFalse(tool.CanExportFbx);
            Assert.IsEmpty(tool.SaveEntries(asset.owned));
            tool.ExportFbx(true);
            Assert.AreEqual(0, asset.exportRequests, "Without computed AO, not even a file should be offered for export.");
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(asset.Path));
            Assert.AreEqual(savedTime, File.GetLastWriteTimeUtc(asset.Path));
            Assert.IsFalse(EditorUtility.IsDirty(asset.Imported()));
            asset.AssertImporterUnchanged();
        }

        /// <summary>Bake &amp; Export Variants writes the variant's colour from a Read/Write-disabled
        /// import too, and leaves the source file and its imported mesh as they were.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void VariantExport_WritesTheColourOfAnUnreadableImport(bool readable)
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), readable);
            VertexChannels.LastAppliedTargetChannel = null; // No AO UV channel rides along with the colours.
            var imported = asset.Imported();
            var before = new VertexAoMeshState(imported);
            var bytes = File.ReadAllBytes(asset.Path);
            var node = new GameObject(imported.name);
            try
            {
                var filter = node.AddComponent<MeshFilter>();
                filter.sharedMesh = imported;
                var entry = new MeshEntry { renderer = node.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = imported, fbxMesh = imported };
                if (!readable)
                    Assert.IsFalse(FbxChannelWrite.HasEdits(entry, FbxExportIntent.VertexColors),
                        "The bug's condition: the unreadable scene entry alone counts as unedited.");
                var hidden = HiddenMeshes(imported.name);
                var red = new Color32(255, 0, 0, 255);

                var results = VariantExportPipeline.ExportVariants(new UvToolContext().Assets, asset.Path, null,
                    new[] { entry }, new[] { new VariantExportPipeline.Variant { color = red, suffix = "Red" } });

                var result = results.Single();
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(asset.assetFolder + "/source_Red.fbx", result.fbxPath);
                var written = AssetDatabase.LoadAllAssetsAtPath(result.fbxPath).OfType<Mesh>().Single();
                var read = MeshAccess.Readable(written, out bool copy);
                try { CollectionAssert.AreEqual(Enumerable.Repeat(red, read.vertexCount).ToArray(), read.colors32, "Every vertex wears the variant's colour."); }
                finally { if (copy) UnityEngine.Object.DestroyImmediate(read); }
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(asset.Path), "The source FBX is not written.");
                before.AssertMatches(asset.Imported());
                Assert.AreSame(imported, entry.originalMesh, "The scene entry keeps its mesh.");
                Assert.AreEqual(FbxExportIntent.None, entry.writtenChannels);
                CollectionAssert.AreEquivalent(hidden, HiddenMeshes(imported.name), "The painted copies are destroyed.");
                asset.AssertImporterUnchanged();
            }
            finally { UnityEngine.Object.DestroyImmediate(node); }
        }

        /// <summary>A variant takes the colours alone: an AO channel applied to the model in a UV set
        /// (an unsaved edit of the source, the tab's last Apply) does not ride along into the variant.</summary>
        [Test]
        public void VariantExport_TakesNoAoChannelAppliedToTheModel()
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), true);
            VertexChannels.LastAppliedTargetChannel = AOTargetChannel.UV2_X;
            var imported = asset.Imported();
            var sourceUv2 = new List<Vector2>();
            imported.GetUVs(2, sourceUv2);
            Assert.IsNotEmpty(sourceUv2);
            // The AO Apply wrote into the working mesh's UV2.
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.name = imported.name;
            working.SetUVs(2, sourceUv2.Select(uv => new Vector2(0.123f, uv.y)).ToList());
            var node = new GameObject(imported.name);
            try
            {
                var filter = node.AddComponent<MeshFilter>();
                filter.sharedMesh = working;
                var entry = new MeshEntry { renderer = node.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = working, fbxMesh = imported };
                var red = new Color32(255, 0, 0, 255);

                var result = VariantExportPipeline.ExportVariants(new UvToolContext().Assets, asset.Path, null,
                    new[] { entry }, new[] { new VariantExportPipeline.Variant { color = red, suffix = "Red" } }).Single();

                Assert.IsTrue(result.ok, result.error);
                var written = AssetDatabase.LoadAllAssetsAtPath(result.fbxPath).OfType<Mesh>().Single();
                var read = MeshAccess.Readable(written, out bool copy);
                try
                {
                    CollectionAssert.AreEqual(Enumerable.Repeat(red, read.vertexCount).ToArray(), read.colors32);
                    var variantUv2 = new List<Vector2>();
                    read.GetUVs(2, variantUv2);
                    CollectionAssert.AreEqual(sourceUv2, variantUv2, "The variant's UV2 is the source file's, not the working mesh's AO.");
                }
                finally { if (copy) UnityEngine.Object.DestroyImmediate(read); }
            }
            finally { UnityEngine.Object.DestroyImmediate(node); }
        }

        /// <summary>The tab's job writes one variant a step: stopped after the first (Cancel), the
        /// first variant is whole on disk and the second never begun.</summary>
        [Test]
        public void VariantExportSteps_StopBetweenTwoVariants()
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), true);
            VertexChannels.LastAppliedTargetChannel = null;
            var imported = asset.Imported();
            var node = new GameObject(imported.name);
            try
            {
                var filter = node.AddComponent<MeshFilter>();
                filter.sharedMesh = imported;
                var entry = new MeshEntry { renderer = node.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = imported, fbxMesh = imported };
                var results = new List<VariantExportPipeline.Result>();
                var variants = new[]
                {
                    new VariantExportPipeline.Variant { color = Color.red, suffix = "Red" },
                    new VariantExportPipeline.Variant { color = Color.blue, suffix = "Blue" },
                };
                using (var steps = VariantExportPipeline.ExportVariantSteps(new UvToolContext().Assets, asset.Path, null,
                           new[] { entry }, variants, results))
                {
                    Assert.IsTrue(steps.MoveNext());
                    Assert.AreEqual(0.5f, steps.Current);
                    Assert.AreEqual(1, results.Count, "One variant a step.");
                    Assert.IsTrue(results[0].ok, results[0].error);
                }
                Assert.IsTrue(File.Exists(asset.assetFolder + "/source_Red.fbx"));
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(asset.assetFolder + "/source_Red.fbx"), "The first variant is imported.");
                Assert.IsFalse(File.Exists(asset.assetFolder + "/source_Blue.fbx"), "The variant after the stop is never begun.");
            }
            finally { UnityEngine.Object.DestroyImmediate(node); }
        }

        /// <summary>In a job's steps a Cancel pressed once a variant's file is written waits for its prefab: the first
        /// variant is whole, in the colours its stack gives, and the second never begun.</summary>
        [Test]
        public void VariantExportSteps_CancelledPastTheWrite_FinishTheVariant()
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), true);
            VertexChannels.LastAppliedTargetChannel = null;
            var imported = asset.Imported();
            var node = new GameObject(imported.name);
            GameObject instance = null;
            try
            {
                node.AddComponent<MeshFilter>().sharedMesh = imported;
                node.AddComponent<MeshRenderer>();
                var prefab = PrefabUtility.SaveAsPrefabAsset(node, asset.assetFolder + "/Tent.prefab");
                instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                var entry = new MeshEntry { renderer = instance.GetComponent<MeshRenderer>(), meshFilter = instance.GetComponent<MeshFilter>(), originalMesh = imported, fbxMesh = imported };
                var results = new List<VariantExportPipeline.Result>();
                var variants = new[] { "Red", "Blue" }.Select(name => new VariantExportPipeline.Variant
                    { suffix = name, stack = VertexColorStack.Solid(name == "Red" ? Color.red : Color.blue) }).ToArray();
                string red = asset.assetFolder + "/source_Red.fbx";
                var outcome = UiJobOutcome.Failed;
                var job = new UiJob("Variant export test")
                    .InSlices("Writing", () => VariantExportPipeline.ExportVariantSteps(new UvToolContext().Assets, asset.Path, prefab,
                        new[] { entry }, variants, results, sliced: true), sliceSeconds: 1e-9)
                    .Then((ended, _) => outcome = ended);
                Assert.IsTrue(job.Start(pump: false), "The job starts");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (job.IsRunning && clock.ElapsedMilliseconds < 120000)
                {
                    job.Advance();
                    if (job.IsRunning && File.Exists(red)) job.Cancel();
                    if (job.IsRunning) System.Threading.Thread.Yield();
                }

                Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
                Assert.IsTrue(results.Single().ok, results[0].error);
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(asset.assetFolder + "/Tent_Red.prefab"), "The prefab follows the written file.");
                var written = AssetDatabase.LoadAllAssetsAtPath(red).OfType<Mesh>().Single();
                Assert.That(written.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));
                Assert.IsFalse(File.Exists(asset.assetFolder + "/source_Blue.fbx"), "The variant after the stop is never begun.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(node);
                if (instance != null) UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        /// <summary>A variant FBX is imported once when it is written over one already imported, at most twice when
        /// new (the importer exists only after its first import); its prefab is a Prefab Variant of the source prefab.</summary>
        [Test]
        public void VariantExport_ImportsTheFileOnceOverAnImportedOneAndSavesAPrefabVariant()
        {
            using var asset = new VertexAoAsset(WriteVertexAoSource(), true);
            VertexChannels.LastAppliedTargetChannel = null;
            var imported = asset.Imported();
            var model = new GameObject("Tent");
            var part = new GameObject(imported.name);
            part.transform.SetParent(model.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = imported;
            part.AddComponent<MeshRenderer>();
            model.AddComponent<BoxCollider>();
            var prefab = PrefabUtility.SaveAsPrefabAsset(model, asset.assetFolder + "/Tent.prefab");
            UnityEngine.Object.DestroyImmediate(model);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            string previousPath = MeshAccessImportWatch.Path;
            int previousCount = MeshAccessImportWatch.Count;
            try
            {
                var node = instance.transform.Find(imported.name).gameObject;
                var entry = new MeshEntry { renderer = node.GetComponent<MeshRenderer>(), meshFilter = node.GetComponent<MeshFilter>(), originalMesh = imported, fbxMesh = imported };
                var variant = new VariantExportPipeline.Variant { color = Color.red, suffix = "Red" };
                string output = asset.assetFolder + "/source_Red.fbx";
                MeshAccessImportWatch.Path = output;
                int Export()
                {
                    MeshAccessImportWatch.Count = 0;
                    var result = VariantExportPipeline.ExportVariants(new UvToolContext().Assets, asset.Path, VariantExportPipeline.SourcePrefabOf(node),
                        new[] { entry }, new[] { variant }).Single();
                    Assert.IsTrue(result.ok, result.error);
                    Assert.AreEqual(output, result.fbxPath);
                    Assert.AreEqual(asset.assetFolder + "/Tent_Red.prefab", result.prefabPath);
                    return MeshAccessImportWatch.Count;
                }

                Assert.LessOrEqual(Export(), 2, "A new file: one import to make its importer, one with the source's settings.");
                Assert.AreEqual(1, Export(), "Over a file already imported: its settings are set first, then one import.");

                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(asset.assetFolder + "/Tent_Red.prefab");
                Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(saved), "A Prefab Variant, not a clone.");
                Assert.AreSame(prefab, PrefabUtility.GetCorrespondingObjectFromSource(saved));
                Assert.IsNotNull(saved.GetComponent<BoxCollider>(), "The source's components come with the variant.");
                Assert.AreSame(AssetDatabase.LoadAllAssetsAtPath(output).OfType<Mesh>().Single(),
                    saved.transform.Find(imported.name).GetComponent<MeshFilter>().sharedMesh, "The variant shows the variant FBX's mesh.");
                Assert.AreSame(imported, prefab.transform.Find(imported.name).GetComponent<MeshFilter>().sharedMesh, "The source prefab is unchanged.");
            }
            finally
            {
                MeshAccessImportWatch.Path = previousPath;
                MeshAccessImportWatch.Count = previousCount;
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        static int[] HiddenMeshes(string name) => Resources.FindObjectsOfTypeAll<Mesh>()
            .Where(m => m.name == name && m.hideFlags == HideFlags.HideAndDontSave).Select(m => m.SessionId()).ToArray();

        static FbxExportIntent AoIntent(AOTargetChannel channel)
            => channel == AOTargetChannel.UV2_X ? FbxExportIntent.UV2 : FbxExportIntent.VertexColors;

        string WriteVertexAoSource()
        {
            // Enrich the existing quad / pentagon fixture: four authored UV sets,
            // distinct per-corner UV0 keys, byte-exact RGBA, and a full tangent frame.
            string source = WriteSource(true, withMaterial: true);
            using var document = FbxSourceDocument.Load(source);
            var mesh = document.Meshes.Single();
            var topology = new FbxLayerChannels.Topology(mesh);
            var all = Enumerable.Repeat(true, topology.CornerCount).ToArray();
            for (int ch = 0; ch < 4; ++ch)
                FbxLayerChannels.WriteUv(mesh, ch, topology, Enumerable.Range(0, topology.CornerCount)
                    .SelectMany(c => new[] { (c + 1 + ch) / 16d, (c * c + 1 + ch) / 128d }).ToArray(), all);
            FbxLayerChannels.WriteColor(mesh, topology, Enumerable.Range(0, topology.CornerCount)
                .SelectMany(c => new[] { (17 + c * 11) / 255d, (47 + c * 7) / 255d,
                    (83 + c * 5) / 255d, (193 + c * 3) / 255d }).ToArray(), all);
            double[] Repeat(params double[] vector) => Enumerable.Range(0, topology.CornerCount).SelectMany(_ => vector).ToArray();
            FbxLayerChannels.WriteNormals(mesh, topology, Repeat(0, 0, 1), all);
            FbxLayerChannels.WriteTangentFrame(mesh, topology, Repeat(1, 0, 0), Repeat(0, 1, 0), all);
            document.Save(source);
            return source;
        }

        sealed class VertexAoAsset : IDisposable
        {
            const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            internal readonly string assetFolder = "Assets/MeshLabVertexAo_" + Guid.NewGuid().ToString("N");
            internal readonly List<Mesh> owned = new List<Mesh>();
            readonly AOTargetChannel? previousChannel = VertexChannels.LastAppliedTargetChannel;
            readonly bool readable;
            readonly byte[] meta;
            readonly string guid, importerJson;
            internal int exportRequests;
            internal string Path => assetFolder + "/source.fbx";

            internal VertexAoAsset(string source, bool readable)
            {
                this.readable = readable;
                try
                {
                    Assert.IsNotEmpty(AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7)));
                    File.WriteAllBytes(Path, File.ReadAllBytes(source));
                    AssetDatabase.ImportAsset(Path, ImportAssetOptions.ForceSynchronousImport);
                    var importer = (ModelImporter)AssetImporter.GetAtPath(Path);
                    importer.isReadable = readable;
                    importer.meshCompression = ModelImporterMeshCompression.Off;
                    importer.generateSecondaryUV = false;
                    importer.swapUVChannels = false;
                    importer.keepQuads = false;
                    importer.importNormals = ModelImporterNormals.Import;
                    importer.importTangents = ModelImporterTangents.Import;
                    importer.materialImportMode = ModelImporterMaterialImportMode.None;
                    importer.importAnimation = false;
                    importer.userData = "Vertex AO regression: preserve importer settings";
                    FbxExport.ReimportWithoutSidecars(Path, importer.SaveAndReimport);
                    meta = File.ReadAllBytes(Path + ".meta");
                    guid = AssetDatabase.AssetPathToGUID(Path);
                    importerJson = EditorJsonUtility.ToJson(AssetImporter.GetAtPath(Path));
                    var imported = Imported();
                    Assert.AreEqual(9, imported.vertexCount, "Each FBX corner has a unique UV0 key.");
                    Assert.IsFalse(EditorUtility.IsDirty(imported));
                }
                catch { Dispose(); throw; }
            }

            internal Mesh Imported()
            {
                var mesh = AssetDatabase.LoadAllAssetsAtPath(Path).OfType<Mesh>().Single();
                Assert.AreEqual(readable, mesh.isReadable, "Read/Write state of the imported mesh.");
                return mesh;
            }

            internal Mesh Own(Mesh mesh) { owned.Add(mesh); return mesh; }

            internal VertexColorBakingTool Tool(AOTargetChannel channel, float[] values)
            {
                var imported = Imported();
                var context = new UvToolContext();
                context.MeshEntries.Add(new MeshEntry { originalMesh = imported, fbxMesh = imported });
                context.Assets.ToolExportPathChooser = (source, intent, overwrite) => {
                    Assert.AreEqual(Path, source);
                    Assert.AreEqual(AoIntent(channel), intent);
                    Assert.IsTrue(overwrite);
                    ++exportRequests;
                    return ""; // Replace only this fixture's FBX; the writer/importer are real.
                };
                var tool = new VertexColorBakingTool();
                void Set(string field, object value) => typeof(VertexColorBakingTool).GetField(field, PrivateInstance).SetValue(tool, value);
                Set("ctx", context);
                // UI UV2 X is GetUVs(2) / mesh.uv3, not Unity's mesh.uv2 (UV1).
                Set("channelType", channel == AOTargetChannel.UV2_X ? 3 : 0);
                Set("channelComp", channel == AOTargetChannel.UV2_X ? 0 : channel == AOTargetChannel.VertexColorRGB ? 4 : (int)channel);
                Set("bakedFinalAO", values == null ? new Dictionary<Mesh, float[]>() : new Dictionary<Mesh, float[]> { [imported] = values });
                Assert.AreEqual(values != null, tool.CanExportFbx);
                return tool;
            }

            internal void ApplyAndSaveProject(VertexColorBakingTool tool)
            {
                var imported = Imported();
                Assert.IsFalse(EditorUtility.IsDirty(imported));
                typeof(VertexColorBakingTool).GetMethod("ApplyToMesh", PrivateInstance).Invoke(tool, null);
                while (UiJob.Current != null) UiJob.Current.Advance();
                Undo.FlushUndoRecordObjects();
                Assert.IsTrue(EditorUtility.IsDirty(imported), "The real Apply must mark the imported mesh dirty.");
                AssertImporterUnchanged();
                AssetDatabase.SaveAssets(); // File > Save Project.
                // The editor's Save Project clears an imported mesh's dirty flag; in batch mode Unity keeps it. Either way what
                // follows must export without dirty as its reason, so a flag Save Project left is cleared as the editor would.
                if (EditorUtility.IsDirty(imported))
                    EditorUtility.ClearDirty(imported);
                Assert.IsFalse(EditorUtility.IsDirty(imported), "Save Project must remove dirty as a reason to export.");
                Assert.AreSame(imported, Imported(), "Save Project must keep the applied in-memory mesh.");
                AssertImporterUnchanged();
            }

            internal MeshEntry SaveEntry(VertexColorBakingTool tool, AOTargetChannel channel)
            {
                var entry = tool.SaveEntries(owned).Single();
                Assert.AreSame(Imported(), entry.fbxMesh);
                Assert.AreNotSame(entry.fbxMesh, entry.originalMesh);
                Assert.AreEqual(readable, entry.originalMesh.isReadable, "The save clone must retain the import's Read/Write state.");
                Assert.AreEqual(AoIntent(channel), entry.writtenChannels, "The production SaveEntries must supply the mark.");
                return entry;
            }

            internal void AssertCaptured(MeshEntry entry, FbxExportIntent intent)
            {
                var meshes = Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.SessionId()).ToArray();
                var metaTime = File.GetLastWriteTimeUtc(Path + ".meta");
                string previousPath = MeshAccessImportWatch.Path;
                int previousCount = MeshAccessImportWatch.Count;
                try
                {
                    MeshAccessImportWatch.Path = Path;
                    MeshAccessImportWatch.Count = 0;
                    Assert.IsTrue(FbxChannelWrite.HasEdits(entry, intent), "CaptureDonor must read a marked unreadable clone.");
                    Assert.AreEqual(0, MeshAccessImportWatch.Count, "Reading the donor must not temporarily reimport the source with Read/Write on.");
                }
                finally { MeshAccessImportWatch.Path = previousPath; MeshAccessImportWatch.Count = previousCount; }
                CollectionAssert.AreEquivalent(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.SessionId()).ToArray(),
                    "CaptureDonor must release its temporary MeshAccess.Readable copy.");
                Assert.AreEqual(metaTime, File.GetLastWriteTimeUtc(Path + ".meta"), "Capturing a donor must not rewrite its importer.");
                AssertImporterUnchanged();
            }

            internal Mesh Reimport()
            {
                Undo.ClearUndo(Imported());
                FbxExport.ReimportWithoutSidecars(Path, () => AssetDatabase.ImportAsset(Path,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport));
                var imported = Imported();
                Assert.IsFalse(EditorUtility.IsDirty(imported));
                return imported;
            }

            internal void AssertImporterUnchanged()
            {
                Assert.AreEqual(readable, ((ModelImporter)AssetImporter.GetAtPath(Path)).isReadable);
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(Path), "FBX GUID");
                CollectionAssert.AreEqual(meta, File.ReadAllBytes(Path + ".meta"), "All serialized importer settings and remaps");
                Assert.AreEqual(importerJson, EditorJsonUtility.ToJson(AssetImporter.GetAtPath(Path)), "Live importer settings");
                Assert.IsFalse(SidecarStore.Exists(Path), "AO must persist in the FBX, without a sidecar.");
            }

            public void Dispose()
            {
                try
                {
                    foreach (var mesh in owned) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                    owned.Clear();
                    if (File.Exists(Path))
                        foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(Path).OfType<Mesh>()) Undo.ClearUndo(mesh);
                }
                finally
                {
                    try
                    {
                        if (AssetDatabase.IsValidFolder(assetFolder))
                            Assert.IsTrue(AssetDatabase.DeleteAsset(assetFolder), "Delete only this test's temporary FBX folder.");
                    }
                    finally { VertexChannels.LastAppliedTargetChannel = previousChannel; }
                }
            }
        }

        sealed class VertexAoMeshState
        {
            readonly Vector3[] positions, normals;
            readonly Vector4[] tangents;
            readonly int[][] triangles;
            internal readonly Color32[] colors;
            internal readonly Vector2[][] uvs;

            internal VertexAoMeshState(Mesh mesh)
            {
                var read = MeshAccess.Readable(mesh, out bool owns);
                try
                {
                    positions = read.vertices; normals = read.normals; tangents = read.tangents; colors = read.colors32;
                    uvs = Enumerable.Range(0, 8).Select(ch => { var uv = new List<Vector2>(); read.GetUVs(ch, uv); return uv.ToArray(); }).ToArray();
                    triangles = Enumerable.Range(0, read.subMeshCount).Select(s => {
                        Assert.AreEqual(MeshTopology.Triangles, read.GetTopology(s)); return read.GetTriangles(s);
                    }).ToArray();
                    Assert.AreEqual(positions.Length, uvs[0].Distinct().Count(), "Unique stable UV0 keys");
                    Assert.AreEqual(positions.Length, normals.Length);
                    Assert.AreEqual(positions.Length, tangents.Length);
                    Assert.AreEqual(positions.Length, colors.Length);
                }
                finally { if (owns) UnityEngine.Object.DestroyImmediate(read); }
            }

            internal float[] Values(int pass) => uvs[0].Select(uv => pass == 0 ? .13f + uv.x * .61f : .91f - uv.x * .53f).ToArray();

            internal void ApplyExpected(AOTargetChannel channel, float[] values)
            {
                for (int i = 0; i < values.Length; ++i)
                {
                    float value = Mathf.Clamp01(values[i]);
                    if (channel == AOTargetChannel.UV2_X) { uvs[2][i].x = value; continue; }
                    byte quantized = (byte)(value * 255f); // AO truncates, rather than Color32-rounding.
                    var color = colors[i];
                    if (channel == AOTargetChannel.VertexColorRGB) color.r = color.g = color.b = quantized;
                    else if (channel == AOTargetChannel.VertexColorR) color.r = quantized;
                    else if (channel == AOTargetChannel.VertexColorG) color.g = quantized;
                    else if (channel == AOTargetChannel.VertexColorB) color.b = quantized;
                    else color.a = quantized;
                    colors[i] = color;
                }
            }

            internal void AssertMatches(Mesh mesh)
            {
                var actual = new VertexAoMeshState(mesh);
                Assert.AreEqual(positions.Length, actual.positions.Length);
                var byUv = uvs[0].Select((uv, i) => (uv, i)).ToDictionary(pair => pair.uv, pair => pair.i);
                var map = actual.uvs[0].Select(uv => byUv[uv]).ToArray();
                CollectionAssert.AreEqual(map.Select(i => positions[i]).ToArray(), actual.positions, "Positions");
                CollectionAssert.AreEqual(map.Select(i => normals[i]).ToArray(), actual.normals, "Normals");
                CollectionAssert.AreEqual(map.Select(i => tangents[i]).ToArray(), actual.tangents, "Tangents");
                CollectionAssert.AreEqual(map.Select(i => colors[i]).ToArray(), actual.colors, "All RGBA components");
                for (int ch = 0; ch < 8; ++ch)
                    CollectionAssert.AreEqual(uvs[ch].Length == 0 ? Array.Empty<Vector2>() : map.Select(i => uvs[ch][i]).ToArray(),
                        actual.uvs[ch], "UV" + ch + ", both components including absent channels");
                Assert.AreEqual(triangles.Length, actual.triangles.Length, "Submeshes");
                for (int s = 0; s < triangles.Length; ++s)
                {
                    // Unity may choose another polygon diagonal. The FBX polygon indices
                    // and material assignments are checked exactly by VertexAoFileState.
                    Assert.AreEqual(triangles[s].Length, actual.triangles[s].Length);
                    CollectionAssert.AreEquivalent(triangles[s].Distinct().ToArray(),
                        actual.triangles[s].Select(i => map[i]).Distinct().ToArray(), "Submesh vertex identities");
                }
            }
        }

        sealed class VertexAoFileState
        {
            internal readonly double[] points, normals, tangents, binormals, colors;
            internal readonly int[] sizes, corners, materials;
            internal readonly double[][] uvs;
            internal readonly string[] uvNames;

            internal VertexAoFileState(string source)
            {
                using var document = FbxSourceDocument.Load(Path.GetFullPath(source));
                var mesh = document.Meshes.Single();
                var topology = new FbxLayerChannels.Topology(mesh);
                points = FbxStructureEdit.ControlPoints(mesh); sizes = topology.polygonSizes; corners = topology.cornerControlPoint;
                materials = FbxStructureEdit.PolygonMaterials(mesh);
                uvs = FbxLayerChannels.UvElements(mesh).Select(uv => FbxLayerChannels.ReadUv(uv, topology)).ToArray();
                uvNames = document.UvSetNames(mesh.GetName()).ToArray();
                colors = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology);
                normals = FbxLayerChannels.ReadVectors(FbxLayerChannels.NormalElement(mesh), topology);
                tangents = FbxLayerChannels.ReadVectors(FbxLayerChannels.TangentElement(mesh), topology);
                binormals = FbxLayerChannels.ReadVectors(FbxLayerChannels.BinormalElement(mesh), topology);
            }
        }

        static void AssertVertexAoFile(VertexAoFileState before, VertexAoMeshState expected, AOTargetChannel channel, string path)
        {
            var after = new VertexAoFileState(path);
            CollectionAssert.AreEqual(before.points, after.points, "FBX control points");
            CollectionAssert.AreEqual(before.sizes, after.sizes, "Original quad and pentagon");
            CollectionAssert.AreEqual(before.corners, after.corners, "FBX polygon indices");
            CollectionAssert.AreEqual(before.materials, after.materials, "FBX material assignments");
            CollectionAssert.AreEqual(before.normals, after.normals, "FBX normals");
            CollectionAssert.AreEqual(before.tangents, after.tangents, "FBX tangents");
            CollectionAssert.AreEqual(before.binormals, after.binormals, "FBX binormals");
            CollectionAssert.AreEqual(before.uvNames, after.uvNames, "FBX UV set names and ordering");
            Assert.AreEqual(before.uvs.Length, after.uvs.Length);
            for (int ch = 0; ch < before.uvs.Length; ++ch)
                if (channel != AOTargetChannel.UV2_X || ch != 2)
                    CollectionAssert.AreEqual(before.uvs[ch], after.uvs[ch], "Unwritten FBX UV" + ch);
            if (channel == AOTargetChannel.UV2_X) CollectionAssert.AreEqual(before.colors, after.colors, "Unwritten FBX colors");

            var byUv = expected.uvs[0].Select((uv, i) => (uv, i)).ToDictionary(pair => pair.uv, pair => pair.i);
            for (int c = 0; c < after.corners.Length; ++c)
            {
                int v = byUv[new Vector2((float)after.uvs[0][c * 2], (float)after.uvs[0][c * 2 + 1])];
                if (channel == AOTargetChannel.UV2_X)
                {
                    Assert.That(after.uvs[2][c * 2], Is.EqualTo(expected.uvs[2][v].x).Within(1e-7), "AO in raw FBX UV2 X");
                    Assert.AreEqual(before.uvs[2][c * 2 + 1], after.uvs[2][c * 2 + 1], "Unwritten UV2 Y");
                }
                else
                {
                    var color = expected.colors[v];
                    var rgba = new[] { color.r, color.g, color.b, color.a };
                    for (int component = 0; component < 4; ++component)
                    {
                        bool selected = channel == AOTargetChannel.VertexColorRGB ? component < 3 : component == (int)channel;
                        if (selected) Assert.That(after.colors[c * 4 + component], Is.EqualTo(rgba[component] / 255d).Within(1e-7), "AO in raw FBX RGBA");
                        // A changed corner writes its whole RGBA tuple through Unity's
                        // float Color; other components retain their byte value, with
                        // at most float conversion error in the FBX's double storage.
                        else Assert.That(after.colors[c * 4 + component], Is.EqualTo(before.colors[c * 4 + component]).Within(1e-7),
                            "Unwritten FBX color component");
                    }
                }
            }
        }

        static void AssertTransferredTriangles(Mesh expected, Mesh actual)
        {
            var ei = expected.triangles; var ai = actual.triangles;
            var ep = expected.vertices; var ap = actual.vertices;
            var eu = expected.uv; var au = actual.uv; var el = expected.uv2; var al = actual.uv2;
            Assert.AreEqual(ei.Length, ai.Length);
            var used = new HashSet<int>();
            for (int face = 0; face < ei.Length / 3; ++face) {
                int match = Enumerable.Range(0, ai.Length / 3).Where(f => !used.Contains(f)
                    && Enumerable.Range(0, 3).Any(shift => Enumerable.Range(0, 3).All(c => {
                        int e = ei[face * 3 + c], a = ai[f * 3 + (c + shift) % 3];
                        return Vector3.Distance(ep[e], ap[a]) < 1e-6 && Vector2.Distance(eu[e], au[a]) < 1e-6
                            && Vector2.Distance(el[e], al[a]) < 1e-6;
                    }))).DefaultIfEmpty(-1).First();
                Assert.GreaterOrEqual(match, 0, "Geometry and both UV channels must survive per ordered triangle.");
                used.Add(match);
            }
        }

        static Vector2 TransferredUv(Vector3 position) => new Vector2(0.23f + position.x * 0.2f, 0.67f + position.y * 0.3f);

        [Test]
        public void ChannelWrite_LeavesUnchangedGeneratedLightmapUvsGenerated()
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var importer = (ModelImporter)AssetImporter.GetAtPath(asset.Path);
            importer.generateSecondaryUV = true;
            importer.SaveAndReimport();
            var imported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { entry },
                FbxExportIntent.UV1 | FbxExportIntent.VertexColors, asset.Path, null));
            Assert.IsTrue(((ModelImporter)AssetImporter.GetAtPath(asset.Path)).generateSecondaryUV);
            using var document = FbxSourceDocument.Load(System.IO.Path.GetFullPath(asset.Path));
            Assert.AreEqual(1, FbxLayerChannels.UvElements(document.Meshes.Single()).Count,
                "A colour-only edit must not bake the generated lightmap channel into the FBX.");
        }

        // The steps a job runs give the same file as the write in one call.
        [Test]
        public void ChannelWrite_StepsWriteAsTheOneCallDoes()
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var imported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

            var run = new FbxChannelWrite.WriteRun();
            int steps = 0;
            using (var write = FbxChannelWrite.WriteSteps(asset.Path, new[] { entry }, FbxExportIntent.VertexColors, asset.Path, null,
                null, null, false, null, run, sliced: true))
                while (write.MoveNext()) steps++;

            Assert.IsTrue(run.over);
            Assert.AreEqual(FbxWriteOutcome.Written, run.outcome);
            Assert.Greater(steps, 1, "The write gives the editor its frames between its steps.");
            var reimported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            Assert.That(reimported.colors, Is.All.EqualTo(Color.red), "The written colours come back with the import.");
        }

        // The seams split and the welded points joined on a worker, as a job's steps do, give the file the one call gives.
        [Test]
        public void ChannelWrite_StepsSplitSeamsAndJoinWeldsAsTheOneCallDoes()
        {
            string assetFolder = "Assets/MeshLabSplitAndWeld_" + Guid.NewGuid().ToString("N");
            string source = assetFolder + "/source.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            Mesh working = null;
            try
            {
                WriteSplitAndWeld(source);
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.keepQuads = false;
                importer.importNormals = ModelImporterNormals.None;
                importer.importTangents = ModelImporterTangents.None;
                importer.generateSecondaryUV = false;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single(m => m.name == "Split");
                working = MakeTriangleSeams(imported, FbxExportIntent.UV1, onlyQuad: false);
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };
                FbxSourceDocument Written(bool sliced)
                {
                    var weld = new FbxChannelWrite.WeldWriteReport();
                    var document = WrittenVariant(source, new[] { entry }, FbxExportIntent.UV1, plan => plan.joins.Add("Weld"), sliced, weld);
                    Assert.AreEqual(2, weld.joined["Weld"], "The two points repeated at the shared edge are joined.");
                    return document;
                }
                using var once = Written(false);
                using var steps = Written(true);
                AssertSameMeshes(once, steps);
                Assert.AreEqual(2, FbxLayerChannels.UvElements(steps.Meshes.Single(m => m.GetName() == "Split")).Count);
                foreach (var mesh in steps.Meshes) CollectionAssert.AreEqual(new[] { 3, 3 }, new FbxLayerChannels.Topology(mesh).polygonSizes, mesh.GetName());
            }
            finally
            {
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // Two values of a lightmap seam nearer than Unity's import tells apart stand on points of their own. A Weld joins those
        // points: the seam gets them back, also with no lightmap UV written, or with those of another mesh alone. Two values that
        // are one to Unity, apart in a double's last digits alone, are no seam.
        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_AWeldKeepsANearbyLightmapSeamApart(bool anotherIsEdited)
        {
            string assetFolder = "Assets/MeshLabWeldSeam_" + Guid.NewGuid().ToString("N");
            string source = assetFolder + "/source.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            Mesh working = null;
            try
            {
                var lightmap = new[] { .1,.1, .4,.1, .4,.4, .101,.1, (float).4,.4, .1,.4 };
                WriteSplitAndWeld(source, lightmap);
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.generateSecondaryUV = false;
                importer.SaveAndReimport();
                var entries = new List<MeshEntry>();
                if (anotherIsEdited)
                {
                    var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single(m => m.name == "Split");
                    working = UnityEngine.Object.Instantiate(imported);
                    working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                    entries.Add(new MeshEntry { fbxMesh = imported, originalMesh = working });
                }
                var weld = new FbxChannelWrite.WeldWriteReport();
                using var written = WrittenVariant(source, entries, FbxExportIntent.UV1, plan => plan.joins.Add("Weld"), false, weld);
                Assert.AreEqual(2, weld.joined["Weld"], "The two points repeated at the shared edge are joined.");
                var mesh = written.Meshes.Single(m => m.GetName() == "Weld");
                Assert.AreEqual(5, mesh.GetControlPointsCount(), "Each side of the seam has its point; the other point stays joined.");
                var topology = new FbxLayerChannels.Topology(mesh);
                CollectionAssert.AreEqual(lightmap, FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[1], topology));
            }
            finally
            {
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // The copy with the corner tags shows other lightmap UVs than an import of the file itself: Mesh Compression rounds
        // them by the range of all UVs, the tags among them, which grow with the mesh's place in the file. A mesh whose
        // colours alone were edited keeps the file's, also on other vertices (a Weld, a seam split).
        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_AColourEditOfACompressedModelLeavesItsUvsInTheFile(bool otherVertices)
            => AssertAColourEditLeavesTheUvs(parts: 14, ModelImporterMeshCompression.High, otherVertices);

        // The extra set is present on exactly one of the imports. A postprocessor can tell them apart.
        [TestCase(true, false)] [TestCase(true, true)] [TestCase(false, false)]
        public void ChannelWrite_OnlyOneImportReplacesUv1(bool taggedOnly, bool explicitEdit)
        {
            using var mode = ModelImportPass.InEditor();
            using var seed = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            Assert.IsTrue(FbxChannelWrite.Write(seed.Path, new[] { seed.entry }, FbxExportIntent.UV1, null, null));
            var replacement = new Vector2(.71875f, .625f);
            FbxImportCache.Clear();
            MeshAccessImportWatch.EveryModel = root =>
            {
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter.sharedMesh;
                    if (mesh.HasVertexAttribute(VertexAttribute.TexCoord2) == taggedOnly)
                        mesh.uv2 = Enumerable.Repeat(replacement, mesh.vertexCount).ToArray();
                }
            };
            try
            {
                using var asset = new PreviewMaterialAsset(seed.Path);
                var imported = asset.entry.fbxMesh;
                var working = asset.Own(UnityEngine.Object.Instantiate(imported));
                if (taggedOnly) working.uv2 = Enumerable.Repeat(replacement, working.vertexCount).ToArray();
                else Assert.IsTrue(imported.uv2.All(v => v.Equals(replacement)));
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };
                if (explicitEdit) entry.writtenChannels = FbxExportIntent.UV1;
                var before = File.ReadAllBytes(asset.Path);
                var result = FbxChannelWrite.WriteOutcome(asset.Path, new[] { entry }, FbxExportIntent.UV1, null, null);
                if (!taggedOnly)
                {
                    Assert.AreEqual(FbxWriteOutcome.Unchanged, result);
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(asset.Path));
                    return;
                }
                Assert.AreEqual(FbxWriteOutcome.Written, result);
                using var doc = FbxSourceDocument.Load(Path.GetFullPath(asset.Path));
                var mesh = doc.Meshes.Single();
                var uv = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[1], new FbxLayerChannels.Topology(mesh));
                for (int i = 0; i < uv.Length; i += 2)
                    Assert.AreEqual(replacement, new Vector2((float)uv[i], (float)uv[i + 1]), $"Corner {i / 2}");
            }
            finally { MeshAccessImportWatch.EveryModel = null; FbxImportCache.Clear(); }
        }

        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_SidecarForAnotherChannelDoesNotProveUv1Replay(bool enabled)
        {
            using var mode = ModelImportPass.InEditor();
            bool previous = PostprocessorDefineManager.IsEnabled();
            FbxImportCache.Clear();
            try
            {
                PostprocessorDefineManager.SetEnabled(enabled);
                MeshAccessImportWatch.EveryModel = root =>
                {
                    foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                        if (!filter.sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord1))
                            filter.sharedMesh.uv2 = filter.sharedMesh.uv;
                };
                using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
                var imported = asset.entry.fbxMesh;
                Assert.IsNotEmpty(imported.uv2);
                var side = new MeshUv2Entry { meshName = imported.name, targetUvChannel = 3, uv2 = imported.uv };
                Assert.AreEqual(1, SidecarStore.SaveEntries(asset.Path, new[] { side }));
                var working = asset.Own(UnityEngine.Object.Instantiate(imported));
                var before = File.ReadAllBytes(asset.Path);
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };
                Assert.AreEqual(FbxWriteOutcome.Unchanged, FbxChannelWrite.WriteOutcome(asset.Path, new[] { entry },
                    FbxExportIntent.UV1, null, null));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(asset.Path));
            }
            finally
            {
                MeshAccessImportWatch.EveryModel = null;
                PostprocessorDefineManager.SetEnabled(previous);
                FbxImportCache.Clear();
            }
        }

        // The same for a postprocessor of the project that makes the lightmap UVs anew for the vertices of every import.
        [Test]
        public void ChannelWrite_LightmapUvsThatAPostprocessorMakesOnEveryImportAreNoEdit()
        {
            using var mode = ModelImportPass.InEditor();
            MeshAccessImportWatch.EveryModel = root =>
            {
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    int count = filter.sharedMesh.vertexCount;
                    filter.sharedMesh.uv2 = Enumerable.Range(0, count).Select(v => new Vector2(10f + (float)v / count, count)).ToArray();
                }
            };
            try { AssertAColourEditLeavesTheUvs(parts: 1, ModelImporterMeshCompression.Off); }
            finally { MeshAccessImportWatch.EveryModel = null; }
        }

        // One that changes the UVs of every import has changed those of the asset mesh as well. Where that mesh itself is saved,
        // the UVs it holds are neither the file's nor an edit, but for the vertex a tool moved.
        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_UvsThatAPostprocessorChangesOnEveryImportAreNoEditOfTheAssetMesh(bool oneIsMoved)
            => AssertOnlyTheMovedUvIsWritten(always: true, oneIsMoved, imported =>
            {
                imported.colors = Enumerable.Repeat(Color.red, imported.vertexCount).ToArray();
                if (oneIsMoved) imported.uv = imported.uv.Select((uv, v) => v == 0 ? new Vector2(.71875f, .625f) : uv).ToArray();
                return new MeshEntry { fbxMesh = imported, originalMesh = imported,
                    writtenChannels = FbxExportIntent.VertexColors | (oneIsMoved ? FbxExportIntent.UV0 : FbxExportIntent.None) };
            });

        // One that leaves a mesh with a second UV set alone does not run on the tagged copy, which has one more than the file.
        [Test]
        public void ChannelWrite_UvsThatAPostprocessorChangesOnUntaggedImportsAreNoEditOfAWeldedMesh()
            => AssertOnlyTheMovedUvIsWritten(always: false, oneIsMoved: false, imported =>
            {
                var working = WithItsFirstVertexTwice(imported);
                working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
                return new MeshEntry { fbxMesh = imported, originalMesh = working };
            });

        // A model saved whose UVs a postprocessor changes on every import, or on those of the file as it is alone.
        void AssertOnlyTheMovedUvIsWritten(bool always, bool oneIsMoved, Func<Mesh, MeshEntry> edit)
        {
            using var mode = ModelImportPass.InEditor();
            FbxImportCache.Clear();
            MeshAccessImportWatch.EveryModel = root =>
            {
                foreach (var mesh in root.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh))
                    if (always || !mesh.HasVertexAttribute(VertexAttribute.TexCoord1))
                        mesh.uv = mesh.uv.Select(uv => uv * .5f + new Vector2(.125f, .25f)).ToArray();
            };
            try
            {
                using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
                double[] Stored()
                {
                    using var document = FbxSourceDocument.Load(Path.GetFullPath(asset.Path));
                    var mesh = document.Meshes.Single();
                    return FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh).Single(), new FbxLayerChannels.Topology(mesh));
                }
                var before = Stored();
                var entry = edit(asset.entry.fbxMesh);
                if (entry.originalMesh != entry.fbxMesh) asset.Own(entry.originalMesh);

                Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(asset.Path, new[] { entry }, FbxChannelWrite.ChannelsOnly, null, null));

                var after = Stored();
                Assert.AreEqual(before.Length, after.Length);
                var written = Enumerable.Range(0, before.Length / 2).Where(c => before[c * 2] != after[c * 2] || before[c * 2 + 1] != after[c * 2 + 1]).ToArray();
                foreach (int c in written) Assert.AreEqual(new Vector2(.71875f, .625f), new Vector2((float)after[c * 2], (float)after[c * 2 + 1]), $"Corner {c}");
                Assert.AreEqual(oneIsMoved, written.Length > 0);
                Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single().colors.All(color => color == Color.red));
            }
            finally { MeshAccessImportWatch.EveryModel = null; FbxImportCache.Clear(); }
        }

        // The colours of the last of the meshes are edited, the one mesh saved; the UVs in the file stay its own to the last bit.
        static void AssertAColourEditLeavesTheUvs(int parts, ModelImporterMeshCompression compression, bool otherVertices = false)
        {
            string assetFolder = "Assets/MeshLabKeptUvs_" + Guid.NewGuid().ToString("N");
            string source = assetFolder + "/source.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            Mesh edited = null, renumbered = null;
            try
            {
                var grids = Enumerable.Range(0, parts).Select(i => (name: "Part" + i, data: LightmappedGrid(i))).ToArray();
                WriteMeshes(source, grids);
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.generateSecondaryUV = false;
                importer.meshCompression = compression;
                importer.SaveAndReimport();
                string last = "Part" + (parts - 1);
                var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single(m => m.name == last);
                edited = UnityEngine.Object.Instantiate(imported);
                edited.colors = Enumerable.Repeat(Color.red, edited.vertexCount).ToArray();
                if (otherVertices) renumbered = WithItsFirstVertexTwice(edited);
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = otherVertices ? renumbered : edited };

                Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(source, new[] { entry },
                    FbxExportIntent.UV1 | FbxExportIntent.VertexColors, null, null));

                using (var document = FbxSourceDocument.Load(Path.GetFullPath(source)))
                    foreach (var (name, data) in grids)
                    {
                        var mesh = document.Meshes.Single(m => m.GetName() == name);
                        var topology = new FbxLayerChannels.Topology(mesh);
                        var sets = FbxLayerChannels.UvElements(mesh);
                        Assert.AreEqual(2, sets.Count, name);
                        for (int set = 0; set < 2; set++) CollectionAssert.AreEqual(data.uvs[set], FbxLayerChannels.ReadUv(sets[set], topology), $"{name}, UV{set}");
                    }
                var saved = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().Single(m => m.name == last);
                Assert.IsTrue(saved.colors.Length > 0 && saved.colors.All(color => color == Color.red));
            }
            finally
            {
                if (edited != null) UnityEngine.Object.DestroyImmediate(edited);
                if (renumbered != null) UnityEngine.Object.DestroyImmediate(renumbered);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // 12 by 12 quads that share their points, with lightmap UVs that are neither UV0 nor round numbers.
        static FbxMeshData LightmappedGrid(int part)
        {
            const int size = 12, side = size + 1;
            var corners = Enumerable.Range(0, size * size).SelectMany(q => new[] { q, q + 1, q + side + 1, q + side }.Select(p => p + q / size)).ToArray();
            double[] ByCorner(Func<int, int, (double u, double v)> value)
                => corners.SelectMany(p => { var (u, v) = value(p % side, p / side); return new[] { u, v }; }).ToArray();
            var data = new FbxMeshData {
                controlPoints = Enumerable.Range(0, side * side).SelectMany(p => new double[] { p % side * 10 + part * 200, p / side * 10, 0 }).ToArray(),
                polygonSizes = Enumerable.Repeat(4, size * size).ToArray(), polygonVertices = corners
            };
            data.uvNames.Add("map1"); data.uvs.Add(ByCorner((x, y) => (x / 7.0, y / 7.0)));
            data.uvNames.Add("lightmap"); data.uvs.Add(ByCorner((x, y) => (.013 + x / 13.7, .017 + y / 14.3)));
            return data;
        }

        // The sidecar of an FBX written earlier under the new file's name holds lightmap UVs of then: a file that has its own
        // shows those, one that has none shows the sidecar's, as on every import. A mesh renamed since is found by its geometry.
        [TestCase(true, false)] [TestCase(true, true)] [TestCase(false, false)]
        public void ChannelWrite_ANewFileShowsItsOwnLightmapUvsBeforeAnOldSidecars(bool ownUvs, bool renamed)
        {
            using var first = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            if (ownUvs) Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(first.Path, new[] { first.entry }, FbxExportIntent.UV1, null, null));
            using var asset = new PreviewMaterialAsset(first.Path);
            var working = asset.entry.originalMesh;
            if (!ownUvs)
            {
                working.uv2 = null;
                working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            }
            FbxWriteOutcome Export() => FbxChannelWrite.WriteOutcome(asset.Path, new[] { asset.entry },
                FbxExportIntent.UV1 | FbxExportIntent.VertexColors, asset.Output, null);
            Mesh Exported() => AssetDatabase.LoadAllAssetsAtPath(asset.Output).OfType<Mesh>().Single();
            Assert.AreEqual(FbxWriteOutcome.Written, Export());
            bool before = PostprocessorDefineManager.IsEnabled();
            try
            {
                PostprocessorDefineManager.SetEnabled(true);
                var old = asset.Own(UnityEngine.Object.Instantiate(Exported()));
                old.uv2 = old.vertices.Select(TransferredUv).ToArray();
                Assert.IsTrue(SidecarStore.TryBuildEntry(new MeshEntry { fbxMesh = Exported(), originalMesh = Exported(), transferredMesh = old },
                    old, false, default, out var entry));
                if (renamed) entry.meshName = "Another name";
                SidecarStore.SaveEntries(asset.Output, new[] { entry });
                AssetDatabase.ImportAsset(asset.Output, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var replayed = Exported().uv2;
                Assert.IsNotEmpty(replayed);
                CollectionAssert.AreNotEqual(working.uv2, replayed, "The sidecar is replayed on an import of its own.");

                Assert.AreEqual(FbxWriteOutcome.Written, Export());
                CollectionAssert.AreEqual(ownUvs ? working.uv2 : replayed, Exported().uv2);
            }
            finally { PostprocessorDefineManager.SetEnabled(before); }
        }

        // Of a new file with two meshes one has lightmap UVs of its own. The other keeps those the sidecar gives it, also
        // under the name it had before: the import finds it by its geometry. So it keeps an AO that only the sidecar has, in a
        // channel past the lightmap's, also beside an old entry of the first one. That entry alone is held off: the meshes have
        // the same number of triangles, but it is the first one's by name.
        [TestCase("Bare", 1)] [TestCase("Bare", 2)] [TestCase("Own", 1)]
        public void ChannelWrite_ANewFileKeepsTheSidecarsUvsOfARenamedMeshWithoutAny(string inSidecar, int channel)
        {
            string assetFolder = "Assets/MeshLabMixedUvs_" + Guid.NewGuid().ToString("N");
            string source = assetFolder + "/source.fbx", output = assetFolder + "/saved.fbx";
            var owned = new List<Mesh>();
            Mesh Copy(Mesh mesh) { owned.Add(UnityEngine.Object.Instantiate(mesh)); return owned[owned.Count - 1]; }
            Mesh Shown(string path, string name) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == name);
            Vector2[] Saved()
            {
                var values = new List<Vector2>();
                Shown(output, inSidecar).GetUVs(channel, values);
                return values.ToArray();
            }
            MeshUv2Entry Entry(string name, int ch)
            {
                var old = Copy(Shown(output, name));
                old.SetUVs(ch, old.vertices.Select(TransferredUv).ToArray());
                Assert.IsTrue(SidecarStore.TryBuildEntry(new MeshEntry { fbxMesh = Shown(output, name), originalMesh = Shown(output, name), transferredMesh = old },
                    old, false, ch == 1 ? SidecarStore.AoUvTarget.None : new SidecarStore.AoUvTarget(ch, 0), out var entry));
                Assert.AreEqual(ch, entry.targetUvChannel);
                if (name == "Bare") entry.meshName = "Another name";
                return entry;
            }
            bool before = PostprocessorDefineManager.IsEnabled();
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            try
            {
                var bare = LightmappedGrid(1);
                bare.uvNames.RemoveAt(1); bare.uvs.RemoveAt(1);
                WriteMeshes(source, ("Own", LightmappedGrid(0)), ("Bare", bare));
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var entries = new[] { "Own", "Bare" }.Select(name =>
                {
                    var working = Copy(Shown(source, name));
                    working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
                    return new MeshEntry { fbxMesh = Shown(source, name), originalMesh = working };
                }).ToArray();
                FbxWriteOutcome Export() => FbxChannelWrite.WriteOutcome(source, entries, FbxExportIntent.UV1 | FbxExportIntent.VertexColors, output, null);
                Assert.AreEqual(FbxWriteOutcome.Written, Export());
                var written = Saved();
                Assert.AreEqual(inSidecar == "Bare", written.Length == 0);

                PostprocessorDefineManager.SetEnabled(true);
                SidecarStore.SaveEntries(output, channel == 1 ? new[] { Entry(inSidecar, 1) } : new[] { Entry(inSidecar, channel), Entry("Own", 1) });
                AssetDatabase.ImportAsset(output, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var replayed = Saved();
                Assert.IsNotEmpty(replayed);
                CollectionAssert.AreNotEqual(written, replayed, "The sidecar is replayed on an import of its own.");

                Assert.AreEqual(FbxWriteOutcome.Written, Export());
                CollectionAssert.AreEqual(inSidecar == "Bare" ? replayed : written, Saved());
            }
            finally
            {
                PostprocessorDefineManager.SetEnabled(before);
                foreach (var mesh in owned) UnityEngine.Object.DestroyImmediate(mesh);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // A quad for a seam of UV1 to run through, and two triangles that repeat the points of their shared edge.
        static void WriteSplitAndWeld(string path, double[] weldLightmap = null)
        {
            var split = new FbxMeshData {
                controlPoints = new double[] { 0,0,0, 100,0,0, 100,100,0, 0,100,0 },
                polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 }
            };
            split.uvNames.Add("map1"); split.uvs.Add(new double[] { 0,0, 1,0, 1,1, 0,1 });
            var weld = new FbxMeshData {
                controlPoints = new double[] { 0,0,0, 100,0,0, 100,100,0, 0,0,0, 100,100,0, 0,100,0 },
                polygonSizes = new[] { 3, 3 }, polygonVertices = new[] { 0, 1, 2, 3, 4, 5 }
            };
            if (weldLightmap != null)
            {
                weld.uvNames.Add("map1"); weld.uvs.Add(new double[] { 0,0, 1,0, 1,1, 0,0, 1,1, 0,1 });
                weld.uvNames.Add("lightmap"); weld.uvs.Add(weldLightmap);
            }
            WriteMeshes(path, ("Split", split), ("Weld", weld));
        }

        static void WriteMeshes(string path, params (string name, FbxMeshData data)[] meshes)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Meshes");
            foreach (var (name, data) in meshes)
            {
                var node = FbxNode.Create(scene, name);
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, name, data));
                scene.GetRootNode().AddChild(node);
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        // A file outside the project written from source with a structure plan, in one call or in the steps of a job.
        FbxSourceDocument WrittenVariant(string source, IEnumerable<MeshEntry> entries, FbxExportIntent intent, Action<FbxStructurePlan> fill, bool sliced,
            FbxChannelWrite.WeldWriteReport weld = null)
        {
            string output = Path.Combine(folder, sliced ? "steps.fbx" : "one_call.fbx");
            using var plan = new FbxStructurePlan();
            fill(plan);
            var run = new FbxChannelWrite.WriteRun();
            using (var write = FbxChannelWrite.WriteSteps(source, entries, intent, output, null, plan, null, false, weld, run, sliced))
                while (write.MoveNext()) { /* the test is the job: each step is run right after the last */ }
            Assert.AreEqual(FbxWriteOutcome.Written, run.outcome);
            return FbxSourceDocument.Load(output);
        }

        // Levels, collision and edited faces, each a step of its own and built on a worker, give the file the one call gives.
        [Test]
        public void ChannelWrite_StepsWriteNewMeshesAsTheOneCallDoes()
        {
            string assetFolder = "Assets/MeshLabNewMeshes_" + Guid.NewGuid().ToString("N");
            string source = assetFolder + "/source.fbx";
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            var owned = new List<Mesh>();
            try
            {
                var rock = new FbxMeshData { controlPoints = new double[] { 0,0,0, 100,0,0, 0,0,100, 0,100,0 }, polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 } };
                var chip = new FbxMeshData { controlPoints = new double[] { 0,0,0, 100,0,0, 0,0,100, 0,100,0 }, polygonSizes = new[] { 3, 3 }, polygonVertices = new[] { 0, 1, 2, 0, 2, 3 } };
                WriteMeshes(source, ("Rock_LOD0", rock), ("Chip", chip));
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(source);
                importer.isReadable = true;
                importer.keepQuads = false;
                importer.generateSecondaryUV = false;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Mesh>().ToDictionary(m => m.name);
                Mesh FirstTriangleOf(string name)
                {
                    var mesh = UnityEngine.Object.Instantiate(imported[name]);
                    owned.Add(mesh);
                    mesh.triangles = mesh.triangles.Take(3).ToArray();
                    return mesh;
                }
                Mesh level = FirstTriangleOf("Rock_LOD0"), edited = FirstTriangleOf("Chip");
                void Fill(FbxStructurePlan plan)
                {
                    plan.lods.Add(new FbxStructurePlan.NewLod { name = "Rock_LOD1", sourceName = "Rock_LOD0", mesh = level });
                    // The plan destroys its collision meshes: one of its own for each write.
                    plan.collisions.Add(("Rock", new List<Mesh> { UnityEngine.Object.Instantiate(imported["Rock_LOD0"]) }, false));
                    plan.reshaped.Add(("Chip", edited));
                }

                using var once = WrittenVariant(source, Array.Empty<MeshEntry>(), FbxExportIntent.None, Fill, sliced: false);
                using var steps = WrittenVariant(source, Array.Empty<MeshEntry>(), FbxExportIntent.None, Fill, sliced: true);
                AssertSameMeshes(once, steps);
                CollectionAssert.AreEquivalent(new[] { ("Rock_LOD0", 1), ("Rock_LOD1", 1), ("Rock_COL", 2), ("Chip", 1) },
                    steps.Meshes.Select(m => (m.GetName(), m.GetPolygonCount())));
            }
            finally
            {
                foreach (var mesh in owned) if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        static void AssertSameMeshes(FbxSourceDocument expected, FbxSourceDocument actual)
        {
            CollectionAssert.AreEqual(expected.Meshes.Select(m => m.GetName()), actual.Meshes.Select(m => m.GetName()));
            for (int i = 0; i < expected.Meshes.Count; i++)
            {
                var a = expected.Meshes[i]; var b = actual.Meshes[i];
                var from = new FbxLayerChannels.Topology(a); var to = new FbxLayerChannels.Topology(b);
                CollectionAssert.AreEqual(from.polygonSizes, to.polygonSizes, a.GetName());
                CollectionAssert.AreEqual(from.cornerControlPoint, to.cornerControlPoint, a.GetName());
                CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(a), FbxStructureEdit.ControlPoints(b), a.GetName());
                CollectionAssert.AreEqual(FbxLayerChannels.UvElements(a).SelectMany(set => FbxLayerChannels.ReadUv(set, from)),
                    FbxLayerChannels.UvElements(b).SelectMany(set => FbxLayerChannels.ReadUv(set, to)), a.GetName());
            }
        }

        // A job stopped between two steps (Cancel) leaves the file as it was, also while the new one is written beside it.
        [TestCase(0f)]
        [TestCase(.83f)]
        public void ChannelWrite_StepsStoppedBeforeTheSaveLeaveTheFile(float at)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var imported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };
            byte[] before = File.ReadAllBytes(asset.Path);

            var run = new FbxChannelWrite.WriteRun();
            using (var write = FbxChannelWrite.WriteSteps(asset.Path, new[] { entry }, FbxExportIntent.VertexColors, asset.Path, null,
                null, null, false, null, run, sliced: true))
            {
                bool reached = false;
                while (!reached && write.MoveNext()) reached = write.Current >= at;
                Assert.IsTrue(reached, "The write has steps before its save.");
            }
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => !FbxExport.StillWritten(asset.Path), 10000));

            Assert.IsFalse(run.over);
            Assert.IsFalse(run.written);
            Assert.IsFalse(File.Exists(asset.Path + ".tmp"));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(asset.Path), "A write stopped before its save leaves the file as it was.");
            Assert.IsFalse(Uv2AssetPostprocessor.fbxOverwritePaths.Contains(asset.Path));
        }

        // A batch stopped before its import puts the file back with its maps inside, so those the save took out go. One an
        // earlier save took out is not this save's.
        [TestCase(false)]
        [TestCase(true)]
        public void ChannelWrite_ABatchStoppedBeforeItsImportRemovesTheMapsItTookOut(bool mapWasThere)
        {
            string assetFolder = "Assets/MeshLabBatchMaps_" + Guid.NewGuid().ToString("N");
            string path = assetFolder + "/source.fbx", maps = assetFolder + "/source.fbm";
            string[] Maps() => Directory.Exists(maps) ? Directory.GetFiles(maps, "*.png", SearchOption.AllDirectories) : Array.Empty<string>();
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            Mesh working = null;
            try
            {
                WriteWithMapInside(WriteSource(true), path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true;
                importer.SaveAndReimport();
                byte[] original = File.ReadAllBytes(path), settings = File.ReadAllBytes(path + ".meta");
                if (mapWasThere)
                {
                    using (var document = FbxSourceDocument.Load(path)) document.SaveAtomic(Path.GetFullPath(path));
                    File.WriteAllBytes(path, original);
                }
                string[] before = Maps();
                Assert.AreEqual(mapWasThere ? 1 : 0, before.Length);
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                working = UnityEngine.Object.Instantiate(imported);
                working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

                using (var batch = new ModelImportBatch())
                using (var write = FbxChannelWrite.WriteSteps(path, new[] { entry }, FbxExportIntent.VertexColors, path, null,
                    null, null, false, null, new FbxChannelWrite.WriteRun(), sliced: true, batch))
                {
                    while (batch.Waiting == 0) Assert.IsTrue(write.MoveNext(), "The file waits for the batch's import.");
                    Assert.AreEqual(1, Maps().Length);
                    CollectionAssert.AreNotEqual(original, File.ReadAllBytes(path));
                }

                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(settings, File.ReadAllBytes(path + ".meta"));
                CollectionAssert.AreEqual(before, Maps());
                Assert.AreEqual(mapWasThere, Directory.Exists(maps));
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        void WriteWithMapInside(string source, string target)
        {
            string map = Path.Combine(folder, "map.png");
            var texture = new Texture2D(2, 2);
            try { File.WriteAllBytes(map, texture.EncodeToPNG()); }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
            using var document = FbxSourceDocument.Load(source);
            document.Scene.GetRootNode().GetChild(0).AddMaterial(FbxStructureEdit.NewMaterial(document.Scene, "M_Map", 1, 1, 1, "T_Map", map, "map.png", null));
            var io = document.Manager.GetIOSettings();
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);
            document.ExportScene(document.Scene, Path.GetFullPath(target), new FbxWriteSettings(true, true).WriterFormat(document.Manager), io);
        }

        [Test]
        public void AForeignFileAndALiveTrialSurviveANestedSave()
        {
            string foreign = FbxTempFolder.Folder + "/" + Guid.NewGuid().ToString("N") + ".txt";
            string trial = FbxTempFolder.NewPath("trial");
            FbxTempFolder.MakeOnDisk();
            try
            {
                File.WriteAllText(foreign, "keep");
                using (FbxTempFolder.Hold())
                {
                    Assert.IsTrue(File.Exists(foreign));
                    File.WriteAllText(trial, "live");
                    using (FbxTempFolder.Hold()) FbxTempFolder.DeleteSpent();
                    Assert.IsTrue(File.Exists(trial));
                    FbxTempFolder.Drop(trial);
                }
                Assert.IsFalse(File.Exists(trial));
                Assert.AreEqual("keep", File.ReadAllText(foreign));
            }
            finally
            {
                File.Delete(foreign);
                File.Delete(trial);
                FbxTempFolder.DeleteSpent();
            }
        }

        // An editor that ends in the middle of a save leaves its trial copies in the project: the next save removes them, also
        // one that was written and not imported yet, which the asset database does not know.
        [TestCase(true)] [TestCase(false)]
        public void ChannelWrite_ClearsWhatAnInterruptedSaveLeftInTheTemporaryFolder(bool known)
        {
            const string leftFolder = "Assets/__MeshLabTemp";
            string left = FbxTempFolder.NewPath("corner_tags");
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            if (known)
            {
                if (!AssetDatabase.IsValidFolder(leftFolder)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(leftFolder));
                Assert.IsTrue(AssetDatabase.CopyAsset(asset.Path, left));
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(left));
            }
            var imported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            if (!known)
            {
                Directory.CreateDirectory(Path.GetFullPath(leftFolder));
                File.WriteAllText(Path.GetFullPath(left), "a copy that was never imported");
                Assert.IsFalse(AssetDatabase.IsValidFolder(leftFolder));
            }

            Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(asset.Path,
                new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxExportIntent.VertexColors, null, null));

            Assert.IsFalse(File.Exists(left));
            Assert.IsFalse(AssetDatabase.IsValidFolder(leftFolder));
            Assert.IsFalse(Directory.Exists(Path.GetFullPath(leftFolder)));
        }

        [Test]
        public void ChannelWrite_Uv0AndUv1CanMoveTogetherBetweenCoincidentFaces()
        {
            string dir = "Assets/Double_" + Guid.NewGuid().ToString("N");
            string path = dir + "/source.fbx";
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(dir));
            Mesh work = null;
            try
            {
                var data = new FbxMeshData {
                    controlPoints = new double[] { 0,0,0, 10,0,0, 0,10,0 },
                    polygonSizes = new[] { 3,3 }, polygonVertices = new[] { 0,1,2, 0,1,2 }
                };
                for (int ch = 0; ch < 3; ch++)
                {
                    data.uvNames.Add("map" + (ch + 1));
                    data.uvs.Add(new double[] { 0,0, .25,0, 0,.25, .5,0, .75,0, .5,.25 }
                        .Select(x => x + ch / 16.0).ToArray());
                }
                WriteMeshes(path, ("Doubled", data));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true;
                importer.meshOptimizationFlags = 0;
                importer.generateSecondaryUV = false;
                importer.SaveAndReimport();
                var model = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                work = UnityEngine.Object.Instantiate(model);
                Vector2 Exchange(Vector2 v) => new Vector2(v.x < .5f ? v.x + .5f : v.x - .5f, v.y);
                work.uv = work.uv.Select(Exchange).ToArray();
                work.uv2 = work.uv2.Select(Exchange).ToArray();
                var entry = new MeshEntry { fbxMesh = model, originalMesh = work, writtenChannels = FbxExportIntent.UV0 };
                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV0 | FbxExportIntent.UV1, null, null));
                using var doc = FbxSourceDocument.Load(Path.GetFullPath(path));
                var mesh = doc.Meshes.Single();
                var sets = FbxLayerChannels.UvElements(mesh);
                for (int ch = 0; ch < 3; ch++)
                {
                    var values = FbxLayerChannels.ReadUv(sets[ch], new FbxLayerChannels.Topology(mesh));
                    var expected = data.uvs[ch];
                    if (ch != 2) expected = expected.Skip(6).Concat(expected.Take(6)).ToArray();
                    CollectionAssert.AreEqual(expected, values, $"UV{ch}");
                }
            }
            finally
            {
                if (work != null) UnityEngine.Object.DestroyImmediate(work);
                AssetDatabase.DeleteAsset(dir);
            }
        }

        [Test]
        public void ChannelWrite_UnchangedAuthoredUv1SeparatesCoincidentFaces()
        {
            string source = Path.Combine(folder, "coincident.fbx");
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Coincident");
                var data = new FbxMeshData {
                    controlPoints = new double[] { 0,0,0, 10,0,0, 0,10,0 },
                    polygonSizes = new[] { 3,3 }, polygonVertices = new[] { 0,1,2, 0,1,2 },
                    polygonMaterials = new[] { 0,0 }
                };
                data.uvNames.Add("map1"); data.uvs.Add(new double[] { 0,0, 1,0, 0,1, 0,0, 1,0, 0,1 });
                data.uvNames.Add("lightmap"); data.uvs.Add(new double[] { .1,.1, .3,.1, .1,.3, .6,.6, .8,.6, .6,.8 });
                var node = FbxNode.Create(scene, "Part_LOD0");
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "PartMesh", data));
                node.AddMaterial(FbxSurfacePhong.Create(scene, "AuthoredStone"));
                scene.GetRootNode().AddChild(node);
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
                Assert.IsTrue(exporter.Initialize(source, format, io) && exporter.Export(scene));
            }
            using var asset = new PreviewMaterialAsset(source);
            var imported = asset.entry.fbxMesh;
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = working.uv2.Select(uv => uv.x < .5f ? Color.red : Color.blue).ToArray();
            var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { entry },
                FbxExportIntent.UV1 | FbxExportIntent.VertexColors, asset.Path, null));
            var saved = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            for (int v = 0; v < saved.vertexCount; v++)
                Assert.AreEqual(saved.uv2[v].x < .5f ? Color.red : Color.blue, saved.colors[v]);
        }

        // Whether the lightmap UVs of a working mesh are an edit is read from the tagged copy, with no import for that alone; the
        // copy goes with the model's import, not in a pass of the asset database of its own.
        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_ImportsOneCopyAndDeletesItWithTheModelsImport(bool editedUv)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(asset.Path, new[] { asset.entry }, FbxExportIntent.UV1, null, null),
                "The file has lightmap UVs of its own from here on.");
            var imported = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            var working = asset.Own(UnityEngine.Object.Instantiate(imported));
            working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();
            if (editedUv) working.uv2 = working.uv2.Select(uv => uv + new Vector2(.05f, 0)).ToArray();
            FbxImportCache.Clear();

            List<(string[] imported, string[] deleted)> passes;
            using (var watch = ImportPassWatch.Begin())
            {
                Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(asset.Path,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxExportIntent.UV1 | FbxExportIntent.VertexColors, null, null));
                passes = watch.passes;
            }

            var copies = passes.SelectMany(pass => pass.imported).Where(path => FbxTempFolder.Contains(path) && path != FbxTempFolder.Folder).ToArray();
            Assert.AreEqual(1, copies.Length, string.Join(", ", copies));
            StringAssert.StartsWith(FbxTempFolder.Folder + "/corner_tags_", copies[0]);
            var touching = passes.Where(pass => pass.imported.Concat(pass.deleted).Any(FbxTempFolder.Contains)).ToArray();
            Assert.AreEqual(2, touching.Length, "The copy comes in one pass and goes in another.");
            CollectionAssert.Contains(touching[1].imported, asset.Path, "It goes in the pass that imports the model.");
            Assert.AreEqual(1, passes.Count(pass => pass.imported.Contains(asset.Path)));
            Assert.IsFalse(AssetDatabase.IsValidFolder(FbxTempFolder.Folder));
            Assert.IsFalse(Directory.Exists(Path.GetFullPath(FbxTempFolder.Folder)));

            var saved = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
            Assert.IsTrue(saved.colors.All(color => color == Color.red));
            Assert.AreEqual(working.vertexCount, saved.vertexCount);
            for (int v = 0; v < saved.vertexCount; v++)
                Assert.IsTrue(Enumerable.Range(0, working.vertexCount).Any(w =>
                    Vector3.Distance(working.vertices[w], saved.vertices[v]) < 1e-5f && Vector2.Distance(working.uv[w], saved.uv[v]) < 1e-5f
                    && Vector2.Distance(working.uv2[w], saved.uv2[v]) < 1e-5f), $"{v}: {saved.uv2[v]}");
        }

        // UVs that are all the file's own leave the source as it is, and a file asked for beside it is made all the same.
        // Of a model with Mesh Compression too, whose UVs are held against an import of the file, not against the corner tags.
        [TestCase(false, false)] [TestCase(true, false)] [TestCase(true, true)]
        public void ChannelWrite_TheFilesOwnUvsAreNoEditAndStillMakeANewFile(bool newFile, bool compressed)
        {
            using var first = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(first.Path, new[] { first.entry }, FbxExportIntent.UV1, null, null));
            // A file never saved in this session, whose lightmap UVs are those of its working mesh.
            using var asset = new PreviewMaterialAsset(first.Path);
            if (compressed)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(asset.Path);
                importer.meshCompression = ModelImporterMeshCompression.High;
                importer.SaveAndReimport();
                asset.entry.fbxMesh = AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single();
                asset.entry.originalMesh = asset.Own(UnityEngine.Object.Instantiate(asset.entry.fbxMesh));
            }
            var before = File.ReadAllBytes(asset.Path);
            Assert.AreEqual(newFile ? FbxWriteOutcome.Written : FbxWriteOutcome.Unchanged, FbxChannelWrite.WriteOutcome(asset.Path,
                new[] { asset.entry }, FbxExportIntent.UV1, newFile ? asset.Output : null, null));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(asset.Path));
            Assert.AreEqual(newFile, File.Exists(asset.Output));
            if (newFile) CollectionAssert.AreEqual(asset.entry.originalMesh.uv2, AssetDatabase.LoadAllAssetsAtPath(asset.Output).OfType<Mesh>().Single().uv2);
        }

        // A project's own postprocessor gives every import a UV3 that is in no file. A mesh with another vertex count cannot be
        // held against its import vertex by vertex: only an untagged copy, which gets that UV3 too, shows it is no edit.
        [Test]
        public void ChannelWrite_AUvThatAPostprocessorAddsIsNoEditOfAWeldedMesh()
        {
            // An import worker does not have the callback below.
            using var mode = ModelImportPass.InEditor();
            using var first = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(first.Path, new[] { first.entry }, FbxExportIntent.UV1, null, null));
            MeshAccessImportWatch.EveryModel = root =>
            {
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) filter.sharedMesh.SetUVs(3, filter.sharedMesh.uv);
            };
            try
            {
                using var asset = new PreviewMaterialAsset(first.Path);
                var imported = asset.entry.fbxMesh;
                Assert.IsTrue(imported.HasVertexAttribute(VertexAttribute.TexCoord3));
                var working = asset.Own(WithItsFirstVertexTwice(imported));
                working.colors = Enumerable.Repeat(Color.red, working.vertexCount).ToArray();

                Assert.AreEqual(FbxWriteOutcome.Written, FbxChannelWrite.WriteOutcome(asset.Path,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxChannelWrite.ChannelsOnly, null, null));

                using var document = FbxSourceDocument.Load(Path.GetFullPath(asset.Path));
                Assert.AreEqual(2, FbxLayerChannels.UvElements(document.Meshes.Single()).Count, "UV0 and the lightmap UVs, nothing of the postprocessor's.");
                Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(asset.Path).OfType<Mesh>().Single().colors.All(color => color == Color.red));
            }
            finally { MeshAccessImportWatch.EveryModel = null; }
        }

        // The mesh with a copy of its first corner's vertex for that corner alone: the same faces, another vertex count.
        static Mesh WithItsFirstVertexTwice(Mesh source)
        {
            var mesh = UnityEngine.Object.Instantiate(source);
            mesh.name = source.name;
            var triangles = source.triangles;
            int twice = triangles[0], count = source.vertexCount;
            T[] And<T>(T[] values) => values.Append(values[twice]).ToArray();
            var uvs = Enumerable.Range(0, 4).Select(ch =>
            {
                var uv = new List<Vector2>();
                source.GetUVs(ch, uv);
                return uv.Count == count ? And(uv.ToArray()) : null;
            }).ToArray();
            mesh.vertices = And(source.vertices);
            mesh.normals = And(source.normals);
            mesh.tangents = And(source.tangents);
            mesh.colors = And(source.colors);
            for (int ch = 0; ch < uvs.Length; ch++) if (uvs[ch] != null) mesh.SetUVs(ch, uvs[ch]);
            triangles[0] = count;
            mesh.triangles = triangles;
            return mesh;
        }

        static void AssertPersistentMaterial(Material expected, Material actual)
        {
            Assert.IsNotNull(expected);
            Assert.IsNotNull(actual);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(expected, out string expectedGuid, out long expectedId));
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(actual, out string actualGuid, out long actualId));
            Assert.AreEqual(AssetDatabase.GetAssetPath(expected), AssetDatabase.GetAssetPath(actual), "Reimport must retain the exact material asset path.");
            Assert.AreEqual(expectedGuid, actualGuid, "Reimport must retain the material GUID, not an embedded material with the same name.");
            Assert.AreEqual(expectedId, actualId, "Reimport must retain the exact material subasset.");
        }

        [TestCase(false)] [TestCase(true)]
        public void DocumentWrite_CheckerPreviewKeepsAuthoredMaterialsAndUntouchedChannels(bool overwrite)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var sourceBytes = File.ReadAllBytes(asset.Path);
            var sourceMeta = File.ReadAllBytes(asset.Path + ".meta");
            using var source = FbxSourceDocument.Load(System.IO.Path.GetFullPath(asset.Path));
            var preview = PreviewMaterialAsset.Preview(asset.entry.renderer);
            using var plan = asset.Plan();
            Assert.IsTrue(plan.IsEmpty, "The preview must not become a material or geometry edit.");
            string output = overwrite ? asset.Path : asset.Output;
            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { asset.entry }, FbxExportIntent.UV1, output, null, plan));
            Assert.AreSame(preview, asset.entry.renderer.sharedMaterial, "Saving must not suspend the preview.");
            if (!overwrite)
            {
                CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(asset.Path));
                CollectionAssert.AreEqual(sourceMeta, File.ReadAllBytes(asset.Path + ".meta"));
            }
            using var written = FbxSourceDocument.Load(System.IO.Path.GetFullPath(output));
            var before = source.Meshes.Single(); var after = written.Meshes.Single();
            var original = new FbxLayerChannels.Topology(before); var result = new FbxLayerChannels.Topology(after);
            CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(before), FbxStructureEdit.ControlPoints(after));
            CollectionAssert.AreEqual(original.polygonSizes, result.polygonSizes);
            CollectionAssert.AreEqual(original.cornerControlPoint, result.cornerControlPoint);
            AssertUntouchedLayers(before, original, after, result, null);
            Assert.AreEqual(1, after.GetNode(0).GetMaterialCount());
            Assert.AreEqual(before.GetNode(0).GetMaterial(0).GetName(), after.GetNode(0).GetMaterial(0).GetName());
            var imported = AssetDatabase.LoadAllAssetsAtPath(output).OfType<Mesh>().Single();
            CollectionAssert.AreEqual(TriangleUvRecords(asset.entry.originalMesh), TriangleUvRecords(imported));
            var renderer = AssetDatabase.LoadAssetAtPath<GameObject>(output).GetComponentsInChildren<MeshRenderer>(true).Single();
            Assert.AreEqual("AuthoredStone", renderer.sharedMaterial.name);
            Assert.IsTrue(EditorUtility.IsPersistent(renderer.sharedMaterial));
        }

        [TestCase(false)] [TestCase(true)]
        public void DocumentWrite_CheckerPreviewKeepsPersistentMaterialOverride(bool overwrite)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var authored = asset.entry.renderer.sharedMaterial;
            var replacement = asset.Override("ChosenStone");
            asset.entry.renderer.sharedMaterial = replacement;
            var preview = PreviewMaterialAsset.Preview(asset.entry.renderer);
            using var plan = asset.Plan();
            Assert.That(plan.materials, Has.Count.EqualTo(1));
            CollectionAssert.AreEqual(new[] { replacement }, plan.materials[0].materials);
            CollectionAssert.AreEqual(new[] { authored }, plan.materials[0].replaced);
            string output = overwrite ? asset.Path : asset.Output;
            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { asset.entry }, FbxExportIntent.UV1, output, null, plan));
            var renderer = AssetDatabase.LoadAssetAtPath<GameObject>(output).GetComponentsInChildren<MeshRenderer>(true).Single();
            AssertPersistentMaterial(replacement, renderer.sharedMaterial);
            Assert.AreSame(preview, asset.entry.renderer.sharedMaterial);
            CheckerTexturePreview.Restore();
            if (replacement) AssertPersistentMaterial(replacement, asset.entry.renderer.sharedMaterial);
            else Assert.IsNull(asset.entry.renderer.sharedMaterial);
        }

        [TestCase(false)] [TestCase(true)]
        public void DocumentWrite_GeneratedLodComparesBothAuthoredMaterialsUnderChecker(bool different)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var sourceMaterial = asset.Override("SourceStone");
            var lodMaterial = different ? asset.Override("LodStone") : sourceMaterial;
            asset.entry.renderer.sharedMaterial = sourceMaterial;
            var generated = asset.Generated(lodMaterial);
            var preview = PreviewMaterialAsset.Preview(asset.entry.renderer, generated.renderer);
            using var plan = asset.Plan(generated);
            Assert.IsEmpty(plan.refusals);
            Assert.That(plan.lods, Has.Count.EqualTo(1));
            if (different)
            {
                CollectionAssert.AreEqual(new[] { lodMaterial }, plan.lods[0].materials);
                CollectionAssert.AreEqual(new[] { sourceMaterial }, plan.lods[0].replaced);
            }
            else Assert.IsNull(plan.lods[0].materials, "Equal authored slots need no generated-LOD material edit.");
            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { asset.entry, generated }, FbxExportIntent.UV1, asset.Output, null, plan));
            var renderers = AssetDatabase.LoadAssetAtPath<GameObject>(asset.Output).GetComponentsInChildren<MeshRenderer>(true);
            Assert.That(renderers, Has.Length.EqualTo(2));
            var lod = renderers.Single(r => r.name == generated.renderer.name);
            AssertPersistentMaterial(lodMaterial, lod.sharedMaterial);
            AssertPersistentMaterial(sourceMaterial, renderers.Single(r => r != lod).sharedMaterial);
            Assert.AreSame(preview, asset.entry.renderer.sharedMaterial);
            Assert.AreSame(preview, generated.renderer.sharedMaterial);
        }

        [TestCase(false)] [TestCase(true)]
        public void DocumentWrite_CheckerPreviewStillRefusesTrueNonAssetMaterial(bool overwrite)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var transient = asset.Own(new Material(Shader.Find("Standard")) { name = "UnsavedStone" });
            asset.entry.renderer.sharedMaterial = transient;
            var preview = PreviewMaterialAsset.Preview(asset.entry.renderer);
            using var plan = asset.Plan();
            Assert.That(plan.materials, Has.Count.EqualTo(1));
            Assert.AreSame(transient, plan.materials[0].materials.Single());
            var sourceBytes = File.ReadAllBytes(asset.Path);
            var sourceMeta = File.ReadAllBytes(asset.Path + ".meta");
            string output = overwrite ? asset.Path : asset.Output;
            var error = Assert.Throws<FbxStructureRefusalException>(() =>
                FbxChannelWrite.Write(asset.Path, new[] { asset.entry }, FbxExportIntent.UV1, output, null, plan));
            StringAssert.Contains("UnsavedStone", error.Message);
            StringAssert.Contains("not an asset", error.Message);
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(asset.Path));
            CollectionAssert.AreEqual(sourceMeta, File.ReadAllBytes(asset.Path + ".meta"));
            Assert.IsFalse(File.Exists(asset.Output));
            Assert.AreSame(preview, asset.entry.renderer.sharedMaterial);
        }

        [TestCase(false)] [TestCase(true)]
        public void DocumentWrite_MaterialChangedAfterCheckerApplyUsesCurrentSlot(bool clearSlot)
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var authored = asset.entry.renderer.sharedMaterial;
            PreviewMaterialAsset.Preview(asset.entry.renderer);
            var replacement = clearSlot ? null : asset.Override("ChangedWhilePreviewing");
            asset.entry.renderer.sharedMaterials = new[] { replacement };
            using var plan = asset.Plan();
            Assert.That(plan.materials, Has.Count.EqualTo(1));
            CollectionAssert.AreEqual(new[] { replacement }, plan.materials[0].materials);
            CollectionAssert.AreEqual(new[] { authored }, plan.materials[0].replaced);
            var sourceBytes = File.ReadAllBytes(asset.Path);
            var sourceMeta = File.ReadAllBytes(asset.Path + ".meta");
            if (clearSlot)
            {
                var error = Assert.Throws<FbxStructureRefusalException>(() => FbxChannelWrite.Write(asset.Path,
                    new[] { asset.entry }, FbxExportIntent.UV1, asset.Output, null, plan));
                StringAssert.Contains("has no material", error.Message);
                Assert.IsFalse(File.Exists(asset.Output));
            }
            else
            {
                Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { asset.entry }, FbxExportIntent.UV1, asset.Output, null, plan));
                var renderer = AssetDatabase.LoadAssetAtPath<GameObject>(asset.Output).GetComponentsInChildren<MeshRenderer>(true).Single();
                AssertPersistentMaterial(replacement, renderer.sharedMaterial);
            }
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(asset.Path));
            CollectionAssert.AreEqual(sourceMeta, File.ReadAllBytes(asset.Path + ".meta"));
            if (replacement) AssertPersistentMaterial(replacement, asset.entry.renderer.sharedMaterial);
            else Assert.IsNull(asset.entry.renderer.sharedMaterial);
        }

        [Test]
        public void MaterialPlanSnapshotsAuthoredPreviewSlotsForSourceAndGeneratedLod()
        {
            using var asset = new PreviewMaterialAsset(WriteSource(true, withMaterial: true));
            var sourceMaterial = asset.Override("SourceStone");
            var lodMaterial = asset.Override("LodStone");
            var laterMaterial = asset.Override("LaterStone");
            asset.entry.renderer.sharedMaterial = sourceMaterial;
            var generated = asset.Generated(lodMaterial);
            PreviewMaterialAsset.Preview(asset.entry.renderer, generated.renderer);
            using var plan = asset.Plan(generated);
            // A later scene edit must not change a document plan already captured.
            asset.entry.renderer.sharedMaterials = new[] { laterMaterial };
            generated.renderer.sharedMaterials = new[] { laterMaterial };
            CollectionAssert.AreEqual(new[] { sourceMaterial }, plan.materials.Single().materials);
            CollectionAssert.AreEqual(new[] { lodMaterial }, plan.lods.Single().materials);
            CollectionAssert.AreEqual(new[] { sourceMaterial }, plan.lods.Single().replaced);
            Assert.IsTrue(FbxChannelWrite.Write(asset.Path, new[] { asset.entry, generated }, FbxExportIntent.UV1, asset.Output, null, plan));
            var renderers = AssetDatabase.LoadAssetAtPath<GameObject>(asset.Output).GetComponentsInChildren<MeshRenderer>(true);
            var lod = renderers.Single(r => r.name == generated.renderer.name);
            AssertPersistentMaterial(lodMaterial, lod.sharedMaterial);
            AssertPersistentMaterial(sourceMaterial, renderers.Single(r => r != lod).sharedMaterial);
        }

        [TestCase(true, FbxExportIntent.UV1, true)]
        [TestCase(false, FbxExportIntent.UV1, false)]
        [TestCase(true, FbxExportIntent.UV1, false)]
        [TestCase(false, FbxExportIntent.UV1, true)]
        [TestCase(true, FbxExportIntent.VertexColors, true)]
        [TestCase(true, FbxExportIntent.Normals, true)]
        [TestCase(true, FbxExportIntent.UV1 | FbxExportIntent.VertexColors | FbxExportIntent.Normals, true)]
        public void ChannelWrite_SplitsOnlyThePolygonWithANewInternalSeam(bool binary, FbxExportIntent intent, bool outputBinary)
        {
            MeshLabProjectSettings.Instance.fbxFormat=outputBinary?MeshLabFbxFormat.Binary:MeshLabFbxFormat.ASCII;
            string assetFolder = "Assets/MeshLabPolygonSeam_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            string sourcePath = assetFolder + "/source.fbx";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(sourcePath, File.ReadAllBytes(WriteSource(binary)));
                AssetDatabase.ImportAsset(sourcePath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(sourcePath);
                importer.isReadable = true;
                importer.keepQuads = false;
                importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<Mesh>().Single();
                working = MakeTriangleSeams(imported, intent, onlyQuad: true);
                byte[] before = File.ReadAllBytes(sourcePath), metadata = File.ReadAllBytes(sourcePath + ".meta");
                string output = Path.Combine(folder, "seam.fbx");
                Assert.IsTrue(FbxChannelWrite.Write(sourcePath,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, intent, output, null));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(sourcePath));
                CollectionAssert.AreEqual(metadata, File.ReadAllBytes(sourcePath + ".meta"));
                using var source = FbxSourceDocument.Load(Path.GetFullPath(sourcePath));
                using var result = FbxSourceDocument.Load(output);
                Assert.AreEqual((outputBinary, source.Major, source.Minor), (result.Binary, result.Major, result.Minor));
                var a = source.Meshes.Single(); var b = result.Meshes.Single();
                CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(a), FbxStructureEdit.ControlPoints(b));
                var original = new FbxLayerChannels.Topology(a); var split = new FbxLayerChannels.Topology(b);
                CollectionAssert.AreEqual(new[] { 3, 3, 5 }, split.polygonSizes);
                CollectionAssert.AreEqual(original.cornerControlPoint.Skip(4), split.cornerControlPoint.Skip(6));
                var oldUv = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(a)[0], original);
                var newUv = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(b)[0], split);
                var oldColor = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(a), original);
                var newColor = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(b), split);
                void Preserved(double expected,double actual)
                {
                    // SDK Binary-to-ASCII serialization can round the last
                    // double digit once. All same-format channels stay exact.
                    double tolerance=binary && !outputBinary
                        ?Math.Abs(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(expected)+1)-expected):0;
                    Assert.AreEqual(expected,actual,tolerance);
                }
                for (int c = 0; c < split.CornerCount; c++)
                {
                    int oldCorner = c < 6 ? Array.IndexOf(original.cornerControlPoint, split.cornerControlPoint[c], 0, 4) : c - 2;
                    Preserved(oldUv[oldCorner * 2], newUv[c * 2]);
                    Preserved(oldUv[oldCorner * 2 + 1], newUv[c * 2 + 1]);
                    if ((intent & FbxExportIntent.VertexColors) == 0)
                        for (int k = 0; k < 4; k++) Preserved(oldColor[oldCorner * 4 + k], newColor[c * 4 + k]);
                }
                AssertWrittenSeams(b, split, working, intent);
            }
            finally
            {
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        static Mesh MakeTriangleSeams(Mesh imported, FbxExportIntent intent, bool onlyQuad)
        {
            int[] vertices = Enumerable.Range(0, imported.subMeshCount).SelectMany(imported.GetTriangles).ToArray();
            var originalPositions = imported.vertices; var originalNormals = imported.normals;
            var originalTangents = imported.tangents; var originalColors = imported.colors; var originalUvs = imported.uv;
            var working = new Mesh { name = imported.name, indexFormat = IndexFormat.UInt32 };
            working.vertices = vertices.Select(v => originalPositions[v]).ToArray();
            for (int channel = 0; channel < 8; channel++)
            {
                var uv = new List<Vector4>(); imported.GetUVs(channel, uv);
                if (uv.Count > 0) working.SetUVs(channel, vertices.Select(v => uv[v]).ToList());
            }
            if (originalNormals.Length > 0) working.normals = vertices.Select(v => originalNormals[v]).ToArray();
            if (originalTangents.Length > 0) working.tangents = vertices.Select(v => originalTangents[v]).ToArray();
            if (originalColors.Length > 0) working.colors = vertices.Select(v => originalColors[v]).ToArray();
            var uvs = vertices.Select(v => originalUvs[v] * .4f).ToArray();
            var colors = working.colors;
            var normals = working.normals;
            int quad = 0;
            for (int t = 0; t < vertices.Length; t += 3)
            {
                bool selected = !onlyQuad || Enumerable.Range(t, 3).All(c => originalUvs[vertices[c]].x < .35f);
                if (!selected) continue;
                float delta = .13f * ++quad;
                for (int k = 0; k < 3; k++)
                {
                    uvs[t + k] += new Vector2(delta, delta);
                    if (colors.Length > 0 && (intent & FbxExportIntent.VertexColors) != 0) colors[t + k] = new Color(delta, .2f, .3f, 1f);
                    if (normals.Length > 0 && (intent & FbxExportIntent.Normals) != 0) normals[t + k] = new Vector3(delta, .2f, -1f).normalized;
                }
            }
            if (intent.IncludesUv(1)) working.uv2 = uvs;
            if ((intent & FbxExportIntent.VertexColors) != 0) working.colors = colors;
            if ((intent & FbxExportIntent.Normals) != 0) working.normals = normals;
            working.subMeshCount = imported.subMeshCount;
            for (int s = 0, offset = 0; s < imported.subMeshCount; s++)
            {
                int count = imported.GetTriangles(s).Length;
                working.SetTriangles(Enumerable.Range(offset, count).ToArray(), s); offset += count;
            }
            return working;
        }

        [TestCase(1f)] [TestCase(.001f)] [TestCase(.00001f)]
        public void ChannelWrite_ReimportKeepsSmallLightmapSeams(float scale)
        {
            string assetFolder = "Assets/MeshLabSmallUvSeams_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            Mesh working = null;
            try {
                File.Copy(WriteSource(true), path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.keepQuads = false; importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.optimizeMeshPolygons = importer.optimizeMeshVertices = importer.weldVertices = false;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                working = MakeTriangleSeams(imported, FbxExportIntent.UV1, false);
                working.uv2 = working.uv2.Select(p => p * scale).ToArray();
                var expected = TriangleUvRecords(working);
                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxExportIntent.UV1, null, null));
                var restored = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                string audit = Environment.GetEnvironmentVariable("MESHLAB_FBX_SAVE_AUDIT");
                if (!string.IsNullOrEmpty(audit)) {
                    Directory.CreateDirectory(audit);
                    string stem = Path.Combine(audit, "small-seam-" + scale.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    File.Copy(path, stem + ".fbx", true);
                    File.WriteAllBytes(stem + ".mesh.bin", TransferMeshSnapshot.Capture(working));
                }
                CollectionAssert.AreEqual(expected, TriangleUvRecords(restored));
            }
            finally { if (working) UnityEngine.Object.DestroyImmediate(working); AssetDatabase.DeleteAsset(assetFolder); }
        }

        /// <summary>Small UV seams split only the meshes given, even when every geometry in the file is unnamed.</summary>
        [Test]
        public void SmallUvSeamSplitsOnlyTheGivenMeshAmongUnnamedGeometries()
        {
            using var document = FbxSourceDocument.Load(WriteUnnamedSeamPair(.001));
            Assert.AreEqual(2, document.Meshes.Count);
            Assert.That(document.Meshes.Select(m => m.GetName()), Is.All.Empty);
            // A structural write refreshes the mesh list between the capture and the split.
            var given = new HashSet<FbxMesh> { document.Meshes[0] };
            document.RefreshMeshes();
            Assert.That(document.PreserveSmallUvSeams(given, 1), Is.GreaterThan(0));
            document.RefreshMeshes();
            Assert.That(document.Meshes[0].GetControlPointsCount(), Is.GreaterThan(4), "the given mesh keeps its seam apart");
            Assert.AreEqual(4, document.Meshes[1].GetControlPointsCount(), "the other unnamed mesh is not touched");
        }

        /// <summary>A seam wider than Unity's import merges keeps its control points.</summary>
        [Test]
        public void SmallUvSeamSplitsLeaveSeamsTheImportKeepsApart()
        {
            using var document = FbxSourceDocument.Load(WriteUnnamedSeamPair(.005));
            Assert.AreEqual(0, document.PreserveSmallUvSeams(document.Meshes, 1));
            Assert.That(document.Meshes.Select(m => m.GetControlPointsCount()), Is.All.EqualTo(4));
        }

        // Two unnamed meshes of two triangles on the edge 1-2; in UV set 1 the second
        // triangle's copies of points 1 and 2 lie `seam` from the first's.
        string WriteUnnamedSeamPair(double seam)
        {
            string path = Path.Combine(folder, "unnamed.fbx");
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Unnamed");
            for (int m = 0; m < 2; m++)
            {
                var mesh = FbxMesh.Create(scene, "");
                mesh.InitControlPoints(4);
                for (int i = 0; i < 4; i++) mesh.SetControlPointAt(new FbxVector4(i % 2 * 10 + m * 20, i / 2 * 10, 0), i);
                int[][] triangles = { new[] { 0, 1, 2 }, new[] { 2, 1, 3 } };
                foreach (var triangle in triangles)
                {
                    mesh.BeginPolygon();
                    foreach (int i in triangle) mesh.AddPolygon(i);
                    mesh.EndPolygon();
                }
                var node = FbxNode.Create(scene, "Part" + m);
                node.SetNodeAttribute(mesh);
                scene.GetRootNode().AddChild(node);
                for (int set = 0; set < 2; set++)
                {
                    mesh.CreateLayer();
                    var uv = FbxLayerElementUV.Create(mesh, "map" + (set + 1));
                    uv.SetMappingMode(FbxLayerElement.EMappingMode.eByPolygonVertex);
                    uv.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
                    double offset = set == 1 ? seam : 0;
                    uv.GetDirectArray().Add(new FbxVector2(0, 0));
                    uv.GetDirectArray().Add(new FbxVector2(1, 0));
                    uv.GetDirectArray().Add(new FbxVector2(0, 1));
                    uv.GetDirectArray().Add(new FbxVector2(offset, 1));
                    uv.GetDirectArray().Add(new FbxVector2(1 + offset, 0));
                    uv.GetDirectArray().Add(new FbxVector2(1, 1));
                    mesh.GetLayer(set).SetUVs(uv, FbxLayerElement.EType.eTextureDiffuse);
                }
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.SetFileExportVersion("FBX201400") && exporter.Export(scene));
            return path;
        }

        /// <summary>Splitting small UV seams preserves skin weights and blend-shape deltas through an FBX round trip.</summary>
        [Test]
        public void SmallUvPointSplitsPreserveSkinAndBlendShapeBindings()
        {
            string source = WriteSource(true);
            using (var document = FbxSourceDocument.Load(source)) {
                var mesh = document.Meshes.Single();
                var bone = FbxNode.Create(document.Scene, "Bone");
                var skeleton = FbxSkeleton.Create(document.Scene, "Skeleton");
                skeleton.SetSkeletonType(FbxSkeleton.EType.eRoot); bone.SetNodeAttribute(skeleton);
                document.Scene.GetRootNode().AddChild(bone);
                var skin = FbxSkin.Create(document.Scene, "Skin");
                var cluster = FbxCluster.Create(document.Scene, "Cluster");
                cluster.SetLink(bone); cluster.SetLinkMode(FbxCluster.ELinkMode.eNormalize);
                cluster.SetTransformMatrix(new FbxAMatrix()); cluster.SetTransformLinkMatrix(new FbxAMatrix());
                for (int i = 0; i < mesh.GetControlPointsCount(); ++i) cluster.AddControlPointIndex(i, 1);
                skin.AddCluster(cluster); mesh.AddDeformer(skin);
                var shape = FbxShape.Create(document.Scene, "Raised"); shape.InitControlPoints(mesh.GetControlPointsCount());
                for (int i = 0; i < mesh.GetControlPointsCount(); ++i) {
                    var p = mesh.GetControlPointAt(i);
                    shape.SetControlPointAt(new FbxVector4(p.X, p.Y, p.Z + 2), i);
                }
                var blend = FbxBlendShape.Create(document.Scene, "Blend");
                var channel = FbxBlendShapeChannel.Create(document.Scene, "Raised");
                channel.AddTargetShape(shape); blend.AddBlendShapeChannel(channel); mesh.AddDeformer(blend);
                document.Save(source);
            }
            string assetFolder = "Assets/MeshLabUvBindings_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            Mesh working = null;
            try {
                File.Copy(source, path); AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = false; importer.keepQuads = false;
                importer.weldVertices = false; importer.meshCompression = ModelImporterMeshCompression.Off; importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                Assert.AreEqual(1, imported.blendShapeCount); Assert.AreEqual(imported.vertexCount, imported.boneWeights.Length);
                var beforeDelta = new Vector3[imported.vertexCount]; imported.GetBlendShapeFrameVertices(0, 0, beforeDelta, null, null);
                working = MakeTriangleSeams(imported, FbxExportIntent.UV1, false);
                working.uv2 = working.uv2.Select(uv => uv * .001f).ToArray();
                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxExportIntent.UV1, null, null));
                var restored = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(restored));
                Assert.AreEqual(1, restored.blendShapeCount); Assert.AreEqual(restored.vertexCount, restored.boneWeights.Length);
                var delta = new Vector3[restored.vertexCount]; restored.GetBlendShapeFrameVertices(0, 0, delta, null, null);
                for (int v = 0; v < restored.vertexCount; ++v) {
                    Assert.AreEqual(1, restored.boneWeights[v].weight0); Assert.AreEqual(0, restored.boneWeights[v].boneIndex0);
                    Assert.AreEqual(beforeDelta[0], delta[v]);
                }
            }
            finally { if (working) UnityEngine.Object.DestroyImmediate(working); AssetDatabase.DeleteAsset(assetFolder); }
        }

        /// <summary>Round-trips copied private FBX fixtures with ordinary, independent-seam and prepared LOD0 UVs.</summary>
        [TestCase(false, false)] [TestCase(true, false)] [TestCase(false, true)]
        public void ChannelWrite_PrivateModelRetainsTriangleSeams(bool independentSeams, bool prepareSource)
        {
            string fixture = Environment.GetEnvironmentVariable("MESHLAB_FBX_SEAM_FIXTURE");
            if (string.IsNullOrEmpty(fixture)) Assert.Ignore("Optional FBX seam fixture is not configured.");
            byte[] original = File.ReadAllBytes(fixture);
            string assetFolder = "Assets/MeshLabSeamFixture_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            var working = new List<Mesh>();
            try
            {
                string path = assetFolder + "/source.fbx", output = assetFolder + "/result.fbx";
                File.WriteAllBytes(path, original);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.keepQuads = false;
                importer.weldVertices = false;
                importer.generateSecondaryUV = false; importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var entries = new List<MeshEntry>();
                int seamMeshes = 0;
                var pairs = prepareSource ? TransferBenchmarkAssets.Pairs(new TransferBenchmarkAssets.Case {
                    asset = path, weldUv0 = true, preOptimize = true }) : new List<TransferBenchmarkAssets.Pair>();
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>())
                {
                    if (MeshNaming.IsCollision(mesh.name)) continue;
                    // Distinct edits on coincident degenerate faces are ambiguous.
                    // Those meshes still exercise ordinary and prepared UV writes.
                    bool seams = independentSeams && !HasDegenerateGeometry(mesh);
                    if (seams) seamMeshes++;
                    var donor = seams ? MakeTriangleSeams(mesh, FbxExportIntent.UV1, onlyQuad: false)
                        : UnityEngine.Object.Instantiate(mesh);
                    if (!seams) donor.uv2 = mesh.uv.Select(uv => uv * .4f + new Vector2(.1f,.1f)).ToArray();
                    working.Add(donor);
                    var sourcePair = pairs.FirstOrDefault(pair => pair.source == mesh);
                    if (sourcePair != null)
                    {
                        using var prepared = TransferBenchmarkAssets.Prepare(sourcePair);
                        var preparedCopy = UnityEngine.Object.Instantiate(prepared.source);
                        working.Add(preparedCopy);
                        donor = preparedCopy;
                    }
                    entries.Add(new MeshEntry { fbxMesh = mesh, originalMesh = donor });
                }
                Assert.IsNotEmpty(entries);
                if (independentSeams) Assert.Greater(seamMeshes, 0, "The fixture must exercise actual triangle seams.");
                var expectedUv0 = new Dictionary<int, (double, double, double, double, double)[]>();
                using (var document = FbxSourceDocument.Load(Path.GetFullPath(path)))
                    for (int i = 0; i < document.Meshes.Count; ++i)
                        expectedUv0.Add(i, AuthoredUv0Records(document.Meshes[i]));
                Assert.IsTrue(FbxChannelWrite.Write(path, entries, FbxExportIntent.UV1, output, null));
                var restored = AssetDatabase.LoadAllAssetsAtPath(output).OfType<Mesh>().ToDictionary(m => m.name);
                foreach (var entry in entries)
                {
                    CollectionAssert.AreEqual(PositionLightmapRecords(entry.originalMesh),
                        PositionLightmapRecords(restored[entry.fbxMesh.name]), entry.fbxMesh.name);
                }
                // Unity can choose a different UV0 at a welded corner after a new
                // UV1 seam separates it. The authored FBX UV0 must remain exact.
                using (var document = FbxSourceDocument.Load(Path.GetFullPath(output)))
                    foreach (var pair in expectedUv0)
                    {
                        var mesh = document.Meshes[pair.Key];
                        CollectionAssert.AreEquivalent(pair.Value, AuthoredUv0Records(mesh));
                    }
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(fixture));
            }
            finally
            {
                foreach (var mesh in working) UnityEngine.Object.DestroyImmediate(mesh);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        /// <summary>Canonicalizes oriented position/UV1 triangles while retaining exact Float32 values and duplicate faces.</summary>
        static string[] PositionLightmapRecords(Mesh mesh)
        {
            var positions = mesh.vertices; var uv = mesh.uv2; var triangles = mesh.triangles;
            var corners = triangles.Select(v => string.Join("/", new[] {
                positions[v].x, positions[v].y, positions[v].z, uv[v].x, uv[v].y
            }.Select(value => BitConverter.SingleToInt32Bits(value).ToString("X8")))).ToArray();
            return Enumerable.Range(0, triangles.Length / 3).Select(f => {
                var triangle = corners.Skip(f * 3).Take(3).ToArray();
                return Enumerable.Range(0, 3).Select(k => string.Join("|", triangle.Skip(k).Concat(triangle.Take(k))))
                    .OrderBy(s => s, StringComparer.Ordinal).First();
            }).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        /// <summary>Detects zero-area geometry whose coincident triangle corners cannot carry distinguishable synthetic edits.</summary>
        static bool HasDegenerateGeometry(Mesh mesh)
        {
            var positions = mesh.vertices; var indices = mesh.triangles;
            for (int t = 0; t < indices.Length; t += 3)
            {
                var frame = TransferUvQuality.WorldFrame(positions[indices[t]], positions[indices[t + 1]],
                    positions[indices[t + 2]], Matrix4x4.identity);
                if (!(frame.length > 0 && frame.y > 0)) return true;
            }
            return false;
        }

        /// <summary>Reads exact authored position/UV0 pairs, ignoring duplicate corners introduced by seam splitting.</summary>
        static (double, double, double, double, double)[] AuthoredUv0Records(FbxMesh mesh)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            var elements = FbxLayerChannels.UvElements(mesh);
            if (elements.Count == 0) return Array.Empty<(double, double, double, double, double)>();
            var uv = FbxLayerChannels.ReadUv(elements[0], topology);
            return Enumerable.Range(0, topology.CornerCount).Select(c => {
                var p = mesh.GetControlPointAt(topology.cornerControlPoint[c]);
                return (p.X, p.Y, p.Z, uv[c * 2], uv[c * 2 + 1]);
            }).Distinct().ToArray();
        }

        /// <summary>Round-trips independent triangle UVs on the optional Kamaz fixture while preserving other FBX data and the original files.</summary>
        [Test]
        public void ChannelWrite_RealKamazRoundTripPreservesTriangleUvSeamsAndSource()
        {
            string fixture = Environment.GetEnvironmentVariable("MESHLAB_FBX_KAMAZ");
            if (string.IsNullOrEmpty(fixture)) Assert.Ignore("Set MESHLAB_FBX_KAMAZ to the original FBX for the real-model regression.");
            byte[] original = File.ReadAllBytes(fixture);
            byte[] metadata = File.Exists(fixture + ".meta") ? File.ReadAllBytes(fixture + ".meta") : null;
            string assetFolder = "Assets/MeshLabKamazSeams_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            string sourcePath = assetFolder + "/source.fbx", outputPath = assetFolder + "/result.fbx";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(sourcePath, original);
                AssetDatabase.ImportAsset(sourcePath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(sourcePath);
                importer.isReadable = true; importer.keepQuads = false;
                importer.generateSecondaryUV = false; importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<Mesh>().Single(m => m.name == "Kamaz_Typhoon_LOD0");
                working = MakeTriangleSeams(imported, FbxExportIntent.UV1, onlyQuad: false);
                var tags = FbxChannelWrite.ImportTagged(sourcePath, false, out _);
                Assert.IsTrue(FbxChannelWrite.Write(sourcePath,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } }, FbxExportIntent.UV1, outputPath, null));
                using var source = FbxSourceDocument.Load(Path.GetFullPath(sourcePath));
                using var result = FbxSourceDocument.Load(Path.GetFullPath(outputPath));
                Assert.AreEqual(source.Meshes.Count, result.Meshes.Count);
                for (int m = 0; m < source.Meshes.Count; m++)
                {
                    var a = source.Meshes[m]; var b = result.Meshes[m];
                    Assert.AreEqual(a.GetName(), b.GetName());
                    CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(a), FbxStructureEdit.ControlPoints(b));
                    var ta = new FbxLayerChannels.Topology(a); var tb = new FbxLayerChannels.Topology(b);
                    FbxPolygonSplit plan = a.GetName() == "Kamaz_Typhoon_LOD0"
                        ? FbxPolygonSplit.Plan(ta.polygonSizes, Enumerable.Repeat(true, ta.CornerCount).ToArray(), tags[imported.name].TriangleCorners()) : null;
                    AssertUntouchedLayers(a, ta, b, tb, plan);
                    if (a.GetName() != "Kamaz_Typhoon_LOD0")
                    {
                        CollectionAssert.AreEqual(ta.polygonSizes, tb.polygonSizes);
                        CollectionAssert.AreEqual(ta.cornerControlPoint, tb.cornerControlPoint);
                    }
                }
                var restored = AssetDatabase.LoadAllAssetsAtPath(outputPath).OfType<Mesh>().Single(m => m.name == imported.name);
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(restored));
                TestContext.WriteLine($"Kamaz LOD0: {working.vertexCount / 3} triangles round-tripped with independent UV1 per triangle.");
                CollectionAssert.AreEqual(original, File.ReadAllBytes(sourcePath));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(fixture));
                if (metadata != null) CollectionAssert.AreEqual(metadata, File.ReadAllBytes(fixture + ".meta"));
            }
            finally
            {
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void DocumentWrite_UvSavePreservesUntouchedCollisionSurfaceData()
        {
            string assetFolder = "Assets/MeshLabCollisionChannels_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx", outputPath = assetFolder + "/saved.fbx";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(path, File.ReadAllBytes(WriteSource(true, withCollision: true)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = false; importer.SaveAndReimport();
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                var collision = meshes.Single(m => MeshNaming.IsCollision(m.name));
                Assert.IsTrue(collision.HasVertexAttribute(VertexAttribute.TexCoord0));
                Assert.IsTrue(collision.HasVertexAttribute(VertexAttribute.Color));
                var imported = meshes.Single(m => !MeshNaming.IsCollision(m.name));
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };
                using var plan = FbxStructureWrite.Plan(path, new List<(MeshEntry, Mesh)> { (entry, working) }, 0);
                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, outputPath, null, plan));
                AssertCollisionUnchanged(path, outputPath);
                var restored = AssetDatabase.LoadAllAssetsAtPath(outputPath).OfType<Mesh>().Single(m => m.name == imported.name);
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(restored));
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [TestCase("Part_COL")] [TestCase("Part_Collider_01")]
        public void ChannelWrite_BakingGeneratedUv1LeavesAnUnloadedCollisionMeshOut(string collisionName)
        {
            // Writing UV1 switches 'Generate Lightmap UVs' off for the whole model. A collision
            // mesh the save did not load has no lightmap UVs to lose, numbered or not.
            string assetFolder = "Assets/MeshLabGeneratedUv1Collision_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(path, File.ReadAllBytes(WriteSource(true, withCollision: true, collisionName: collisionName)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = true; importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name != collisionName);
                string partName = imported.name;
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, path, null));
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).generateSecondaryUV);
                var saved = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == partName);
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(saved));
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void ChannelWrite_BakingGeneratedUv1KeepsAnUnloadedMeshsImportedLightmapUvs()
        {
            // Another object of the same file (a cabinet's door) was not loaded: writing UV1
            // switches generation off for it too, so it keeps the UV1 it imports with now.
            string assetFolder = "Assets/MeshLabGeneratedUv1Unloaded_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            const string doorName = "Door_LOD0";
            Mesh working = null;
            try
            {
                // The fixture's second mesh, under a lit name.
                File.WriteAllBytes(path, File.ReadAllBytes(WriteSource(true, withCollision: true, collisionName: doorName)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = true; importer.SaveAndReimport();
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                var door = meshes.Single(m => m.name == doorName);
                Assert.AreEqual(door.vertexCount, door.uv2.Length, "Unity generates the door's lightmap UVs.");
                var doorBefore = TriangleUvRecords(door);
                var imported = meshes.Single(m => m.name != doorName);
                string partName = imported.name;
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, path, null));
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).generateSecondaryUV);
                meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(meshes.Single(m => m.name == partName)));
                CollectionAssert.AreEqual(doorBefore, TriangleUvRecords(meshes.Single(m => m.name == doorName)),
                    "The unloaded mesh keeps its lightmap UVs once Unity no longer generates them.");
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void ChannelWrite_BakingGeneratedUv1SkipsAnUnloadedMeshWithoutVertices()
        {
            // An object of the same file whose geometry has no polygons imports as a mesh without
            // vertices. It has no lightmap UVs to keep and no corners to pair, so the save goes on
            // (SM_Univer_A_Interior_Blocking: 'Front Doorframe_005.001' refused the whole save).
            string assetFolder = "Assets/MeshLabGeneratedUv1Empty_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            const string emptyName = "Doorframe_Empty";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(path, File.ReadAllBytes(WriteSource(true, emptyName: emptyName)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = true; importer.SaveAndReimport();
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                var empty = meshes.SingleOrDefault(m => m.name == emptyName);
                Assert.IsNotNull(empty, "Unity imports the empty geometry as a mesh");
                Assert.AreEqual(0, empty.vertexCount);
                var imported = meshes.Single(m => m.name != emptyName);
                string partName = imported.name;
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, path, null));
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).generateSecondaryUV);
                meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(meshes.Single(m => m.name == partName)));
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void ChannelWrite_BakingGeneratedUv1UnwrapsAnUnpairableUnloadedMeshAgain()
        {
            // An unloaded mesh whose imported lightmap UVs cannot be paired with the file's
            // corners (compressed tags, coincident faces) is unwrapped again instead of
            // refusing the save; pairing is switched off here to take that path.
            string assetFolder = "Assets/MeshLabGeneratedUv1Unwrap_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            const string doorName = "Door_LOD0";
            Mesh working = null;
            try
            {
                File.WriteAllBytes(path, File.ReadAllBytes(WriteSource(true, withCollision: true, collisionName: doorName)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = true; importer.SaveAndReimport();
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                var door = meshes.Single(m => m.name == doorName);
                string partName = meshes.Single(m => m.name != doorName).name;
                working = UnityEngine.Object.Instantiate(door);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = door, originalMesh = working };

                FbxChannelWrite.PairUnloadedUv1 = false;
                try { Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, path, null)); }
                finally { FbxChannelWrite.PairUnloadedUv1 = true; }
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).generateSecondaryUV);
                meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                CollectionAssert.AreEqual(TriangleUvRecords(working), TriangleUvRecords(meshes.Single(m => m.name == doorName)));
                var part = meshes.Single(m => m.name == partName);
                var lightmap = part.uv2;
                Assert.AreEqual(part.vertexCount, lightmap.Length, "the unloaded mesh has lightmap UVs once Unity no longer generates them");
                Assert.IsTrue(lightmap.All(uv => uv.x >= 0 && uv.x <= 1 && uv.y >= 0 && uv.y <= 1));
                var triangles = part.triangles;
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    Vector2 a = lightmap[triangles[t]], b = lightmap[triangles[t + 1]], c = lightmap[triangles[t + 2]];
                    Assert.Greater(Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)), 1e-8f, $"triangle {t / 3} has lightmap area");
                }
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        // Several unloaded meshes unwrapped again: the polygons their charts cut are split in one pass over the file, and each
        // mesh takes the values of its own unwrap.
        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_BakingGeneratedUv1SplitsEveryUnloadedMeshUnwrappedAgain(bool sliced)
        {
            string assetFolder = "Assets/MeshLabGeneratedUv1Several_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/source.fbx";
            FbxMeshData Quad(params double[] points)
            {
                var data = new FbxMeshData { controlPoints = points, polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 } };
                data.uvNames.Add("map1"); data.uvs.Add(new double[] { 0,0, 1,0, 1,1, 0,1 });
                return data;
            }
            Mesh working = null;
            try
            {
                // Folded further than the unwrap's hard angle, along whichever diagonal: a chart for each triangle of the quad.
                string[] folded = { "FoldA", "FoldB" };
                WriteMeshes(path, ("FoldA", Quad(0,0,0, 100,0,0, 0,0,100, 0,100,0)), ("Loaded", Quad(0,0,0, 100,0,0, 100,100,0, 0,100,0)),
                    ("FoldB", Quad(0,0,0, 200,0,0, 0,0,200, 0,200,0)));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.keepQuads = false; importer.generateSecondaryUV = true; importer.SaveAndReimport();
                var loaded = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Loaded");
                working = UnityEngine.Object.Instantiate(loaded);
                working.uv2 = working.uv.Select(uv => uv * .5f).ToArray();
                var entry = new MeshEntry { fbxMesh = loaded, originalMesh = working };

                var run = new FbxChannelWrite.WriteRun();
                FbxChannelWrite.PairUnloadedUv1 = false;
                try
                {
                    using var write = FbxChannelWrite.WriteSteps(path, new[] { entry }, FbxExportIntent.UV1, path, null, null, null, false, null, run, sliced);
                    while (write.MoveNext()) { /* the test is the job: each step is run right after the last */ }
                }
                finally { FbxChannelWrite.PairUnloadedUv1 = true; }

                Assert.AreEqual(FbxWriteOutcome.Written, run.outcome);
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToDictionary(m => m.name);
                using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
                foreach (var mesh in saved.Meshes)
                {
                    string name = mesh.GetName();
                    CollectionAssert.AreEqual(folded.Contains(name) ? new[] { 3, 3 } : new[] { 4 }, new FbxLayerChannels.Topology(mesh).polygonSizes, name);
                    Assert.AreEqual(2, FbxLayerChannels.UvElements(mesh).Count, name);
                    var lightmap = meshes[name].uv2; var triangles = meshes[name].triangles;
                    for (int t = 0; t < triangles.Length; t += 3)
                    {
                        Vector2 a = lightmap[triangles[t]], b = lightmap[triangles[t + 1]], c = lightmap[triangles[t + 2]];
                        Assert.Greater(Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)), 1e-6f, $"{name}: triangle {t / 3} has lightmap area");
                    }
                }
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void ChannelWrite_ALargeMeshUnderMeshCompressionKeepsItsCornerTags()
        {
            // 6400 corners: the tag's corner component spans 0..4095, more than High
            // compression keeps whole. The corners are read from an uncompressed import.
            const int n = 40;
            string source = Path.Combine(folder, "grid.fbx");
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Grid");
                var points = new List<double>();
                for (int y = 0; y <= n; y++) for (int x = 0; x <= n; x++) points.AddRange(new double[] { x, y, 0 });
                var sizes = new List<int>(); var corners = new List<int>();
                for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                {
                    int a = y * (n + 1) + x;
                    sizes.Add(4); corners.AddRange(new[] { a, a + 1, a + n + 2, a + n + 1 });
                }
                var data = new FbxMeshData { controlPoints = points.ToArray(), polygonSizes = sizes.ToArray(),
                    polygonVertices = corners.ToArray(), polygonMaterials = new int[sizes.Count] };
                data.uvNames.Add("map1");
                data.uvs.Add(corners.SelectMany(v => new[] { v % (n + 1) / (double)n, v / (n + 1) / (double)n }).ToArray());
                var node = FbxNode.Create(scene, "Grid");
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "GridMesh", data));
                node.AddMaterial(FbxSurfacePhong.Create(scene, "Stone"));
                scene.GetRootNode().AddChild(node);
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
                Assert.IsTrue(exporter.Initialize(source, format, io) && exporter.Export(scene));
            }
            string assetFolder = "Assets/MeshLabCompressedTags_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/grid.fbx", output = assetFolder + "/saved.fbx";
            Mesh working = null;
            try
            {
                File.Copy(source, path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.High;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = working.uv;
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = working };

                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, output, null));
                using var written = FbxSourceDocument.Load(Path.GetFullPath(output));
                var mesh = written.Meshes.Single();
                var topology = new FbxLayerChannels.Topology(mesh);
                var sets = FbxLayerChannels.UvElements(mesh);
                var uv0 = FbxLayerChannels.ReadUv(sets[0], topology);
                var uv1 = FbxLayerChannels.ReadUv(sets[1], topology);
                // Each corner takes its own vertex's UV1 (its UV0 under compression); a corner
                // paired with a neighbouring vertex would be a grid step (0.025) off.
                for (int c = 0; c < topology.CornerCount; c++)
                    Assert.That(Math.Abs(uv1[c * 2] - uv0[c * 2]) + Math.Abs(uv1[c * 2 + 1] - uv0[c * 2 + 1]), Is.LessThan(.008), $"corner {c}");
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        static void AssertCollisionUnchanged(string sourcePath, string outputPath)
        {
            using var source = FbxSourceDocument.Load(Path.GetFullPath(sourcePath));
            using var output = FbxSourceDocument.Load(Path.GetFullPath(outputPath));
            var before = source.Meshes.Single(m => MeshNaming.IsCollision(m.GetName()));
            var after = output.Meshes.Single(m => m.GetName() == before.GetName());
            var original = new FbxLayerChannels.Topology(before); var written = new FbxLayerChannels.Topology(after);
            CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(before), FbxStructureEdit.ControlPoints(after));
            CollectionAssert.AreEqual(original.polygonSizes, written.polygonSizes);
            CollectionAssert.AreEqual(original.cornerControlPoint, written.cornerControlPoint);
            AssertUntouchedLayers(before, original, after, written, null);
        }

        [UnityEngine.TestTools.UnityTest]
        [Timeout(600000)] // Full-model Reverse UV and FBX round trips can exceed the default three minutes.
        public System.Collections.IEnumerator DocumentWrite_RealKamazAfterReverseExclusive() => RealKamazReverseDocument(false);

        [UnityEngine.TestTools.UnityTest]
        [Timeout(600000)]
        public System.Collections.IEnumerator DocumentWrite_RealKamazAfterReverseOverlap() => RealKamazReverseDocument(true);

        [TestCase(false)] [TestCase(true)]
        public void ChannelWrite_CapturedReverseKamazPreservesEveryUvCorner(bool completeDocument)
        {
            string fixture = Environment.GetEnvironmentVariable("MESHLAB_FBX_REPLAY_DIR");
            if (string.IsNullOrEmpty(fixture)) Assert.Ignore("Set MESHLAB_FBX_REPLAY_DIR to a captured reverse-save case.");
            string assetFolder = "Assets/MeshLabReverseSaveReplay_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring(7));
            string path = assetFolder + "/Kamaz.fbx";
            Mesh working = null;
            var owned = new List<Mesh>();
            try
            {
                File.Copy(Path.Combine(fixture, "before.fbx"), path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.keepQuads = false; importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.optimizeMeshPolygons = importer.optimizeMeshVertices = importer.weldVertices = false;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Kamaz_Typhoon_LOD0");
                working = TransferMeshSnapshot.Restore(File.ReadAllBytes(Path.Combine(fixture, imported.name + ".mesh.bin")));
                owned.Add(working);
                var expected = TriangleUvRecords(working).Distinct().ToArray();
                var entries = new List<MeshEntry> { new MeshEntry { fbxMesh = imported, originalMesh = working, transferredMesh = working } };
                if (completeDocument)
                    foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(m => m != imported)) {
                        string snapshot = Path.Combine(fixture, mesh.name + ".mesh.bin");
                        if (!File.Exists(snapshot)) continue;
                        var copy = TransferMeshSnapshot.Restore(File.ReadAllBytes(snapshot)); owned.Add(copy);
                        entries.Add(new MeshEntry { fbxMesh = mesh, originalMesh = copy, transferredMesh = copy, lodIndex = MeshNaming.LodIndex(mesh.name) });
                    }
                var allExpected = entries.ToDictionary(e => e.fbxMesh.name, e => TriangleUvRecords(e.originalMesh).Distinct().ToArray());
                using var plan = completeDocument ? FbxStructureWrite.Plan(path, entries.Select(e => (e, e.originalMesh)).ToList(), 0) : null;
                Assert.IsTrue(FbxChannelWrite.Write(path, entries, FbxChannelWrite.Supported, null, null, plan));
                var restored = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == imported.name);
                string audit = Environment.GetEnvironmentVariable("MESHLAB_FBX_SAVE_AUDIT");
                if (!string.IsNullOrEmpty(audit)) {
                    Directory.CreateDirectory(audit);
                    File.WriteAllBytes(Path.Combine(audit, "restored.mesh.bin"), TransferMeshSnapshot.Capture(restored));
                }
                var actual = TriangleUvRecords(restored).Distinct().ToArray();
                foreach (string missing in expected.Except(actual)) TestContext.WriteLine("Missing corner: " + missing);
                CollectionAssert.AreEqual(expected, actual, "Captured Reverse UV must survive FBX write and reimport.");
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(m => allExpected.ContainsKey(m.name))) {
                    var records = TriangleUvRecords(mesh).Distinct().ToArray();
                    foreach (string missing in allExpected[mesh.name].Except(records).Take(10)) TestContext.WriteLine(mesh.name + " missing: " + missing);
                    foreach (string extra in records.Except(allExpected[mesh.name]).Take(10)) TestContext.WriteLine(mesh.name + " extra: " + extra);
                    if (!string.IsNullOrEmpty(audit)) File.WriteAllBytes(Path.Combine(audit, mesh.name + ".mesh.bin"), TransferMeshSnapshot.Capture(mesh));
                }
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(m => allExpected.ContainsKey(m.name)))
                    CollectionAssert.AreEqual(allExpected[mesh.name], TriangleUvRecords(mesh).Distinct().ToArray(), mesh.name);
            }
            finally { foreach (var mesh in owned) if (mesh) UnityEngine.Object.DestroyImmediate(mesh); AssetDatabase.DeleteAsset(assetFolder); }
        }

        static System.Collections.IEnumerator RealKamazReverseDocument(bool overlap)
        {
            string fixture = Environment.GetEnvironmentVariable("MESHLAB_FBX_KAMAZ");
            if (string.IsNullOrEmpty(fixture)) Assert.Ignore("Set MESHLAB_FBX_KAMAZ to the original FBX for the real-model regression.");
            byte[] original = File.ReadAllBytes(fixture);
            byte[] metadata = File.Exists(fixture + ".meta") ? File.ReadAllBytes(fixture + ".meta") : null;
            string folder = "Assets/MeshLabKamazReverseSave_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            string path = folder + "/Kamaz.fbx";
            GameObject root = null;
            var canvas = new UvCanvasView();
            var workflow = new UvTransferWorkflow();
            var context = new UvToolContext();
            try
            {
                File.WriteAllBytes(path, original);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.keepQuads = false; importer.generateSecondaryUV = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.optimizeMeshPolygons = importer.optimizeMeshVertices = importer.weldVertices = false;
                importer.SaveAndReimport();
                root = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                root.transform.SetPositionAndRotation(new Vector3(52.7f, -.07f, 85.75f), Quaternion.Euler(0, 148.031784f, 0));
                var lod = root.GetComponentInChildren<LODGroup>();
                if (!lod)
                {
                    lod = root.AddComponent<LODGroup>();
                    var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
                    var levels = renderers.GroupBy(r => {
                        var match = System.Text.RegularExpressions.Regex.Match(r.name, "_LOD(\\d+)$");
                        Assert.IsTrue(match.Success, r.name);
                        return int.Parse(match.Groups[1].Value);
                    }).OrderBy(g => g.Key).Select(g => new LOD(.5f / (g.Key + 1), g.Cast<Renderer>().ToArray())).ToArray();
                    lod.SetLODs(levels);
                }
                context.Refresh(lod); workflow.OnActivate(context, canvas);
                context.LightmapDensity = 32; context.ShellPaddingPx = 2; context.RepackPerMesh = false;
                context.RepackResolutionMode = ResolutionMode.AutoFromTexelDensity;
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(UvTransferWorkflow).GetField("reversePreserveOverlap", flags).SetValue(workflow, overlap);
                var task = workflow.RunReverseTransfer(false);
                while (!task.IsCompleted) yield return null;
                task.GetAwaiter().GetResult();
                Assert.IsTrue(context.HasTransfer);
                var group = context.MeshEntries.Where(e => e.include)
                    .Select(e => (entry: e, resultMesh: context.Assets.GetResultMesh(e))).ToList();
                Assert.IsTrue(group.All(p => !string.IsNullOrEmpty(p.entry.reverseTransferJson)));
                var expected = group.ToDictionary(p => p.entry.fbxMesh.name, p => TriangleUvRecords(p.resultMesh));
                string auditFolder = Environment.GetEnvironmentVariable("MESHLAB_FBX_SAVE_AUDIT");
                if (!string.IsNullOrEmpty(auditFolder))
                {
                    auditFolder = Path.Combine(auditFolder, overlap ? "overlap" : "exclusive");
                    Directory.CreateDirectory(auditFolder);
                    File.Copy(path, Path.Combine(auditFolder, "before.fbx"), true);
                    foreach (var p in group)
                        File.WriteAllBytes(Path.Combine(auditFolder, p.entry.fbxMesh.name + ".mesh.bin"), TransferMeshSnapshot.Capture(p.resultMesh));
                }
                string collisionBefore = Path.Combine(Path.GetTempPath(), "meshlab-kamaz-collision-" + Guid.NewGuid().ToString("N") + ".fbx");
                File.WriteAllBytes(collisionBefore, File.ReadAllBytes(path));
                string guid = AssetDatabase.AssetPathToGUID(path);
                try
                {
                    using var plan = FbxStructureWrite.Plan(path, group, context.SourceLodIndex);
                    Assert.IsTrue(FbxChannelWrite.Write(path, group.Select(p => p.entry.PreviewCopy(p.resultMesh)),
                        FbxChannelWrite.Supported, null, null, plan));
                    AssertCollisionUnchanged(collisionBefore, path);
                    TestContext.WriteLine($"Kamaz Reverse overlap={overlap}: {group.Count} meshes saved; {plan.reshaped.Count} geometry replacements.");
                }
                finally { File.Delete(collisionBefore); }
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path));
                if (!string.IsNullOrEmpty(auditFolder)) File.Copy(path, Path.Combine(auditFolder, "after.fbx"), true);
                var restored = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToDictionary(m => m.name);
                foreach (var result in expected)
                {
                    var actual = TriangleUvRecords(restored[result.Key]);
                    // Unsplit FBX polygons may import with a different diagonal after UV edits.
                    // Compare every distinct position/UV corner, independently of how often
                    // triangulation repeats it, and keep the total triangle corner count.
                    var wantedCorners = result.Value.Distinct().ToArray(); var savedCorners = actual.Distinct().ToArray();
                    TestContext.WriteLine($"{result.Key}: {result.Value.Length} triangle corners, " +
                        $"{wantedCorners.Length}/{savedCorners.Length} distinct corners, " +
                        $"{wantedCorners.Except(savedCorners).Count()} missing, {savedCorners.Except(wantedCorners).Count()} extra.");
                    CollectionAssert.AreEqual(wantedCorners, savedCorners, result.Key + " UV corners round trip");
                    Assert.AreEqual(result.Value.Length, actual.Length, result.Key + " triangle corner count");
                }
                CollectionAssert.AreEqual(original, File.ReadAllBytes(fixture), "The user's original FBX must remain untouched.");
                if (metadata != null) CollectionAssert.AreEqual(metadata, File.ReadAllBytes(fixture + ".meta"));
            }
            finally
            {
                if (root)
                {
                    workflow.OnDeactivate();
                    typeof(UvTransferWorkflow).GetMethod("ResetWorkingMeshesToFbx",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(workflow, null);
                }
                canvas.Cleanup();
                if (root) UnityEngine.Object.DestroyImmediate(root);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        static string[] TriangleUvRecords(Mesh mesh)
        {
            var positions = mesh.vertices; var uv0 = mesh.uv; var uv1 = mesh.uv2;
            return Enumerable.Range(0, mesh.subMeshCount).SelectMany(mesh.GetTriangles).Select(v =>
                string.Join("/", new[] { positions[v].x, positions[v].y, positions[v].z, uv0[v].x, uv0[v].y, uv1[v].x, uv1[v].y }
                    .Select(value => BitConverter.SingleToInt32Bits(value).ToString("X8")))).OrderBy(record => record, StringComparer.Ordinal).ToArray();
        }

        static void AssertUntouchedLayers(FbxMesh source, FbxLayerChannels.Topology original, FbxMesh written,
            FbxLayerChannels.Topology result, FbxPolygonSplit plan)
        {
            void Same(double[] before, double[] after, int stride)
                => CollectionAssert.AreEqual(plan == null ? before : plan.Expand(before, stride), after);
            double[] Vectors(FbxLayerElementTemplateFbxVector4 element, FbxLayerChannels.Topology topology)
                => element == null ? null : FbxLayerChannels.ReadVectors(element, topology);
            var oldUv = FbxLayerChannels.UvElements(source); var newUv = FbxLayerChannels.UvElements(written);
            for (int ch = 0; ch < oldUv.Count; ch++)
                if (plan == null || ch != 1) Same(FbxLayerChannels.ReadUv(oldUv[ch], original), FbxLayerChannels.ReadUv(newUv[ch], result), 2);
            Same(FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(source), original), FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(written), result), 4);
            Same(Vectors(FbxLayerChannels.NormalElement(source), original), Vectors(FbxLayerChannels.NormalElement(written), result), 3);
            Same(Vectors(FbxLayerChannels.TangentElement(source), original), Vectors(FbxLayerChannels.TangentElement(written), result), 3);
            Same(Vectors(FbxLayerChannels.BinormalElement(source), original), Vectors(FbxLayerChannels.BinormalElement(written), result), 3);
            var materials = FbxStructureEdit.PolygonMaterials(source);
            CollectionAssert.AreEqual(plan == null ? materials : plan.polygons.Select(p => materials[p]), FbxStructureEdit.PolygonMaterials(written));
        }

        [Test]
        public void PolygonSplit_Binary75KeepsUnchangedChannelsAndControlPoints()
        {
            using var source = FbxSourceDocument.Load(WriteSource(true, "FBX201800"));
            using var result = FbxSourceDocument.Load(WriteSource(true, "FBX201800"));
            var original = new FbxLayerChannels.Topology(source.Meshes.Single());
            var plan = FbxPolygonSplit.Plan(original.polygonSizes,
                new[] { true, false, true, false, false, false, false, false, false }, new[] { 0, 2, 1, 0, 3, 2 });
            result.SplitPolygons(new Dictionary<int, FbxPolygonSplit> { { 0, plan } });
            string path = Path.Combine(folder, "split75.fbx"); result.Save(path);
            using var reloaded = FbxSourceDocument.Load(path);
            Assert.AreEqual((7, 5), (reloaded.Major, reloaded.Minor));
            var mesh = reloaded.Meshes.Single(); var topology = new FbxLayerChannels.Topology(mesh);
            CollectionAssert.AreEqual(new[] { 3, 3, 5 }, topology.polygonSizes);
            CollectionAssert.AreEqual(FbxStructureEdit.ControlPoints(source.Meshes.Single()), FbxStructureEdit.ControlPoints(mesh));
            AssertUntouchedLayers(source.Meshes.Single(), original, mesh, topology, plan);
        }

        static void AssertWrittenSeams(FbxMesh mesh, FbxLayerChannels.Topology topology, Mesh working, FbxExportIntent intent)
        {
            double[] values = intent.IncludesUv(1)
                ? FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[1], topology)
                : intent == FbxExportIntent.VertexColors
                    ? FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology)
                    : FbxLayerChannels.ReadVectors(FbxLayerChannels.NormalElement(mesh), topology);
            int stride = intent.IncludesUv(1) ? 2 : intent == FbxExportIntent.VertexColors ? 4 : 3;
            // Both triangles must retain distinct values at the two shared control points.
            foreach (int point in topology.cornerControlPoint.Take(3).Intersect(topology.cornerControlPoint.Skip(3).Take(3)))
            {
                int a = Array.IndexOf(topology.cornerControlPoint, point, 0, 3);
                int b = Array.IndexOf(topology.cornerControlPoint, point, 3, 3);
                Assert.AreNotEqual(values[a * stride], values[b * stride], $"seam at control point {point}");
            }
            Assert.Greater(working.vertexCount, mesh.GetControlPointsCount());
        }

        [TestCase(ModelImporterMeshCompression.Off)]
        [TestCase(ModelImporterMeshCompression.Low)]
        [TestCase(ModelImporterMeshCompression.Medium)]
        [TestCase(ModelImporterMeshCompression.High)]
        public void ChannelWrite_CompressedImportKeepsSourceAndWritesUv1(ModelImporterMeshCompression compression)
        {
            string assetFolder = "Assets/MeshLabCornerTags_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            string sourcePath = assetFolder + "/source.fbx";
            string outputPath = Path.Combine(folder, "written.fbx");
            Mesh working = null;
            try
            {
                File.WriteAllBytes(sourcePath, File.ReadAllBytes(WriteSource(true)));
                AssetDatabase.ImportAsset(sourcePath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(sourcePath);
                importer.isReadable = true;
                importer.keepQuads = true;
                importer.generateSecondaryUV = false;
                importer.meshCompression = compression;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<Mesh>().Single();
                working = UnityEngine.Object.Instantiate(imported);
                working.uv2 = imported.uv.Select(uv => new Vector2(uv.x * .37f + .13f, uv.y * .41f + .17f)).ToArray();
                var sourceBytes = File.ReadAllBytes(sourcePath);
                var metaBytes = File.ReadAllBytes(sourcePath + ".meta");
                Assert.IsTrue(FbxChannelWrite.Write(sourcePath,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } },
                    FbxExportIntent.UV1, outputPath, null));
                CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath));
                CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(sourcePath + ".meta"));
                Assert.AreEqual(compression, ((ModelImporter)AssetImporter.GetAtPath(sourcePath)).meshCompression);
                using var source = FbxSourceDocument.Load(Path.GetFullPath(sourcePath));
                using var written = FbxSourceDocument.Load(outputPath);
                var sourceMesh = source.Meshes.Single();
                var writtenMesh = written.Meshes.Single();
                Assert.AreEqual((source.Binary, source.Major, source.Minor), (written.Binary, written.Major, written.Minor));
                Assert.AreEqual(sourceMesh.GetControlPointsCount(), writtenMesh.GetControlPointsCount());
                for (int p = 0; p < sourceMesh.GetControlPointsCount(); p++)
                {
                    var before = sourceMesh.GetControlPointAt(p);
                    var after = writtenMesh.GetControlPointAt(p);
                    for (int axis = 0; axis < 3; axis++) Assert.AreEqual(before[axis], after[axis]);
                }
                var sourceTopology = new FbxLayerChannels.Topology(sourceMesh);
                var writtenTopology = new FbxLayerChannels.Topology(writtenMesh);
                CollectionAssert.AreEqual(sourceTopology.polygonSizes, writtenTopology.polygonSizes);
                CollectionAssert.AreEqual(sourceTopology.cornerControlPoint, writtenTopology.cornerControlPoint);
                CollectionAssert.AreEqual(FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(sourceMesh)[0], sourceTopology),
                    FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(writtenMesh)[0], writtenTopology));
                CollectionAssert.AreEqual(FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(sourceMesh), sourceTopology),
                    FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(writtenMesh), writtenTopology));
                var uv1 = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(writtenMesh)[1], writtenTopology);
                Assert.AreEqual(sourceTopology.CornerCount * 2, uv1.Length);
                var uv0 = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(sourceMesh)[0], sourceTopology);
                var importedUvs = imported.uv;
                var editedUvs = working.uv2;
                for (int c = 0; c < sourceTopology.CornerCount; c++)
                {
                    // The original values are distinct (apart from corners sharing an edit).
                    // Find their imported, compressed counterparts independently of the tags.
                    var originalUv = new Vector2((float)uv0[c * 2], (float)uv0[c * 2 + 1]);
                    int vertex = Enumerable.Range(0, importedUvs.Length)
                        .OrderBy(i => (importedUvs[i] - originalUv).sqrMagnitude).First();
                    Assert.That((importedUvs[vertex] - originalUv).magnitude, Is.LessThan(.005f));
                    Assert.AreEqual((double)editedUvs[vertex].x, uv1[c * 2], $"corner {c} U");
                    Assert.AreEqual((double)editedUvs[vertex].y, uv1[c * 2 + 1], $"corner {c} V");
                }
            }
            finally
            {
                if (working != null) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        [Test]
        public void CornerTags_DecodeSmallCompressionNoiseIncludingNegativeZero()
        {
            Assert.AreEqual(0, FbxChannelWrite.TagOrdinal(new List<Vector2>
                { new Vector2(-.000000894f, -1), new Vector2(131.00101f, -1) }));
        }

        [TestCase(-1f, -1f)]
        [TestCase(-.125f, -1f)]
        [TestCase(.125f, -1f)]
        [TestCase(1f, -1.125f)]
        [TestCase(1f, -4097f)]
        [TestCase(4096f, -1f)]
        [TestCase(1f, 0f)]
        [TestCase(1f, -16777218f)]
        [TestCase(float.NaN, -1f)]
        [TestCase(float.PositiveInfinity, -1f)]
        public void CornerTags_RefuseInvalidNumbersAndMixedOrdinals(float corner, float ordinal)
        {
            Assert.AreEqual(-1, FbxChannelWrite.TagOrdinal(new List<Vector2>
                { new Vector2(0, -1), new Vector2(corner, ordinal) }));
        }

        [TestCase(0, 0)]
        [TestCase(4095, 0)]
        [TestCase(4096, 7)]
        [TestCase(33743, 7)]
        [TestCase(16777215, 4095)]
        public void CornerTags_DecodeBothDigitsAndMeshOrdinal(int expectedCorner, int expectedOrdinal)
        {
            int radix = FbxLayerChannels.CornerTagRadix;
            var tag = new Vector2(expectedCorner % radix, -(expectedOrdinal * radix + expectedCorner / radix + 1));
            Assert.IsTrue(FbxChannelWrite.DecodeTag(tag, out int corner, out int ordinal));
            Assert.AreEqual(expectedCorner, corner);
            Assert.AreEqual(expectedOrdinal, ordinal);
        }

        [Test]
        public void CornerTags_EmptyChannelIsNotATag()
        {
            Assert.AreEqual(-1, FbxChannelWrite.TagOrdinal(new List<Vector2>()));
        }

        [Test]
        public void CornerTags_AVertexNoFaceUsesDoesNotVote()
        {
            var tags = new List<Vector2> { new Vector2(0, -1), Vector2.zero, new Vector2(1, -1) };
            Assert.AreEqual(-1, FbxChannelWrite.TagOrdinal(tags));
            Assert.AreEqual(0, FbxChannelWrite.TagOrdinal(tags, new[] { true, false, true }));
            Assert.AreEqual(-1, FbxChannelWrite.TagOrdinal(tags, new[] { false, false, false }));
        }

        // A control point outside every polygon can import as a vertex no face uses (Unity
        // keeps such points from some files, not from a file the FBX SDK writes here); it has
        // no corner and its tag is (0, 0), which must not refuse the mesh's other tags.
        [Test]
        public void CornerTags_AVertexNoFaceUsesDoesNotRefuseTheMeshTags()
        {
            int radix = FbxLayerChannels.CornerTagRadix;
            Vector2 Tag(int corner) => new Vector2(corner % radix, -(corner / radix + 1));
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(5, 5, 5) };
                mesh.SetUVs(0, new List<Vector2> { new Vector2(.1f, .1f), new Vector2(.2f, .2f), new Vector2(.3f, .3f), new Vector2(.9f, .9f) });
                mesh.SetUVs(1, new List<Vector2> { Tag(0), Tag(1), Tag(2), Vector2.zero });
                mesh.triangles = new[] { 0, 1, 2 };
                var tag = FbxChannelWrite.ReadTags(mesh, new Dictionary<int, int> { { 0, 1 } }, new Dictionary<int, int> { { 0, 3 } });
                Assert.IsNotNull(tag, "the vertex no face uses refused the tag channel");
                Assert.AreEqual(0, tag.ordinal);
                CollectionAssert.AreEqual(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, tag.cornerPositions);
                CollectionAssert.AreEqual(new[] { new Vector2(.1f, .1f), new Vector2(.2f, .2f), new Vector2(.3f, .3f) }, tag.uvs[0]);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, tag.submeshCorners[0]);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(ModelImporterMeshCompression.Off, true)]
        [TestCase(ModelImporterMeshCompression.Low, true)]
        [TestCase(ModelImporterMeshCompression.Medium, true)]
        [TestCase(ModelImporterMeshCompression.High, true)]
        [TestCase(ModelImporterMeshCompression.High, false)]
        public void ChannelWrite_LargeCompressedGridWritesEveryCorner(ModelImporterMeshCompression compression, bool keepQuads)
        {
            const int size = 96; // 36,864 FBX corners: exercises both tag digits.
            string assetFolder = "Assets/MeshLabLargeTags_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", assetFolder.Substring("Assets/".Length));
            string sourcePath = assetFolder + "/grid.fbx";
            string outputPath = Path.Combine(folder, "grid_written.fbx");
            Mesh working = null;
            try
            {
                WriteGridSource(sourcePath, size);
                AssetDatabase.ImportAsset(sourcePath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(sourcePath);
                importer.isReadable = true;
                importer.keepQuads = keepQuads;
                importer.meshCompression = compression;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<Mesh>().Single();
                working = UnityEngine.Object.Instantiate(imported);
                Vector2 Edited(Vector2 uv) => new Vector2(Mathf.Round(uv.x * size) / 127f + .07f,
                    Mathf.Round(uv.y * size) / 131f + .11f);
                working.uv2 = imported.uv.Select(Edited).ToArray();
                var sourceBytes = File.ReadAllBytes(sourcePath);
                var metaBytes = File.ReadAllBytes(sourcePath + ".meta");
                Assert.IsTrue(FbxChannelWrite.Write(sourcePath,
                    new[] { new MeshEntry { fbxMesh = imported, originalMesh = working } },
                    FbxExportIntent.UV1, outputPath, null));
                CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath));
                CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(sourcePath + ".meta"));
                using var source = FbxSourceDocument.Load(Path.GetFullPath(sourcePath));
                using var written = FbxSourceDocument.Load(outputPath);
                var a = source.Meshes.Single(); var b = written.Meshes.Single();
                var at = new FbxLayerChannels.Topology(a); var bt = new FbxLayerChannels.Topology(b);
                CollectionAssert.AreEqual(at.polygonSizes, bt.polygonSizes);
                CollectionAssert.AreEqual(at.cornerControlPoint, bt.cornerControlPoint);
                Assert.AreEqual(a.GetControlPointsCount(), b.GetControlPointsCount());
                for (int p = 0; p < a.GetControlPointsCount(); p++)
                    for (int axis = 0; axis < 3; axis++) Assert.AreEqual(a.GetControlPointAt(p)[axis], b.GetControlPointAt(p)[axis]);
                var original = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(a)[0], at);
                CollectionAssert.AreEqual(original, FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(b)[0], bt));
                var saved = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(b)[1], bt);
                Assert.AreEqual(at.CornerCount * 2, saved.Length);
                for (int c = 0; c < at.CornerCount; c++)
                {
                    var expected = Edited(new Vector2((float)original[c * 2], (float)original[c * 2 + 1]));
                    Assert.AreEqual((double)expected.x, saved[c * 2], $"Corner {c} U");
                    Assert.AreEqual((double)expected.y, saved[c * 2 + 1], $"Corner {c} V");
                }
            }
            finally
            {
                if (working) UnityEngine.Object.DestroyImmediate(working);
                AssetDatabase.DeleteAsset(assetFolder);
            }
        }

        static void WriteGridSource(string path, int size)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Grid");
            var mesh = FbxMesh.Create(scene, "GridMesh");
            int side = size + 1;
            mesh.InitControlPoints(side * side);
            mesh.CreateLayer();
            var uv = FbxLayerElementUV.Create(mesh, "map1");
            uv.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
            uv.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    mesh.SetControlPointAt(new FbxVector4(x, y, 0), y * side + x);
                    uv.GetDirectArray().Add(new FbxVector2((double)x / size, (double)y / size));
                }
            mesh.GetLayer(0).SetUVs(uv, FbxLayerElement.EType.eTextureDiffuse);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int p = y * side + x;
                    mesh.BeginPolygon();
                    mesh.AddPolygon(p); mesh.AddPolygon(p + 1); mesh.AddPolygon(p + side + 1); mesh.AddPolygon(p + side);
                    mesh.EndPolygon();
                }
            var node = FbxNode.Create(scene, "Grid"); node.SetNodeAttribute(mesh); scene.GetRootNode().AddChild(node);
            using var exporter = FbxExporter.Create(manager, "Write");
            Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), -1, io) && exporter.Export(scene));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Edit_WritesOnlyTheChangedChannelAndKeepsPolygonsInBinaryOutput(bool binary)
        {
            string source = WriteSource(binary), edited = Path.Combine(folder, "edited.fbx");
            double[] uv0, colorsBefore;
            int[] sizes, controlPoints;
            using (var document = FbxSourceDocument.Load(source))
            {
                Assert.AreEqual(binary, document.Binary);
                Assert.AreEqual((7, 4), (document.Major, document.Minor));
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                sizes = topology.polygonSizes;
                controlPoints = topology.cornerControlPoint;
                uv0 = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[0], topology);
                colorsBefore = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology);

                // A new UV1 at every corner, and one corner's colour changed.
                var uv1 = new double[topology.CornerCount * 2];
                for (int c = 0; c < uv1.Length; c++) uv1[c] = c * 0.01;
                Assert.AreEqual(9, FbxLayerChannels.WriteUv(mesh, 1, topology, uv1, Enumerable.Repeat(true, 9).ToArray()));
                var color = new double[topology.CornerCount * 4];
                var changed = new bool[topology.CornerCount];
                changed[4] = true;
                color[16] = 0.75; color[17] = 0.5; color[18] = 0.25; color[19] = 1;
                Assert.AreEqual(1, FbxLayerChannels.WriteColor(mesh, topology, color, changed));
                document.Save(edited);
            }

            using (var document = FbxSourceDocument.Load(edited))
            {
                Assert.IsTrue(document.Binary, "default output is binary even for an ASCII source");
                Assert.AreEqual((7, 4), (document.Major, document.Minor), "file version");
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                CollectionAssert.AreEqual(sizes, topology.polygonSizes, "a quad and a pentagon, not triangles");
                CollectionAssert.AreEqual(controlPoints, topology.cornerControlPoint, "control points and corner order");
                var sets = FbxLayerChannels.UvElements(mesh);
                Assert.AreEqual(2, sets.Count);
                CollectionAssert.AreEqual(uv0, FbxLayerChannels.ReadUv(sets[0], topology), "UV0 untouched, seam included");
                var colors = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology);
                for (int c = 0; c < topology.CornerCount; c++)
                    if (c == 4) Assert.AreEqual(0.75, colors[c * 4]);
                    else Assert.AreEqual(colorsBefore[c * 4], colors[c * 4], 0.0, $"corner {c} keeps its stored colour exactly");
            }
        }

        [Test]
        public void Edit_SharesValuesOnlyWithinAControlPoint()
        {
            using var document = FbxSourceDocument.Load(WriteSource(true));
            var mesh = document.Meshes[0];
            var topology = new FbxLayerChannels.Topology(mesh);
            // Every corner gets (0.5, 0.5): corners on one control point may share an entry,
            // corners on different points must not (separate islands stay separate).
            var values = Enumerable.Repeat(0.5, topology.CornerCount * 2).ToArray();
            FbxLayerChannels.WriteUv(mesh, 1, topology, values, Enumerable.Repeat(true, topology.CornerCount).ToArray());
            var index = FbxLayerChannels.UvElements(mesh)[1].GetIndexArray();
            for (int a = 0; a < topology.CornerCount; a++)
                for (int b = a + 1; b < topology.CornerCount; b++)
                {
                    bool samePoint = topology.cornerControlPoint[a] == topology.cornerControlPoint[b];
                    Assert.AreEqual(samePoint, index.GetAt(a) == index.GetAt(b), $"corners {a} and {b}");
                }
        }

        [Test]
        public void Edit_RemovesTheLastUvSetAndTheColours()
        {
            string source = WriteSource(true), edited = Path.Combine(folder, "edited.fbx");
            using (var document = FbxSourceDocument.Load(source))
            {
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                FbxLayerChannels.WriteUv(mesh, 1, topology, new double[topology.CornerCount * 2], Enumerable.Repeat(true, topology.CornerCount).ToArray());
                Assert.Throws<InvalidOperationException>(() => FbxLayerChannels.RemoveUv(mesh, 0), "UV1 would become UV0");
                FbxLayerChannels.RemoveUv(mesh, 1);
                Assert.IsTrue(FbxLayerChannels.RemoveColor(mesh));
                document.Save(edited);
            }
            using (var document = FbxSourceDocument.Load(edited))
            {
                var mesh = document.Meshes[0];
                Assert.AreEqual(1, FbxLayerChannels.UvElements(mesh).Count);
                Assert.IsNull(FbxLayerChannels.ColorElement(mesh));
                Assert.AreEqual(4, mesh.GetPolygonSize(0), "polygons untouched");
            }
        }

        [Test]
        public void KeepsImportedShading_TellsAWeldsLeftoverNormalFromAnEditedOne()
        {
            // A hard edge: two imported vertices at each of two positions, facing -y and -x.
            var importedPositions = new[] { Vector3.zero, Vector3.zero, Vector3.up, Vector3.up };
            var importedNormals = new[] { V(Vector3.down), V(Vector3.left), V(Vector3.down), V(Vector3.left) };
            var welded = new[] { Vector3.zero, Vector3.up };

            Assert.IsTrue(FbxChannelWrite.KeepsImportedShading(welded, new[] { V(Vector3.left), V(Vector3.left) }, importedPositions, importedNormals),
                "the weld kept one side's normal for both faces: no edit to write");
            var smoothed = V((Vector3.down + Vector3.left).normalized);
            Assert.IsFalse(FbxChannelWrite.KeepsImportedShading(welded, new[] { smoothed, smoothed }, importedPositions, importedNormals),
                "a normal the import has nowhere at that position is an edit");
            Assert.IsFalse(FbxChannelWrite.KeepsImportedShading(new[] { Vector3.right }, new[] { V(Vector3.left) }, importedPositions, importedNormals),
                "no imported vertex there");
            // Two imported vertices a hair apart share a cell of the lookup: a normal is kept only from the vertex's own place.
            var near = new[] { Vector3.zero, new Vector3(.00004f, 0, 0) };
            var nearNormals = new[] { V(Vector3.up), V(Vector3.right) };
            Assert.IsFalse(FbxChannelWrite.KeepsImportedShading(new[] { Vector3.zero }, new[] { V(Vector3.right) }, near, nearNormals),
                "the neighbour's normal on this vertex is an edit");
            Assert.IsTrue(FbxChannelWrite.KeepsImportedShading(new[] { Vector3.zero }, new[] { V(Vector3.up) }, near, nearNormals));
            // Tangents: the same direction with the other handedness is another frame.
            var tangent = new Vector4(1, 0, 0, 1);
            Assert.IsFalse(FbxChannelWrite.KeepsImportedShading(new[] { Vector3.zero }, new[] { new Vector4(1, 0, 0, -1) }, new[] { Vector3.zero }, new[] { tangent }));
            Assert.IsTrue(FbxChannelWrite.KeepsImportedShading(new[] { Vector3.zero }, new[] { tangent }, new[] { Vector3.zero }, new[] { tangent }));
        }

        static Vector4 V(Vector3 n) => new Vector4(n.x, n.y, n.z, 0f);

        [Test]
        public void WriteNormals_NewElementOnAnUnsmoothedMeshIsPerControlPoint()
        {
            string source = WriteSource(true);
            using var document = FbxSourceDocument.Load(source);
            var mesh = document.Meshes[0];
            var topology = new FbxLayerChannels.Topology(mesh);
            int corners = topology.CornerCount;
            var all = Enumerable.Repeat(true, corners).ToArray();
            var smooth = Enumerable.Range(0, corners).SelectMany(_ => new double[] { 0, 0, 1 }).ToArray();
            Assert.AreEqual(corners, FbxLayerChannels.WriteNormals(mesh, topology, smooth, all, true));
            var element = FbxLayerChannels.NormalElement(mesh);
            Assert.AreEqual(FbxLayerElement.EMappingMode.eByControlPoint, element.GetMappingMode());
            Assert.AreEqual(FbxLayerElement.EReferenceMode.eDirect, element.GetReferenceMode());
            Assert.AreEqual(topology.controlPointCount, element.GetDirectArray().GetCount());
            CollectionAssert.AreEqual(smooth, FbxLayerChannels.ReadVectors(element, topology));

            // A hard edge (two normals on one point: corner 1 shares point 1 with corner 4)
            // cannot be held per point.
            Assert.IsTrue(FbxLayerChannels.RemoveNormals(mesh));
            var hard = (double[])smooth.Clone();
            hard[3] = 1; hard[5] = 0;
            Assert.AreEqual(corners, FbxLayerChannels.WriteNormals(mesh, topology, hard, all, true));
            element = FbxLayerChannels.NormalElement(mesh);
            Assert.AreEqual(FbxLayerElement.EMappingMode.eByPolygonVertex, element.GetMappingMode());
            CollectionAssert.AreEqual(hard, FbxLayerChannels.ReadVectors(element, topology));
        }

        [Test]
        public void Edit_WritesColoursOnLayerZero()
        {
            using var document = FbxSourceDocument.Load(WriteSource(true));
            var mesh = document.Meshes[0];
            var topology = new FbxLayerChannels.Topology(mesh);
            Assert.IsNotNull(FbxLayerChannels.ColorElement(mesh));
            Assert.AreEqual(1, FbxLayerChannels.WriteColor(mesh, topology, new double[topology.CornerCount * 4], Enumerable.Range(0, topology.CornerCount).Select(c => c == 0).ToArray()));
            Assert.IsNotNull(mesh.GetLayer(0).GetVertexColors(), "Unity reads colours from layer 0 only");
        }

        [Test]
        public void Edit_WritesNormalsAndTheTangentFrameOnLayerZeroKeepingUnchangedCorners()
        {
            string source = WriteSource(true), first = Path.Combine(folder, "first.fbx"), second = Path.Combine(folder, "second.fbx");
            int corners;
            using (var document = FbxSourceDocument.Load(source))
            {
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                corners = topology.CornerCount;
                Assert.IsNull(FbxLayerChannels.NormalElement(mesh), "the source has no normals");
                var all = Enumerable.Repeat(true, corners).ToArray();
                double[] Repeat(params double[] v) => Enumerable.Range(0, corners).SelectMany(_ => v).ToArray();
                Assert.AreEqual(corners, FbxLayerChannels.WriteNormals(mesh, topology, Repeat(0, 0, 1), all));
                Assert.AreEqual(corners, FbxLayerChannels.WriteTangentFrame(mesh, topology, Repeat(1, 0, 0), Repeat(0, 1, 0), all));
                document.Save(first);
            }
            using (var document = FbxSourceDocument.Load(first))
            {
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                var normals = FbxLayerChannels.ReadVectors(FbxLayerChannels.NormalElement(mesh), topology);
                normals[3 * 3] = 0.6; normals[3 * 3 + 2] = 0.8;
                var changed = Enumerable.Range(0, corners).Select(c => c == 3).ToArray();
                Assert.AreEqual(1, FbxLayerChannels.WriteNormals(mesh, topology, normals, changed));
                document.Save(second);
            }
            using (var document = FbxSourceDocument.Load(second))
            {
                var mesh = document.Meshes[0];
                var topology = new FbxLayerChannels.Topology(mesh);
                var normals = FbxLayerChannels.ReadVectors(FbxLayerChannels.NormalElement(mesh), topology);
                CollectionAssert.AreEqual(new[] { 0.6, 0, 0.8 }, normals.Skip(9).Take(3).ToArray(), "the changed corner");
                CollectionAssert.AreEqual(new[] { 0.0, 0, 1 }, normals.Take(3).ToArray(), "an unchanged corner keeps its value");
                CollectionAssert.AreEqual(new[] { 1.0, 0, 0 }, FbxLayerChannels.ReadVectors(FbxLayerChannels.TangentElement(mesh), topology).Take(3).ToArray());
                CollectionAssert.AreEqual(new[] { 0.0, 1, 0 }, FbxLayerChannels.ReadVectors(FbxLayerChannels.BinormalElement(mesh), topology).Take(3).ToArray());
                Assert.AreEqual(4, mesh.GetPolygonSize(0), "polygons untouched");
                Assert.IsTrue(FbxLayerChannels.RemoveTangentFrame(mesh));
                Assert.IsTrue(FbxLayerChannels.RemoveNormals(mesh));
                Assert.IsNull(FbxLayerChannels.TangentElement(mesh));
                Assert.IsNull(FbxLayerChannels.NormalElement(mesh));
            }
        }

        [Test]
        public void Edit_RefusesAUvSetThatWouldSkipAChannel()
        {
            using var document = FbxSourceDocument.Load(WriteSource(true));
            var mesh = document.Meshes[0];
            var topology = new FbxLayerChannels.Topology(mesh);
            Assert.Throws<InvalidOperationException>(() =>
                FbxLayerChannels.WriteUv(mesh, 2, topology, new double[topology.CornerCount * 2], Enumerable.Repeat(true, topology.CornerCount).ToArray()));
        }

        /// <summary>A save leaves out only the channels a gap keeps from the file: UV3 next to UV0 and UV1, not a UV2 that follows them.</summary>
        [Test]
        public void Save_LeavesOutOnlyTheUvSetsPastAGap()
        {
            static bool[] Present(params int[] channels) => Enumerable.Range(0, 8).Select(c => channels.Contains(c)).ToArray();
            CollectionAssert.AreEqual(new[] { 3 }, FbxChannelWrite.UnplaceableUvChannels(Present(0, 1, 3), 2, false));
            CollectionAssert.AreEqual(new[] { 3, 5 }, FbxChannelWrite.UnplaceableUvChannels(Present(1, 3, 5), 2, false));
            CollectionAssert.IsEmpty(FbxChannelWrite.UnplaceableUvChannels(Present(1, 2, 3), 2, false), "UV2 goes in first, then UV3 follows it");
            CollectionAssert.IsEmpty(FbxChannelWrite.UnplaceableUvChannels(Present(0, 1, 7), 8, false));
            // With 'Swap UVs' Unity UV1 is FBX set 0, so a file with no sets takes it but not UV0 alone.
            CollectionAssert.IsEmpty(FbxChannelWrite.UnplaceableUvChannels(Present(1), 0, true));
            CollectionAssert.AreEqual(new[] { 0 }, FbxChannelWrite.UnplaceableUvChannels(Present(0), 0, true));
        }

        /// <summary>
        /// A weld changes the vertex count; an imported UV channel it left unchanged is not an
        /// edit (the save would try to write it, and ask to leave out a UV3 the file cannot take).
        /// A changed value, a merge that dropped one of a position's values, or a position and
        /// UV0 with two values in the import is.
        /// </summary>
        [Test]
        public void Save_ComparesAnImportedUvChannelAcrossAWeld()
        {
            Vector2 a = new Vector2(.1f, .2f), b = new Vector2(.3f, .4f), c = new Vector2(.5f, .6f);
            // Vertex 3 duplicates vertex 1 (a false seam); the weld drops it.
            var importedPositions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.right };
            var importedUv0 = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.right };
            var importedCorners = new[] { 0, 1, 2, 2, 3, 0 };
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up };
            var uv0 = new[] { Vector2.zero, Vector2.right, Vector2.up };
            bool Keeps(Vector2[] values, Vector2[] imported, Vector3[] at = null, Vector2[] atUv0 = null)
                => FbxChannelWrite.KeepsImportedUvs(at ?? positions, atUv0 ?? uv0, values,
                    importedPositions, importedUv0, imported, importedCorners);

            Assert.IsTrue(Keeps(new[] { a, b, c }, new[] { a, b, c, b }), "the weld dropped a duplicate vertex only");
            Assert.IsFalse(Keeps(new[] { a, Vector2.one, c }, new[] { a, b, c, b }), "a changed value is an edit");
            Assert.IsFalse(Keeps(new[] { a, b, c }, null), "a channel the import lacks is an edit");
            Assert.IsFalse(Keeps(new[] { a, b, c }, new[] { a, b, c, c }), "one position and UV0 with two values cannot be told apart");
            // A UV0 seam (the same position under two UV0s) merged into one UV0 drops a key.
            var seamUv0 = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
            Assert.IsFalse(FbxChannelWrite.KeepsImportedUvs(positions, uv0, uv0,
                importedPositions, seamUv0, seamUv0, importedCorners), "a collapsed seam is an edit");
        }

        /// <summary>
        /// An entry whose working mesh is the asset mesh as imported (the UV tabs' unedited entry) has nothing to write,
        /// known without an import; written in memory (dirty) or named by the tool, its channels go to the file.
        /// </summary>
        [Test]
        public void Save_AnUntouchedAssetMeshHasNothingToWrite()
        {
            string folder = "Assets/MeshLabUntouched_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            try
            {
                var mesh = new Mesh { name = "Part" };
                mesh.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.up });
                mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
                mesh.SetUVs(0, new[] { Vector2.zero, Vector2.right, Vector2.up });
                mesh.SetUVs(2, new[] { new Vector2(.2f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                AssetDatabase.CreateAsset(mesh, folder + "/Part.asset");
                AssetDatabase.SaveAssets();
                EditorUtility.ClearDirty(mesh);
                var entry = new MeshEntry { fbxMesh = mesh, originalMesh = mesh };
                Assert.IsFalse(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV2), "the asset mesh as imported: nothing to write");
                Assert.IsFalse(FbxChannelWrite.MayWriteChannels(folder + "/Part.asset", new[] { entry }, FbxExportIntent.UV2));
                EditorUtility.SetDirty(mesh);
                Assert.IsTrue(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV2), "written in memory: its channels are edits");
                EditorUtility.ClearDirty(mesh);
                entry.writtenChannels = FbxExportIntent.UV2;
                Assert.IsTrue(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV2), "named by the tool: an edit with the dirty mark gone");
                // Written in place through VertexChannels from any tab (another entry of the same mesh), then a Save Project.
                var other = new MeshEntry { fbxMesh = mesh, originalMesh = mesh };
                VertexChannels.SetUvs(mesh, 2, new[] { new Vector2(.3f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                EditorUtility.ClearDirty(mesh);
                Assert.IsTrue(FbxChannelWrite.HasEdits(other, FbxExportIntent.UV2), "written into the asset mesh in memory: an edit for every entry");
                // An Undo of the write puts the import's values back: no longer an edit.
                mesh.SetUVs(2, new[] { new Vector2(.2f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                EditorUtility.ClearDirty(mesh);
                Assert.IsFalse(FbxChannelWrite.HasEdits(other, FbxExportIntent.UV2), "the write undone: nothing to write");
                // Two writes, the second undone: the first is still an edit.
                VertexChannels.SetUvs(mesh, 2, new[] { new Vector2(.3f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                VertexChannels.SetUvs(mesh, 2, new[] { new Vector2(.4f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                mesh.SetUVs(2, new[] { new Vector2(.3f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
                EditorUtility.ClearDirty(mesh);
                Assert.IsTrue(FbxChannelWrite.HasEdits(other, FbxExportIntent.UV2), "the later write undone: the earlier one stays an edit");
                VertexChannels.ForgetWritten(mesh);
                Assert.IsFalse(FbxChannelWrite.HasEdits(other, FbxExportIntent.UV2), "once its file was written and imported, nothing again");
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        /// <summary>
        /// Vertex AO's Apply writes its channel into the imported mesh in memory, and a Save Project
        /// takes its dirty mark: compared with that mesh the channel looks unchanged. A channel the
        /// tool says it wrote goes to the file whatever the imported mesh holds.
        /// </summary>
        [Test]
        public void Save_TakesAChannelTheToolWroteEvenWhenTheImportedMeshHoldsItToo()
        {
            var imported = new Mesh { name = "Part" };
            imported.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.up });
            imported.SetTriangles(new[] { 0, 1, 2 }, 0);
            imported.SetUVs(0, new[] { Vector2.zero, Vector2.right, Vector2.up });
            imported.SetUVs(2, new[] { new Vector2(.2f, 0f), new Vector2(.5f, 0f), new Vector2(.9f, 0f) });
            var saved = UnityEngine.Object.Instantiate(imported);
            // Apply's channel is in the imported mesh, and a Save Project took its dirty mark.
            EditorUtility.ClearDirty(imported);
            try
            {
                var entry = new MeshEntry { fbxMesh = imported, originalMesh = saved };
                Assert.IsFalse(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV2), "the same values and no word from the tool: nothing to write");
                entry.writtenChannels = FbxExportIntent.UV2;
                Assert.IsTrue(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV2), "the tool wrote UV2: it goes to the file");
                Assert.IsFalse(FbxChannelWrite.HasEdits(entry, FbxExportIntent.UV3), "a channel the save does not take stays out");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(saved);
                UnityEngine.Object.DestroyImmediate(imported);
            }
        }

        /// <summary>The leave-out question lists every channel unless the Console line has them all.</summary>
        [Test]
        public void Save_LeaveOutQuestionListsEveryChannelTheConsoleDoesNot()
        {
            var channels = Enumerable.Range(0, 5).Select(i => $"'Part{i}': UV3").ToList();
            string shortened = FbxChannelWrite.LeaveOutMessage("Model.fbx", channels, true);
            StringAssert.Contains("'Part2': UV3", shortened);
            StringAssert.DoesNotContain("'Part3': UV3", shortened);
            StringAssert.Contains("…and 2 more (see the Console)", shortened);

            string whole = FbxChannelWrite.LeaveOutMessage("Model.fbx", channels, false);
            StringAssert.Contains("'Part4': UV3", whole);
            StringAssert.DoesNotContain("see the Console", whole);
            StringAssert.DoesNotContain("more", FbxChannelWrite.LeaveOutMessage("Model.fbx", channels.Take(2).ToList(), true));
        }

        [Test]
        public void CornerTag_TakesTheNextChannel()
        {
            using var document = FbxSourceDocument.Load(WriteSource(true));
            var mesh = document.Meshes[0];
            Assert.AreEqual(1, FbxLayerChannels.AddCornerTag(mesh, 4));
            var topology = new FbxLayerChannels.Topology(mesh);
            var tags = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[1], topology);
            for (int c = 0; c < topology.CornerCount; c++)
            {
                Assert.AreEqual(c % FbxLayerChannels.CornerTagRadix, tags[c * 2]);
                Assert.AreEqual(-(4 * FbxLayerChannels.CornerTagRadix + c / FbxLayerChannels.CornerTagRadix + 1), tags[c * 2 + 1]);
            }
        }

        [Test]
        public void WriterVersion_PicksTheSourceVersionOrTheOldestNewer()
        {
            Assert.AreEqual("FBX201400", FbxSourceDocument.WriterVersion(7, 4));
            Assert.AreEqual("FBX202000", FbxSourceDocument.WriterVersion(7, 7));
            Assert.AreEqual("FBX201800", FbxSourceDocument.WriterVersion(7, 5));
            Assert.AreEqual("FBX201100", FbxSourceDocument.WriterVersion(6, 1));
        }
#endif
    }
}
