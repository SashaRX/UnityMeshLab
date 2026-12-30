using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // A Vertex AO bake of many meshes goes in parts split in space, each with the occluders near its own meshes,
    // so a scene-sized selection is not refused for gathering every occluder around every target at once.
    public sealed class VertexAOPartsTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        static readonly System.Type Tool = typeof(VertexColorBakingTool);
        static readonly System.Type Batch = Tool.GetNestedType("LodBakeBatch", BindingFlags.NonPublic);
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned)
                if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        List<MeshEntry> CubesInARow(int count, float spacing)
        {
            var root = new GameObject("AoPartsRoot");
            owned.Add(root);
            var entries = new List<MeshEntry>();
            for (int i = 0; i < count; i++)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(root.transform, false);
                cube.transform.localPosition = new Vector3(i * spacing, 0f, 0f);
                var filter = cube.GetComponent<MeshFilter>();
                entries.Add(new MeshEntry
                {
                    lodIndex = 0, renderer = cube.GetComponent<MeshRenderer>(), meshFilter = filter,
                    originalMesh = filter.sharedMesh, fbxMesh = filter.sharedMesh, include = true
                });
            }
            return entries;
        }

        static IList Build(List<MeshEntry> entries, VertexAOSettings settings)
        {
            var batches = NewList();
            var building = (IEnumerator)Tool.GetMethod("LodBatchSteps", Private).Invoke(new VertexColorBakingTool(), new object[] { entries, settings, batches });
            while (building.MoveNext()) Assert.LessOrEqual((float)building.Current, 1f);
            return batches;
        }

        static IList NewList() => (IList)System.Activator.CreateInstance(typeof(List<>).MakeGenericType(Batch));

        static T Field<T>(object batch, string name) => (T)Batch.GetField(name).GetValue(batch);

        static List<(Mesh mesh, Matrix4x4 transform)> Targets(object batch) => Field<List<(Mesh, Matrix4x4)>>(batch, "targetMeshes");
        static List<(Mesh mesh, Matrix4x4 transform)> Occluders(object batch) => Field<List<(Mesh, Matrix4x4)>>(batch, "occluderMeshes");

        static bool Valid(IList batches)
        {
            var list = NewList();
            foreach (var b in batches) list.Add(b);
            var args = new object[] { list, null };
            return (bool)Tool.GetMethod("TryValidateBakeWorkload", PrivateStatic).Invoke(null, args);
        }

        [Test]
        public void ManyTargetsAreBakedInPartsThatEachTakeOnlyTheirNeighbours()
        {
            var entries = CubesInARow(300, 1.5f);
            var settings = new VertexAOSettings { occluderMode = VertexAOOccluderMode.SameRootNearby, occluderRadiusMultiplier = 1f, maxRadius = 10f };
            var batches = Build(entries, settings);

            Assert.Greater(batches.Count, 1, "300 targets go in parts");
            int targets = 0;
            foreach (var batch in batches)
            {
                Assert.LessOrEqual(Targets(batch).Count, 128);
                targets += Targets(batch).Count;
                // A cube reaches its radius (0.87 m) beyond its bounds: the next cube, 0.5 m away, and not the one after.
                Assert.LessOrEqual(Occluders(batch).Count, 2, "only the cubes beside the part's ends occlude it");
                Assert.AreEqual(Field<int>(batch, "partCount"), batches.Count);
                Assert.AreEqual(-0.5f, Field<float>(batch, "groundBaseY"), 1e-4f, "every part stands on the LOD's ground");
            }
            Assert.AreEqual(300, targets, "every target is baked once");
            Assert.IsTrue(Valid(batches), "the parts fit the safety limits");
        }

        [Test]
        public void InSelfOnlyEveryOtherTargetStillOccludesAPart()
        {
            var entries = CubesInARow(300, 1.5f);
            var settings = new VertexAOSettings { occluderMode = VertexAOOccluderMode.SelfOnly, maxRadius = 0f };
            var batches = Build(entries, settings);

            Assert.Greater(batches.Count, 1);
            foreach (var batch in batches)
                Assert.AreEqual(300, Targets(batch).Count + Occluders(batch).Count, "with no ray limit the whole LOD occludes each part");
        }

        [Test]
        public void MaxRadiusBoundsTheOccluders()
        {
            var entries = CubesInARow(20, 1.5f);
            // A reach of 8 cube radii, but rays of 1 m: only the cube beside each end can be hit.
            var settings = new VertexAOSettings { occluderMode = VertexAOOccluderMode.SameRootNearby, occluderRadiusMultiplier = 8f, maxRadius = 1f };
            var target = entries[10];
            var batches = Build(new List<MeshEntry> { target }, settings);

            Assert.AreEqual(1, batches.Count);
            Assert.AreEqual(1, Field<int>(batches[0], "partCount"));
            Assert.IsTrue(float.IsNaN(Field<float>(batches[0], "groundBaseY")), "one part bakes on its own ground, as before");
            Assert.AreEqual(2, Occluders(batches[0]).Count);
        }

        [Test]
        public void ASingleTargetOverTheLimitKeepsItsNearestOccluders()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            owned.Add(cube);
            var mesh = cube.GetComponent<MeshFilter>().sharedMesh;
            var batch = System.Activator.CreateInstance(Batch, true);
            Targets(batch).Add((mesh, Matrix4x4.identity));
            var add = Batch.GetMethod("AddOccluder");
            for (int i = 3000; i >= 1; i--)
                add.Invoke(batch, new object[] { mesh, Matrix4x4.Translate(new Vector3(i * 2f, 0f, 0f)), false });

            Tool.GetMethod("KeepNearestOccluders", PrivateStatic).Invoke(null, new[] { batch });

            var kept = Occluders(batch);
            Assert.AreEqual(2047, kept.Count, "as many as fit beside the target");
            Assert.AreEqual(2047, Field<int>(batch, "renderableOccluderCount"));
            float farthest = kept.Max(o => o.transform.GetColumn(3).x);
            Assert.AreEqual(2047 * 2f, farthest, 1e-3f, "the nearest are kept");
        }

        // The colours are the mesh's own: of the objects showing it only the last one's answer was ever kept.
        [Test]
        public void AMeshSeveralObjectsShowIsBakedOnceWithTheSameAnswer()
        {
            var entries = CubesInARow(3, 1.2f);
            // A mesh of its own between them, and the last of the three stands lower: the ground and the offsets are the whole row's.
            var middle = Object.Instantiate(entries[1].originalMesh);
            owned.Add(middle);
            entries[1].meshFilter.sharedMesh = entries[1].originalMesh = entries[1].fbxMesh = middle;
            entries[0].renderer.transform.localPosition = new Vector3(0f, -.4f, 0f);
            var shared = entries[2].originalMesh;
            var settings = new VertexAOSettings { sampleCount = 64, maxRadius = 5f };

            Dictionary<Mesh, float[]> Bake(IList batches)
            {
                Assert.AreEqual(1, batches.Count);
                var own = (VertexAOSettings)Tool.GetMethod("SettingsFor", PrivateStatic).Invoke(null, new[] { batches[0], settings });
                var bake = VertexAOBaker.CpuBake.Read(Targets(batches[0]), Occluders(batches[0]), own);
                try
                {
                    Assert.IsTrue(bake.Bake(() => false));
                    return bake.Raw();
                }
                finally { bake.Release(); }
            }
            var each = Bake(Build(entries, settings));
            var once = Build(entries, settings);
            Tool.GetMethod("BakeEachMeshOnce", PrivateStatic).Invoke(null, new object[] { once });

            CollectionAssert.AreEquivalent(new[] { middle, shared }, Targets(once[0]).Select(t => t.mesh));
            Assert.AreEqual(2.4f, Targets(once[0]).Single(t => t.mesh == shared).transform.GetColumn(3).x, 1e-4f, "The last one showing it stays");
            Assert.AreEqual(1, Occluders(once[0]).Count, "The other still darkens its neighbours");
            Assert.AreEqual(0, Field<int>(once[0], "renderableOccluderCount"), "It is no mesh found nearby");

            var answer = Bake(once);
            CollectionAssert.AreEquivalent(each.Keys, answer.Keys);
            foreach (var mesh in each.Keys)
            {
                Assert.AreEqual(each[mesh].Length, answer[mesh].Length);
                for (int v = 0; v < each[mesh].Length; v++) Assert.AreEqual(each[mesh][v], answer[mesh][v], 1e-5f);
            }
        }

        [Test]
        public void APartWhoseMeshesAreAllBakedInALaterOneGoes()
        {
            var entries = CubesInARow(300, 1.5f);
            var batches = Build(entries, new VertexAOSettings { occluderRadiusMultiplier = 1f, maxRadius = 10f });
            Assert.Greater(batches.Count, 1);
            Tool.GetMethod("BakeEachMeshOnce", PrivateStatic).Invoke(null, new object[] { batches });
            Assert.AreEqual(1, batches.Count, "One mesh, one part");
            Assert.AreEqual(1, Targets(batches[0]).Count);
            Assert.AreEqual(1, Field<int>(batches[0], "partCount"));
            Assert.AreEqual(-0.5f, Field<float>(batches[0], "groundBaseY"), 1e-4f, "on the LOD's ground, as before");
        }
    }
}
