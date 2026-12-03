using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyGuardedDiagnosticTests
    {
        internal static RemeshSource Source(bool grid = false)
        {
            var input = grid ? StructureProxyGuardedComponentTests.Grid(10) : StructureProxyGuardedComponentTests.Tetra();
            int vertices = input.Positions.Length, faces = input.Indices.Length / 3;
            var image = new RemeshSource.Image { width = 1, height = 1, pixels = new[] { new Color32(10, 20, 30, 255) },
                hdrPixels = new[] { new Color(.1f, .2f, .3f, 1) }, srgb = true, normalReadback = true,
                wrapU = TextureWrapMode.Repeat, wrapV = TextureWrapMode.Clamp };
            return new RemeshSource {
                positions = input.Positions, indices = input.Indices, normals = Enumerable.Repeat(Vector3.up, vertices).ToArray(),
                tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), vertices).ToArray(),
                uv = Enumerable.Repeat(new Vector2(.2f, .3f), vertices).ToArray(), uv2 = Enumerable.Repeat(new Vector2(.4f, .5f), vertices).ToArray(),
                colors = Enumerable.Repeat(new Color(.6f, .7f, .8f, 1), vertices).ToArray(), hasColors = true,
                faceMaterials = new int[faces], faceLightmaps = Enumerable.Repeat(-1, faces).ToArray(),
                materials = new[] { new RemeshSource.Surface { color = new RemeshSource.Map { image = image, scale = new Vector2(2, 3) },
                    normal = new RemeshSource.Map { image = image }, tint = new Color(.2f, .3f, .4f, 1), twoSided = true, smoothness = .7f } },
                vertexRenderer = new int[vertices], rendererToSpace = new[] { Matrix4x4.identity }, rendererLayer = new[] { 3 },
                sourceTriangleIds = Enumerable.Range(0, faces).ToArray(), faceLocalTriangleIds = Enumerable.Range(0, faces).ToArray(), sourceTriangleCount = faces,
                structureOwners = new[] { new StructureProxySourceOwner { NodeId = 0, LocalToCapture = Matrix4x4.identity, SourceMeshId = "fixture", GeometrySignature = "fixed" } },
                structureNodes = new[] { new StructureProxySourceNode { ParentId = -1, RelativePath = "not-a-classifier" } },
                diagonal = 2, groundNormal = Vector3.up, warnings = new[] { "fixture" },
                lightmapRefs = new[] { new RemeshSource.LightmapRef { scaleOffset = new Vector4(1, 1, 0, 0) } },
                lightmaps = new[] { new RemeshBeauty.Lightmap { width = 1, height = 1, pixels = new[] { new Color(.8f, .7f, .6f, 1) },
                    dirWidth = 1, dirHeight = 1, dirPixels = new[] { new Color(1, 0, 0, 1) }, hasDir = true } }
            };
        }

        [Test] public void ActualDiagnosticCallerReportsUnapprovedReductionWithoutPublication()
        {
            var source = Source(true); var report = StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings(.25f, .1f));
            Assert.IsTrue(report.DiagnosticOnly); Assert.IsFalse(report.CanPublish);
            Assert.AreEqual(200, report.SourceTriangles); Assert.AreEqual(200, report.RetainedTriangles);
            Assert.Less(report.UnapprovedProposalTriangles, 200); Assert.Greater(report.UnapprovedProposalTriangles, 0);
            Assert.AreEqual(200, report.UnfilteredDonor.TriangleCount);
            Assert.IsTrue(report.Warnings.Any(w => w.Contains("not a Hausdorff")));
            Assert.IsTrue(report.Warnings.Any(w => w.Contains("external Unity lightmap handles")));
        }

        [Test] public void FrozenDonorAndDetachedCopiesDoNotAliasSourceGeometryOrPixels()
        {
            var source = Source(); var snapshot = new StructureProxyGuardedDonorSnapshot(source, 1024 * 1024, default);
            var before = snapshot.CreateDetachedCopy();
            source.positions[0] = Vector3.one * 9; source.indices[0] = 3; source.normals[0] = Vector3.right;
            source.uv[0] = new Vector2(8, 9); source.uv2[0] = new Vector2(9, 8); source.colors[0] = new Color(1, 1, 1, 1);
            source.tangents[0] = new Vector4(9, 8, 7, 6); source.faceMaterials[0] = 9; source.faceLightmaps[0] = 8;
            source.vertexRenderer[0] = 7; source.rendererLayer[0] = 6; source.rendererToSpace[0] = Matrix4x4.Translate(Vector3.one);
            source.sourceTriangleIds[0] = 99; source.faceLocalTriangleIds[0] = 98; source.warnings[0] = "changed";
            source.structureOwners[0].SourceMeshId = "changed"; source.structureNodes[0].RelativePath = "changed";
            source.materials[0].color.image.pixels[0] = new Color32(1, 2, 3, 4);
            source.materials[0].color.image.hdrPixels[0] = new Color(1, 1, 1, 1); source.materials[0].smoothness = 0;
            source.lightmaps[0].pixels[0] = new Color(0, 0, 0, 0); source.lightmaps[0].dirPixels[0] = new Color(0, 0, 0, 0);
            source.lightmapRefs[0].scaleOffset = new Vector4(8, 8, 8, 8);
            var after = snapshot.CreateDetachedCopy();
            foreach (string name in new[] { "positions", "indices", "normals", "tangents", "uv", "uv2", "colors", "faceMaterials", "faceLightmaps",
                "vertexRenderer", "rendererLayer", "rendererToSpace", "sourceTriangleIds", "faceLocalTriangleIds", "warnings", "structureOwners", "structureNodes" }) {
                var field = typeof(RemeshSource).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                CollectionAssert.AreEqual((Array)field.GetValue(before), (Array)field.GetValue(after), name);
                Assert.AreNotSame(field.GetValue(before), field.GetValue(after), name);
            }
            Assert.AreEqual(before.materials[0].color.image.pixels[0], after.materials[0].color.image.pixels[0]);
            Assert.AreEqual(before.materials[0].color.image.hdrPixels[0], after.materials[0].color.image.hdrPixels[0]);
            Assert.AreEqual(before.materials[0].smoothness, after.materials[0].smoothness);
            Assert.AreEqual(before.lightmaps[0].pixels[0], after.lightmaps[0].pixels[0]);
            Assert.AreEqual(before.lightmaps[0].dirPixels[0], after.lightmaps[0].dirPixels[0]);
            Assert.AreEqual(before.lightmapRefs[0].scaleOffset, after.lightmapRefs[0].scaleOffset);
            Assert.AreSame(after.materials[0].color.image, after.materials[0].normal.image, "Shared image identity stays shared only within each copy.");
            before.materials[0].color.image.pixels[0] = new Color32(0, 0, 0, 0);
            Assert.AreNotEqual(before.materials[0].color.image.pixels[0], snapshot.CreateDetachedCopy().materials[0].color.image.pixels[0]);
        }

        [Test] public void DiagnosticCaptureRequiresCompleteOriginalFaceCoverage()
        {
            var source = Source(); source.sourceTriangleCount += 1;
            Assert.Throws<ArgumentException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
            source = Source(); source.sourceTriangleIds[0] = 100;
            Assert.Throws<ArgumentException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
            source = Source(); source.sourceTriangleIds[0] = source.sourceTriangleIds[1];
            Assert.Throws<ArgumentException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
        }

        [Test] public void DiagnosticRequiresFinishedSuccessfulTextureReadbacks()
        {
            var source = Source(); var pending = new TaskCompletionSource<bool>(); source.TextureReadbacks = pending.Task;
            Assert.Throws<InvalidOperationException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
            source.TextureReadbacks = Task.FromException(new InvalidOperationException("readback failed"));
            Assert.Throws<InvalidOperationException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
            using (var cancelled = new CancellationTokenSource()) {
                cancelled.Cancel(); source.TextureReadbacks = Task.FromCanceled(cancelled.Token);
                Assert.Throws<TaskCanceledException>(() => StructureProxyGuardedDiagnostic.Build(source, new StructureProxyNativeSurfaceSimplifier.Settings()));
            }
        }

        [Test] public void DonorBudgetAndCancellationReturnNoDiagnosticReport()
        {
            StructureProxyGuardedDiagnostic.Report report = null;
            Assert.Throws<InvalidOperationException>(() => report = StructureProxyGuardedDiagnostic.Build(Source(), new StructureProxyNativeSurfaceSimplifier.Settings(), maximumDonorArrayBytes: 1));
            Assert.IsNull(report);
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                Assert.Throws<OperationCanceledException>(() => report = StructureProxyGuardedDiagnostic.Build(Source(), new StructureProxyNativeSurfaceSimplifier.Settings(), cancellation.Token));
                Assert.IsNull(report);
            }
        }

        [Test] public void SnapshotCopiesEveryCurrentRemeshSourceInstanceField()
        {
            // Keep explicit clone maintenance visible when RemeshSource grows fields.
            string[] supported = { "TextureReadbacks", "positions", "normals", "tangents", "uv", "uv2", "colors", "hasColors", "indices", "faceMaterials",
                "faceLightmaps", "lightmapRefs", "lightmaps", "materials", "diagonal", "groundNormal", "warnings", "vertexRenderer", "rendererToSpace",
                "rendererLayer", "sourceTriangleIds", "faceLocalTriangleIds", "sourceTriangleCount", "structureOwners", "structureNodes" };
            CollectionAssert.AreEquivalent(supported, typeof(RemeshSource).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => f.Name));
        }
    }
}
