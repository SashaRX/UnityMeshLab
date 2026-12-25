using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public class HierarchicalRepackTests
    {
        [Test]
        public void CanonicalFrame_PreservesIslandShapeAndNormalizesArea()
        {
            var shell = new HierarchicalRepack.Shell3D { faceIndices = new List<int> { 0 }, totalArea = 4f };
            var uv = new[] { Vector2.zero, new Vector2(2, 0), new Vector2(0, 1) };
            Assert.IsTrue(HierarchicalRepack.TryCanonicalUvFrame(shell, new[] { 0, 1, 2 }, uv, out var center, out float scale));
            Assert.That(center.x, Is.EqualTo(2f / 3f).Within(1e-6));
            Assert.That(center.y, Is.EqualTo(1f / 3f).Within(1e-6));
            Assert.That(scale, Is.EqualTo(2f).Within(1e-6));
            CollectionAssert.AreEqual(new[] { Vector2.zero, new Vector2(2, 0), new Vector2(0, 1) }, uv);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Placement_RecoversAffineAndKeepsDegenerateAxis(bool degenerateV)
        {
            var input = new HierarchicalRepack.DomainPackInput(1);
            input.pendingScale[0] = 1;
            var fit = new HierarchicalRepack.DomainPlacementFit(1);
            var coords = new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1) };
            for (int i = 0; i < coords.Length; i++)
            {
                float v = degenerateV ? 0 : coords[i].y;
                input.inputVertGroup.Add(0); input.inputVertU.Add(coords[i].x); input.inputVertV.Add(v);
                fit.Add(0, i, new Vector2(coords[i].x * .25f + .5f, v * .25f + .75f), input);
            }
            var placement = fit.Placement(0, input, 32f, 64);
            Assert.IsTrue(placement.valid);
            Assert.That(placement.su, Is.EqualTo(.25f).Within(1e-6));
            Assert.That(placement.sv, Is.EqualTo(.25f).Within(1e-6));
            Assert.That(placement.ou, Is.EqualTo(.5f).Within(1e-6));
            Assert.That(placement.ov, Is.EqualTo(.75f).Within(1e-6));
        }

        [Test]
        public void Placement_PointChartUsesPackDensityAndMissingGroupStaysInvalid()
        {
            var input = new HierarchicalRepack.DomainPackInput(2);
            input.pendingScale[0] = 1;
            input.inputVertGroup.Add(0); input.inputVertU.Add(0); input.inputVertV.Add(0);
            var fit = new HierarchicalRepack.DomainPlacementFit(2);
            fit.Add(0, 0, new Vector2(.4f, .7f), input);
            var placement = fit.Placement(0, input, 32f, 64);
            Assert.IsTrue(placement.valid);
            Assert.That(placement.su, Is.EqualTo(.5f).Within(1e-6));
            Assert.That(placement.sv, Is.EqualTo(.5f).Within(1e-6));
            Assert.That(placement.ou, Is.EqualTo(.4f).Within(1e-6));
            Assert.That(placement.ov, Is.EqualTo(.7f).Within(1e-6));
            Assert.IsFalse(fit.Placement(1, input, 32f, 64).valid);
        }

        [Test]
        public void Build_PacksSharedDomainWithoutChangingAuthoredMeshes()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyRefactorTest");
            var mesh = Plane();
            try
            {
                var group = Group(root, mesh, mesh);
                var result = HierarchicalRepack.Build(group, SmallOptions());
                Assert.IsNull(result.error);
                Assert.That(result.domainPlacements, Has.Length.EqualTo(1));
                Assert.IsTrue(result.domainPlacements[0].valid);
                Assert.That(result.domainAtlasUv, Is.Not.Empty);
                Assert.IsNull(result.proxyUv2Clean, "A build for the meshes makes no layout for the pictures");
                Assert.IsNull(result.proxySamples); Assert.IsNull(result.proxyHitsPerFace); Assert.IsNull(result.fineClassicalUv2);
                Assert.That(result.finalUv2[0], Is.Not.Empty);
                Assert.That(result.finalUv2[1], Is.Not.Empty);
                CollectionAssert.AreEqual(new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, mesh.uv);
                Assert.That(mesh.uv2, Is.Empty);
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>()) Assert.AreSame(mesh, filter.sharedMesh);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Build_PictureLayoutsLeaveTheFinalUv2AsItIs()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyPicturesTest");
            // Triangles small in the layout: stage 2 lays no samples on one that spans a third of it.
            var mesh = Quads(4, 4, apart: false);
            try
            {
                var group = Group(root, mesh, mesh);
                var options = SmallOptions();
                var plain = HierarchicalRepack.Build(group, options);
                options.diagnosticLayouts = true;
                var pictures = HierarchicalRepack.Build(group, options);
                Assert.That(pictures.proxyUv2Clean, Is.Not.Empty);
                Assert.That(pictures.proxySamples, Is.Not.Empty);
                Assert.That(pictures.proxyHitsPerFace[0], Is.All.GreaterThan(0));
                Assert.That(pictures.fineClassicalUv2[0], Is.Not.Empty);
                for (int li = 0; li < 2; li++)
                {
                    CollectionAssert.AreEqual(plain.finalUv2[li], pictures.finalUv2[li]);
                    CollectionAssert.AreEqual(plain.finalTris[li], pictures.finalTris[li]);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void FinalMeshKeepsTheMaterialsAndEveryUvComponent()
        {
            var root = new GameObject("HierarchyFinalMeshTest");
            // Three quads in a row, the middle one of the second material; the last face has no area.
            var mesh = new Mesh { name = "TwoMaterials" };
            HierarchicalRepack.Result result = null;
            try
            {
                var positions = new Vector3[8]; var wide = new List<Vector4>();
                for (int i = 0; i < 8; i++)
                {
                    positions[i] = new Vector3(i / 2, i % 2, 0);
                    wide.Add(new Vector4(i, 10 + i, 20 + i, 30 + i));
                }
                mesh.vertices = positions;
                mesh.SetUVs(0, new List<Vector2>(new Vector2[8])); mesh.SetUVs(3, wide);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(new[] { 0, 1, 2, 1, 3, 2, 4, 5, 6, 5, 7, 6 }, 0);
                mesh.SetTriangles(new[] { 2, 3, 4, 3, 5, 4, 6, 6, 7 }, 1);
                var group = Group(root, mesh);

                // Emitted shell by shell: not in the order of the triangles.
                var faceSource = new[] { 4, 5, 2, 3, 0, 1 };
                var uv2 = new Vector2[faceSource.Length * 3];
                var triangles = mesh.triangles;
                Vector2 Uv2Of(int face, int corner) => new Vector2(positions[triangles[face * 3 + corner]].x + 10 * (face / 2), positions[triangles[face * 3 + corner]].y);
                for (int i = 0; i < uv2.Length; i++) uv2[i] = Uv2Of(faceSource[i / 3], i % 3);
                result = new HierarchicalRepack.Result {
                    source = HierarchicalRepack.ReadSourceAsync("test", group.GetLODs(), interactive: false).Result,
                    finalUv2 = new[] { uv2 }, finalFaceSource = new[] { faceSource } };
                HierarchicalRepack.BuildFinalMeshes(result);

                var made = result.finalMeshes[0];
                Assert.AreEqual("TwoMaterials_hierUv2", made.name);
                Assert.AreEqual(HideFlags.None, made.hideFlags, "The mesh must be saved with the scene");
                Assert.AreEqual(2, made.subMeshCount);
                Assert.AreEqual(12, made.GetTriangles(0).Length); Assert.AreEqual(9, made.GetTriangles(1).Length);
                var madeTriangles = made.triangles; var madePositions = made.vertices; var madeUv2 = made.uv2;
                var madeWide = new List<Vector4>(); made.GetUVs(3, madeWide);
                for (int i = 0; i < triangles.Length; i++)
                {
                    int vertex = madeTriangles[i];
                    Assert.AreEqual(positions[triangles[i]], madePositions[vertex]);
                    Assert.AreEqual(wide[triangles[i]], madeWide[vertex]);
                    Assert.AreEqual(i / 3 < 6 ? Uv2Of(i / 3, i % 3) : Vector2.zero, madeUv2[vertex]);
                }
            }
            finally
            {
                if (result?.finalMeshes != null) foreach (var made in result.finalMeshes) UnityEngine.Object.DestroyImmediate(made);
                UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EveryStageTakesTheFirstRendererWithAMeshAndStepsOverAnEmptyLevel(bool readable)
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyGapTest");
            var mesh = Plane();
            HierarchicalRepack.Result result = null;
            try
            {
                if (!readable) mesh.UploadMeshData(markNoLongerReadable: true);
                var group = Group(root, mesh, null, mesh);
                // The first slot of LOD0 holds a renderer without a mesh, a particle system's for one.
                var bare = new GameObject("Bare"); bare.transform.SetParent(root.transform, false);
                var lods = group.GetLODs();
                lods[0].renderers = new Renderer[] { bare.AddComponent<MeshRenderer>(), lods[0].renderers[0] };
                group.SetLODs(lods);

                result = HierarchicalRepack.Build(group, SmallOptions());
                Assert.IsNull(result.error);
                Assert.That(result.groups, Has.Length.EqualTo(1), "LOD0's island belongs to LOD2's group");
                CollectionAssert.AreEqual(new[] { (2, 0), (0, 0) }, result.groups[0].members);
                Assert.AreEqual(0, result.finalUnplacedFaces[0]);
                CollectionAssert.AreEqual(result.finalUv2[2], result.finalUv2[0], "One bake has to fit both levels");

                HierarchicalRepack.BuildFinalMeshes(result);
                Assert.IsNull(result.finalMeshes[1]);
                Assert.AreEqual(2, HierarchicalApply.ApplyFinalMeshesToLodGroup(group, result));
                Assert.AreSame(result.finalMeshes[0], lods[0].renderers[1].GetComponent<MeshFilter>().sharedMesh);
                Assert.That(result.finalMeshes[0].uv2, Is.Not.Empty.And.Some.Not.EqualTo(Vector2.zero));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh);
                if (result?.finalMeshes != null) foreach (var made in result.finalMeshes) UnityEngine.Object.DestroyImmediate(made);
            }
        }

        [Test]
        public void DomainsThatDoNotFitTheAtlasAskedForShareNoTexel()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyOverfullTest");
            // 324 islands on 64 px: with their padding they need more than that.
            var mesh = Quads(18, 18, apart: true);
            try
            {
                var result = HierarchicalRepack.Build(Group(root, mesh, mesh), SmallOptions());
                Assert.IsNull(result.error);
                Assert.That(result.domainPlacements, Has.Length.EqualTo(324));
                Assert.That(result.domainPlacements, Has.All.Matches<HierarchicalRepack.DomainPlacement>(placement => placement.valid));
                foreach (var placement in result.domainPlacements)
                {
                    Assert.That(placement.su, Is.EqualTo(result.domainPlacements[0].su).Within(1e-4f), "One density for all domains");
                    Assert.That(placement.sv, Is.EqualTo(placement.su).Within(1e-4f), "One scale for both axes");
                }
                foreach (var level in result.stageEMetrics)
                {
                    Assert.AreEqual(0, level.overlapTexels);
                    Assert.AreEqual(0, level.oobVerts);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(4)]
        [TestCase(12)] // At 64 px these islands need a larger square.
        public void FourUvStripsInOneShellKeepTheirNativePlacesOnBothLods(int padding)
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyFourStrips");
            var coarse = Tube(4, 1, false);
            var fine = Tube(8, 4, true);
            try
            {
                var options = SmallOptions();
                options.interDomainPaddingPx = padding;
                var result = HierarchicalRepack.Build(Group(root, fine, coarse), options);
                Assert.IsNull(result.error);
                Assert.That(result.groups, Has.Length.EqualTo(1));
                Assert.AreEqual(1, result.groups[0].canonicalLod);
                Assert.AreEqual(2, result.groups[0].members.Count);
                CheckStripCorners(result, coarse, fine, options.atlasResolutionPx, padding);
                foreach (var m in result.stageEMetrics)
                {
                    Assert.AreEqual(0, m.unplacedFaces);
                    Assert.AreEqual(0, m.overlapTexels);
                    Assert.AreEqual(0, m.oobVerts);
                    Assert.That(m.tpuSpread, Is.EqualTo(1).Within(.001));
                }
                var canonical = result.stageEMetrics[1];
                Assert.That(result.stageEMetrics[0].tpuMean, Is.EqualTo(canonical.tpuMean).Within(.01 * canonical.tpuMean));
                Assert.That(result.stageEMetrics[0].xLodContainedPct, Is.EqualTo(100).Within(.01));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(fine);
                UnityEngine.Object.DestroyImmediate(coarse);
            }
        }

        static void CheckStripCorners(HierarchicalRepack.Result r, Mesh coarse, Mesh fine, int side, int padding)
        {
            // The UV mesh bridge returns faces in input order. For this single
            // domain that is the canonical shell's order, independent of LOD0.
            var packed = new Vector2[coarse.vertexCount];
            var tris = coarse.triangles;
            int corner = 0;
            foreach (int f in r.perLodShells[1][0].faceIndices)
                for (int k = 0; k < 3; k++)
                    packed[tris[3 * f + k]] = r.domainAtlasUv[r.domainAtlasTris[corner++]] * side;
            Assert.AreEqual(tris.Length, corner);
            for (int i = 0; i < r.finalUv2[1].Length; i++)
                Assert.That((r.finalUv2[1][i] * side - packed[r.finalSourceVertexIdx[1][i]]).magnitude,
                    Is.LessThan(.001f), $"canonical corner {i}");

            // Each canonical strip has five columns and two rows. The finer
            // strips run in reverse order and include fully interior triangles.
            var uv = fine.uv;
            for (int i = 0; i < r.finalUv2[0].Length; i++)
            {
                var p = uv[r.finalSourceVertexIdx[0][i]] * 4f;
                int strip = Mathf.FloorToInt(p.x);
                int start = 10 * strip;
                var expected = packed[start] + (packed[start + 4] - packed[start]) * ((p.x - strip) / .75f)
                    + (packed[start + 5] - packed[start]) * (p.y / .75f);
                Assert.That((r.finalUv2[0][i] * side - expected).magnitude, Is.LessThan(.001f), $"fine corner {i}");
            }
            for (int i = 0; i < 40; i += 10)
                for (int j = 0; j < i; j += 10)
                {
                    var gap = Vector2.Max(packed[i] - packed[j + 9], packed[j] - packed[i + 9]);
                    Assert.That(Mathf.Max(gap.x, gap.y), Is.GreaterThanOrEqualTo(padding - .001f));
                }
        }

        [Test]
        public void ARegularTubeAtTheShellAngleLimitKeepsOneDomainAcrossLods()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyAngleLimit");
            var coarse = Tube(6, 1, false, 2); // Twelve sides, exactly 30 degrees.
            var fine = Tube(8, 4, true, 2);
            try
            {
                var options = SmallOptions();
                options.atlasResolutionPx = 128;
                options.interDomainPaddingPx = 4;
                var group = Group(root, fine, coarse);
                var result = HierarchicalRepack.Build(group, options);
                Assert.IsNull(result.error);
                Assert.That(result.groups, Has.Length.EqualTo(1));
                Assert.AreEqual(0, result.stageEMetrics[0].oobVerts);
                Assert.AreEqual(0, result.stageEMetrics[0].overlapTexels);
                Assert.That(result.stageEMetrics[0].xLodContainedPct, Is.EqualTo(100).Within(.01));

                options.shellNormalThresholdDeg = 29.9f;
                var sharper = HierarchicalRepack.Build(group, options);
                Assert.IsNull(sharper.error);
                Assert.That(sharper.perLodShells[1], Has.Length.EqualTo(12));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(fine);
                UnityEngine.Object.DestroyImmediate(coarse);
            }
        }

        [Test]
        public void ARegularTubeFarFromTheOriginOfTheSceneKeepsOneDomain() {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyFarTube");
            var tube = Tube(6, 1, false, 2);
            try {
                var group = Group(root, tube, tube);
                root.transform.localScale = Vector3.one * .03f;
                root.transform.SetPositionAndRotation(new Vector3(153.37f, 21.7f, -248.9f), Quaternion.Euler(17, 53, 31));
                var result = HierarchicalRepack.Build(group, SmallOptions());
                Assert.IsNull(result.error);
                Assert.That(result.perLodShells[0], Has.Length.EqualTo(1));
                Assert.That(result.groups, Has.Length.EqualTo(1));
            } finally {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(tube);
            }
        }

        // The finer level's left island bulges towards the right one, past the middle of the gap:
        // its outermost quads stand nearer to the right one's chart than to their own.
        [Test]
        public void AnIslandThatRunsPastItsChartStaysWholeAndItsQuadsStayQuads() {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyBulge");
            var coarse = Board(2, 1, 1, 0);
            var fine = Board(2, 24, 6, .055f);
            HierarchicalRepack.Result result = null;
            try {
                result = HierarchicalRepack.Build(Group(root, fine, coarse), BoardOptions());
                Assert.IsNull(result.error);
                Assert.That(result.groups, Has.Length.EqualTo(1));
                CheckOnePlacePerUv0(result, 0, fine);
                Assert.AreEqual(0, result.stageEMetrics[0].oobVerts);
                Assert.AreEqual(0, result.stageEMetrics[0].overlapTexels);

                HierarchicalRepack.BuildFinalMeshes(result);
                var made = result.finalMeshes[0];
                Assert.AreEqual(fine.vertexCount, made.vertexCount, "No vertex needs two places");
                Assert.AreEqual(MeshTopology.Quads, made.GetTopology(0));
                Assert.AreEqual(MeshTopology.Triangles, made.GetTopology(1));
                Assert.AreEqual(fine.GetIndexCount(0), made.GetIndexCount(0));
            } finally {
                Destroy(root, result, fine, coarse);
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void AnIslandTheDeepestLodLacksGetsAPlaceOfItsOwnOnTheFinerOnes(int shared) {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyNewIsland");
            var coarse = Board(shared, 1, 1, 0);
            var middle = Board(shared + 1, 2, 2, 0, shared);
            var fine = Board(shared + 1, 6, 6, 0, shared);
            HierarchicalRepack.Result result = null;
            try {
                result = HierarchicalRepack.Build(Group(root, fine, middle, coarse), BoardOptions());
                Assert.IsNull(result.error);
                Assert.That(result.groups, Has.Length.EqualTo(1));
                foreach (var level in result.stageEMetrics) {
                    Assert.AreEqual(0, level.oobVerts);
                    Assert.AreEqual(0, level.overlapTexels);
                    Assert.AreEqual(0, level.unplacedFaces);
                }
                var places = CheckOnePlacePerUv0(result, 0, fine);
                foreach (var corner in CheckOnePlacePerUv0(result, 1, middle)) {
                    Assert.That((places[corner.Key] - corner.Value).magnitude, Is.LessThan(1e-5f), "One bake has to fit both levels");
                }
            } finally {
                Destroy(root, result, fine, middle, coarse);
            }
        }

        [Test]
        public void AFaceWhoseUv0IsNoNumberDoesNotStopTheBuild() {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyNaN");
            var coarse = Board(2, 1, 1, 0);
            var fine = Board(2, 4, 4, 0);
            try {
                var uv = fine.uv;
                uv[12] = new Vector2(float.NaN, 0);
                fine.uv = uv;
                var result = HierarchicalRepack.Build(Group(root, fine, coarse), BoardOptions());
                Assert.IsNull(result.error);
                Assert.AreEqual(fine.triangles.Length, result.finalUv2[0].Length);
                Assert.AreEqual(0, result.stageEMetrics[1].oobVerts);
            } finally {
                Destroy(root, null, fine, coarse);
            }
        }

        static HierarchicalRepack.Options BoardOptions() {
            var options = SmallOptions();
            options.atlasResolutionPx = 256;
            options.interDomainPaddingPx = 4;
            return options;
        }

        static void Destroy(GameObject root, HierarchicalRepack.Result result, params Mesh[] meshes) {
            UnityEngine.Object.DestroyImmediate(root);
            foreach (var mesh in meshes) {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
            if (result?.finalMeshes != null) {
                foreach (var made in result.finalMeshes) {
                    UnityEngine.Object.DestroyImmediate(made);
                }
            }
        }

        // An island torn over two charts would put one of its UV0 corners in two places.
        static Dictionary<Vector2, Vector2> CheckOnePlacePerUv0(HierarchicalRepack.Result r, int level, Mesh mesh) {
            var places = new Dictionary<Vector2, Vector2>();
            var uv = mesh.uv;
            for (int i = 0; i < r.finalUv2[level].Length; i++) {
                var corner = uv[r.finalSourceVertexIdx[level][i]];
                if (places.TryGetValue(corner, out var place)) {
                    Assert.AreEqual(place, r.finalUv2[level][i], $"UV0 {corner} of LOD{level}");
                } else {
                    places.Add(corner, r.finalUv2[level][i]);
                }
            }
            return places;
        }

        // A flat board cut into UV0 islands side by side, the ones from upper on lying above the others instead.
        // The first island is quads, the others triangles. The bulge pushes the first one's right border out in UV0.
        static Mesh Board(int islands, int columns, int rows, float bulge, int upper = int.MaxValue) {
            var positions = new List<Vector3>();
            var uv = new List<Vector2>();
            var quads = new List<int>();
            var triangles = new List<int>();
            for (int s = 0; s < islands; s++) {
                for (int y = 0; y <= rows; y++) {
                    for (int x = 0; x <= columns; x++) {
                        float u = (float)x / columns, v = (float)y / rows;
                        float pushed = s == 0 && x == columns ? bulge * 4 * v * (1 - v) : 0;
                        positions.Add(new Vector3(s + u, 0, v));
                        uv.Add(s < upper ? new Vector2(.36f * s + .3f * u + pushed, .5f * v) : new Vector2(.02f + .26f * u, .55f + .1f * v));
                        if (x == 0 || y == 0) {
                            continue;
                        }
                        int c = positions.Count - 1, b = c - columns - 1, d = c - 1, a = b - 1;
                        if (s == 0) {
                            quads.AddRange(new[] { a, d, c, b });
                        } else {
                            triangles.AddRange(new[] { a, c, b, a, d, c });
                        }
                    }
                }
            }
            var mesh = new Mesh { name = "Board", vertices = positions.ToArray(), uv = uv.ToArray(), subMeshCount = 2 };
            mesh.SetIndices(quads.ToArray(), MeshTopology.Quads, 0);
            mesh.SetIndices(triangles.ToArray(), MeshTopology.Triangles, 1);
            return mesh;
        }

        static Mesh Tube(int steps, int rows, bool reverse, int strips = 4)
        {
            var positions = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            for (int s = 0; s < strips; s++)
            {
                int strip = reverse ? strips - 1 - s : s;
                for (int y = 0; y <= rows; y++)
                    for (int x = 0; x <= steps; x++)
                    {
                        float u = (float)x / steps, v = (float)y / rows;
                        float angle = 2 * Mathf.PI * ((strip + u) % strips) / strips;
                        positions.Add(new Vector3(Mathf.Cos(angle), 1.56f * v, Mathf.Sin(angle)));
                        uv.Add(new Vector2((strip + .75f * u) / strips, .75f * v / strips));
                        if (x == 0 || y == 0) continue;
                        int c = positions.Count - 1, b = c - steps - 1, d = c - 1, a = b - 1;
                        triangles.AddRange(new[] { a, b, c, a, c, d });
                    }
            }
            return new Mesh { name = "Tube", vertices = positions.ToArray(), triangles = triangles.ToArray(), uv = uv.ToArray() };
        }

        [Test]
        public void ADenseMeshOfOneDomainIsPacked()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyDenseTest");
            // The last level is what is packed: one island of 20000 triangles at 1024 px, past the budget when each counts as a chart.
            Mesh coarse = Quads(1, 1, apart: false), dense = Quads(100, 100, apart: false);
            try
            {
                var options = SmallOptions();
                options.atlasResolutionPx = 1024;
                var result = HierarchicalRepack.Build(Group(root, coarse, dense), options);
                Assert.IsNull(result.error);
                Assert.That(result.domainPlacements, Has.Length.EqualTo(1));
                Assert.IsTrue(result.domainPlacements[0].valid);
                CollectionAssert.AreEqual(new[] { 0, 0 }, result.finalUnplacedFaces);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(coarse); UnityEngine.Object.DestroyImmediate(dense); }
        }

        [UnityTest]
        public System.Collections.IEnumerator TheEditorsBuildGivesTheLayoutOfTheInlineOneAndHoldsNoFrame()
        {
            RequireNativeXatlas();
            var root = new GameObject("HierarchyWorkerTest");
            var mesh = Plane();
            try
            {
                var group = Group(root, mesh, mesh);
                var inline = HierarchicalRepack.Build(group, SmallOptions());
                var build = HierarchicalRepack.BuildAsync(group, SmallOptions());
                Assert.IsFalse(build.IsCompleted, "The first stage must not run in the caller's frame");
                while (!build.IsCompleted) yield return null;
                Assert.IsNull(build.Result.error);
                for (int li = 0; li < 2; li++)
                {
                    CollectionAssert.AreEqual(inline.finalUv2[li], build.Result.finalUv2[li]);
                    Assert.AreEqual(inline.stageEMetrics[li], build.Result.stageEMetrics[li]);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ALevelThatGotAnotherMeshDuringTheBuildIsLeftAsItIs()
        {
            var root = new GameObject("HierarchySwappedMeshTest");
            var mesh = Plane(); var other = Plane();
            try
            {
                var group = Group(root, mesh);
                var result = new HierarchicalRepack.Result {
                    source = HierarchicalRepack.ReadSourceAsync("test", group.GetLODs(), interactive: false).Result,
                    finalUv2 = new[] { new Vector2[6] }, finalFaceSource = new[] { new[] { 0, 1 } } };
                root.GetComponentInChildren<MeshFilter>().sharedMesh = other;
                HierarchicalRepack.BuildFinalMeshes(result);
                Assert.IsNull(result.finalMeshes[0]);
                Assert.AreEqual(0, HierarchicalApply.ApplyFinalMeshesToLodGroup(group, result));
                Assert.AreSame(other, root.GetComponentInChildren<MeshFilter>().sharedMesh);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(other); }
        }

        [Test]
        public void ARendererMovedToAnotherLevelDuringTheBuildIsLeftAsItIs()
        {
            var root = new GameObject("HierarchyMovedRendererTest");
            var mesh = Plane();
            try
            {
                var group = Group(root, mesh, mesh);
                var result = new HierarchicalRepack.Result {
                    source = HierarchicalRepack.ReadSourceAsync("test", group.GetLODs(), interactive: false).Result,
                    finalUv2 = new[] { new Vector2[6], null }, finalFaceSource = new[] { new[] { 0, 1 }, null } };
                HierarchicalRepack.BuildFinalMeshes(result);
                Assert.IsNotNull(result.finalMeshes[0]);
                var lods = group.GetLODs();
                (lods[0].renderers, lods[1].renderers) = (lods[1].renderers, lods[0].renderers);
                group.SetLODs(lods);

                Assert.AreEqual(0, HierarchicalApply.ApplyFinalMeshesToLodGroup(group, result));
                Assert.IsNull(result.finalMeshes[0]);
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>()) Assert.AreSame(mesh, filter.sharedMesh);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AMeshWhoseFacesChangedDuringTheBuildIsLeftAsItIs()
        {
            var root = new GameObject("HierarchyChangedFacesTest");
            var mesh = Plane();
            try
            {
                var result = new HierarchicalRepack.Result {
                    source = HierarchicalRepack.ReadSourceAsync("test", Group(root, mesh).GetLODs(), interactive: false).Result,
                    finalUv2 = new[] { new Vector2[6] }, finalFaceSource = new[] { new[] { 0, 1 } } };
                mesh.triangles = new[] { 0, 1, 3, 1, 2, 3 };
                HierarchicalRepack.BuildFinalMeshes(result);
                Assert.IsNull(result.finalMeshes[0]);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AMeshWithBlendShapesAndReadWriteOffIsRefused()
        {
            var root = new GameObject("HierarchyShapesTest");
            var mesh = Plane();
            try
            {
                mesh.AddBlendShapeFrame("Bend", 100f, new Vector3[4], null, null);
                var lods = Group(root, mesh).GetLODs();
                Assert.IsNotNull(HierarchicalRepack.ReadSourceAsync("test", lods, interactive: false).Result.lods[0]);

                mesh.UploadMeshData(true);
                var refused = Assert.Throws<AggregateException>(() => _ = HierarchicalRepack.ReadSourceAsync("test", lods, interactive: false).Result);
                Assert.IsInstanceOf<InvalidOperationException>(refused.InnerException);
                StringAssert.Contains("Read/Write", refused.InnerException.Message);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        static Mesh Plane()
        {
            var mesh = new Mesh { name = "SharedPlane" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            mesh.RecalculateNormals();
            return mesh;
        }

        // A LODGroup on root with one level per mesh, a level without a renderer for null.
        static LODGroup Group(GameObject root, params Mesh[] meshes)
        {
            var lods = new LOD[meshes.Length];
            for (int li = 0; li < lods.Length; li++)
            {
                lods[li] = new LOD(.5f / (li + 1), Array.Empty<Renderer>());
                if (meshes[li] == null) continue;
                var child = new GameObject("Part_LOD" + li);
                child.transform.SetParent(root.transform, false);
                child.AddComponent<MeshFilter>().sharedMesh = meshes[li];
                lods[li].renderers = new Renderer[] { child.AddComponent<MeshRenderer>() };
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(lods);
            return group;
        }

        static HierarchicalRepack.Options SmallOptions()
        {
            var options = HierarchicalRepack.Options.Default;
            options.atlasResolutionPx = 64;
            options.interDomainPaddingPx = 1;
            options.proxySampleDensity = 64;
            return options;
        }

        // A flat sheet of quads over the unit square and as much of UV0; apart, a gap is left between them in both.
        static Mesh Quads(int columns, int rows, bool apart)
        {
            var positions = new List<Vector3>(); var triangles = new List<int>();
            float width = 1f / columns, height = 1f / rows, filled = apart ? .8f : 1f;
            int Corner(int x, int y, int right, int up)
            {
                if (!apart) return (y + up) * (columns + 1) + x + right;
                positions.Add(new Vector3((x + right * filled) * width, (y + up * filled) * height));
                return positions.Count - 1;
            }
            if (!apart) for (int y = 0; y <= rows; y++) for (int x = 0; x <= columns; x++) positions.Add(new Vector3(x * width, y * height));
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < columns; x++)
                {
                    int a = Corner(x, y, 0, 0), b = Corner(x, y, 1, 0), c = Corner(x, y, 1, 1), d = Corner(x, y, 0, 1);
                    triangles.AddRange(new[] { a, b, c, a, c, d });
                }
            var mesh = new Mesh { name = "Quads", vertices = positions.ToArray(), triangles = triangles.ToArray() };
            mesh.uv = positions.ConvertAll(p => new Vector2(p.x, p.y)).ToArray();
            return mesh;
        }

        static void RequireNativeXatlas() => JointAtlasDensityTests.RequireNative();
    }
}
