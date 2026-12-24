// UvKeepQuadsTests.cs — UV2 Transfer on a model imported with Keep Quads: every cut and join of the repack takes a mesh
// of quads as the triangles Unity makes of them and leaves its quads quads, the full pipeline runs on such an FBX, and
// Reverse UV with its sidecar reads it. A submesh of lines, which has no faces, never stops the run.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class UvKeepQuadsTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const UvMirrorUnfold.Joins EveryJoin = UvMirrorUnfold.Joins.Mirrored | UvMirrorUnfold.Joins.Cut;
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        // A frame of 24 quads around a 5 by 5 hole, one shell in UV0: the junction cuts take it apart at its corners.
        static void Frame(List<Vector3> positions, List<Vector2> uv, List<int> quads)
        {
            var vertices = new Dictionary<(int, int), int>();
            for (int y = 0; y < 7; ++y)
                for (int x = 0; x < 7; ++x)
                {
                    if (x > 0 && x < 6 && y > 0 && y < 6) continue;
                    foreach (var corner in new[] { (x, y), (x + 1, y), (x + 1, y + 1), (x, y + 1) })
                    {
                        if (!vertices.TryGetValue(corner, out int vertex))
                        {
                            vertex = positions.Count; vertices.Add(corner, vertex);
                            positions.Add(new Vector3(corner.Item1, corner.Item2, 0));
                            uv.Add(new Vector2(corner.Item1, corner.Item2) / 7f);
                        }
                        quads.Add(vertex);
                    }
                }
        }

        // Three quads in a row, each on vertices of its own: the second mirrors the first about their edge, the third
        // is a piece cut to another strip of the atlas.
        static void Wall(List<Vector3> positions, List<Vector2> uv, List<int> quads, Vector3 at = default)
        {
            for (int piece = 0; piece < 3; ++piece)
                for (int k = 0; k < 4; ++k)
                {
                    int x = k == 1 || k == 2 ? 1 : 0, y = k >= 2 ? 1 : 0;
                    quads.Add(positions.Count);
                    positions.Add(at + new Vector3(piece + x, y, 0));
                    uv.Add(new Vector2(piece == 1 ? 1 - x : x, y + (piece == 2 ? 2 : 0)));
                }
        }

        Mesh Quads(string name, List<Vector3> positions, List<Vector2> uv, List<int> quads)
        {
            var mesh = new Mesh { name = name }; owned.Add(mesh);
            mesh.SetVertices(positions); mesh.SetUVs(0, uv);
            mesh.SetIndices(quads.ToArray(), MeshTopology.Quads, 0);
            return mesh;
        }

        Mesh FrameMesh()
        {
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var quads = new List<int>();
            Frame(positions, uv, quads);
            return Quads("Frame_LOD0", positions, uv, quads);
        }

        Mesh WallMesh()
        {
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var quads = new List<int>();
            Wall(positions, uv, quads);
            return Quads("Wall_LOD0", positions, uv, quads);
        }

        // The same mesh as an import without Keep Quads stores it.
        Mesh AsTriangles(Mesh quads)
        {
            var mesh = Object.Instantiate(quads); owned.Add(mesh);
            mesh.name = quads.name;
            mesh.SetTriangles(quads.GetTriangles(0), 0);
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(0));
            return mesh;
        }

        static Vector3[] Corners(Mesh mesh)
        {
            var positions = mesh.vertices;
            return mesh.triangles.Select(v => positions[v]).ToArray();
        }

        static Vector2[] UvCorners(Mesh mesh, Vector2[] uv) => mesh.triangles.Select(v => uv[v]).ToArray();

        [Test]
        public void AFrameOfQuadsIsCutAtItsCornersAsTheSameFrameOfTriangles()
        {
            var quads = FrameMesh(); var triangles = AsTriangles(quads);
            var cut = UvJunctionCuts.CopyForRepack(quads, Vector2.one); owned.Add(cut);
            var expected = UvJunctionCuts.CopyForRepack(triangles, Vector2.one); owned.Add(expected);
            Assert.IsNotNull(cut); Assert.IsNotNull(expected);
            Assert.AreEqual(MeshTopology.Quads, cut.GetTopology(0), "no cut parts a quad's two triangles");
            Assert.AreEqual(quads.GetIndexCount(0), cut.GetIndexCount(0));
            Assert.AreEqual(expected.vertexCount, cut.vertexCount);
            Assert.AreEqual(UvShellExtractor.Extract(expected.uv, expected.triangles).Count, UvShellExtractor.Extract(cut.uv, cut.triangles).Count);
            CollectionAssert.AreEqual(Corners(expected), Corners(cut), "every face keeps its place and its corners");
            CollectionAssert.AreEqual(UvCorners(expected, expected.uv), UvCorners(cut, cut.uv));
        }

        [Test]
        public void NoJunctionCutRunsAlongAQuadsDiagonal()
        {
            // The shortest way across this strip's jog is the diagonal of its middle quad, an edge only in triangles.
            var uv = new List<Vector2>
            {
                new Vector2(0, 0), new Vector2(3, 1), new Vector2(0, 1), new Vector2(-3, 0),
                new Vector2(-3, -10), new Vector2(0, -10), new Vector2(3, 11), new Vector2(0, 11)
            };
            var quads = Quads("Jog_LOD0", uv.Select(p => (Vector3)p).ToList(), uv, new List<int> { 0, 1, 2, 3, 3, 4, 5, 0, 2, 1, 6, 7 });
            var plan = UvJunctionCuts.Find(quads.uv, quads.triangles);
            Assert.AreNotEqual(plan.regions[0], plan.regions[1], "the same strip of triangles is cut there");
            var cut = UvJunctionCuts.CopyForRepack(quads, Vector2.one); owned.Add(cut);
            Assert.IsNotNull(cut, "the strip of quads is cut too, along the quads' own edges");
            Assert.AreEqual(MeshTopology.Quads, cut.GetTopology(0));
            Assert.AreEqual(3, UvShellExtractor.Extract(cut.uv, cut.triangles).Count);
            CollectionAssert.AreEqual(Corners(quads), Corners(cut));
        }

        [TestCase(false)] [TestCase(true)]
        public void PiecesOfQuadsAreJoinedForThePackAsTheSamePiecesOfTriangles(bool cutJunctions)
        {
            var quads = WallMesh(); var triangles = AsTriangles(quads);
            var joined = UvMirrorUnfold.CopyForRepack(quads, Vector2.one, EveryJoin, cutJunctions, false).GetAwaiter().GetResult();
            var expected = UvMirrorUnfold.CopyForRepack(triangles, Vector2.one, EveryJoin, cutJunctions, false).GetAwaiter().GetResult();
            Assert.IsNotNull(joined, "quads are joined too"); Assert.IsNotNull(expected);
            owned.Add(joined.mesh); owned.Add(joined.kept); owned.Add(expected.mesh); owned.Add(expected.kept);
            Assert.AreEqual(MeshTopology.Quads, joined.mesh.GetTopology(0));
            CollectionAssert.AreEqual(Corners(expected.mesh), Corners(joined.mesh));
            CollectionAssert.AreEqual(UvCorners(expected.mesh, expected.uv), UvCorners(joined.mesh, joined.uv), "the layout the pack reads");
            Assert.AreEqual(expected.standsIn, joined.standsIn);

            // The packed lightmap goes to the mesh the copy stood in for, which has its quads yet.
            var kept = joined.kept ? joined.kept : quads;
            joined.mesh.SetUVs(1, joined.uv);
            var taken = UvMirrorUnfold.TakeLightmap(kept, joined.mesh); owned.Add(taken);
            Assert.AreEqual(MeshTopology.Quads, taken.GetTopology(0));
            CollectionAssert.AreEqual(Corners(quads), Corners(taken));
            CollectionAssert.AreEqual(UvCorners(joined.mesh, joined.uv), UvCorners(taken, taken.uv2));
        }

        [Test]
        public void AShellOfQuadsFoldedOverItselfIsTakenApartAndUnfolded()
        {
            // Two quads on one set of vertices along their edge, both over [0,1]² in UV0.
            var mesh = Quads("Folded_LOD0",
                new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up, new Vector3(2, 0, 0), new Vector3(2, 1, 0) },
                new List<Vector2> { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, Vector2.up },
                new List<int> { 0, 1, 2, 3, 1, 4, 5, 2 });
            var unfolded = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, UvMirrorUnfold.Joins.Mirrored, false, false).GetAwaiter().GetResult();
            Assert.IsNotNull(unfolded);
            owned.Add(unfolded.mesh); owned.Add(unfolded.kept);
            Assert.AreEqual(MeshTopology.Quads, unfolded.mesh.GetTopology(0));
            CollectionAssert.AreEqual(Corners(mesh), Corners(unfolded.mesh));
            Assert.AreEqual(2f, unfolded.uv.Max(p => p.x) - unfolded.uv.Min(p => p.x), 1e-5f, "one island two quads wide");
        }

        [Test]
        public void AQuadFoldedAlongItsDiagonalIsAQuadAgainOnceUnfolded()
        {
            // The mirror line of the texture runs through the quad itself: its two triangles lie on each other in UV0.
            var mesh = Quads("Gusset_LOD0",
                new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up },
                new List<Vector2> { Vector2.zero, Vector2.right, Vector2.one, Vector2.right },
                new List<int> { 0, 1, 2, 3 });
            var unfolded = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, UvMirrorUnfold.Joins.Mirrored, false, false).GetAwaiter().GetResult();
            Assert.IsNotNull(unfolded);
            owned.Add(unfolded.mesh); owned.Add(unfolded.kept);
            Assert.IsFalse(unfolded.standsIn);
            Assert.AreEqual(4, unfolded.mesh.vertexCount, "no seam is left on the diagonal");
            Assert.AreEqual(MeshTopology.Quads, unfolded.mesh.GetTopology(0));
            CollectionAssert.AreEqual(Corners(mesh), Corners(unfolded.mesh));
        }

        [Test]
        public void ACopyThatChangesNoFaceKeepsTheQuadsAndASubdividedOneIsTriangles()
        {
            // What Transfer publishes when it places single faces anew.
            var mesh = FrameMesh();
            var unit = new[] { Vector3.right, Vector3.up, Vector3.forward };
            var corners = Enumerable.Range(0, 48 * 3).Select(i => unit[i % 3]).ToArray();
            var uv = UvCorners(mesh, mesh.uv);
            var same = ReverseUvRefinedMesh.Copy(mesh, Enumerable.Range(0, 48).ToArray(), corners, uv); owned.Add(same);
            Assert.AreEqual(MeshTopology.Quads, same.GetTopology(0));
            CollectionAssert.AreEqual(Corners(mesh), Corners(same));
            CollectionAssert.AreEqual(uv, UvCorners(same, same.uv2));

            // Its two halves placed one by one, apart by rounding alone, are one quad.
            var rounded = uv.Select((p, i) => i < 3 ? p + Vector2.one * 1e-7f : p).ToArray();
            var near = ReverseUvRefinedMesh.Copy(mesh, Enumerable.Range(0, 48).ToArray(), corners, rounded); owned.Add(near);
            Assert.AreEqual(MeshTopology.Quads, near.GetTopology(0));
            Assert.AreEqual(mesh.vertexCount, near.vertexCount);

            // One face of a quad on a lightmap place of its own is a seam on the diagonal: triangles, each at its place.
            var moved = uv.Select((p, i) => i < 3 ? p + Vector2.one : p).ToArray();
            var parted = ReverseUvRefinedMesh.Copy(mesh, Enumerable.Range(0, 48).ToArray(), corners, moved); owned.Add(parted);
            Assert.AreEqual(MeshTopology.Triangles, parted.GetTopology(0));
            CollectionAssert.AreEqual(Corners(mesh), Corners(parted));
            CollectionAssert.AreEqual(moved, UvCorners(parted, parted.uv2));

            var middle = new Vector3(0, .5f, .5f);
            var faces = new[] { 0 }.Concat(Enumerable.Range(0, 48)).ToArray();
            var halves = new[] { Vector3.right, Vector3.up, middle, Vector3.right, middle, Vector3.forward }.Concat(corners.Skip(3)).ToArray();
            var halved = ReverseUvRefinedMesh.Copy(mesh, faces, halves, uv.Take(3).Concat(uv).ToArray()); owned.Add(halved);
            Assert.AreEqual(MeshTopology.Triangles, halved.GetTopology(0));
            Assert.AreEqual(49 * 3, halved.GetIndexCount(0));
        }

        [Test]
        public void TheSharedLightmapPlacesCollapsedFacesOfQuadsAndLeavesAMeshWithLinesAlone()
        {
            var source = WallMesh();
            source.uv2 = source.uv.Select((p, i) => new Vector2((i / 4 + p.x) * .3f + .02f, .1f + (i % 4 >= 2 ? .3f : 0))).ToArray();
            var target = Object.Instantiate(source); owned.Add(target);
            // The last quad's shell collapsed to a point.
            var legacy = source.uv2.Select((p, i) => i < 8 ? p : Vector2.zero).ToArray();
            var shells = Enumerable.Range(0, 12).Select(i => i < 8 ? i / 4 : -1).ToArray();
            var placed = SharedLightmapFallback.Apply(source, target, legacy, shells, new SharedLightmapFallback.Report()).mesh; owned.Add(placed);
            Assert.IsNotNull(placed);
            Assert.AreEqual(MeshTopology.Quads, placed.GetTopology(0));
            CollectionAssert.AreEqual(Corners(target), Corners(placed));
            Assert.IsNull(SharedLightmapFallback.Apply(source, WithLines(target), legacy, shells, new SharedLightmapFallback.Report()).mesh,
                "the placed copy would lose the lines");
        }

        [Test]
        public void TheImportReplayOfAWeldKeepsTheQuads()
        {
            // Two quads side by side, each on vertices of its own, one UV0 over both: the weld joins their edge.
            var mesh = Quads("Panel_LOD0",
                new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up, Vector3.right, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0) },
                new List<Vector2> { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.right, new Vector2(2, 0), new Vector2(2, 1), Vector2.one },
                new List<int> { 0, 1, 2, 3, 4, 5, 6, 7 });
            var corners = Corners(mesh);
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>(); owned.Add(data);
            data.entries = new List<MeshUv2Entry> { new MeshUv2Entry { meshName = mesh.name, edgeWelded = true,
                schemaVersion = Uv2DataAsset.CurrentSchemaVersion, targetUvChannel = 1, uv2 = new Vector2[6] } };
            var arguments = new object[] { data, mesh, null };
            Assert.IsTrue((bool)typeof(Uv2AssetPostprocessor).GetMethod("ApplyEntryToMesh", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, arguments));
            Assert.AreEqual(6, mesh.vertexCount, "welded");
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(corners, Corners(mesh));
        }

        [Test]
        public void ReverseUvReadsQuadsAndLeavesThemQuads()
        {
            var mesh = FrameMesh();
            using var prepared = ReverseUvInputs.Prepare(new[] { Level(1, mesh), Level(0, mesh) });
            var input = prepared.levels[0].inputs[0];
            Assert.AreEqual(MeshTopology.Quads, input.mesh.GetTopology(0));
            CollectionAssert.AreEqual(mesh.GetIndices(0), input.mesh.GetIndices(0));
            CollectionAssert.AreEqual(Enumerable.Range(0, 48), input.sourceFaces, "two faces per quad");
            Assert.IsEmpty(input.removedSourceFaces);
        }

        [Test]
        public void ReverseUvCarriesTheAtlasOfQuadsToEveryLevel()
        {
            var cut = UvJunctionCuts.CopyForRepack(FrameMesh(), Vector2.one); owned.Add(cut);
            var pack = RepackOptions.Default; pack.resolution = 128; pack.bruteForce = false;
            var packed = XatlasRepack.RepackSingle(cut, pack);
            Assert.IsTrue(packed.ok, packed.error);
            var levels = new[] { Level(1, cut), Level(0, cut) };
            foreach (var level in levels) level.inputs[0].usePreparedUv2 = true;
            using var result = ReverseUvTransfer.Build(levels, new ReverseUvTransfer.Options
                { seedResolution = 128, regroupPreparedAtlas = true, repackFinalAtlas = true }).GetAwaiter().GetResult();
            Assert.AreEqual(48, result.report.inheritedFaces);
            foreach (var output in result.meshes.SelectMany(level => level))
            {
                CollectionAssert.AreEqual(Corners(cut), Corners(output), "every face keeps its place and its corners");
                Assert.AreEqual(MeshTopology.Quads, output.GetTopology(0), "no seam runs along a quad's diagonal");
                Assert.AreEqual(output.vertexCount, output.uv2.Length);
            }
            Assert.AreEqual(MeshTopology.Quads, cut.GetTopology(0), "the source is not touched");
        }

        [Test]
        public void AQuadWithAnEmptyHalfLosesOnlyThatHalfInReverseUv()
        {
            // The second quad's last two corners are one point: its second triangle has no area.
            var mesh = Quads("Wedge_LOD0",
                new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(2, 1, 0) },
                new List<Vector2> { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, new Vector2(2, 0), new Vector2(2, 1), new Vector2(2, 1) },
                new List<int> { 0, 1, 2, 3, 1, 4, 5, 6 });
            using var prepared = ReverseUvInputs.Prepare(new[] { Level(1, mesh) });
            var input = prepared.levels[0].inputs[0];
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, input.sourceFaces);
            CollectionAssert.AreEqual(new[] { 3 }, input.removedSourceFaces);
            Assert.AreEqual(MeshTopology.Triangles, input.mesh.GetTopology(0));
            CollectionAssert.AreEqual(mesh.GetTriangles(0).Take(9), input.mesh.GetTriangles(0));
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0), "the source keeps its quads");
        }

        [Test]
        public void AReverseResultOnQuadsIsKeptInTheSidecar()
        {
            var source = WallMesh();
            var result = Object.Instantiate(source); owned.Add(result);
            result.uv2 = source.uv;
            var entry = new MeshEntry { fbxMesh = source, originalMesh = source, reverseTransferJson = "ancestry" };
            Assert.IsTrue(SidecarStore.TryBuildEntry(entry, result, false, SidecarStore.AoUvTarget.None, out var saved));
            CollectionAssert.AreEqual(new[] { 18 }, saved.submeshTriangleCounts, "three quads are six triangles");
            CollectionAssert.AreEqual(source.triangles, saved.optimizedTriangles);
            Assert.IsTrue(SidecarStore.ReverseLegacyTopologySafe(source, saved));
            // The other diagonal of a quad is another pair of faces.
            source.SetTriangles(new[] { 0, 1, 3, 1, 2, 3 }.Concat(source.GetTriangles(0).Skip(6)).ToArray(), 0);
            Assert.IsFalse(SidecarStore.ReverseLegacyTopologySafe(source, saved));
        }

        static ReverseUvTransfer.Level Level(int lod, Mesh mesh) => new ReverseUvTransfer.Level
            { lod = lod, inputs = new[] { new ReverseUvTransfer.Input { mesh = mesh, key = mesh.name } } };

        Mesh WithLines(Mesh source)
        {
            var mesh = Object.Instantiate(source); owned.Add(mesh);
            mesh.name = "Curtain_LOD0"; mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 1);
            return mesh;
        }

        [Test]
        public void AMeshWithLinesIsNeitherCutNorJoinedAndReverseUvNamesIt()
        {
            var frame = WithLines(FrameMesh()); var wall = WithLines(WallMesh());
            Assert.IsNull(UvCollapsedShellCuts.CopyForRepack(frame));
            Assert.IsNull(UvJunctionCuts.CopyForRepack(frame, Vector2.one));
            Assert.IsNull(UvMirrorUnfold.CopyForRepack(wall, Vector2.one, EveryJoin, true, false).GetAwaiter().GetResult());
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Curtain_LOD0.*submesh 1 is Lines"));
            using var prepared = ReverseUvInputs.Prepare(new[] { Level(1, frame) });
            CollectionAssert.AreEqual(frame.GetTriangles(0), prepared.levels[0].inputs[0].mesh.triangles, "the faces stay, the lines are left out");
        }

        [Test]
        public void AMeshWithLinesDoesNotStopTheRepackOfTheOthers()
        {
            var frame = FrameMesh(); var curtain = WithLines(FrameMesh());
            // Lines and nothing else: the native pack has no chart to make of them.
            var wire = new Mesh { name = "Wire_LOD0", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one }, uv = new Vector2[4] };
            owned.Add(wire);
            wire.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Lines, 0);
            var context = new UvToolContext { CutNarrowUvJunctions = true, RepackResolutionMode = ResolutionMode.Manual, AtlasResolution = 128 };
            foreach (var mesh in new[] { curtain, frame, wire })
            {
                var go = new GameObject(mesh.name); owned.Add(go);
                context.MeshEntries.Add(new MeshEntry { fbxMesh = mesh, originalMesh = mesh, meshGroupKey = mesh.name,
                    meshFilter = go.AddComponent<MeshFilter>(), renderer = go.AddComponent<MeshRenderer>() });
            }
            // Unity says itself, as an error, that lines have no triangles whenever a mesh with them is asked for its triangles.
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var task = (Task)typeof(UvTransferWorkflow).GetMethod("ExecRepackCoreImpl", Private)
                    .Invoke(Workflow(context), new object[] { context.MeshEntries, false });
                task.GetAwaiter().GetResult();
                foreach (var entry in context.MeshEntries.Take(2)) Assert.IsNotNull(entry.repackedMesh, entry.renderer.name);
                Assert.IsNull(context.MeshEntries[2].repackedMesh, "a mesh of lines alone is left out");
                Assert.AreEqual(MeshTopology.Lines, context.MeshEntries[0].repackedMesh.GetTopology(1), "its lines stay");
                Assert.AreEqual(curtain.vertexCount, context.MeshEntries[0].repackedMesh.vertexCount, "not cut");
                Assert.Greater(context.MeshEntries[1].repackedMesh.vertexCount, frame.vertexCount, "cut at its corners");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
                foreach (var entry in context.MeshEntries) if (entry.repackedMesh) owned.Add(entry.repackedMesh);
            }
        }

        static UvTransferWorkflow Workflow(UvToolContext context)
        {
            var workflow = new UvTransferWorkflow();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, context);
            return workflow;
        }

        [TestCase(false)] [TestCase(true)]
        public void TheFullPipelineRunsOnAnFbxImportedWithKeepQuads(bool joins)
        {
            // With Keep Quads on, the cut of the frame ended the run. The wall in pieces stands over the frame.
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var quads = new List<int>();
            Frame(positions, uv, quads);
            if (joins) Wall(positions, uv, quads, new Vector3(0, 10, 0));
            string folder = "Assets/__MeshLabKeepQuads_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            string path = folder + "/Frame.fbx";
            UvToolContext context = null;
            try
            {
                File.WriteAllText(path, Fbx("Frame_LOD0", positions, uv, quads));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.keepQuads = true; importer.isReadable = true; importer.weldVertices = false;
                importer.meshCompression = ModelImporterMeshCompression.Off; importer.meshOptimizationFlags = 0;
                importer.generateSecondaryUV = false; importer.importNormals = ModelImporterNormals.Import;
                importer.SaveAndReimport();
                byte[] file = File.ReadAllBytes(path);
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                Assert.AreEqual(MeshTopology.Quads, imported.GetTopology(0), "the import has the file's quads");

                var root = new GameObject("Keep Quads test"); owned.Add(root);
                var filter = root.AddComponent<MeshFilter>(); filter.sharedMesh = imported;
                var renderer = root.AddComponent<MeshRenderer>();
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.1f, new Renderer[] { renderer }) });
                context = new UvToolContext { LodGroup = group, RepackResolutionMode = ResolutionMode.Manual, AtlasResolution = 128,
                    CutNarrowUvJunctions = true, UnfoldMirroredUvShells = joins, SewCutUvShells = joins };
                context.MeshEntries.Add(new MeshEntry { fbxMesh = imported, originalMesh = imported, meshFilter = filter, renderer = renderer });
                var task = (Task<bool>)typeof(UvTransferWorkflow).GetMethod("ExecFullPipelineImpl", Private)
                    .Invoke(Workflow(context), new object[] { "Keep Quads", false });
                Assert.IsTrue(task.GetAwaiter().GetResult(), "the run completes");
                Assert.IsTrue(context.HasRepack);

                var packed = context.MeshEntries[0].repackedMesh;
                Assert.AreEqual(MeshTopology.Quads, packed.GetTopology(0), "the result has the import's quads: no save turns them into triangles");
                var corners = Corners(packed);
                CollectionAssert.AreEqual(Corners(context.MeshEntries[0].fbxMesh), corners, "every face keeps its place and its corners");
                var uv2 = packed.uv2; var indices = packed.triangles;
                Assert.AreEqual(packed.vertexCount, uv2.Length);
                Assert.IsTrue(uv2.All(p => p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1), "UV2 inside the unit square");
                var atlas = UvAtlasDiagnostics.Measure(UvAtlasDiagnostics.ShellGeometry(Enumerable.Range(0, indices.Length / 3).ToList(), indices, v => uv2[v]),
                    CancellationToken.None, comparisonBudget: 100000);
                Assert.AreEqual(0, atlas.pairs, "no face lies over another");
                float wallFrom = joins ? packed.bounds.max.y * .8f : float.MaxValue;
                var frameShells = UvShellExtractor.Extract(uv2, indices).Count(shell => shell.faceIndices.All(f => corners[f * 3].y < wallFrom));
                Assert.AreEqual(4, frameShells, "the frame is cut at its four corners");
                foreach (var place in Enumerable.Range(0, indices.Length).Where(i => corners[i].y > wallFrom).GroupBy(i => corners[i]))
                    Assert.AreEqual(1, place.Select(i => uv2[indices[i]]).Distinct().Count(), $"the wall is one island at {place.Key}");
                CollectionAssert.AreEqual(file, File.ReadAllBytes(path), "the run does not write the FBX");
            }
            finally
            {
                if (context != null)
                    foreach (var entry in context.MeshEntries)
                    {
                        owned.Add(entry.repackedMesh); owned.Add(entry.transferredMesh);
                        if (entry.originalMesh != entry.fbxMesh) owned.Add(entry.originalMesh);
                    }
                // Both are kept in the project's user settings.
                UvTransferInputPreparation.Keep(new[] { path });
                UvTransferTriedImports.Forget(new[] { path });
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // An ASCII FBX of one mesh of quads, with a normal and a UV0 per corner: no FBX Exporter needed.
        static string Fbx(string name, List<Vector3> positions, List<Vector2> uv, List<int> quads)
        {
            string Numbers(IEnumerable<float> values) => string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
            string Array(string key, int count, string values) => $"{key}: *{count} {{\n a: {values}\n }}\n";
            string Layer(string type, string layerName, string data) => $"{type}: 0 {{\n Version: 101\n Name: \"{layerName}\"\n"
                + " MappingInformationType: \"ByPolygonVertex\"\n ReferenceInformationType: \"Direct\"\n " + data + " }\n";
            string Element(string type) => $"LayerElement: {{\n Type: \"{type}\"\n TypedIndex: 0\n }}\n";
            return "; FBX 7.4.0 project file\nFBXHeaderExtension: {\n FBXHeaderVersion: 1003\n FBXVersion: 7400\n}\n"
                + "GlobalSettings: {\n Version: 1000\n Properties70: {\n"
                + " P: \"UpAxis\", \"int\", \"Integer\", \"\", 1\n P: \"UpAxisSign\", \"int\", \"Integer\", \"\", 1\n"
                + " P: \"FrontAxis\", \"int\", \"Integer\", \"\", 2\n P: \"FrontAxisSign\", \"int\", \"Integer\", \"\", 1\n"
                + " P: \"CoordAxis\", \"int\", \"Integer\", \"\", 0\n P: \"CoordAxisSign\", \"int\", \"Integer\", \"\", 1\n"
                + " P: \"UnitScaleFactor\", \"double\", \"Number\", \"\", 100\n }\n}\n"
                + "Definitions: {\n Version: 100\n Count: 2\n ObjectType: \"Model\" {\n Count: 1\n }\n ObjectType: \"Geometry\" {\n Count: 1\n }\n}\n"
                + $"Objects: {{\nGeometry: 100, \"Geometry::{name}\", \"Mesh\" {{\n"
                + Array("Vertices", positions.Count * 3, Numbers(positions.SelectMany(p => new[] { p.x, p.y, p.z })))
                + Array("PolygonVertexIndex", quads.Count, string.Join(",", quads.Select((v, i) => i % 4 == 3 ? ~v : v)))
                + "GeometryVersion: 124\n"
                + Layer("LayerElementNormal", "", Array("Normals", quads.Count * 3, string.Join(",", quads.Select(_ => "0,0,1"))))
                + Layer("LayerElementUV", "map1", Array("UV", quads.Count * 2, Numbers(quads.SelectMany(v => new[] { uv[v].x, uv[v].y }))))
                + "Layer: 0 {\n Version: 100\n" + Element("LayerElementNormal") + Element("LayerElementUV") + "}\n}\n"
                + $"Model: 200, \"Model::{name}\", \"Mesh\" {{\n Version: 232\n Shading: T\n Culling: \"CullingOff\"\n}}\n}}\n"
                + "Connections: {\n C: \"OO\",100,200\n C: \"OO\",200,0\n}\n";
        }
    }
}
