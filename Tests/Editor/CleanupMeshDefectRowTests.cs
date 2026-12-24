using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // The defect rows of Cleanup's Mesh check table (CleanupTool.MeshDefects.cs), run as the
    // row buttons run them, on a mesh that has one defect for each row.
    public sealed class CleanupMeshDefectRowTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type CheckType = typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic);
        static readonly string[] Rows = Enum.GetNames(CheckType);
        readonly List<Object> owned = new List<Object>();
        CleanupTool tool;
        MeshEntry entry;
        Mesh mesh;
        GameObject go;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, Private).Invoke(tool, args);
        static object Check(string row) => Enum.Parse(CheckType, row);
        string State(string row) => Call("StateOf", Check(row)).ToString();
        bool HasIssues(string row) => (bool)Call("HasIssues", Check(row));
        bool OffersFix(string row) => (bool)Call("OffersFix", Check(row));
        void Run(string row, bool fix) => Call("RunMeshRow", Check(row), fix);
        string Status(string row) => (string)Call("StatusText", Check(row));

        [TearDown]
        public void TearDown()
        {
            tool?.OnDeactivate();
            foreach (var item in owned)
            {
                if (!item) continue;
                Undo.ClearUndo(item);
                Object.DestroyImmediate(item);
            }
            owned.Clear();
        }

        // A strip of three faces, the middle one turned over (open edges, flipped winding);
        // UV0 without area on the first face, a NaN in UV3, one normal twice too long, an
        // empty second submesh with its material slot, and a mirrored scale.
        void OpenDefectMesh()
        {
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
                new Vector3(1, 1, 0), new Vector3(2, 0, 0),
            };
            mesh = new Mesh { name = "CleanupDefectFixture", vertices = positions };
            owned.Add(mesh);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2, 1, 2, 3, 1, 4, 3 }, 0);
            mesh.SetTriangles(new int[0], 1);
            var normals = Enumerable.Repeat(Vector3.forward, positions.Length).ToArray();
            normals[3] = new Vector3(0, 0, 2);
            mesh.normals = normals;
            mesh.SetUVs(0, new List<Vector2> { Vector2.zero, Vector2.zero, Vector2.up, Vector2.one, Vector2.right });
            mesh.SetUVs(3, new List<Vector2> { Vector2.zero, Vector2.right, Vector2.up, Vector2.one, new Vector2(float.NaN, 0) });

            go = new GameObject("CleanupDefectFixture_LOD0");
            owned.Add(go);
            go.transform.localScale = new Vector3(-1, 1, 1);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            var a = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "A" };
            var b = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "B" };
            owned.Add(a); owned.Add(b);
            renderer.sharedMaterials = new[] { a, b };
            entry = new MeshEntry { renderer = renderer, meshFilter = filter, originalMesh = mesh, fbxMesh = mesh, lodIndex = 0 };
            var context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(entry);
            tool = new CleanupTool();
            tool.OnActivate(context, null);
        }

        [TestCase("NonFinite", false)]
        [TestCase("Normals", true)]
        [TestCase("Edges", false)]
        [TestCase("Winding", false)]
        [TestCase("UvArea", false)]
        [TestCase("EmptySubmeshes", true)]
        [TestCase("Placement", false)]
        public void CheckReadsOnlyItsRowAndOffersFixOnlyWhereOneIsSafe(string row, bool fixable)
        {
            OpenDefectMesh();
            var vertices = mesh.vertices;
            var normals = mesh.normals;
            int submeshes = mesh.subMeshCount;

            Run(row, false);

            Assert.AreEqual("Checked", State(row));
            Assert.IsTrue(HasIssues(row), Status(row));
            Assert.AreEqual(fixable, OffersFix(row));
            foreach (string other in Rows.Where(other => other != row))
                Assert.AreEqual("NotChecked", State(other), other);
            CollectionAssert.AreEqual(vertices, mesh.vertices, "Check changes nothing");
            CollectionAssert.AreEqual(normals, mesh.normals);
            Assert.AreEqual(submeshes, mesh.subMeshCount);
            Assert.AreSame(mesh, entry.meshFilter.sharedMesh);
        }

        [Test]
        public void StatusNamesWhatEachRowFound()
        {
            OpenDefectMesh();
            Call("ScanMesh");
            StringAssert.Contains("UV3", Status("NonFinite"));
            Assert.AreEqual("5 open", Status("Edges"));
            Assert.AreEqual("1 face", Status("Winding"));
            StringAssert.Contains("UV0", Status("UvArea"));
            Assert.AreEqual("1 object", Status("Placement"));
            Assert.IsFalse(HasIssues("BoneWeights"), "the fixture is not skinned");
        }

        // Beside Show and the button "712 open in 3 meshes" was cut to "712 open in 3 r".
        [Test]
        public void ARowSaysTheNumberAndItsTooltipInHowManyMeshes()
        {
            OpenDefectMesh();
            Call("ScanMesh");
            foreach (var check in new[] { CleanupTool.MeshCheck.Edges, CleanupTool.MeshCheck.Winding, CleanupTool.MeshCheck.Normals })
            {
                var row = tool.MeshRow(check);
                StringAssert.DoesNotContain(" in 1 mesh", row.Status);
                StringAssert.Contains(row.Status + " in 1 mesh. ", row.StatusTooltip);
            }
            var placement = tool.MeshRow(CleanupTool.MeshCheck.Placement);
            StringAssert.Contains("1 object. ", placement.StatusTooltip, "no Show, so the row says all of it");
        }

        [Test]
        public void NormalsFixScalesToUnitLengthAndMarksTheWeldRowStale()
        {
            OpenDefectMesh();
            Call("ScanMesh");
            Undo.IncrementCurrentGroup();
            Run("Normals", OffersFix("Normals"));
            var fixedMesh = entry.meshFilter.sharedMesh;
            Assert.That(fixedMesh.normals.All(n => Mathf.Abs(n.magnitude - 1f) < 1e-4f));
            Assert.IsFalse(HasIssues("Normals"));
            Assert.AreEqual("Checked", State("Normals"));
            Assert.AreEqual("Stale", State("Weld"), "the strict weld compares normals");
            Assert.AreEqual("Checked", State("Edges"), "a normal fix changes no edge");
        }

        [Test]
        public void EmptySubmeshFixDropsTheSubmeshAndItsMaterialSlot()
        {
            OpenDefectMesh();
            Run("EmptySubmeshes", false);
            var materialA = entry.renderer.sharedMaterials[0];
            Undo.IncrementCurrentGroup();
            Run("EmptySubmeshes", true);
            var fixedMesh = entry.meshFilter.sharedMesh;
            Assert.AreEqual(1, fixedMesh.subMeshCount);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 1, 2, 3, 1, 4, 3 }, fixedMesh.GetTriangles(0));
            CollectionAssert.AreEqual(new[] { materialA }, entry.renderer.sharedMaterials);
            Assert.IsFalse(HasIssues("EmptySubmeshes"));
        }

        [Test]
        public void AFaceFixMarksTheEdgeRowsStale()
        {
            OpenDefectMesh();
            Call("ScanMesh");
            Call("AfterMeshEdit", (object)ToChecks("Degenerate"));
            Assert.AreEqual("Checked", State("Edges"), "only the rows named are marked");
            var touches = (Array)typeof(CleanupTool).GetMethod("Touches", Private).Invoke(null, new[] { Check("Degenerate") });
            var names = touches.Cast<object>().Select(t => t.ToString()).ToList();
            CollectionAssert.IsSubsetOf(new[] { "Edges", "Winding", "UvArea", "EmptySubmeshes", "Normals" }, names);
        }

        [Test]
        public void BoneWeightsWithMoreThanFourInfluencesAreReportedWithoutAFix()
        {
            OpenDefectMesh();
            // Unity scales every vertex's weights to add up to 1 on any setter (MeshDefectsTests
            // covers weights that do not); five influences stay, and Unity's default skin quality drops one.
            var perVertex = Enumerable.Repeat((byte)1, mesh.vertexCount).ToArray();
            perVertex[2] = 5;
            var weights = new List<BoneWeight1>();
            for (int i = 0; i < mesh.vertexCount; i++)
            {
                if (i != 2) { weights.Add(new BoneWeight1 { boneIndex = 0, weight = 1f }); continue; }
                for (int b = 0; b < 5; b++) weights.Add(new BoneWeight1 { boneIndex = b, weight = .2f });
            }
            using (var counts = new Unity.Collections.NativeArray<byte>(perVertex, Unity.Collections.Allocator.Temp))
            using (var all = new Unity.Collections.NativeArray<BoneWeight1>(weights.ToArray(), Unity.Collections.Allocator.Temp))
                mesh.SetBoneWeights(counts, all);
            mesh.bindposes = Enumerable.Repeat(Matrix4x4.identity, 5).ToArray();
            Run("BoneWeights", false);
            Assert.IsTrue(HasIssues("BoneWeights"), "weights as read back: " +
                string.Join(" ", mesh.GetAllBoneWeights().Select(w => w.boneIndex + ":" + w.weight)));
            StringAssert.StartsWith("1 over 4", Status("BoneWeights"));
            Assert.IsFalse(OffersFix("BoneWeights"));
            Assert.AreEqual(UiState.Warning, Level("BoneWeights"), "more than four influences is an observation");
        }

        UiState Level(string row) => (UiState)Call("RowLevel", Check(row));

        [Test]
        public void OpenEdgesAndFacesCollapsedInUv0AloneAreObservations()
        {
            OpenDefectMesh();
            Call("ScanMesh");
            Assert.AreEqual(UiState.Warning, Level("Edges"), Status("Edges"));
            Assert.AreEqual(UiState.Warning, Level("UvArea"), Status("UvArea"));
            StringAssert.Contains("UV0 alone", Status("UvArea"));
            Assert.AreEqual(UiState.Error, Level("Winding"), "a face turned over is an error");
            Assert.AreEqual(UiState.Error, Level("NonFinite"));
            Assert.AreEqual(UiState.Warning, Level("EmptySubmeshes"));
        }

        [Test]
        public void FacesWithoutAreaInTheLightmapUvAreAnError()
        {
            OpenDefectMesh();
            mesh.SetUVs(1, new List<Vector2> { Vector2.zero, Vector2.right, Vector2.right * 2f, Vector2.one, Vector2.up });
            Run("UvArea", false);
            Assert.AreEqual(UiState.Error, Level("UvArea"), Status("UvArea"));
            StringAssert.StartsWith("1 face in the lightmap UV", Status("UvArea"));
        }

        [TestCase(0, 0, "OK")]
        [TestCase(1, 0, "1 error")]
        [TestCase(0, 2, "2 observations")]
        [TestCase(2, 1, "2 errors, 1 observation")]
        public void HeadersCountErrorsAndObservationsApart(int errors, int observations, string expected)
            => Assert.AreEqual(expected, typeof(CleanupTool).GetMethod("Counted", Private, null, new[] { typeof(int), typeof(int) }, null).Invoke(null, new object[] { errors, observations }));

        [Test]
        public void ShowDrawsTheFlippedFaceAndTheOpenEdges()
        {
            OpenDefectMesh();
            var read = typeof(CleanupTool).GetMethod("ReadShape", Private);
            FindingShape Shape(string row) => ((Func<CancellationToken, FindingShape>)read.Invoke(null, new[] { Check(row), mesh }))(CancellationToken.None);
            var flipped = Shape("Winding");
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, flipped.triangles);
            var edges = Shape("Edges");
            Assert.AreEqual(10, edges.edges.Count, "five open edges, two vertices each");
            var uv = Shape("UvArea");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, uv.triangles);
        }

        [Test]
        public void EmptySubmeshRemovalKeepsTheBaseVertexOfTheOthers()
        {
            var m = new Mesh { name = "BaseVertexFixture" };
            owned.Add(m);
            m.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.zero, Vector3.right, Vector3.up };
            m.subMeshCount = 2;
            m.SetIndices(new int[0], MeshTopology.Triangles, 0);
            m.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 1, false, 3);
            Assert.AreEqual(1, CleanupTool.RemoveEmptySubmeshes(m, null));
            Assert.AreEqual(1, m.subMeshCount);
            Assert.AreEqual(3u, m.GetBaseVertex(0));
            CollectionAssert.AreEqual(new[] { 3, 4, 5 }, m.GetIndices(0));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void OverflowMaterialsFollowTheLastSubmesh(bool lastIsEmpty)
        {
            var m = new Mesh { name = "OverflowFixture", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up } };
            owned.Add(m);
            m.subMeshCount = 2;
            m.SetIndices(lastIsEmpty ? new[] { 0, 1, 2 } : new int[0], MeshTopology.Triangles, 0);
            m.SetIndices(lastIsEmpty ? new int[0] : new[] { 0, 1, 2 }, MeshTopology.Triangles, 1);
            var holder = new GameObject("OverflowFixture");
            owned.Add(holder);
            var renderer = holder.AddComponent<MeshRenderer>();
            var mats = new[] { "A", "B", "C" }.Select(n => new Material(Shader.Find("Hidden/InternalErrorShader")) { name = n }).ToArray();
            owned.AddRange(mats);
            renderer.sharedMaterials = mats;
            Assert.AreEqual(1, CleanupTool.RemoveEmptySubmeshes(m, renderer));
            var names = renderer.sharedMaterials.Select(x => x.name).ToArray();
            CollectionAssert.AreEqual(lastIsEmpty ? new[] { "A" } : new[] { "B", "C" }, names,
                "C drew over the last submesh: it goes with it, or stays with it");
        }

        static Array ToChecks(params string[] rows)
        {
            var checks = Array.CreateInstance(CheckType, rows.Length);
            for (int i = 0; i < rows.Length; i++) checks.SetValue(Check(rows[i]), i);
            return checks;
        }

        // Only meshes without bones are read (UvToolContext.MeshEntries): OK would promise a check nobody made.
        [Test]
        public void OnACharacterARowSaysThatNothingWasRead()
        {
            var body = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
            owned.Add(body);
            go = new GameObject("Soldier");
            owned.Add(go);
            var skin = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(go.transform, false);
            skin.sharedMesh = body;
            var lodGroup = go.AddComponent<LODGroup>();
            lodGroup.SetLODs(new[] { new LOD(.01f, new Renderer[] { skin }) });
            var ctx = new UvToolContext();
            ctx.Refresh(lodGroup);
            tool = new CleanupTool();
            tool.OnActivate(ctx, null);

            Run("BoneWeights", false);

            var row = tool.MeshRow(CleanupTool.MeshCheck.BoneWeights);
            Assert.AreEqual(UiState.Skipped, UiCheckRow.State(row));
            Assert.AreEqual("nothing read: skinned meshes", UiCheckRow.StatusText(row));

            skin.sharedMesh = null;
            ctx.Refresh(lodGroup);
            Assert.AreEqual("nothing read: empty levels", tool.NothingRead);
        }
    }
}
