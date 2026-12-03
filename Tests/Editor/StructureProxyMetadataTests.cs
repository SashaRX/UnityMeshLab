using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMetadataTests
    {
        readonly List<Object> allocated = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            for (int i = allocated.Count - 1; i >= 0; --i)
                if (allocated[i]) Object.DestroyImmediate(allocated[i]);
            allocated.Clear();
        }

        // Reflection keeps the red test executable before the additive snapshot API exists.
        static object Input(RemeshSource source)
        {
            var method = typeof(RemeshSource).GetMethod("ToStructureProxyInput", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Capture must expose preserved structural provenance.");
            return method.Invoke(source, null);
        }

        static T Field<T>(object value, string name)
        {
            var field = value.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, name);
            return (T)field.GetValue(value);
        }

        GameObject Node(string name, Transform parent = null)
        {
            var go = new GameObject(name); allocated.Add(go);
            if (parent) go.transform.SetParent(parent, false);
            return go;
        }

        Renderer Geometry(Transform parent, string name = "surface")
        {
            var go = Node(name, parent);
            var mesh = new Mesh { vertices = new[] {
                new Vector3(0, 0, 0), new Vector3(.01f, 0, 0), new Vector3(0, .01f, 0),
                new Vector3(2, 0, 0), new Vector3(6, 0, 0), new Vector3(2, 4, 0) },
                triangles = new[] { 0, 1, 2, 3, 4, 5 } };
            mesh.RecalculateBounds(); mesh.RecalculateNormals(); allocated.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            return go.AddComponent<MeshRenderer>();
        }

        static RemeshSource Capture(Transform root, params Renderer[] renderers) =>
            RemeshSource.Capture(Matrix4x4.identity, renderers, geometryOnly: true, captureRoot: root);

        [Test]
        public void CaptureRetainsNonRendererAncestorsAndAuthoredOwnerBounds()
        {
            var root = Node("root"); var parent = Node("group", root.transform);
            var renderer = Geometry(parent.transform);
            renderer.transform.localPosition = new Vector3(3, 2, -4);
            renderer.transform.localRotation = Quaternion.Euler(12, 35, 8);
            renderer.transform.localScale = new Vector3(2, 3, .5f);
            var source = Capture(root.transform, renderer); var input = Input(source);
            CollectionAssert.AreEqual(new[] { 0, 1 }, Field<int[]>(input, "SourceTriangleIds"));
            CollectionAssert.AreEqual(new[] { 0, 0 }, Field<int[]>(input, "FaceOwners"));
            CollectionAssert.AreEqual(source.faceMaterials, Field<int[]>(input, "FaceMaterials"));
            var owners = Field<Array>(input, "Owners"); var nodes = Field<Array>(input, "Nodes");
            Assert.That(owners.Length, Is.EqualTo(1)); Assert.That(nodes.Length, Is.EqualTo(3));
            int id = Field<int>(owners.GetValue(0), "NodeId");
            Assert.That(Field<string>(nodes.GetValue(id), "RelativePath"), Does.Contain("surface"));
            int parentId = Field<int>(nodes.GetValue(id), "ParentId");
            Assert.That(Field<string>(nodes.GetValue(parentId), "RelativePath"), Does.Contain("group"));
            Assert.That(Field<int>(nodes.GetValue(Field<int>(nodes.GetValue(parentId), "ParentId")), "ParentId"), Is.EqualTo(-1));
            Assert.That(Field<Bounds>(owners.GetValue(0), "LocalBounds"), Is.EqualTo(renderer.GetComponent<MeshFilter>().sharedMesh.bounds));
            Assert.That(Field<Matrix4x4>(owners.GetValue(0), "LocalToCapture"), Is.EqualTo(source.rendererToSpace[0]));
        }

        [Test]
        public void FilteringKeepsOriginalFaceIdsAndDoesNotMutateDonorMetadata()
        {
            var root = Node("root"); var original = Capture(root.transform, Geometry(root.transform));
            var filtered = original.CopyForFiltering();
            Assert.That(filtered.FilterSmallParts(.1f, 0, 32, out _, out _), Is.True);
            Assert.That(filtered.indices.Length, Is.EqualTo(3));
            CollectionAssert.AreEqual(new[] { 1 }, Field<int[]>(Input(filtered), "SourceTriangleIds"));
            CollectionAssert.AreEqual(new[] { 0, 1 }, Field<int[]>(Input(original), "SourceTriangleIds"));
            Assert.That(original.indices.Length, Is.EqualTo(6));
        }

        [Test]
        public void InSpaceRebasesOwnerAxesButKeepsLocalBoundsAndFaceIdentity()
        {
            var root = Node("root"); var source = Capture(root.transform, Geometry(root.transform));
            var transform = Matrix4x4.TRS(new Vector3(100, -7, 20), Quaternion.Euler(15, 75, 20), new Vector3(-2, 3, .5f));
            var changed = source.InSpace(transform, source.diagonal); var input = Input(changed);
            var before = Field<Array>(Input(source), "Owners").GetValue(0);
            var after = Field<Array>(input, "Owners").GetValue(0);
            Assert.That(Field<Matrix4x4>(after, "LocalToCapture"), Is.EqualTo(transform * Field<Matrix4x4>(before, "LocalToCapture")));
            Assert.That(Field<Bounds>(after, "LocalBounds"), Is.EqualTo(Field<Bounds>(before, "LocalBounds")));
            CollectionAssert.AreEqual(new[] { 0, 1 }, Field<int[]>(input, "SourceTriangleIds"));
            Assert.That(changed.indices[1], Is.EqualTo(source.indices[2]), "Mirrored winding must keep face identity.");
            Assert.That(Field<Vector3>(input, "Up"), Is.EqualTo(changed.groundNormal));
        }

        [Test]
        public void CombineRemapsOwnersNodesAndOriginalFaceRangesIncludingFilteredGaps()
        {
            var root = Node("root"); var a = Capture(root.transform, Geometry(root.transform, "a"));
            var b = Capture(root.transform, Geometry(root.transform, "b"));
            a.FilterSmallParts(.1f, 0, 32, out _, out _);
            var combined = RemeshSource.Combine(new[] { (a, Matrix4x4.identity),
                (b, Matrix4x4.Translate(new Vector3(10, 0, 0))) }, Vector3.up);
            var input = Input(combined);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Field<int[]>(input, "SourceTriangleIds"));
            CollectionAssert.AreEqual(new[] { 0, 1, 1 }, Field<int[]>(input, "FaceOwners"));
            var owners = Field<Array>(input, "Owners"); var nodes = Field<Array>(input, "Nodes");
            int aNode = Field<int>(owners.GetValue(0), "NodeId"), bNode = Field<int>(owners.GetValue(1), "NodeId");
            Assert.That(aNode, Is.Not.EqualTo(bNode));
            Assert.That(Field<string>(nodes.GetValue(aNode), "RelativePath"), Does.Contain("a"));
            Assert.That(Field<string>(nodes.GetValue(bNode), "RelativePath"), Does.Contain("b"));
            Assert.That(Field<int>(nodes.GetValue(bNode), "ParentId"), Is.GreaterThan(aNode));
            Assert.That(Field<Matrix4x4>(owners.GetValue(1), "LocalToCapture").GetColumn(3).x, Is.EqualTo(10));
        }

        [Test]
        public void SkippedRendererLeavesNoOwnerOrFaceProvenanceAndDuplicateNamesStayDistinct()
        {
            var root = Node("root"); var bad = Geometry(root.transform, "same");
            bad.transform.localScale = Vector3.zero;
            var a = Geometry(root.transform, "same"); var b = Geometry(root.transform, "same");
            var source = Capture(root.transform, bad, a, b); var input = Input(source);
            var owners = Field<Array>(input, "Owners"); var nodes = Field<Array>(input, "Nodes");
            Assert.That(owners.Length, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] { 0, 0, 1, 1 }, Field<int[]>(input, "FaceOwners"));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, Field<int[]>(input, "SourceTriangleIds"));
            int aId = Field<int>(owners.GetValue(0), "NodeId"), bId = Field<int>(owners.GetValue(1), "NodeId");
            Assert.That(aId, Is.Not.EqualTo(bId));
            Assert.That(Field<string>(nodes.GetValue(aId), "RelativePath"), Is.Not.EqualTo(Field<string>(nodes.GetValue(bId), "RelativePath")));
        }

        [Test]
        public void PersistentPreparationCacheTracksNonRendererAncestorReparenting()
        {
            var root = Node("root"); var a = Node("a", root.transform); var b = Node("b", root.transform);
            var group = Node("group", a.transform); Geometry(group.transform);
            var settings = new RemeshSettings { sourceShape = RemeshShape.StructureProxy };
            var algorithm = typeof(StructureProxySettings).GetField("Algorithm");
            Assert.That(algorithm, Is.Not.Null);
            algorithm.SetValue(settings.structureProxy, Enum.ToObject(algorithm.FieldType, 1));
            string before = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, root);
            var legacy = new RemeshSettings { sourceShape = RemeshShape.Hull };
            string oldLegacy = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, legacy, root);
            group.transform.SetParent(b.transform, true);
            Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, root), Is.Not.EqualTo(before));
            Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, legacy, root), Is.EqualTo(oldLegacy));
        }

        [Test]
        public void SharedMeshesAndIdenticalCopiesKeepGeometryIdentitySeparateFromInstanceTransforms()
        {
            var root = Node("root"); var a = Geometry(root.transform, "a");
            var b = Geometry(root.transform, "b"); var c = Geometry(root.transform, "c");
            b.GetComponent<MeshFilter>().sharedMesh = a.GetComponent<MeshFilter>().sharedMesh;
            b.transform.localPosition = new Vector3(100, 20, -30);
            b.transform.localRotation = Quaternion.Euler(10, 35, 5);
            b.transform.localScale = new Vector3(-2, 3, .5f);
            var source = Capture(root.transform, a, b, c);
            var owners = Field<Array>(Input(source), "Owners");
            string signature = Field<string>(owners.GetValue(0), "GeometrySignature");
            Assert.That(signature, Is.Not.Null.And.Not.Empty);
            Assert.That(Field<string>(owners.GetValue(1), "SourceMeshId"), Is.EqualTo(Field<string>(owners.GetValue(0), "SourceMeshId")));
            Assert.That(Field<string>(owners.GetValue(2), "SourceMeshId"), Is.Not.EqualTo(Field<string>(owners.GetValue(0), "SourceMeshId")));
            Assert.That(Field<string>(owners.GetValue(1), "GeometrySignature"), Is.EqualTo(signature));
            Assert.That(Field<string>(owners.GetValue(2), "GeometrySignature"), Is.EqualTo(signature));
            Assert.That(Field<Matrix4x4>(owners.GetValue(1), "LocalToCapture"), Is.Not.EqualTo(Field<Matrix4x4>(owners.GetValue(0), "LocalToCapture")));
            var copied = source.InSpace(Matrix4x4.Translate(Vector3.one), source.diagonal);
            Assert.That(Field<string>(Field<Array>(Input(copied), "Owners").GetValue(1), "GeometrySignature"), Is.EqualTo(signature));
            var mesh = c.GetComponent<MeshFilter>().sharedMesh; var vertices = mesh.vertices; vertices[1].x = .02f; mesh.vertices = vertices;
            var changed = Capture(root.transform, c);
            Assert.That(Field<string>(Field<Array>(Input(changed), "Owners").GetValue(0), "GeometrySignature"), Is.Not.EqualTo(signature));
        }

        [Test]
        public void PerOwnerOriginalTriangleIdsSurviveDifferentFiltersAndCombining()
        {
            var root = Node("root"); var a = Capture(root.transform, Geometry(root.transform, "a"));
            var b = Capture(root.transform, Geometry(root.transform, "b"));
            a.FilterSmallParts(.1f, 0, 32, out _, out _);
            var combined = RemeshSource.Combine(new[] { (a, Matrix4x4.identity), (b, Matrix4x4.identity) }, Vector3.up);
            CollectionAssert.AreEqual(new[] { 1, 0, 1 }, Field<int[]>(Input(combined), "FaceLocalTriangleIds"));
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Field<int[]>(Input(combined), "SourceTriangleIds"));
            CollectionAssert.AreEqual(new[] { 1 }, Field<int[]>(Input(a), "FaceLocalTriangleIds"));
        }

        [Test]
        public void PersistentSourceCacheDetectsMeshReassignmentAndSameBoundsGeometryChanges()
        {
            var root = Node("root"); var renderer = Geometry(root.transform); var filter = renderer.GetComponent<MeshFilter>();
            var settings = new RemeshSettings { sourceShape = RemeshShape.StructureProxy };
            settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
            string original = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, root);
            var replacement = Object.Instantiate(filter.sharedMesh); allocated.Add(replacement); filter.sharedMesh = replacement;
            string reassigned = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, root);
            Assert.That(reassigned, Is.Not.EqualTo(original));
            var bounds = replacement.bounds; var positions = replacement.vertices;
            positions[1].x = .02f; replacement.vertices = positions;
            Assert.That(replacement.bounds, Is.EqualTo(bounds), "Fixture must not rely on changed bounds to invalidate.");
            Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, root), Is.Not.EqualTo(reassigned));
        }
    }
}
