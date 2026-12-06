using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class TransferQualityRegressionTests
    {
        // A lip whose UV0 covers every vertex of a narrow side and 31 of its 32 sampled face
        // centres, the last one in a hole of the lip 0.0004 from its edge: the mean squared
        // distance (5e-9) is under the 1e-8 tolerance, the worst (1.6e-7) is not. The lip
        // must not take the side; without the hole it does.
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void ALipWithAHoleUnderOneSampledCentreDoesNotTakeTheSide(bool hole, bool expected)
        {
            var uv = new List<Vector2>(); var faces = new List<int>();
            void Tri(Vector2 origin) { faces.Add(faces.Count); uv.Add(origin); uv.Add(origin + new Vector2(.003f, 0)); uv.Add(origin + new Vector2(0, .003f)); }
            Tri(new Vector2(10, 10));
            for (int i = 0; i < 31; ++i) Tri(new Vector2(20 + i, 20));
            var target = new UvShell { faceIndices = faces, vertexIndices = new HashSet<int>(Enumerable.Range(0, uv.Count)) };
            var triangles = Enumerable.Range(0, uv.Count).ToArray();
            var a = new List<Vector2>(); var b = new List<Vector2>(); var c = new List<Vector2>();
            List<int> Quad(float x0, float y0, float x1, float y1)
            {
                int first = a.Count;
                a.Add(new Vector2(x0, y0)); b.Add(new Vector2(x1, y0)); c.Add(new Vector2(x1, y1));
                a.Add(new Vector2(x0, y0)); b.Add(new Vector2(x1, y1)); c.Add(new Vector2(x0, y1));
                return new List<int> { first, first + 1 };
            }
            var winner = Quad(100, 100, 101, 101);
            // The first triangle's corners lie on two strips that leave its centre (10.001, 10.001) 0.0004 out.
            var lip = Quad(9.9f, 9.9f, 10.1f, 10.0006f).Concat(Quad(9.9f, 9.9f, 10.0006f, 10.1f)).Concat(Quad(19, 19, 60, 21)).ToList();
            if (!hole) lip.AddRange(Quad(9.9f, 9.9f, 10.1f, 10.1f));
            var method = typeof(GroupedShellTransfer).GetMethod("SampleInteriorUv0Distance", BindingFlags.Static | BindingFlags.NonPublic);
            float mean = (float)method.Invoke(null, new object[] { target, triangles, uv.ToArray(), lip, null, a.ToArray(), b.ToArray(), c.ToArray(), false });
            Assert.Less(mean, 1e-8f, "the case is one an average lets through");
            Assert.AreEqual(expected, GroupedShellTransfer.AlternativeAloneCoversUv0(target, triangles, uv.ToArray(),
                winner, null, lip, null, a.ToArray(), b.ToArray(), c.ToArray()));
        }

        // The test that a lip covers a narrow side's sampled interiors needs every sample
        // covered: an average lets one point in a hole of the lip's UV0 through.
        [Test]
        public void InteriorSamplingReportsTheWorstUncoveredPoint()
        {
            // Two target triangles; the donor covers the first and misses the second by 0.5 in U.
            var uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1),
                             new Vector2(1.5f, 0), new Vector2(2.5f, 0), new Vector2(1.5f, 1) };
            var target = new UvShell { faceIndices = new List<int> { 0, 1 } };
            var triangles = new[] { 0, 1, 2, 3, 4, 5 };
            var a = new[] { new Vector2(-1, -1) }; var b = new[] { new Vector2(2, -1) }; var c = new[] { new Vector2(-1, 2) };
            var method = typeof(GroupedShellTransfer).GetMethod("SampleInteriorUv0Distance", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "GroupedShellTransfer.SampleInteriorUv0Distance was renamed; update this test.");
            float Sample(bool worst) => (float)method.Invoke(null, new object[] { target, triangles, uv, new List<int> { 0 }, null, a, b, c, worst });
            float mean = Sample(false), worst = Sample(true);
            Assert.Greater(worst, 0f, "the second triangle's centre lies outside the donor");
            Assert.AreEqual(worst / 2f, mean, 1e-6f, "the mean halves it over two samples");
        }

        /// <summary>Recovers the full strip while retaining mirrored or moderately stretched anchors and atomic cancellation.</summary>
        [TestCase(false, 1f)] [TestCase(true, 1f)] [TestCase(false, .2f)]
        public void BoundaryBevelRecoveryRetainsTheHealthyFaceAndUnfoldsTheCompleteStrip(bool mirrored, float width)
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(1,1,.1f), new Vector3(0,2,.1f) };
            var indices = new[] { 0,1,2, 2,1,3, 2,3,4 };
            var original = new[] { Vector2.zero, Vector2.right, Vector2.up, new Vector2(.5f,.5f), Vector2.up };
            original = original.Select(p => new Vector2(p.x * width * (mirrored ? -1 : 1), p.y)).ToArray();
            var flat = original.SelectMany(p => new[] {p.x,p.y}).ToArray();
            var shell = UvShellExtractor.Extract(original, indices).Single();
            Assert.IsTrue(XatlasRepack.RecoverBoundaryBevel(shell, indices, positions, flat, default));
            CollectionAssert.AreEqual(original.Take(3).SelectMany(p => new[] {p.x,p.y}).ToArray(),flat.Take(6).ToArray());
            for (int f = 3; f < indices.Length; f += 3)
            {
                int a = indices[f], b = indices[f+1], c = indices[f+2];
                Assert.Less(ReverseUvTransfer.TriangleAnisotropy(positions[a],positions[b],positions[c],
                    new Vector2(flat[a*2],flat[a*2+1]),new Vector2(flat[b*2],flat[b*2+1]),new Vector2(flat[c*2],flat[c*2+1])),1.001);
            }
            using var cancelled = new System.Threading.CancellationTokenSource(); cancelled.Cancel();
            var snapshot = (float[])flat.Clone();
            Assert.Throws<System.OperationCanceledException>(() => XatlasRepack.RecoverBoundaryBevel(shell,indices,positions,flat,cancelled.Token));
            CollectionAssert.AreEqual(snapshot,flat);
        }

        /// <summary>Accepts valid closing faces independently of traversal order and refuses a distorted closure atomically.</summary>
        [TestCase(false, false)] [TestCase(true, false)] [TestCase(false, true)]
        public void BoundaryBevelRecoveryClosesWeldedQuads(bool reversed, bool distorted)
        {
            float height = distorted ? 10 : .1f;
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.right * 2,
                new Vector3(0, 1, height), new Vector3(1, 1, height),
                new Vector3(2, 1, distorted ? -height : height),
                new Vector3(0, -1, 0), new Vector3(1, -1, 0), new Vector3(2, -1, 0) };
            var uv = positions.Select(p => new Vector2(p.x, Mathf.Min(p.y, 0))).ToArray();
            var faces = new[] { new[] { 0, 6, 7 }, new[] { 0, 7, 1 }, new[] { 1, 7, 8 }, new[] { 1, 8, 2 },
                new[] { 0, 1, 4 }, new[] { 0, 4, 3 }, new[] { 1, 2, 5 }, new[] { 1, 5, 4 } };
            var indices = (reversed ? faces.Reverse() : faces).SelectMany(f => f).ToArray();
            var flat = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            var before = (float[])flat.Clone();
            var shell = UvShellExtractor.Extract(uv, indices).Single();
            Assert.AreEqual(!distorted, XatlasRepack.RecoverBoundaryBevel(shell, indices, positions, flat, default));
            if (distorted) CollectionAssert.AreEqual(before, flat);
            else
            {
                foreach (int v in new[] { 0, 1, 2, 6, 7, 8 })
                {
                    Assert.AreEqual(uv[v].x, flat[v * 2]);
                    Assert.AreEqual(uv[v].y, flat[v * 2 + 1]);
                }
                var candidate = shell.vertexIndices.ToDictionary(v => v, v => new Vector2(flat[v * 2], flat[v * 2 + 1]));
                var quality = TransferCandidateQuality.Measure(shell, indices, positions, candidate);
                Assert.Less(quality.worstAnisotropy, 1.001);
                Assert.AreEqual(0, quality.overlapPairs);
                Assert.IsTrue(quality.overlapScanComplete);
            }
        }

        /// <summary>Contact-producing and incomplete candidates leave every caller-owned UV untouched.</summary>
        [TestCase(false)] [TestCase(true)]
        public void BoundaryBevelRecoveryRefusesContactsAndIncompleteStrips(bool contact)
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(1, 1, .1f), new Vector3(1, 1, 0), new Vector3(.8f, 1, 0) };
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up,
                new Vector2(.5f, .5f), new Vector2(1, 1), new Vector2(.8f, 1) };
            var indices = contact ? new[] { 0, 1, 2, 2, 1, 3, 1, 4, 5 }
                : new[] { 0, 1, 2, 2, 1, 3, 3, 4, 5 };
            if (!contact) uv[4] = uv[5] = uv[3];
            var flat = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            var before = (float[])flat.Clone();
            var shell = UvShellExtractor.Extract(uv, indices).Single();
            Assert.IsFalse(XatlasRepack.RecoverBoundaryBevel(shell, indices, positions, flat, default));
            CollectionAssert.AreEqual(before, flat, "A refused candidate must never publish partial changes.");
        }

        /// <summary>Invalid original UV coordinates cause a refusal rather than a winding-sign exception.</summary>
        [TestCase(float.NaN)] [TestCase(float.PositiveInfinity)]
        public void BoundaryBevelRecoveryRefusesNonfiniteOriginalCoordinates(float invalid)
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, .1f) };
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up, new Vector2(invalid, .5f) };
            var indices = new[] { 0, 1, 2, 2, 1, 3 };
            var flat = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            var before = (float[])flat.Clone();
            var shell = new UvShell {
                faceIndices = new List<int> { 0, 1 },
                vertexIndices = new HashSet<int> { 0, 1, 2, 3 }
            };
            Assert.IsFalse(XatlasRepack.RecoverBoundaryBevel(shell, indices, positions, flat, default));
            CollectionAssert.AreEqual(before, flat);
        }

        /// <summary>Three incident faces cannot supply an unambiguous edge for unfolding.</summary>
        [Test]
        public void BoundaryBevelRecoveryRefusesANonmanifoldAnchor()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(1, 1, .1f), new Vector3(.2f, .2f, -.1f) };
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up,
                new Vector2(.5f, .5f), new Vector2(.2f, .2f) };
            var indices = new[] { 0, 1, 2, 2, 1, 3, 4, 1, 2 };
            var flat = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            var before = (float[])flat.Clone();
            var shell = UvShellExtractor.Extract(uv, indices).Single();
            Assert.IsFalse(XatlasRepack.RecoverBoundaryBevel(shell, indices, positions, flat, default));
            CollectionAssert.AreEqual(before, flat);
        }

        /// <summary>Checks exact source geometry and UV degeneracy through all symmetry modes using a disposable private-fixture copy.</summary>
        [Test]
        public void PrivateBevelSourcePreparationPreservesGeometry()
        {
            string fixture = System.Environment.GetEnvironmentVariable("MESHLAB_FBX_SEAM_FIXTURE");
            if (string.IsNullOrEmpty(fixture)) Assert.Ignore("Optional furniture fixture is not configured.");
            string folder = "Assets/MeshLabBevel_" + System.Guid.NewGuid().ToString("N");
            UnityEditor.AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            string path = folder + "/source.fbx";
            var problems = new List<string>();
            try
            {
                System.IO.File.WriteAllBytes(path, System.IO.File.ReadAllBytes(fixture));
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                var importer = (UnityEditor.ModelImporter)UnityEditor.AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = false;
                importer.weldVertices = false; importer.SaveAndReimport();
                foreach (var mode in new[] { "off", "legacy", "adaptive" })
                foreach (var pair in TransferBenchmarkAssets.Pairs(new TransferBenchmarkAssets.Case {
                    asset = path, symmetry = mode, weldUv0 = true, preOptimize = true }))
                {
                    using var prepared = TransferBenchmarkAssets.Prepare(pair);
                    var before = GeometryCorners(pair.source);
                    var after = GeometryCorners(prepared.source);
                    bool changed = !before.SequenceEqual(after);
                    var quality = TransferUvQuality.Measure(prepared.source, prepared.source.uv2, Vector2.one, Matrix4x4.identity);
                    int collapsed = quality.faceAnisotropy.Count(v => v == float.MaxValue);
                    TestContext.WriteLine($"{pair.source.name} / {mode}: geometry changed={changed}, collapsed UV={collapsed}, degenerate geometry={quality.degenerateFaces - collapsed}, overlaps={quality.overlapPairs}, worst={quality.worstAnisotropy}");
                    if (changed) problems.Add(pair.source.name + " / " + mode + ": source geometry changed");
                    if (collapsed != 0 || quality.invalidFaces != 0) problems.Add(pair.source.name + " / " + mode + ": collapsed/invalid UV2");
                }
                Assert.IsEmpty(problems, string.Join("\n", problems));
            }
            finally { UnityEditor.AssetDatabase.DeleteAsset(folder); }
        }

        /// <summary>Canonicalizes oriented geometry triangles without losing duplicate faces or Float32 coordinate bits.</summary>
        static string[] GeometryCorners(Mesh mesh)
        {
            var positions = mesh.vertices;
            var corners = mesh.triangles.Select(v => positions[v]).Select(p =>
                System.BitConverter.SingleToInt32Bits(p.x) + ":" +
                System.BitConverter.SingleToInt32Bits(p.y) + ":" +
                System.BitConverter.SingleToInt32Bits(p.z)).ToArray();
            return Enumerable.Range(0, corners.Length / 3).Select(f => {
                var triangle = corners.Skip(f * 3).Take(3).ToArray();
                return Enumerable.Range(0, 3).Select(k => string.Join("/", triangle.Skip(k).Concat(triangle.Take(k))))
                    .OrderBy(s => s, System.StringComparer.Ordinal).First();
            }).OrderBy(s => s, System.StringComparer.Ordinal).ToArray();
        }

        /// <summary>Verifies that asynchronous forward-transfer CPU work executes outside the editor thread and always closes its progress scope.</summary>
        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ForwardCpuWorkRunsOffTheEditorThread()
        {
            int editorThread=System.Threading.Thread.CurrentThread.ManagedThreadId;
            UvProgress.Begin("Forward CPU worker regression",cancelable:true);
            try
            {
                var task=ReverseUvTransfer.RunForwardCpuWork(_=>System.Threading.Thread.CurrentThread.ManagedThreadId,true,default);
                while(!task.IsCompleted) yield return null;
                Assert.AreNotEqual(editorThread,task.GetAwaiter().GetResult());
            }
            finally {UvProgress.End();}
        }

        [TestCase(false)] [TestCase(true)]
        public void CancelledForwardCpuWorkDoesNotTouchOwnedData(bool useAsync)
        {
            using var cancellation=new System.Threading.CancellationTokenSource();cancellation.Cancel();bool touched=false;
            var task=ReverseUvTransfer.RunForwardCpuWork(_=>{touched=true;return 1;},useAsync,cancellation.Token);
            Assert.Catch<System.OperationCanceledException>(()=>task.GetAwaiter().GetResult());
            Assert.IsFalse(touched);
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ForwardCancellationWaitsForTheWorkerToReleaseItsData()
        {
            using var cancellation=new System.Threading.CancellationTokenSource();
            using var entered=new System.Threading.ManualResetEventSlim();
            using var release=new System.Threading.ManualResetEventSlim();
            bool exited=false;
            UvProgress.Begin("Forward worker ownership regression",cancelable:true);
            try
            {
                var pending=ReverseUvTransfer.RunForwardCpuWork(token=>
                {
                    entered.Set();
                    token.WaitHandle.WaitOne(5000);
                    release.Wait(5000);
                    exited=true;
                    token.ThrowIfCancellationRequested();
                    return 1;
                },true,cancellation.Token);
                while(!entered.IsSet && !pending.IsCompleted) yield return null;
                cancellation.Cancel();
                // Give the editor continuation several worker-poll intervals
                // while the worker still owns its data and cannot exit.
                double observeUntil=UnityEditor.EditorApplication.timeSinceStartup+.25;
                while(UnityEditor.EditorApplication.timeSinceStartup<observeUntil && !pending.IsCompleted) yield return null;
                bool returnedBeforeRelease=pending.IsCompleted;
                release.Set();
                while(!pending.IsCompleted || !exited) yield return null;
                Assert.Catch<System.OperationCanceledException>(()=>pending.GetAwaiter().GetResult());
                Assert.IsFalse(returnedBeforeRelease,"The owner must keep its data until the cancelled worker exits.");
                Assert.IsTrue(exited);
            }
            finally {release.Set();cancellation.Cancel();UvProgress.End();}
        }

        [TestCase(false,false)] [TestCase(true,false)] [TestCase(false,true)]
        public void PartialForwardRecoveryKeepsSharedPointsButRespectsRealSeams(bool donorSeam,bool existingSeam)
        {
            var positions=new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.zero,Vector3.up,new Vector3(-1,0,0)};
            var legacy=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.up,Vector2.left};
            if(existingSeam) {legacy[3]+=Vector2.one*10;legacy[4]+=Vector2.one*10;}
            var uv=(Vector2[])legacy.Clone();for(int i=0;i<3;++i) uv[i]+=Vector2.one*(donorSeam?2:.005f);
            var sources=new[] {0,0,0,donorSeam?1:0,donorSeam?1:0,donorSeam?1:0};
            ReverseUvTransfer.KeepForwardContinuity(positions,legacy,
                new[] {true,true},new HashSet<int> {0},uv,sources,.01f,Matrix4x4.identity);
            if(donorSeam || existingSeam) Assert.Greater(Vector2.Distance(uv[0],uv[3]),1);
            else {Assert.AreEqual(legacy[0],uv[0]);Assert.AreEqual(uv[0],uv[3]);Assert.AreEqual(uv[2],uv[4]);}
            Assert.AreEqual(legacy[3],uv[3]);Assert.AreEqual(legacy[4],uv[4]);
        }

        [Test]
        public void CompatibleProjectedCornersShareOneValueWithinTheTexelBand()
        {
            var positions=new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.zero,Vector3.up,new Vector3(-1,0,0)};
            var legacy=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.up,Vector2.left};
            var uv=System.Array.ConvertAll(legacy,p=>p+Vector2.one);uv[3]+=Vector2.one*.001f;uv[4]+=Vector2.one*.001f;
            var sources=new int[6];
            ReverseUvTransfer.KeepForwardContinuity(positions,legacy,
                new[] {true,true},new HashSet<int> {0,1},uv,sources,.01f,Matrix4x4.identity);
            Assert.AreEqual(Vector2.one,uv[0]);Assert.AreEqual(uv[0],uv[3]);Assert.AreEqual(uv[2],uv[4]);
        }

        [Test]
        public void ContinuityDoesNotForceIncompatibleSamplesBackToLegacyUvs()
        {
            var positions=new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.zero,Vector3.up,Vector3.left};
            var legacy=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.up,Vector2.left};
            var uv=(Vector2[])legacy.Clone();for(int i=0;i<3;++i) uv[i]+=Vector2.one*2;
            var before=(Vector2[])uv.Clone();
            ReverseUvTransfer.KeepForwardContinuity(positions,legacy,new[] {true,true},
                new HashSet<int> {0},uv,new int[6],.01f,Matrix4x4.identity);
            CollectionAssert.AreEqual(before,uv,"A large mismatch needs a real recovery candidate, not a forced weld.");
        }

        [Test]
        public void ContinuityCannotCollapseASmallHealthyTriangle()
        {
            var positions=new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.zero,Vector3.up,Vector3.left};
            var legacy=new[] {Vector2.zero,Vector2.right*1e-6f,Vector2.up*1e-6f,
                Vector2.zero,Vector2.up*1e-6f,Vector2.left*1e-6f};
            var uv=(Vector2[])legacy.Clone();uv[3]=Vector2.one*5e-7f;
            var before=(Vector2[])uv.Clone();
            ReverseUvTransfer.KeepForwardContinuity(positions,legacy,new[] {true,true},new HashSet<int> {0},
                uv,new int[6],1e-6f,Matrix4x4.identity);
            CollectionAssert.AreEqual(before,uv);
        }

        [TestCase(false)] [TestCase(true)]
        public void ForwardContinuityCannotReflectAHealthyTriangle(bool mirrored)
        {
            float h=1f/1024;
            var shared=new Vector2(.5f,.5f-h);
            var legacy=new[] {shared,new Vector2(.625f,.375f),new Vector2(.375f,.375f),
                shared,new Vector2(.5f-h,.5f),new Vector2(.5f+h,.5f)};
            var uv=(Vector2[])legacy.Clone();uv[3]=new Vector2(.5f,.5f+h);
            if(mirrored)
                for(int i=0;i<uv.Length;++i) {legacy[i].x=1-legacy[i].x;uv[i].x=1-uv[i].x;}
            var positions=legacy.Select(p=>new Vector3(p.x,p.y,0)).ToArray();
            var before=(Vector2[])uv.Clone();
            ReverseUvTransfer.KeepForwardContinuity(positions,legacy,new[] {true,true},new HashSet<int> {1},
                uv,new int[6],.01f,Matrix4x4.identity);
            CollectionAssert.AreEqual(before,uv,"A reflected placement has unchanged stretch but must not be used to join the point.");
        }

        [TestCase(false)] [TestCase(true)]
        public void ForwardContinuityFinalAuditRefusesAReflectedFace(bool mirrored)
        {
            Assert.IsFalse(ContinuityOrientationTrial(mirrored,true));
        }

        [TestCase(false)] [TestCase(true)]
        public void ForwardContinuityFinalAuditKeepsExistingWinding(bool mirrored)
        {
            Assert.IsTrue(ContinuityOrientationTrial(mirrored,false));
        }

        static bool ContinuityOrientationTrial(bool mirrored,bool reflect)
        {
            float h=1f/1024;
            var before=new[] {new Vector2(.5f,.5f-h),new Vector2(.5f-h,.5f),new Vector2(.5f+h,.5f)};
            if(mirrored) for(int i=0;i<before.Length;++i) before[i].x=1-before[i].x;
            var after=(Vector2[])before.Clone();
            if(reflect) after[0].y=.5f+h;
            else for(int i=0;i<after.Length;++i) after[i]+=Vector2.one/8192;
            var surface=new ReverseUvTransfer.Surface {positions=before.Select(p=>new Vector3(p.x,p.y,0)).ToArray(),
                indices=new[] {0,1,2},faces=new[] {new ReverseUvTransfer.Face()}};
            var audit=typeof(ReverseUvTransfer).GetMethod("ForwardContinuityFits",BindingFlags.Static|BindingFlags.NonPublic);
            Assert.IsNotNull(audit);
            return (bool)audit.Invoke(null,new object[] {surface,new[] {1d},before,after,Matrix4x4.identity,
                System.Threading.CancellationToken.None});
        }

        [Test]
        public void OverlapAreaRetainsTheSameDefectWhenBothFacesAreSubdivided()
        {
            var source=new Mesh {vertices=new[] {Vector3.zero,Vector3.right,Vector3.up,
                Vector3.forward,new Vector3(1,0,1),new Vector3(0,1,1)},triangles=new[] {0,1,2,3,4,5},
                uv2=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.right,Vector2.up}};
            var refined=new Mesh {vertices=new[] {Vector3.zero,Vector3.right,Vector3.up,
                Vector3.forward,new Vector3(1,0,1),new Vector3(0,1,1),new Vector3(.5f,.5f,0),new Vector3(.5f,.5f,1)},
                triangles=new[] {0,1,6,0,6,2,3,4,7,3,7,5},
                uv2=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.right,Vector2.up,
                    Vector2.one*.5f,Vector2.one*.5f}};
            try {
                var before=TransferUvQuality.Measure(source,source.uv2,Vector2.one,Matrix4x4.identity);
                var after=TransferUvQuality.Measure(refined,refined.uv2,Vector2.one,Matrix4x4.identity);
                Assert.IsTrue(before.overlapScanComplete && after.overlapScanComplete);
                Assert.Greater(after.overlapPairs,before.overlapPairs);
                Assert.AreEqual(.5,before.overlapPairArea,1e-12);
                Assert.AreEqual(before.overlapPairArea,after.overlapPairArea,1e-12);
                var uv=refined.uv2;uv[3]*=.5f;uv[4]*=.5f;uv[5]*=.5f;uv[7]*=.5f;refined.uv2=uv;
                Assert.Less(TransferUvQuality.Measure(refined,uv,Vector2.one,Matrix4x4.identity).overlapPairArea,after.overlapPairArea);
            }
            finally {Object.DestroyImmediate(source);Object.DestroyImmediate(refined);}
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ForwardSeamRecoveryJudgesStretchInTheRenderedTargetFrame(bool projectedLayoutImproves)
        {
            var source = new Mesh { vertices = new[] { Vector3.zero, new Vector3(.5f, 0, 0), new Vector3(.5f, 1, 0), Vector3.up,
                new Vector3(.5f, 0, 0), Vector3.right, new Vector3(1, 1, 0), new Vector3(.5f, 1, 0) },
                triangles = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, Vector2.right, Vector2.one, Vector2.up } };
            var target = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up },
                triangles = new[] { 0,1,2, 0,2,3 }, uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up } };
            var frame = Matrix4x4.TRS(new Vector3(500, -200, 100), Quaternion.Euler(15, 30, 20), new Vector3(8, 1, 2));
            float width = projectedLayoutImproves ? .4f : .1f, height = projectedLayoutImproves ? .1f : .2f;
            source.uv2 = new[] { new Vector2(.05f, .05f), new Vector2(.05f + width, .05f), new Vector2(.05f + width, .05f + height), new Vector2(.05f, .05f + height),
                new Vector2(.55f, .05f), new Vector2(.55f + width, .05f), new Vector2(.55f + width, .05f + height), new Vector2(.55f, .05f + height) };
            var legacy = projectedLayoutImproves ? new[] { new Vector2(.05f, .05f), new Vector2(.25f, .05f), new Vector2(.25f, .25f), new Vector2(.05f, .25f) }
                : new[] { new Vector2(.05f, .05f), new Vector2(.85f, .05f), new Vector2(.85f, .15f), new Vector2(.05f, .15f) };
            var sourceBefore = TransferMeshSnapshot.Capture(source); var targetBefore = TransferMeshSnapshot.Capture(target);
            Mesh recovered = null;
            try {
                var before = TransferUvQuality.Measure(target, legacy, Vector2.one, frame);
                Assert.That(before.worstAnisotropy, Is.EqualTo(projectedLayoutImproves ? 8 : 1).Within(.001));
                recovered = ReverseUvTransfer.PrepareForwardSeams(source, target, legacy, new[] { 0,0,0,0 }, 128, out _, frame);
                if (projectedLayoutImproves) {
                    Assert.IsNotNull(recovered, "A locally stretched donor becomes isotropic at the renderer's scale");
                    Assert.Greater(recovered.triangles.Length, target.triangles.Length);
                    Assert.Less(TransferUvQuality.Measure(recovered, recovered.uv2, Vector2.one, frame).worstAnisotropy, 1.01);
                }
                else if (recovered) Assert.LessOrEqual(TransferUvQuality.Measure(recovered, recovered.uv2, Vector2.one, frame).worstAnisotropy, before.worstAnisotropy * 1.01);
                CollectionAssert.AreEqual(sourceBefore, TransferMeshSnapshot.Capture(source));
                CollectionAssert.AreEqual(targetBefore, TransferMeshSnapshot.Capture(target));
            }
            finally { if (recovered) Object.DestroyImmediate(recovered); Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void SharedForwardSeamPassesMatchIndependentPasses()
        {
            // Rendered-frame stretch and seam/corner cuts reach the incremental
            // passes and protected-face retries that share one projection prefix.
            long passes=0;int cases=0;
            void Compare(Mesh source,Mesh target,Vector2[] legacy,Matrix4x4? frame)
            {
                (Mesh mesh,int[] sources) Run(bool share,TransferPerformanceProfile profile)=>ReverseUvTransfer.PrepareForwardSeamsAsync(
                    source,target,legacy,new[] {0,0,0,0},128,false,targetLocalToWorld:frame,performance:profile,shareSeamPasses:share).GetAwaiter().GetResult();
                var profile=new TransferPerformanceProfile();
                var independent=Run(false,null);var shared=Run(true,profile);
                try
                {
                    Assert.AreEqual(independent.mesh==null,shared.mesh==null);
                    if(independent.mesh)
                        CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(independent.mesh),TransferMeshSnapshot.Capture(shared.mesh));
                    CollectionAssert.AreEqual(independent.sources,shared.sources);
                    long count=profile.samples.Where(s=>s.stage=="Forward seam passes").Sum(s=>s.count);
                    Assert.AreEqual(count==0?0:1,profile.samples.Where(s=>s.stage=="Projection initial faces").Sum(s=>s.count),
                        "All seam retries must reuse one completed initial projection.");
                    passes+=count;++cases;
                }
                finally {if(independent.mesh) Object.DestroyImmediate(independent.mesh);if(shared.mesh) Object.DestroyImmediate(shared.mesh);}
            }
            foreach(bool improves in new[] {false,true})
            {
                var source=new Mesh {vertices=new[] {Vector3.zero,new Vector3(.5f,0,0),new Vector3(.5f,1,0),Vector3.up,
                    new Vector3(.5f,0,0),Vector3.right,new Vector3(1,1,0),new Vector3(.5f,1,0)},triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7},
                    uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up,Vector2.zero,Vector2.right,Vector2.one,Vector2.up}};
                var target=new Mesh {vertices=new[] {Vector3.zero,Vector3.right,new Vector3(1,1,0),Vector3.up},
                    triangles=new[] {0,1,2,0,2,3},uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up}};
                float width=improves?.4f:.1f,height=improves?.1f:.2f;
                source.uv2=new[] {new Vector2(.05f,.05f),new Vector2(.05f+width,.05f),new Vector2(.05f+width,.05f+height),new Vector2(.05f,.05f+height),
                    new Vector2(.55f,.05f),new Vector2(.55f+width,.05f),new Vector2(.55f+width,.05f+height),new Vector2(.55f,.05f+height)};
                var legacy=improves?new[] {new Vector2(.05f,.05f),new Vector2(.25f,.05f),new Vector2(.25f,.25f),new Vector2(.05f,.25f)}
                    :new[] {new Vector2(.05f,.05f),new Vector2(.85f,.05f),new Vector2(.85f,.15f),new Vector2(.05f,.15f)};
                try {Compare(source,target,legacy,Matrix4x4.TRS(new Vector3(500,-200,100),Quaternion.Euler(15,30,20),new Vector3(8,1,2)));}
                finally {Object.DestroyImmediate(source);Object.DestroyImmediate(target);}
            }
            foreach(var (seamGap,nearCorner) in new[] {(0f,false),(.00000012f,false),(0f,true)})
            {
                var source=new Mesh {vertices=new[] {Vector3.zero,new Vector3(.5f,0,0),new Vector3(.5f,1,0),Vector3.up,
                    new Vector3(.5f+seamGap,0,0),Vector3.right,new Vector3(1,1,0),new Vector3(.5f+seamGap,1,0)},
                    triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7},
                    uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up,Vector2.zero,Vector2.right,Vector2.one,Vector2.up},
                    uv2=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.4f),new Vector2(.1f,.4f),
                        new Vector2(.6f,.1f),new Vector2(.75f,.1f),new Vector2(.75f,.4f),new Vector2(.6f,.4f)}};
                var target=new Mesh {vertices=new[] {nearCorner?new Vector3(.49999988f,0,0):Vector3.zero,Vector3.right,new Vector3(1,1,0),Vector3.up},
                    triangles=new[] {0,1,2,0,2,3},uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up}};
                var legacy=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.101f),new Vector2(.1f,.101f)};
                try {Compare(source,target,legacy,null);}
                finally {Object.DestroyImmediate(source);Object.DestroyImmediate(target);}
            }
            Assert.Greater(passes,cases,"At least one case must run more than one seam pass over a shared prefix.");
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator AsyncForwardSeamAuditsPreserveTheSynchronousResultAndInputs()
        {
            var source=new Mesh {vertices=new[] {Vector3.zero,new Vector3(.5f,0,0),new Vector3(.5f,1,0),Vector3.up,
                new Vector3(.5f,0,0),Vector3.right,new Vector3(1,1,0),new Vector3(.5f,1,0)},
                triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7},
                uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up,Vector2.zero,Vector2.right,Vector2.one,Vector2.up},
                uv2=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.4f),new Vector2(.1f,.4f),
                    new Vector2(.6f,.1f),new Vector2(.75f,.1f),new Vector2(.75f,.4f),new Vector2(.6f,.4f)}};
            var target=new Mesh {vertices=new[] {Vector3.zero,Vector3.right,new Vector3(1,1,0),Vector3.up},
                triangles=new[] {0,1,2,0,2,3},uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up}};
            var legacy=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.101f),new Vector2(.1f,.101f)};
            var sources=new int[4];
            var beforeSource=TransferMeshSnapshot.Capture(source);var beforeTarget=TransferMeshSnapshot.Capture(target);
            Mesh expected=null,actual=null;
            UvProgress.Begin("Forward asynchronous contact audit regression",cancelable:true);
            try
            {
                expected=ReverseUvTransfer.PrepareForwardSeams(source,target,legacy,sources,128,out var expectedSources);
                Assert.IsNotNull(expected,"The fixture must exercise a completed seam recovery.");
                var pending=ReverseUvTransfer.PrepareForwardSeamsAsync(source,target,legacy,sources,128,true);
                while(!pending.IsCompleted) yield return null;
                var result=pending.GetAwaiter().GetResult();actual=result.mesh;
                Assert.IsNotNull(actual);
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(expected),TransferMeshSnapshot.Capture(actual));
                CollectionAssert.AreEqual(expectedSources,result.sources);
                CollectionAssert.AreEqual(beforeSource,TransferMeshSnapshot.Capture(source));
                CollectionAssert.AreEqual(beforeTarget,TransferMeshSnapshot.Capture(target));
            }
            finally
            {
                UvProgress.End();
                if(expected) Object.DestroyImmediate(expected);if(actual) Object.DestroyImmediate(actual);
                Object.DestroyImmediate(source);Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void RepackRepairsLocalStretchHiddenByTheAreaAverage()
        {
            var mesh=new Mesh {vertices=new[] {Vector3.zero,new Vector3(10,0),new Vector3(10,1),new Vector3(0,.01f)},
                triangles=new[] {0,1,2,0,2,3},uv=new[] {Vector2.zero,new Vector2(10,0),new Vector2(10,1),new Vector2(0,.05f)}};
            try
            {
                var uv=mesh.uv; var flat=new float[uv.Length*2];
                for(int i=0;i<uv.Length;++i) {flat[i*2]=uv[i].x;flat[i*2+1]=uv[i].y;}
                var shells=UvShellExtractor.Extract(uv,mesh.triangles);
                Assert.Less(ShellQuality.ComputeL2Stretch(shells[0],mesh.triangles,mesh.vertices,flat),1.5);
                var before=TransferMeshSnapshot.Capture(mesh);
                var repair=typeof(XatlasRepack).GetMethod("ReparameterizeStretchedShells",BindingFlags.Static|BindingFlags.NonPublic);
                repair.Invoke(null,new object[] {RepackOptions.Default,shells,mesh.triangles,mesh.vertices,flat,
                    System.Threading.CancellationToken.None});
                var coordinates=new Dictionary<int,Vector2>();
                for(int i=0;i<uv.Length;++i) coordinates.Add(i,new Vector2(flat[i*2],flat[i*2+1]));
                var quality=TransferCandidateQuality.Measure(shells[0],mesh.triangles,mesh.vertices,coordinates);
                Assert.Less(quality.worstAnisotropy,1.01); Assert.AreEqual(0,quality.overlapPairs);
                CollectionAssert.AreEqual(before,TransferMeshSnapshot.Capture(mesh));
            }
            finally {Object.DestroyImmediate(mesh);}
        }

        [Test]
        public void PlanarRecoveryUsesGeometryAndRefusesAnUncoveredRegion()
        {
            var indices=new[] {0,1,2,0,2,3};
            var positions=new[] {Vector3.zero,Vector3.right,Vector3.one,Vector3.up};
            // Keep the source planar in XY; Vector3.one also has a Z component.
            positions[2]=new Vector3(1,1,0);
            var sourceUv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up};
            var source=UvShellExtractor.Extract(sourceUv,indices)[0];
            var target=UvShellExtractor.Extract(new[] {Vector2.zero,Vector2.right,Vector2.one*2,Vector2.up*7},indices)[0];
            var result=PlanarTransferRecovery.Project(target,indices,positions,source,indices,positions,sourceUv);
            Assert.IsNotNull(result);
            Assert.Less(TransferCandidateQuality.Measure(target,indices,positions,result).worstAnisotropy,1.001);
            var outside=(Vector3[])positions.Clone(); outside[2]=new Vector3(1.2f,1.2f,0);
            Assert.IsNull(PlanarTransferRecovery.Project(target,indices,outside,source,indices,positions,sourceUv));
            var missing=new UvShell {faceIndices=new List<int> {0},vertexIndices=new HashSet<int> {0,1,2}};
            Assert.IsNull(PlanarTransferRecovery.Project(target,indices,positions,missing,indices,positions,sourceUv));
        }

        [TestCase(0f,false)]
        [TestCase(.00000012f,false)]
        [TestCase(0f,true)]
        public void ForwardRecoveryKeepsValidSeamCutsAndRefusesUnsafeCornerCuts(float seamGap,bool nearCorner)
        {
            var source=new Mesh {vertices=new[] {Vector3.zero,new Vector3(.5f,0,0),new Vector3(.5f,1,0),Vector3.up,
                new Vector3(.5f+seamGap,0,0),Vector3.right,new Vector3(1,1,0),new Vector3(.5f+seamGap,1,0)},
                triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7}};
            var target=new Mesh {vertices=new[] {Vector3.zero,Vector3.right,new Vector3(1,1,0),Vector3.up},triangles=new[] {0,1,2,0,2,3},
                uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up}};
            Mesh recovered=null;
            try
            {
                if (nearCorner)
                {
                    var positions=target.vertices;positions[0]=new Vector3(.49999988f,0,0);target.vertices=positions;
                }
                source.uv=new[] {Vector2.zero,Vector2.right,Vector2.one,Vector2.up,Vector2.zero,Vector2.right,Vector2.one,Vector2.up};
                source.uv2=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.4f),new Vector2(.1f,.4f),
                    new Vector2(.6f,.1f),new Vector2(.75f,.1f),new Vector2(.75f,.4f),new Vector2(.6f,.4f)};
                var sourceBefore=TransferMeshSnapshot.Capture(source);var targetBefore=TransferMeshSnapshot.Capture(target);
                var legacy=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.101f),new Vector2(.1f,.101f)};
                recovered=ReverseUvTransfer.PrepareForwardSeams(source,target,legacy,new[] {0,0,0,0},128,out var sources);
                Assert.IsNotNull(recovered);
                if(nearCorner) Assert.AreEqual(target.triangles.Length,recovered.triangles.Length,"An inherited corner collapses under this cut; keep its complete triangles.");
                else Assert.Greater(recovered.triangles.Length,target.triangles.Length);
                Assert.AreEqual(recovered.vertexCount,sources.Length);
                var quality=TransferUvQuality.Measure(recovered,recovered.uv2,Vector2.one,Matrix4x4.identity);
                if(nearCorner)
                {
                    var previous=TransferUvQuality.Measure(target,legacy,Vector2.one,Matrix4x4.identity);
                    Assert.LessOrEqual(quality.worstAnisotropy,previous.worstAnisotropy);
                    for(int i=0;i<target.triangles.Length;++i)
                        Assert.AreEqual(target.vertices[target.triangles[i]],recovered.vertices[recovered.triangles[i]],"Refusing the cut must preserve the complete surface.");
                }
                else Assert.Less(quality.worstAnisotropy,1.01);
                Assert.AreEqual(0,quality.overlapPairs);Assert.AreEqual(0,quality.degenerateFaces);
                CollectionAssert.AreEqual(sourceBefore,TransferMeshSnapshot.Capture(source));
                CollectionAssert.AreEqual(targetBefore,TransferMeshSnapshot.Capture(target));
            }
            finally {if(recovered) Object.DestroyImmediate(recovered);Object.DestroyImmediate(source);Object.DestroyImmediate(target);}
        }

        [Test]
        public void PlanarRecoveryDoesNotCreateAContactWithAnotherTargetChart()
        {
            var quad=new[] {Vector3.zero,Vector3.right,new Vector3(1,1,0),Vector3.up};
            var positions=new Vector3[8];quad.CopyTo(positions,0);quad.CopyTo(positions,4);
            var sourceIndices=new[] {0,1,2,0,2,3};var indices=new[] {0,1,2,0,2,3,4,5,6,4,6,7};
            var uv=new[] {new Vector2(.1f,.1f),new Vector2(.4f,.1f),new Vector2(.4f,.101f),new Vector2(.1f,.101f),
                new Vector2(.1f,.2f),new Vector2(.4f,.2f),new Vector2(.4f,.5f),new Vector2(.1f,.5f)};
            var sourceUv=new[] {new Vector2(.1f,.1f),new Vector2(.4f,.1f),new Vector2(.4f,.4f),new Vector2(.1f,.4f)};
            var result=new GroupedShellTransfer.TransferResult {uv2=(Vector2[])uv.Clone(),targetShellToSourceShell=new[] {0,0},
                targetShellStatus=new GroupedShellTransfer.ShellStatus[2],faceToTargetShell=new[] {0,0,1,1}};
            int changed=PlanarTransferRecovery.Apply(result,UvShellExtractor.Extract(uv,indices),indices,positions,
                UvShellExtractor.Extract(sourceUv,sourceIndices),sourceIndices,quad,sourceUv,null);
            Assert.AreEqual(0,changed);CollectionAssert.AreEqual(uv,result.uv2);
        }

        [TestCase(-1f, 8)]
        [TestCase(1f, 6)]
        [TestCase(0f, 6)]
        public void UvEdgeWeldPreservesMirroredTangentSeams(float secondHandedness, int expectedVertices)
        {
            var mesh = new Mesh { name = "Adjacent charts with a tangent seam" };
            Mesh welded = null;
            try {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up,
                    Vector3.right, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0) };
                mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up,
                    Vector2.right, new Vector2(2, 0), new Vector2(2, 1), Vector2.one };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                mesh.RecalculateNormals();
                if (secondHandedness != 0) {
                    var tangents = new Vector4[8];
                    for (int i = 0; i < tangents.Length; ++i)
                        tangents[i] = new Vector4(1, 0, 0, i < 4 ? 1 : secondHandedness);
                    mesh.tangents = tangents;
                }
                welded = Uv0Analyzer.UvEdgeWeld(mesh);
                Assert.AreEqual(expectedVertices, welded.vertexCount);
                var originalTriangles = mesh.triangles;
                var weldedTriangles = welded.triangles;
                for (int i = 0; i < originalTriangles.Length; ++i) {
                    Assert.AreEqual(mesh.vertices[originalTriangles[i]], welded.vertices[weldedTriangles[i]]);
                    Assert.AreEqual(mesh.uv[originalTriangles[i]], welded.uv[weldedTriangles[i]]);
                    if (secondHandedness != 0)
                        Assert.AreEqual(mesh.tangents[originalTriangles[i]].w, welded.tangents[weldedTriangles[i]].w,
                            "Every triangle corner must keep its tangent handedness.");
                }
            }
            finally {
                if (welded != mesh) Object.DestroyImmediate(welded);
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(true, 14, 3)]
        [TestCase(false, 8, 1)]
        public void UvEdgeWeldKeepsTheSeamsOfAChartAsSmallAsItsGaps(bool relativeToEdges, int expectedVertices, int expectedShells)
        {
            // Univer_Interior_doors.007 (SM_Univer_A_Interior_Blocking): a square tube of four
            // walls, each on its own rectangle of one trim-sheet texel, 0.0004 of UV0 across. The
            // gaps between the walls' rectangles are under the 0.002 threshold but as wide as the
            // walls' edges: welded, the walls were one closed ring that packed folded flat (195%
            // atlas coverage). Held to a quarter of the edges, only the two walls 0.00005 apart join.
            var corners = new[] { new Vector3(-10.1289f, -7.8095f, 5.1446f), new Vector3(-13.9352f, -7.3725f, 2.9071f),
                new Vector3(-10.086f, -7.3725f, 5.1446f), new Vector3(-13.9781f, -7.8095f, 2.9071f),
                new Vector3(-10.002f, -7.8095f, 4.6402f), new Vector3(-13.9781f, -7.8095f, 2.3526f),
                new Vector3(-9.959f, -7.3725f, 4.6402f), new Vector3(-13.9352f, -7.3725f, 2.3526f) };
            int[][] walls = { new[] { 3, 0, 2, 1 }, new[] { 5, 7, 6, 4 }, new[] { 2, 6, 7, 1 }, new[] { 3, 5, 4, 0 } };
            Vector2[][] wallUvs = {
                new[] { new Vector2(0.993376f, 0.758866f), new Vector2(0.992999f, 0.758866f), new Vector2(0.992996f, 0.758829f), new Vector2(0.993372f, 0.758829f) },
                new[] { new Vector2(0.993385f, 0.758536f), new Vector2(0.993382f, 0.758573f), new Vector2(0.992996f, 0.758573f), new Vector2(0.992999f, 0.758536f) },
                new[] { new Vector2(0.993394f, 0.758494f), new Vector2(0.993382f, 0.758536f), new Vector2(0.992996f, 0.758531f), new Vector2(0.993018f, 0.758494f) },
                new[] { new Vector2(0.993372f, 0.758452f), new Vector2(0.993394f, 0.758489f), new Vector2(0.993008f, 0.758494f), new Vector2(0.992996f, 0.758452f) } };
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            for (int w = 0; w < walls.Length; ++w)
            {
                int first = vertices.Count;
                for (int c = 0; c < 4; ++c) { vertices.Add(corners[walls[w][c]]); uv.Add(wallUvs[w][c]); }
                triangles.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
            var mesh = new Mesh { name = "Trim tube", vertices = vertices.ToArray(), uv = uv.ToArray(), triangles = triangles.ToArray() };
            Mesh welded = null;
            try
            {
                welded = Uv0Analyzer.UvEdgeWeld(mesh, relativeToEdges: relativeToEdges);
                Assert.AreEqual(expectedVertices, welded.vertexCount);
                Assert.AreEqual(expectedShells, UvShellExtractor.Extract(welded.uv, welded.triangles).Count);
            }
            finally
            {
                if (welded != mesh) Object.DestroyImmediate(welded);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void UvEdgeWeldJoinsAGapOfNoiseAcrossALongEdge()
        {
            // Two quads on one edge, their UV0 0.0001 apart there along a UV edge 0.5 long.
            var mesh = new Mesh { name = "Near seam" };
            Mesh welded = null;
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up,
                    Vector3.right, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0) };
                mesh.uv = new[] { Vector2.zero, new Vector2(.5f, 0), new Vector2(.5f, .5f), new Vector2(0, .5f),
                    new Vector2(.5001f, 0), new Vector2(1, 0), new Vector2(1, .5f), new Vector2(.5001f, .5f) };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                welded = Uv0Analyzer.UvEdgeWeld(mesh);
                Assert.AreEqual(6, welded.vertexCount);
            }
            finally
            {
                if (welded != mesh) Object.DestroyImmediate(welded);
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(.6f, 0)]
        [TestCase(0f, 0)]
        [TestCase(-.2f, 1)]
        public void SharedSourceOverlapRequiresPositiveTriangleArea(float corner, int expected)
        {
            var uv = FragmentUvs(corner);
            var triangles = new[] { 0, 1, 2, 3, 4, 5 };
            var shells = UvShellExtractor.Extract(uv, triangles);
            Assert.AreEqual(expected, (int)GroupedShellTransfer.CompareShellUvOverlap(shells[0], shells[1], uv, triangles));
        }

        [Test]
        public void SharedSourceOverlapBudgetDoesNotCertifyFragmentsAsClean()
        {
            var uv = FragmentUvs(.6f);
            var triangles = new[] { 0, 1, 2, 3, 4, 5 };
            var shells = UvShellExtractor.Extract(uv, triangles);
            Assert.AreEqual(GroupedShellTransfer.ShellUvOverlap.Incomplete,
                GroupedShellTransfer.CompareShellUvOverlap(shells[0], shells[1], uv, triangles, comparisonBudget: 0));
        }

        static Vector2[] FragmentUvs(float corner) => new[] { Vector2.zero, Vector2.right, Vector2.up,
            Vector2.one, new Vector2(corner, 1), new Vector2(1, corner) };

        [TestCase(1f, 1f, 1)]   // both faces agree with the query: the near one
        [TestCase(1f, -1f, 0)]  // only the far face agrees: it is preferred
        [TestCase(-1f, -1f, 1)] // no face agrees: the nearest of any orientation
        public void SafetyNetScanOfASmallSourceFindsTheFaceItsBvhWould(float farNormalZ, float nearNormalZ, int expected)
        {
            // A source too small for a UV0 BVH (16 faces or fewer) is scanned instead.
            // Face 0 is 0.9 from the point, face 1 is 0.1 from it.
            var a = new[] { Vector2.zero, new Vector2(2, 0) };
            var b = new[] { Vector2.right, new Vector2(3, 0) };
            var c = new[] { Vector2.up, new Vector2(2, 1) };
            var normals = new[] { new Vector3(0, 0, farNormalZ), new Vector3(0, 0, nearNormalZ) };
            var faces = new List<int> { 0, 1 };
            var point = new Vector2(1.9f, .1f);
            var query = Vector3.forward;
            int scanned = GroupedShellTransfer.NearestSourceUv0Face(point, query, null, faces, normals, a, b, c,
                out float u, out float v, out float w);
            int indexed = GroupedShellTransfer.NearestSourceUv0Face(point, query, new TriangleBvh2D(a, b, c), faces, normals, a, b, c,
                out float bu, out float bv, out float bw);
            Assert.AreEqual(expected, scanned);
            Assert.AreEqual(indexed, scanned, "The scan agrees with the BVH.");
            Assert.AreEqual(bu, u, 1e-6f); Assert.AreEqual(bv, v, 1e-6f); Assert.AreEqual(bw, w, 1e-6f);
        }

        [Test]
        public void DisjointUvFragmentsWithIntersectingBoundsKeepTheirSharedSource()
        {
            var source = new Mesh { name = "Shared square chart" };
            var target = new Mesh { name = "Disjoint triangular fragments" };
            try {
                // Another physical surface has the same authored UV0. This prevents
                // pre-merging the fragments and exercises shared-source dedup itself.
                source.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up,
                    Vector3.forward, new Vector3(1, 0, 1), Vector3.one, new Vector3(0, 1, 1) };
                source.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up,
                    Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                source.uv2 = new[] { new Vector2(.1f, .1f), new Vector2(.45f, .1f),
                    new Vector2(.45f, .45f), new Vector2(.1f, .45f), new Vector2(.55f, .55f), new Vector2(.9f, .55f),
                    new Vector2(.9f, .9f), new Vector2(.55f, .9f) };
                source.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 }; source.RecalculateNormals();
                var uv = FragmentUvs(.6f);
                var vertices = new Vector3[uv.Length];
                for (int i = 0; i < uv.Length; i++) vertices[i] = new Vector3(uv[i].x, uv[i].y, 0);
                target.vertices = vertices; target.uv = uv;
                target.triangles = new[] { 0, 1, 2, 3, 4, 5 }; target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source);
                Assert.AreEqual(2, result.shellsMatched);
                Assert.AreEqual(0, result.dedupConflicts, "Disjoint UV triangles are not a shared-source conflict.");
                Assert.AreEqual(0, result.shellsMerged, "Disjoint fragments must not be evicted or forced into a merged fallback.");
                CollectionAssert.AreEqual(new[] { 0, 0 }, result.targetShellToSourceShell);
                for (int i = 0; i < uv.Length; i++)
                    Assert.That(Vector2.Distance(uv[i] * .35f + Vector2.one * .1f, result.uv2[i]), Is.LessThan(1e-5));
                Assert.AreEqual(0, UvAtlasDiagnostics.Measure(new RemeshNative.Geometry
                    { uv = result.uv2, indices = target.triangles, charts = new int[target.vertexCount] },
                    System.Threading.CancellationToken.None).pairs);
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void ASmallMergedShellTheConstrainedPassCollapsesTakesTheSourceItsUv0LiesOn()
        {
            var source = new Mesh { name = "Two charts far apart in 3D" };
            var target = new Mesh { name = "Quad on the first chart with the second chart's UV0" };
            try {
                // Constrained to the chart it lies on in 3D, every corner clamps to one UV0 edge
                // of that chart, and the reject gate would leave the quad at (0,0).
                var quad = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
                var uv0 = new[] { Vector2.zero, new Vector2(.1f, 0), new Vector2(.1f, .1f), new Vector2(0, .1f) };
                var shifted = uv0.Select(uv => uv + new Vector2(.15f, 0)).ToArray();
                source.vertices = quad.Concat(quad.Select(p => p + Vector3.forward * 5)).ToArray();
                source.uv = uv0.Concat(shifted).ToArray();
                source.uv2 = uv0.Select(uv => uv * 3 + Vector2.one * .1f)
                    .Concat(uv0.Select(uv => uv * 3 + Vector2.one * .6f)).ToArray();
                source.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 }; source.RecalculateNormals();
                target.vertices = quad; target.uv = shifted;
                target.triangles = new[] { 0, 1, 2, 0, 2, 3 }; target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                Assert.AreNotEqual(GroupedShellTransfer.ShellStatus.Rejected, result.targetShellStatus[0]);
                Assert.AreEqual(4, result.verticesTransferred);
                Assert.AreEqual(1, result.targetShellToSourceShell[0], "The shell records the source its UV2 came from.");
                for (int i = 0; i < uv0.Length; i++)
                    Assert.That(Vector2.Distance(uv0[i] * 3 + Vector2.one * .6f, result.uv2[i]), Is.LessThan(1e-4f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        // A control point outside every polygon imports as a vertex no face uses. On the source
        // it must not widen the distance tolerances; on the target it is not a miss.
        [Test]
        public void AVertexNoFaceUsesNeitherScalesTheSourceNorCountsAsAMiss()
        {
            var source = new Mesh { name = "Chart" };
            var target = new Mesh { name = "Strip" };
            var looseSource = new Mesh { name = "Chart with a far point" };
            var looseTarget = new Mesh { name = "Strip with a far point" };
            try {
                ChartAndStripReachingPastIt(source, target);
                WithAFarPoint(source, looseSource);
                WithAFarPoint(target, looseTarget);
                var plain = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                var loose = GroupedShellTransfer.Transfer(looseTarget, looseSource, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                Assert.AreEqual(target.vertexCount, plain.verticesTotal);
                Assert.AreEqual(target.vertexCount, loose.verticesTotal, "the far target vertex is not a vertex to transfer");
                Assert.AreEqual(plain.verticesTransferred, loose.verticesTransferred);
                for (int i = 0; i < target.vertexCount; i++)
                    Assert.AreEqual(plain.uv2[i], loose.uv2[i], $"vertex {i}");
            }
            finally {
                Object.DestroyImmediate(source); Object.DestroyImmediate(target);
                Object.DestroyImmediate(looseSource); Object.DestroyImmediate(looseTarget);
            }
        }

        static void WithAFarPoint(Mesh mesh, Mesh copy)
        {
            copy.vertices = mesh.vertices.Append(new Vector3(500, -300, 200)).ToArray();
            copy.normals = mesh.normals.Append(Vector3.up).ToArray();
            copy.uv = mesh.uv.Append(new Vector2(.9f, .9f)).ToArray();
            if (mesh.uv2.Length > 0) copy.uv2 = mesh.uv2.Append(new Vector2(.95f, .95f)).ToArray();
            copy.triangles = mesh.triangles;
        }

        [Test]
        public void AShellReachingPastItsSourceKeepsTheUnclampedSimilarity()
        {
            var source = new Mesh { name = "Small chart" };
            var target = new Mesh { name = "Strip reaching past the chart" };
            try {
                var strip = ChartAndStripReachingPastIt(source, target);
                // Another mesh of the atlas lies clear of the strip.
                var neighbour = new[] { new Vector2(.7f, .1f), new Vector2(.8f, .1f), new Vector2(.7f, .3f) };
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, null, 512, 512, null,
                    UvTransferTolerance.BoundaryTexels, neighbour);
                for (int i = 0; i < strip.Length; i++)
                    Assert.That(Vector2.Distance(strip[i] * 3 + Vector2.one * .1f, result.uv2[i]), Is.LessThan(1e-4f));
                var tris = target.triangles;
                for (int f = 0; f < tris.Length / 3; f++) {
                    Vector2 a = result.uv2[tris[f * 3]], b = result.uv2[tris[f * 3 + 1]], c = result.uv2[tris[f * 3 + 2]];
                    Assert.That(Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)), Is.GreaterThan(1e-6f), $"face {f}");
                }
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void AShellReachingPastItsSourceKeepsOffAnotherMeshOfTheAtlas()
        {
            var source = new Mesh { name = "Small chart" };
            var target = new Mesh { name = "Strip reaching past the chart" };
            try {
                var strip = ChartAndStripReachingPastIt(source, target);
                // Another mesh of the atlas lies where the strip's right column would land.
                var neighbour = new[] { new Vector2(.45f, .15f), new Vector2(.6f, .15f), new Vector2(.45f, .35f) };
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, null, 512, 512, null,
                    UvTransferTolerance.BoundaryTexels, neighbour);
                foreach (int i in new[] { 2, 5 }) {
                    Assert.That(Vector2.Distance(strip[i] * 3 + Vector2.one * .1f, result.uv2[i]), Is.GreaterThan(1e-2f), $"vertex {i}");
                    Assert.That(result.uv2[i].x, Is.LessThan(.45f), $"vertex {i}");
                }
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void AShellReachingPastAReparameterizedSourceKeepsInterpolation()
        {
            var source = new Mesh { name = "Sheared chart" };
            var target = new Mesh { name = "Strip reaching past the chart" };
            try {
                // The chart's UV2 is a shear of its UV0, as a reparameterized chart is no
                // similarity of it: the similarity would turn the strip by about 9.5° and move
                // its top-left corner 0.025 off the chart's own UV2.
                var chart = new[] { Vector2.zero, new Vector2(.1f, 0), new Vector2(.1f, .1f), new Vector2(0, .1f) };
                source.vertices = chart.Select(uv => (Vector3)(uv * 10)).ToArray();
                source.uv = chart;
                source.uv2 = chart.Select(uv => new Vector2(uv.x * 3 + uv.y + .1f, uv.y * 3 + .1f)).ToArray();
                source.triangles = new[] { 0, 1, 2, 0, 2, 3 }; source.RecalculateNormals();
                var strip = new[] { new Vector2(.05f, 0), new Vector2(.12f, 0), new Vector2(.15f, 0),
                    new Vector2(.05f, .1f), new Vector2(.12f, .1f), new Vector2(.15f, .1f) };
                target.vertices = strip.Select(uv => (Vector3)(uv * 10)).ToArray();
                target.uv = strip;
                target.triangles = new[] { 0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4 }; target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                // Interpolation maps the strip's top-left corner by the chart's own UV2.
                Assert.That(Vector2.Distance(new Vector2(.35f, .4f), result.uv2[3]), Is.LessThan(1e-4f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void AShellReachingPastItsSourceKeepsInterpolationWhereTheSimilarityStretchesIt()
        {
            var source = new Mesh { name = "Small chart" };
            var target = new Mesh { name = "Strip reaching past the chart" };
            try {
                var strip = ChartAndStripReachingPastIt(source, target);
                // The right column lies 5 units further in 3D than its UV0 says: the similarity
                // would stretch the faces past the chart about 18:1, where the chart has none.
                var vertices = target.vertices;
                foreach (int i in new[] { 2, 5 }) vertices[i].x += 5;
                target.vertices = vertices; target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                foreach (int i in new[] { 2, 5 })
                    Assert.That(Vector2.Distance(strip[i] * 3 + Vector2.one * .1f, result.uv2[i]), Is.GreaterThan(1e-2f), $"vertex {i}");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void TheOverlapWithOtherShellsCountsTheirFacesAsPlaced()
        {
            // Two quads, separate in UV0; in UV2 the second lies over the right half of the first.
            var uv0 = new[] { Vector2.zero, new Vector2(.2f, 0), new Vector2(.2f, .2f), new Vector2(0, .2f),
                new Vector2(.5f, 0), new Vector2(.7f, 0), new Vector2(.7f, .2f), new Vector2(.5f, .2f) };
            var uv2 = new[] { Vector2.zero, new Vector2(.2f, 0), new Vector2(.2f, .2f), new Vector2(0, .2f),
                new Vector2(.1f, 0), new Vector2(.3f, 0), new Vector2(.3f, .2f), new Vector2(.1f, .2f) };
            var tris = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
            var shells = UvShellExtractor.Extract(uv0, tris);
            Assert.That(shells.Count, Is.EqualTo(2));
            var faceToShell = new int[tris.Length / 3];
            for (int s = 0; s < shells.Count; s++)
                foreach (int f in shells[s].faceIndices) faceToShell[f] = s;
            int first = faceToShell[0];
            var placed = shells[first].vertexIndices.ToDictionary(v => v, v => uv2[v]);
            Assert.That(GroupedShellTransfer.OtherShellPairs(shells[first], first, tris, uv2, faceToShell, placed), Is.GreaterThan(0));
            // The shell's own faces never count, and a layout clear of the other shell has no pairs.
            var clear = shells[first].vertexIndices.ToDictionary(v => v, v => uv2[v] + new Vector2(.5f, .5f));
            Assert.That(GroupedShellTransfer.OtherShellPairs(shells[first], first, tris, uv2, faceToShell, clear), Is.EqualTo(0));
        }

        // A square chart with UV2 = UV0 * 3 + 0.1 and a two-quad strip whose right column lies
        // beyond the chart's UV0 edge: interpolation presses it onto that edge, and clamping the
        // similarity presses it onto the chart's UV2 box. Returns the strip's UV0.
        static Vector2[] ChartAndStripReachingPastIt(Mesh source, Mesh target)
        {
            var chart = new[] { Vector2.zero, new Vector2(.1f, 0), new Vector2(.1f, .1f), new Vector2(0, .1f) };
            source.vertices = chart.Select(uv => (Vector3)(uv * 10)).ToArray();
            source.uv = chart;
            source.uv2 = chart.Select(uv => uv * 3 + Vector2.one * .1f).ToArray();
            source.triangles = new[] { 0, 1, 2, 0, 2, 3 }; source.RecalculateNormals();
            var strip = new[] { new Vector2(.05f, 0), new Vector2(.12f, 0), new Vector2(.15f, 0),
                new Vector2(.05f, .1f), new Vector2(.12f, .1f), new Vector2(.15f, .1f) };
            target.vertices = strip.Select(uv => (Vector3)(uv * 10)).ToArray();
            target.uv = strip;
            target.triangles = new[] { 0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4 }; target.RecalculateNormals();
            return strip;
        }

        [Test]
        public void ARescueStaysOutOfSourcesOtherShellsAreMatchedToAndOutOfEarlierRescues()
        {
            var srcMin = new[] { Vector2.zero, new Vector2(.5f, 0) };
            var srcMax = new[] { new Vector2(.4f, .4f), new Vector2(.9f, .4f) };
            var bounds = (new Vector2(.6f, .1f), new Vector2(.7f, .2f));
            var rescues = new List<(Vector2 min, Vector2 max)>();
            var written = new GroupedShellTransfer.ShellStatus[2];
            // Source 1 is matched only to the rescued shell itself.
            Assert.IsFalse(GroupedShellTransfer.RescueMeetsPlacedShells(bounds, 0, new[] { 1, 0 }, written, srcMin, srcMax, rescues));
            Assert.IsTrue(GroupedShellTransfer.RescueMeetsPlacedShells(bounds, 0, new[] { 0, 1 }, written, srcMin, srcMax, rescues));
            // A rejected shell wrote no UV2 on its source.
            var rejected = new[] { GroupedShellTransfer.ShellStatus.Accepted, GroupedShellTransfer.ShellStatus.Rejected };
            Assert.IsFalse(GroupedShellTransfer.RescueMeetsPlacedShells(bounds, 0, new[] { 0, 1 }, rejected, srcMin, srcMax, rescues));
            // An unmatched shell reserves nothing; an earlier rescue does.
            Assert.IsFalse(GroupedShellTransfer.RescueMeetsPlacedShells(bounds, 0, new[] { 0, -1 }, written, srcMin, srcMax, rescues));
            rescues.Add((new Vector2(.65f, .15f), new Vector2(.8f, .3f)));
            Assert.IsTrue(GroupedShellTransfer.RescueMeetsPlacedShells(bounds, 0, new[] { 0, -1 }, written, srcMin, srcMax, rescues));
        }

        [TestCase(12f, 0f)]
        [TestCase(100f, 45f)]
        public void CollapseDiagnosticAcceptsIsometricThinChartsAtAnyRotation(float length, float uvAngle)
        {
            var uv = new[] { Vector2.zero, new Vector2(length, 0), new Vector2(length, 1), Vector2.up };
            var vertices = new Vector3[uv.Length];
            var packed = new Vector2[uv.Length];
            for (int i = 0; i < uv.Length; i++) {
                var point = new Vector3(uv[i].x, uv[i].y, 0);
                vertices[i] = Quaternion.Euler(20, 30, 45) * point;
                packed[i] = (Vector2)(Quaternion.Euler(0, 0, uvAngle) * point) * .005f + Vector2.one * .1f;
            }
            var original = (Vector2[])packed.Clone();
            var triangles = new[] { 0, 1, 2, 0, 2, 3 };
            Assert.AreEqual(0, GroupedShellTransfer.DiagnoseCollapsedTargetShells(
                UvShellExtractor.Extract(uv, triangles), triangles, vertices, packed));
            CollectionAssert.AreEqual(original, packed);
        }

        [TestCase(0f)]
        [TestCase(.02f)]
        public void CollapseDiagnosticStillReportsCollapsedAndStretchedCharts(float height)
        {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            var packed = new[] { Vector2.zero, Vector2.right, new Vector2(1, height), new Vector2(0, height) };
            var triangles = new[] { 0, 1, 2, 0, 2, 3 };
            Assert.AreEqual(1, GroupedShellTransfer.DiagnoseCollapsedTargetShells(
                UvShellExtractor.Extract(uv, triangles), triangles, vertices, packed));
        }

        /// <summary>
        /// A shell whose UV2 is one point reads one lightmap texel and counts with the
        /// rejected shells; a line, an ordinary layout or a shell without 3D area does not.
        /// </summary>
        [Test]
        public void OnlyAShellWithAreaCollapsedToOnePointCountsAsUnlit()
        {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            var triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var shell = UvShellExtractor.Extract(uv, triangles).Single();
            var point = Enumerable.Repeat(new Vector2(.3f, .3f), 4).ToArray();
            Assert.IsTrue(GroupedShellTransfer.CollapsedToPoint(shell, triangles, vertices, point));
            Assert.IsFalse(GroupedShellTransfer.CollapsedToPoint(shell, triangles, vertices,
                new[] { Vector2.zero, Vector2.right * .1f, Vector2.right * .1f, Vector2.zero }), "A line is not a point.");
            Assert.IsFalse(GroupedShellTransfer.CollapsedToPoint(shell, triangles, vertices, uv));
            Assert.IsFalse(GroupedShellTransfer.CollapsedToPoint(shell, triangles, new Vector3[4], point),
                "A shell without 3D area has nothing to light.");
        }

        [TestCase(.0001f)]
        [TestCase(1f)]
        [TestCase(1000f)]
        public void TopologyCorrectionPreservesAnIsometricThinTriangle(float scale)
        {
            var positions = new[] { Vector3.zero, new Vector3(100, 0, 0) * scale, Vector3.up * scale };
            var uv = new[] { new Vector2(.1f, .1f), new Vector2(.9f, .1f), new Vector2(.1f, .108f) };
            var original = (Vector2[])uv.Clone();
            var triangles = new[] { 0, 1, 2 };
            var method = typeof(GroupedShellTransfer).GetMethod("EnforceShellTopologyOnUv2", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            method.Invoke(null, new object[] { uv, positions, triangles, UvShellExtractor.Extract(uv, triangles) });
            CollectionAssert.AreEqual(original, uv, "A valid one-triangle island must not collapse onto its opposite edge.");
            Assert.AreEqual(0, GroupedShellTransfer.LastTopologyFixed);
        }

        [Test]
        public void PipelinePreOptimizationKeepsPointContactUvChartsSeparate()
        {
            var mesh = PointContactAtlas();
            try {
                var originalUv2 = mesh.uv2;
                PreOptimize(mesh);
                Assert.AreEqual(8, mesh.vertexCount, "Coincident UV0 corners are still separate chart vertices.");
                Assert.AreEqual(2, UvShellExtractor.Extract(mesh.uv, mesh.triangles).Count);
                CollectionAssert.AreEqual(originalUv2, mesh.uv2);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PipelinePreOptimizationPreservesTheTargetAtlasAfterTransfer()
        {
            var source = PointContactAtlas(); var target = Object.Instantiate(source);
            try {
                PreOptimize(target);
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                var quality = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, quality.degenerateFaces);
                Assert.AreEqual(0, quality.overlapPairs);
                Assert.AreEqual(1, quality.areaWeightedAnisotropy, .001);
                CollectionAssert.AreEqual(source.uv2, result.uv2);
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        static void PreOptimize(Mesh mesh)
        {
            var root = new GameObject("Preoptimization regression");
            try {
                var context = new UvToolContext { LodGroup = root.AddComponent<LODGroup>() };
                context.MeshEntries.Add(new MeshEntry { originalMesh = mesh });
                var workflow = new UvTransferWorkflow();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(UvTransferWorkflow).GetField("ctx", flags).SetValue(workflow, context);
                typeof(UvTransferWorkflow).GetMethod("ExecMeshOptimize", flags).Invoke(workflow, null);
            }
            finally { Object.DestroyImmediate(root); }
        }

        static Mesh PointContactAtlas()
        {
            var mesh = new Mesh { name = "Separate point-contact UV charts" };
            mesh.vertices = new[] { new Vector3(-1, -1, 0), new Vector3(0, -1, 0), Vector3.zero, new Vector3(-1, 0, 0),
                Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            mesh.uv = new[] { new Vector2(-1, -1), new Vector2(0, -1), Vector2.zero, new Vector2(-1, 0),
                Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            mesh.uv2 = new[] { new Vector2(.05f, .05f), new Vector2(.15f, .05f), new Vector2(.15f, .15f), new Vector2(.05f, .15f),
                new Vector2(.85f, .85f), new Vector2(.95f, .85f), new Vector2(.95f, .95f), new Vector2(.85f, .95f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
            mesh.RecalculateNormals(); return mesh;
        }

        [Test]
        public void TopologyMoveRejectsCollapseFlipAndNewStretchButAllowsImprovement()
        {
            var a = Vector2.zero; var b = Vector2.right; var c = Vector2.up;
            Assert.IsFalse(Safe(a, b, c, a, b, new Vector2(.5f, 0)));
            Assert.IsFalse(Safe(a, b, c, a, b, -c));
            Assert.IsFalse(Safe(a, b, c, a, b, c * .2f));
            Assert.IsTrue(Safe(a, b, c * .2f, a, b, c));
        }

        static bool Safe(Vector2 a0, Vector2 b0, Vector2 c0, Vector2 a1, Vector2 b1, Vector2 c1)
            => GroupedShellTransfer.TopologyMovePreservesTriangle(Vector3.zero, Vector3.right, Vector3.up,
                a0, b0, c0, a1, b1, c1);

        [Test]
        public void SmoothedLodNormalsDoNotFoldACleanBentChart()
        {
            var source = new Mesh { name = "Bent clean chart" }; Mesh target = null;
            try {
                source.vertices = new[] { new Vector3(-1, 0, 0), Vector3.forward, Vector3.right,
                    new Vector3(-1, 1, 0), new Vector3(0, 1, 1), new Vector3(1, 1, 0) };
                var uv = new[] { new Vector2(-1, 0), Vector2.zero, Vector2.right,
                    new Vector2(-1, 1), Vector2.up, Vector2.one };
                source.uv = uv;
                var packed = new Vector2[uv.Length];
                for (int i = 0; i < uv.Length; ++i) packed[i] = uv[i] * .25f + Vector2.one * .4f;
                source.uv2 = packed;
                source.triangles = new[] { 0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4 }; source.RecalculateNormals();
                target = Object.Instantiate(source);
                var positions = target.vertices;
                for (int i = 0; i < positions.Length; ++i) positions[i].z += .001f;
                target.vertices = positions;
                uv[1].x = .001f; uv[4].x = -.001f; target.uv = uv;
                target.normals = new[] { Vector3.left, Vector3.right, Vector3.left, Vector3.right, Vector3.left, Vector3.right };
                var trace = new TransferMatchTrace();
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, null, 512, 512, trace);
                var quality = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
                Assert.Less(quality.worstAnisotropy, 1.5);
                Assert.Greater(trace.shells[0].normalFallbackVertices, 0);
                Assert.IsNotNull(trace.shells[0].beforeTopologyQuality); Assert.IsNotNull(trace.shells[0].finalQuality);
            }
            finally { if (target) Object.DestroyImmediate(target); Object.DestroyImmediate(source); }
        }

        [Test]
        public void CandidateComparisonDoesNotTreatARoundoffSliverAsARepairedLine()
        {
            var triangles = new[] { 0, 1, 2 };
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up };
            var shell = UvShellExtractor.Extract(new[] { Vector2.zero, Vector2.right, Vector2.up }, triangles)[0];
            var uv = new Dictionary<int, Vector2> { [0] = Vector2.zero, [1] = Vector2.right, [2] = new Vector2(.5f, 0) };
            var line = TransferCandidateQuality.Measure(shell, triangles, positions, uv);
            uv[2] = new Vector2(.5f, 1e-8f);
            var sliver = TransferCandidateQuality.Measure(shell, triangles, positions, uv);
            Assert.AreEqual(1, line.issues); Assert.AreEqual(1, sliver.issues);
            Assert.IsFalse(sliver.Improves(line));
        }

        [Test]
        public void InheritedSourceStretchIsReportedInTheFinalShellStatus()
        {
            var source = new Mesh { name = "Stretched source atlas" }; Mesh target = null;
            try {
                source.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
                source.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                source.uv2 = new[] { new Vector2(.1f, .1f), new Vector2(.9f, .1f),
                    new Vector2(.9f, .2f), new Vector2(.1f, .2f) };
                source.triangles = new[] { 0, 1, 2, 0, 2, 3 }; source.RecalculateNormals();
                target = Object.Instantiate(source);
                var result = GroupedShellTransfer.Transfer(target, source);
                CollectionAssert.AreEqual(source.uv2, result.uv2);
                Assert.AreEqual(GroupedShellTransfer.ShellStatus.Poor, result.targetShellStatus[0],
                    "An inherited non-degenerate but stretched atlas must not be labelled Accepted.");
            }
            finally { if (target) Object.DestroyImmediate(target); Object.DestroyImmediate(source); }
        }

        [Test]
        public void CandidateComparisonDoesNotTradeFoldsForLowerStretch()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up };
            var triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var shell = UvShellExtractor.Extract(new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, triangles)[0];
            var clean = new Dictionary<int, Vector2> { [0] = Vector2.zero, [1] = Vector2.right,
                [2] = Vector2.one, [3] = Vector2.up };
            var folded = new Dictionary<int, Vector2>(clean) { [3] = Vector2.right };
            var cleanQuality = TransferCandidateQuality.Measure(shell, triangles, positions, clean);
            var foldedQuality = TransferCandidateQuality.Measure(shell, triangles, positions, folded);
            Assert.Greater(foldedQuality.overlapPairs, 0);
            Assert.IsFalse(foldedQuality.Improves(cleanQuality));
            Assert.IsTrue(cleanQuality.Improves(foldedQuality));
        }

        [Test]
        public void CandidateScoringDetectsRoundoffWidthButAcceptsIsometricSlivers()
        {
            var triangle = new[] { 0, 1, 2 }; var faces = new List<int> { 0 };
            var uv = new Dictionary<int, Vector2> { [0] = new Vector2(.1f, .1f),
                [1] = new Vector2(.9f, .1f), [2] = new Vector2(.9f, .1000001f) };
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.one };
            Assert.AreEqual(1, GroupedShellTransfer.CountShellIssues(faces, triangle, positions, uv));
            positions[2] = new Vector3(1, (.1000001f - .1f) / .8f, 0);
            Assert.AreEqual(0, GroupedShellTransfer.CountShellIssues(faces, triangle, positions, uv));
        }

        [Test]
        public void OwnUv0DefectsAreCountedAtTheTransformsScale()
        {
            // A large face and a tiny one (UV area 1e-9): the zero-area test (1e-10) passes it in
            // UV0, fails it once a similarity shrinks the layout to a fifth.
            var triangles = new[] { 0, 1, 2, 3, 4, 5 }; var faces = new List<int> { 0, 1 };
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up,
                Vector3.zero, Vector3.right * 1e-4f, Vector3.up * 1e-4f };
            var uv0 = new Dictionary<int, Vector2> { [0] = Vector2.zero, [1] = Vector2.right, [2] = Vector2.up,
                [3] = new Vector2(.5f, .5f), [4] = new Vector2(.5f + 4.47e-5f, .5f), [5] = new Vector2(.5f, .5f + 4.47e-5f) };
            var shrink = new GroupedShellTransfer.SimilarityTransform { a = .2f, tx = .3f, ty = .3f, valid = true };
            var shrunk = uv0.ToDictionary(kv => kv.Key, kv => shrink.Apply(kv.Value));
            Assert.AreEqual(0, GroupedShellTransfer.CountShellIssues(faces, triangles, positions, uv0));
            Assert.AreEqual(1, GroupedShellTransfer.CountShellIssues(faces, triangles, positions, shrunk));
            Assert.AreEqual(.04f, GroupedShellTransfer.AreaScale(shrink), 1e-6f);
            Assert.AreEqual(1, GroupedShellTransfer.CountShellIssues(faces, triangles, positions,
                GroupedShellTransfer.ScaledUv(uv0, Mathf.Sqrt(GroupedShellTransfer.AreaScale(shrink)))));
        }

        [TestCase(.04f, "partition-xform")]
        [TestCase(0f, "ray+partition")]
        public void FoldShareFragmentTakesASimilarityThatOnlyShrinksItsOwnUv0(float areaScale, string expected)
        {
            // Three large faces and a tiny one (UV area 1e-9). The partition transform shrinks the
            // layout to a fifth, which takes the tiny face below the zero-area test: one issue that
            // the UV0 has at that scale. Ray projection mends the face, issue-free. A transform split
            // between partitions (no single similarity, area scale 0) is held to the unscaled UV0.
            var triangles = new[] { 0, 1, 2, 1, 3, 2, 3, 4, 2, 5, 6, 7 };
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0), new Vector3(0, 2, 0),
                new Vector3(.5f, .5f, 0), new Vector3(.5f + 1e-4f, .5f, 0), new Vector3(.5f, .5f + 1e-4f, 0) };
            var uv0 = new Dictionary<int, Vector2>();
            for (int i = 0; i < positions.Length; i++) uv0[i] = (Vector2)positions[i] * .25f;
            uv0[6] = uv0[5] + new Vector2(4.47e-5f, 0); uv0[7] = uv0[5] + new Vector2(0, 4.47e-5f);
            var shrink = new GroupedShellTransfer.SimilarityTransform { a = .2f, tx = .3f, ty = .3f, valid = true };
            var shell = new UvShell { faceIndices = new List<int> { 0, 1, 2, 3 }, vertexIndices = new HashSet<int>(uv0.Keys) };
            var mended = uv0.ToDictionary(kv => kv.Key, kv => kv.Value * .2f + new Vector2(.3f, .3f));
            mended[6] = mended[5] + new Vector2(.01f, 0); mended[7] = mended[5] + new Vector2(0, .01f);

            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var candidateType = typeof(GroupedShellTransfer).GetNestedType("OverlapCandidate", BindingFlags.NonPublic);
            var candidates = (System.Collections.IList)System.Activator.CreateInstance(typeof(List<>).MakeGenericType(candidateType));
            object Candidate(string method, Dictionary<int, Vector2> uv2, float scale)
            {
                object candidate = System.Activator.CreateInstance(candidateType);
                candidateType.GetField("method").SetValue(candidate, method);
                candidateType.GetField("uv2").SetValue(candidate, uv2);
                candidateType.GetField("coverage").SetValue(candidate, uv2.Count);
                candidateType.GetField("areaScale").SetValue(candidate, scale);
                return candidate;
            }
            candidates.Add(Candidate("ray+partition", mended, 0));
            candidates.Add(Candidate("partition-xform", uv0.ToDictionary(kv => kv.Key, kv => shrink.Apply(kv.Value)), areaScale));
            var selected = typeof(GroupedShellTransfer).GetMethod("SelectBestCandidate", flags).Invoke(null,
                new object[] { candidates, shell, triangles, positions, false, true, uv0 });
            Assert.AreEqual(expected, candidateType.GetField("method").GetValue(selected));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReparameterizationDoesNotRestoreZeroAreaAfterRepairingCollapsedUv0(bool singleFace)
        {
            var positions = singleFace ? new[] { Vector3.zero, new Vector3(2, 0, 0), Vector3.up }
                : new[] { Vector3.zero, new Vector3(2, 0, 0), new Vector3(2, 1, 0), Vector3.up };
            var triangles = singleFace ? new[] { 0, 1, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
            var uv = new float[positions.Length * 2];
            for (int i = 0; i < uv.Length; ++i) uv[i] = .333f;
            var vertices = new List<int>(); for (int i = 0; i < positions.Length; ++i) vertices.Add(i);
            var faces = singleFace ? new[] { 0 } : new[] { 0, 1 };
            Assert.IsTrue(ArapParameterization.Reparameterize(positions, triangles, faces, vertices, uv, 25, out _));
            var mesh = new Mesh { vertices = positions, triangles = triangles };
            try {
                var mapped = new Vector2[positions.Length];
                for (int i = 0; i < mapped.Length; ++i) mapped[i] = new Vector2(uv[i * 2], uv[i * 2 + 1]);
                var quality = TransferUvQuality.Measure(mesh, mapped, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
                Assert.AreEqual(1, quality.areaWeightedAnisotropy, .01);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase(.01f)]
        [TestCase(.0001f)]
        [TestCase(.000001f)]
        public void SmallUvTrianglesPreserveAllCornersAndCollapsedTrianglesUseTheirEdges(float scale)
        {
            var offset = new Vector2(.1f, .1f);
            var a = offset; var b = offset + Vector2.right * scale; var c = offset + Vector2.up * scale;
            foreach (var vertex in new[] { (a, Vector3.right), (b, Vector3.up), (c, Vector3.forward) }) {
                float distance = TriangleBvh2D.PointToTri2D(vertex.Item1, a, b, c, out float u, out float v, out float w);
                Assert.AreEqual(0, distance);
                Assert.That(Vector3.Distance(vertex.Item2, new Vector3(u, v, w)), Is.LessThan(1e-6f));
            }
            float lineDistance = TriangleBvh2D.PointToTri2D(b, a, b, a, out float lu, out float lv, out float lw);
            Assert.AreEqual(0, lineDistance); Assert.AreEqual(1, lv); Assert.AreEqual(0, lu + lw);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TinyUvChartsTransferWithoutCollapsingInEitherDirection(bool reverse)
        {
            using var input = TransferBenchmarkFixtures.Create("retriangulated-lod");
            foreach (var mesh in new[] { input.source, input.target }) {
                var uv = mesh.uv;
                for (int i = 0; i < uv.Length; ++i) uv[i] = new Vector2(.1f, .1f) + uv[i] * .0001f;
                mesh.uv = uv;
            }
            var source = reverse ? input.target : input.source;
            var target = reverse ? input.source : input.target;
            var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
            Assert.IsNotNull(result.uv2);
            var quality = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
            Assert.AreEqual(1, quality.areaWeightedAnisotropy, .003);
            for (int i = 0; i < target.vertexCount; ++i)
                Assert.That(Vector2.Distance(target.uv2[i], result.uv2[i]), Is.LessThan(.0001f));
        }

        [TestCase("texture-1024x2048-corrected")]
        [TestCase("mirrored-stacked-uv0")]
        [TestCase("close-opposite-surfaces")]
        [TestCase("retriangulated-lod")]
        public void ReverseTransferPreservesTheAnalyticAtlas(string fixture)
        {
            using var input = TransferBenchmarkFixtures.Create(fixture);
            var result = GroupedShellTransfer.Transfer(input.source, input.target, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
            Assert.IsNotNull(result.uv2);
            Assert.AreEqual(input.source.vertexCount, result.verticesTransferred);
            var expected = input.source.uv2;
            for (int i = 0; i < expected.Length; ++i)
                Assert.That(Vector2.Distance(expected[i], result.uv2[i]), Is.LessThan(1e-5f), "vertex " + i);
            var quality = TransferUvQuality.Measure(input.source, result.uv2, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, quality.degenerateFaces);
            Assert.AreEqual(0, quality.overlapPairs);
            Assert.IsTrue(quality.overlapScanComplete);
        }

        [Test]
        public void DecimatedVerticesCrossingAThinSheetKeepTheNormalCompatibleAtlas()
        {
            using var input = TransferBenchmarkFixtures.Create("close-opposite-surfaces");
            var result = GroupedShellTransfer.Transfer(input.target, input.source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
            Assert.IsNotNull(result.uv2);
            for (int i = 0; i < input.reference.Length; ++i)
                Assert.That(Vector2.Distance(input.reference[i], result.uv2[i]), Is.LessThan(1e-5f));
            Assert.AreEqual(0, TransferUvQuality.Measure(input.target, result.uv2, Vector2.one, Matrix4x4.identity).overlapPairs);
        }

        [Test]
        public void DisplacedAuthoredUvRowDoesNotCollapseTheMatchedSurface()
        {
            using var input = TransferBenchmarkFixtures.Create("retriangulated-lod");
            foreach (var mesh in new[] { input.source, input.target }) {
                var uv = mesh.uv;
                for (int i = 0; i < uv.Length; ++i)
                    uv[i].y = uv[i].y * .005f + (mesh == input.target ? .01f : 0);
                mesh.uv = uv;
            }
            var result = GroupedShellTransfer.Transfer(input.target, input.source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
            Assert.IsNotNull(result.uv2);
            var quality = TransferUvQuality.Measure(input.target, result.uv2, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
            for (int i = 0; i < input.target.vertexCount; ++i)
                Assert.That(Vector2.Distance(input.target.uv2[i], result.uv2[i]), Is.LessThan(1e-5f));
            Assert.AreEqual(1, result.shellsUv0Aligned);
        }

        [Test]
        public void NearbyParallelChartDoesNotHideAnExactSurfaceMatch()
        {
            var source = new Mesh { name = "Parallel charts" };
            var target = new Mesh { name = "Exact surface fragment" };
            try {
                source.vertices = new[] {
                    new Vector3(0, 0, .01f), new Vector3(1, 0, .01f), new Vector3(1, 1, .01f), new Vector3(0, 1, .01f),
                    Vector3.zero, new Vector3(2, 0, 0), new Vector3(2, 1, 0), Vector3.up
                };
                source.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up,
                    Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                source.uv2 = new[] {
                    new Vector2(.05f, .1f), new Vector2(.35f, .1f), new Vector2(.35f, .4f), new Vector2(.05f, .4f),
                    new Vector2(.55f, .1f), new Vector2(.85f, .1f), new Vector2(.85f, .25f), new Vector2(.55f, .25f)
                };
                source.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                target.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
                target.uv = new[] { Vector2.zero, new Vector2(.5f, 0), new Vector2(.5f, 1), Vector2.up };
                target.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                source.RecalculateNormals(); target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                Assert.AreEqual(1, result.targetShellToSourceShell[0]);
                var expected = new[] { new Vector2(.55f, .1f), new Vector2(.7f, .1f),
                    new Vector2(.7f, .25f), new Vector2(.55f, .25f) };
                for (int i = 0; i < expected.Length; ++i)
                    Assert.That(Vector2.Distance(expected[i], result.uv2[i]), Is.LessThan(1e-5f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void ExactFragmentOfCurvedSourceWinsAgainstRemoteNormalAlignedChart()
        {
            var source = new Mesh { name = "U shaped chart and remote wall" };
            var target = new Mesh { name = "Exact side of U shaped chart" };
            try {
                source.vertices = new[] {
                    new Vector3(.02f, 0, 0), new Vector3(.02f, 1, 0),
                    new Vector3(.02f, 1, 1), new Vector3(.02f, 0, 1),
                    Vector3.zero, new Vector3(2, 0, 0), new Vector3(2, 1, 0), Vector3.up,
                    Vector3.forward, new Vector3(0, 1, 1), new Vector3(2, 0, 1), new Vector3(2, 1, 1)
                };
                source.uv = new[] {
                    Vector2.right, Vector2.one, Vector2.up, Vector2.zero,
                    Vector2.right, new Vector2(3, 0), new Vector2(3, 1), Vector2.one,
                    Vector2.zero, Vector2.up, new Vector2(4, 0), new Vector2(4, 1)
                };
                var sourceUv2 = source.uv;
                for (int i = 0; i < sourceUv2.Length; ++i)
                    sourceUv2[i] = sourceUv2[i] * .18f + new Vector2(.1f, i < 4 ? .1f : .55f);
                source.uv2 = sourceUv2;
                source.triangles = new[] {
                    0, 1, 2, 0, 2, 3,
                    4, 5, 6, 4, 6, 7, 4, 7, 9, 4, 9, 8, 5, 10, 11, 5, 11, 6
                };
                target.vertices = new[] { Vector3.zero, Vector3.up, new Vector3(0, 1, 1), Vector3.forward };
                target.uv = new[] { Vector2.right, Vector2.one, Vector2.up, Vector2.zero };
                target.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                source.RecalculateNormals(); target.RecalculateNormals();
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                Assert.AreEqual(1, result.targetShellToSourceShell[0],
                    "The source chart's average normal is orthogonal to this exact fragment.");
                var sourceVertices = new[] { 4, 7, 9, 8 };
                for (int i = 0; i < sourceVertices.Length; ++i)
                    Assert.That(Vector2.Distance(sourceUv2[sourceVertices[i]], result.uv2[i]), Is.LessThan(1e-5f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [TestCase(.001f, false)]
        [TestCase(1f, false)]
        [TestCase(1000f, false)]
        [TestCase(.001f, true)]
        [TestCase(1f, true)]
        [TestCase(1000f, true)]
        public void FilledChartDoesNotMatchCoplanarFrameSharingItsBoundary(float scale, bool wrongPreviousLodHint)
        {
            var source = new Mesh { name = "Frame and filled chart with a shared geometric boundary" };
            var target = new Mesh { name = "Filled target chart" };
            try {
                var outline = new[] { new Vector2(-1, -1), new Vector2(2, -1), new Vector2(2, 2), new Vector2(-1, 2),
                    Vector2.zero, Vector2.right, Vector2.one, Vector2.up,
                    Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                var positions = new Vector3[outline.Length]; var atlas = new Vector2[outline.Length];
                for (int i = 0; i < outline.Length; ++i) {
                    positions[i] = new Vector3(outline[i].x, outline[i].y, 0) * scale;
                    atlas[i] = i < 8 ? (outline[i] + Vector2.one) * .1f + Vector2.one * .05f
                        : outline[i] * .25f + Vector2.one * .65f;
                }
                var indices = new List<int>();
                for (int i = 0; i < 4; ++i) {
                    int next = (i + 1) % 4;
                    indices.AddRange(new[] { i, next, next + 4, i, next + 4, i + 4 });
                }
                indices.AddRange(new[] { 8, 9, 10, 8, 10, 11 });
                source.vertices = positions; source.uv = outline; source.uv2 = atlas;
                source.SetTriangles(indices, 0); source.RecalculateNormals();
                target.vertices = new[] { positions[8], positions[9], positions[10], positions[11] };
                target.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                target.triangles = new[] { 0, 1, 2, 0, 2, 3 }; target.RecalculateNormals();
                var trace = new TransferMatchTrace();
                var hints = wrongPreviousLodHint ? new List<GroupedShellTransfer.CrossLodMatchHint> {
                    new GroupedShellTransfer.CrossLodMatchHint {
                        sourceShellIndex = 0, centroid3D = new Vector3(.5f, .5f, 0) * scale,
                        uv0Centroid = Vector2.one * .5f, uv0BoundsMin = Vector2.zero, uv0BoundsMax = Vector2.one,
                        quality = GroupedShellTransfer.ShellStatus.Accepted
                    }
                } : null;
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, hints, 512, 512, trace);
                Assert.AreEqual(1, result.targetShellToSourceShell[0],
                    "Coincident boundary vertices do not mean the frame covers the target face interiors.");
                var frame = trace.shells[0].candidates.Find(candidate => candidate.sourceShell == 0 && candidate.phase == "match");
                var filled = trace.shells[0].candidates.Find(candidate => candidate.sourceShell == 1 && candidate.phase == "match");
                Assert.That(frame.faceInteriorDistanceSquared, Is.GreaterThan(scale * scale * .01f));
                Assert.That(filled.faceInteriorDistanceSquared, Is.LessThan(scale * scale * 1e-8f));
                if (wrongPreviousLodHint) {
                    Assert.IsFalse(trace.shells[0].hintMatched);
                    StringAssert.Contains("hint rejected", trace.shells[0].initialReason);
                }
                for (int i = 0; i < 4; ++i)
                    Assert.That(Vector2.Distance(atlas[8 + i], result.uv2[i]), Is.LessThan(1e-5f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        // The diagonal strip lies outside the corner of the panel in UV0.
        // Clamping its ends to different panel edges spans that corner in UV2.
        static Vector2 LipUv(Vector2 corner, bool diagonal) => diagonal
            ? new Vector2(.85f + .3f * corner.y, 1.17f - .3f * corner.y) + Vector2.one * (.0004f * corner.x)
            : new Vector2(1.1f + .02f * corner.x, corner.y);

        static void PanelWithLip(Mesh source, Mesh target, float lipDepth, float inset,
            bool diagonal, float uvOffset, out Vector2[] expected)
        {
            var quad = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            Vector2 PanelAtlas(Vector2 q) => new Vector2(.1f + .4f * q.x + .06f * q.y, .1f + .4f * q.y);
            Vector2 LipAtlas(Vector2 q) => new Vector2(.7f + .4f * lipDepth * q.x, .1f + .4f * q.y);
            var panel = new[] { Vector2.zero, Vector2.up, new Vector2(.5f, 0), new Vector2(.5f, 1),
                Vector2.right, Vector2.one };
            source.vertices = panel.Select(q => (Vector3)q)
                .Concat(quad.Select(q => new Vector3(1, q.y, -lipDepth * q.x))).ToArray();
            source.uv = panel.Concat(quad.Select(q => LipUv(q, diagonal))).ToArray();
            source.uv2 = panel.Select(PanelAtlas).Concat(quad.Select(LipAtlas)).ToArray();
            source.triangles = new[] { 0,2,3, 0,3,1, 2,4,5, 2,5,3, 6,7,8, 6,8,9 };
            source.RecalculateNormals();

            // Simplification removes the middle edge, trims the ends and moves the
            // panel seam inboard. The target side is 2 cm deep and leans out by 1 mm.
            var lod = quad.Select(q => new Vector2(q.x, .02f + .96f * q.y)).ToArray();
            target.vertices = lod.Select(q => new Vector3(q.x * (1 - inset), q.y, 0))
                .Concat(lod.Select(q => new Vector3(1 - inset + .001f * q.x, q.y, -.02f * q.x))).ToArray();
            target.uv = lod.Concat(lod.Select(q => LipUv(q, diagonal) + Vector2.one * uvOffset)).ToArray();
            target.triangles = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 };
            target.RecalculateNormals();
            expected = lod.Select(PanelAtlas).Concat(lod.Select(LipAtlas)).ToArray();
        }

        [TestCase(.02f, true)]
        [TestCase(.004f, true)]
        [TestCase(.004f, false)]
        public void InsetLodSideInheritsTheFacingLipOutsideThePanelUv(float lipDepth, bool diagonal)
        {
            var source = new Mesh();
            var target = new Mesh();
            try {
                PanelWithLip(source, target, lipDepth, .021f, diagonal, 0, out var expected);
                GroupedShellTransfer.TransferResult result = null;
                for (int lod = 1; lod <= 2; ++lod) {
                    // LOD2 retains one triangle of the LOD1 strip and uses its match hints.
                    if (lod == 2) target.triangles = target.triangles.Take(9).ToArray();
                    result = GroupedShellTransfer.Transfer(target, source, result?.overlapHints, result?.matchHints, 1024, 1024);
                    var quality = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
                    var reference = TransferUvQuality.Measure(target, expected, Vector2.one, Matrix4x4.identity);
                    Assert.That(result.targetShellToSourceShell, Is.EqualTo(new[] { 0, 1 }));
                    Assert.That(quality.overlapScanComplete, Is.True);
                    Assert.That(quality.overlapPairs, Is.Zero);
                    Assert.That(quality.invalidFaces + quality.degenerateFaces + quality.outOfBoundsVertices, Is.Zero);
                    foreach (int i in target.triangles.Distinct())
                        Assert.That(Vector2.Distance(result.uv2[i], expected[i]), Is.LessThan(1e-5f), $"LOD{lod} corner {i}");
                    // Measure against the authored lip. Inheriting 4 mm of UV2 on
                    // a 20 mm side necessarily compresses the transverse axis by 5.
                    Assert.That(quality.worstAnisotropy, Is.EqualTo(reference.worstAnisotropy).Within(.001));
                    Assert.That(result.targetShellStatus[1], Is.EqualTo(lipDepth < .02f
                        ? GroupedShellTransfer.ShellStatus.Poor : GroupedShellTransfer.ShellStatus.Accepted));
                }
            }
            finally { Object.DestroyImmediate(target); Object.DestroyImmediate(source); }
        }

        [Test]
        public void AnEarlierPanelHintDoesNotPutTheSideBackOnThePanel()
        {
            var source = new Mesh();
            var target = new Mesh();
            try {
                PanelWithLip(source, target, .02f, .021f, true, 0, out var expected);
                var first = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 1024, sourceAtlasHeight: 1024);
                var hint = first.matchHints.Single(h => h.uv0BoundsMax.x > 1f);
                hint.sourceShellIndex = 0; // Same strip on a previous LOD, associated with the panel.
                var trace = new TransferMatchTrace();
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null,
                    new List<GroupedShellTransfer.CrossLodMatchHint> { hint }, 1024, 1024, trace);
                Assert.That(trace.shells[1].hintMatched, Is.False);
                Assert.That(result.targetShellToSourceShell[1], Is.EqualTo(1));
                for (int i = 4; i < expected.Length; ++i)
                    Assert.That(Vector2.Distance(result.uv2[i], expected[i]), Is.LessThan(1e-5f));
            }
            finally { Object.DestroyImmediate(target); Object.DestroyImmediate(source); }
        }

        [TestCase(.12f, 0f)]     // The only UV-compatible lip is too far away.
        [TestCase(.021f, .01f)]  // The UV boxes overlap but the diagonal triangles do not.
        public void AnUnsupportedLipDoesNotDisplaceTheGeometricMatch(float inset, float uvOffset)
        {
            var source = new Mesh();
            var target = new Mesh();
            try {
                PanelWithLip(source, target, .004f, inset, true, uvOffset, out _);
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 1024, sourceAtlasHeight: 1024);
                Assert.That(result.targetShellToSourceShell, Is.EqualTo(new[] { 0, 0 }));
            }
            finally { Object.DestroyImmediate(target); Object.DestroyImmediate(source); }
        }

        [Test]
        public void PanelWhoseUv0FoldsOverItselfTakesEachHalfFromItsOwnSide()
        {
            // A panel mirrored in UV0 about its middle (Ventilation_Cabinet_A's back wall):
            // its halves share one UV0 rectangle and are unfolded side by side in UV2.
            // The LOD's corners moved a little, so UV0 alone finds a point on each half.
            var source = new Mesh { name = "Panel mirrored in UV0" };
            var target = new Mesh { name = "The same panel, its corners moved" };
            try {
                Vector3[] Panel(float width, float bottom, float top) => new[] {
                    new Vector3(-width, bottom), new Vector3(0, bottom), new Vector3(width, bottom),
                    new Vector3(-width, top), new Vector3(0, top), new Vector3(width, top) };
                Vector2[] Mirrored(Vector3[] points) => points.Select(p => new Vector2(.2f + .6f * Mathf.Abs(p.x), .2f + .6f * p.y)).ToArray();
                Vector2 Unfolded(Vector3 p) => new Vector2(.1f + .4f * (p.x + 1), .3f + .4f * p.y);
                var halves = new[] { 0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4 };
                var sourcePoints = Panel(1, 0, 1);
                source.vertices = sourcePoints; source.uv = Mirrored(sourcePoints);
                source.uv2 = sourcePoints.Select(Unfolded).ToArray();
                source.triangles = halves; source.RecalculateNormals();
                var targetPoints = Panel(.97f, .02f, .98f);
                target.vertices = targetPoints; target.uv = Mirrored(targetPoints);
                target.triangles = halves; target.RecalculateNormals();
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, null, 512, 512, null);
                for (int i = 0; i < targetPoints.Length; ++i)
                    Assert.That(Vector2.Distance(result.uv2[i], Unfolded(targetPoints[i])), Is.LessThan(1e-3f),
                        $"corner {i} at x = {targetPoints[i].x} takes the UV2 of its own half");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [Test]
        public void CrossLodHintRetainsUv0FeatureWhenDecimationMovesSurface()
        {
            var source = new Mesh { name = "Parallel surfaces with different UV0 features" };
            var target = new Mesh { name = "Detail decimated onto nearby surface" };
            try {
                var corners = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                var vertices = new Vector3[8]; var uv0 = new Vector2[8]; var atlas = new Vector2[8];
                for (int i = 0; i < 8; ++i) {
                    vertices[i] = new Vector3(corners[i % 4].x, corners[i % 4].y, i < 4 ? 0 : .01f);
                    uv0[i] = corners[i % 4] + (i < 4 ? Vector2.zero : Vector2.right * 2);
                    atlas[i] = corners[i % 4] * .25f + Vector2.one * (i < 4 ? .05f : .65f);
                }
                source.vertices = vertices; source.uv = uv0; source.uv2 = atlas;
                source.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 }; source.RecalculateNormals();
                target.vertices = new[] { vertices[4], vertices[5], vertices[6], vertices[7] };
                target.uv = corners; target.triangles = new[] { 0, 1, 2, 0, 2, 3 }; target.RecalculateNormals();
                var hints = new List<GroupedShellTransfer.CrossLodMatchHint> {
                    new GroupedShellTransfer.CrossLodMatchHint {
                        sourceShellIndex = 0, centroid3D = new Vector3(.5f, .5f, 0),
                        uv0Centroid = Vector2.one * .5f, uv0BoundsMin = Vector2.zero, uv0BoundsMax = Vector2.one,
                        quality = GroupedShellTransfer.ShellStatus.Accepted
                    }
                };
                var trace = new TransferMatchTrace();
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, hints, 512, 512, trace);
                Assert.AreEqual(0, result.targetShellToSourceShell[0]);
                Assert.IsTrue(trace.shells[0].hintMatched, "Geometric proximity cannot discard a surviving UV0 feature.");
                for (int i = 0; i < 4; ++i)
                    Assert.That(Vector2.Distance(atlas[i], result.uv2[i]), Is.LessThan(1e-5f));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [TestCase(0)]
        [TestCase(1)]
        public void CrossLodHintClaimedByOneSurfaceIsNotSharedWithTheParallelSurface(int hintedSource)
        {
            // Two parallel faces 6 cm apart share one UV0 rectangle and have their
            // own UV2 charts. The previous LOD left one hint for the feature: one
            // face takes it, the other must not share its source and so its UV2.
            var source = new Mesh { name = "Two parallel faces, one UV0" };
            var target = new Mesh { name = "The same two faces, decimated" };
            try {
                var corners = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                var vertices = new Vector3[8]; var uv0 = new Vector2[8]; var atlas = new Vector2[8];
                for (int i = 0; i < 8; ++i) {
                    vertices[i] = new Vector3(corners[i % 4].x, corners[i % 4].y, i < 4 ? 0f : .06f);
                    uv0[i] = corners[i % 4];
                    atlas[i] = corners[i % 4] * .25f + Vector2.one * (i < 4 ? .05f : .65f);
                }
                var quads = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                source.vertices = vertices; source.uv = uv0; source.uv2 = atlas;
                source.triangles = quads; source.RecalculateNormals();
                target.vertices = vertices; target.uv = uv0;
                target.triangles = quads; target.RecalculateNormals();
                var hints = new List<GroupedShellTransfer.CrossLodMatchHint> {
                    new GroupedShellTransfer.CrossLodMatchHint {
                        sourceShellIndex = hintedSource, centroid3D = new Vector3(.5f, .5f, .03f),
                        uv0Centroid = Vector2.one * .5f, uv0BoundsMin = Vector2.zero, uv0BoundsMax = Vector2.one,
                        quality = GroupedShellTransfer.ShellStatus.Accepted
                    }
                };
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, hints, 512, 512, null);
                Assert.AreNotEqual(result.targetShellToSourceShell[0], result.targetShellToSourceShell[1],
                    "the faces take different sources");
                for (int i = 0; i < 4; ++i)
                    Assert.That(Vector2.Distance(result.uv2[i], result.uv2[i + 4]), Is.GreaterThan(.1f),
                        $"corner {i} of the two faces lands in two charts, not one");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CrossLodHintIsSharedByFragmentsOfOneChartThatAreDisjointInUv0(bool overlappingCopy)
        {
            // The front face of the two parallel faces above is decimated into two
            // fragments with disjoint UV0; the right one has moved toward the back
            // face. The previous LOD hinted the front face for both: the second
            // fragment still takes it, though the first already did. A copy of the
            // first fragment just off the front face, overlapping it in UV0, claims
            // the front face too: dedup evicts the copy, not the disjoint fragment.
            var source = new Mesh { name = "Two parallel faces, one UV0" };
            var target = new Mesh { name = "The front face in two fragments" };
            try {
                var corners = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                var vertices = new Vector3[8]; var uv0 = new Vector2[8]; var atlas = new Vector2[8];
                for (int i = 0; i < 8; ++i) {
                    vertices[i] = new Vector3(corners[i % 4].x, corners[i % 4].y, i < 4 ? 0f : .06f);
                    uv0[i] = corners[i % 4];
                    atlas[i] = corners[i % 4] * .25f + Vector2.one * (i < 4 ? .05f : .65f);
                }
                var quads = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                source.vertices = vertices; source.uv = uv0; source.uv2 = atlas;
                source.triangles = quads; source.RecalculateNormals();
                int count = overlappingCopy ? 12 : 8;
                var fragment = new Vector3[count]; var fragmentUv0 = new Vector2[count];
                for (int i = 0; i < count; ++i) {
                    var c = corners[i % 4];
                    float x = i >= 4 && i < 8 ? .55f + c.x * .45f : c.x * .45f;
                    fragment[i] = new Vector3(x, c.y, i < 4 ? 0f : i < 8 ? .05f : .002f);
                    fragmentUv0[i] = new Vector2(x, c.y);
                }
                target.vertices = fragment; target.uv = fragmentUv0;
                target.triangles = overlappingCopy ? new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, 8, 9, 10, 8, 10, 11 } : quads;
                target.RecalculateNormals();
                var hints = new List<GroupedShellTransfer.CrossLodMatchHint>();
                for (int half = 0; half < 2; ++half)
                    hints.Add(new GroupedShellTransfer.CrossLodMatchHint {
                        sourceShellIndex = -1, centroid3D = new Vector3(half == 0 ? .225f : .775f, .5f, half * .05f),
                        uv0Centroid = new Vector2(half == 0 ? .225f : .775f, .5f),
                        uv0BoundsMin = new Vector2(half * .55f, 0f), uv0BoundsMax = new Vector2(.45f + half * .55f, 1f),
                        quality = GroupedShellTransfer.ShellStatus.Accepted
                    });
                // The front face's source index, as surface matching alone finds it for the first fragment.
                var plain = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, null, 512, 512, null);
                int front = plain.targetShellToSourceShell[0];
                Assert.That(front, Is.GreaterThanOrEqualTo(0), "the first fragment finds the front face");
                for (int half = 0; half < 2; ++half) { var h = hints[half]; h.sourceShellIndex = front; hints[half] = h; }
                var result = GroupedShellTransfer.TransferWithDiagnostics(target, source, null, hints, 512, 512, null);
                Assert.AreEqual(front, result.targetShellToSourceShell[0], "the first fragment keeps the front face");
                Assert.AreEqual(front, result.targetShellToSourceShell[1], "the second fragment takes the hinted front face");
                for (int i = 4; i < 8; ++i)
                    Assert.That(result.uv2[i].x, Is.LessThan(.5f), $"corner {i} of the second fragment is in the front face's chart");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        [TestCase(8, false)]
        [TestCase(40, false)]
        [TestCase(8, true)]
        [TestCase(40, true)]
        public void CurvedChartMatchDoesNotFlipWhenSmallFacesAreSubdivided(int subdivisions, bool subdivideSource)
        {
            var source = FoldedStrip(subdivideSource ? 1 : 4, subdivideSource ? subdivisions : 2,
                remoteWall: true, remoteForward: subdivideSource);
            var target = FoldedStrip(subdivideSource ? 4 : 1, subdivideSource ? 2 : subdivisions,
                remoteWall: false, remoteForward: false);
            try {
                var expected = target.uv;
                for (int i = 0; i < expected.Length; ++i) expected[i] = expected[i] * .25f + Vector2.one * .05f;
                var result = GroupedShellTransfer.Transfer(target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                Assert.AreEqual(0, result.targetShellToSourceShell[0],
                    "Changing tessellation must not make the chart match a remote wall.");
                for (int i = 0; i < expected.Length; ++i)
                    Assert.That(Vector2.Distance(expected[i], result.uv2[i]), Is.LessThan(1e-5f));
                var quality = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
                Assert.IsTrue(quality.overlapScanComplete);
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }

        static Mesh FoldedStrip(int frontSegments, int backSegments, bool remoteWall, bool remoteForward)
        {
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var indices = new List<int>();
            void Column(float x, float z, float distance) {
                positions.Add(new Vector3(x, 0, z)); positions.Add(new Vector3(x, 1, z));
                uv.Add(new Vector2(distance / 2.7f, 0)); uv.Add(new Vector2(distance / 2.7f, 1));
            }
            for (int i = 0; i <= frontSegments; ++i) Column(2f * i / frontSegments, 0, 2f * i / frontSegments);
            Column(2, .2f, 2.2f);
            for (int i = 1; i <= backSegments; ++i) Column(2f - .5f * i / backSegments, .2f, 2.2f + .5f * i / backSegments);
            for (int i = 0; i < positions.Count - 2; i += 2)
                indices.AddRange(new[] { i, i + 2, i + 3, i, i + 3, i + 1 });
            var uv2 = new List<Vector2>();
            foreach (var value in uv) uv2.Add(value * .25f + Vector2.one * .05f);
            if (remoteWall) {
                int first = positions.Count;
                positions.AddRange(new[] { new Vector3(0, 0, 2), new Vector3(2, 0, 2), new Vector3(2, 1, 2), new Vector3(0, 1, 2) });
                uv.AddRange(new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up });
                uv2.AddRange(new[] { new Vector2(.65f, .65f), new Vector2(.9f, .65f), new Vector2(.9f, .9f), new Vector2(.65f, .9f) });
                indices.AddRange(remoteForward ? new[] { first, first + 1, first + 2, first, first + 2, first + 3 }
                    : new[] { first, first + 2, first + 1, first, first + 3, first + 2 });
            }
            var mesh = new Mesh { name = "Retessellated folded strip" };
            mesh.SetVertices(positions); mesh.SetUVs(0, uv); mesh.SetUVs(1, uv2); mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals(); return mesh;
        }

        [Test]
        public void RetainedVerticesPreserveUv2WhenAuthoredUv0CornersCoincide()
        {
            using var input = TransferBenchmarkFixtures.Create("retriangulated-lod");
            var source = Object.Instantiate(input.target);
            try {
                var uv = source.uv; uv[1] = uv[0]; source.uv = uv;
                input.target.uv = uv;
                var result = GroupedShellTransfer.Transfer(input.target, source, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
                CollectionAssert.AreEqual(source.uv2, result.uv2);
                var quality = TransferUvQuality.Measure(input.target, result.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void CleanSourceAtlasSupportsReverseTransferDespiteCollapsedAuthoredUv0()
        {
            using var input = TransferBenchmarkFixtures.Create("retriangulated-lod");
            foreach (var mesh in new[] { input.source, input.target }) {
                var uv = mesh.uv; for (int i = 0; i < uv.Length; ++i) uv[i] = new Vector2(.3f, .3f);
                mesh.uv = uv;
            }
            var positions = input.source.vertices;
            for (int i = 0; i < positions.Length; ++i) positions[i].z += .01f;
            input.source.vertices = positions;
            var result = GroupedShellTransfer.Transfer(input.source, input.target, sourceAtlasWidth: 512, sourceAtlasHeight: 512);
            Assert.AreEqual(1, result.shellsGeometryFallback);
            for (int i = 0; i < input.source.vertexCount; ++i)
                Assert.That(Vector2.Distance(input.source.uv2[i], result.uv2[i]), Is.LessThan(1e-5f));
            var quality = TransferUvQuality.Measure(input.source, result.uv2, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, quality.degenerateFaces); Assert.AreEqual(0, quality.overlapPairs);
        }

        [TestCase(SymmetrySplitShells.ThresholdMode.LegacyFixed)]
        [TestCase(SymmetrySplitShells.ThresholdMode.Adaptive)]
        public void DenseCleanChartIsNotMistakenForBinarySymmetry(SymmetrySplitShells.ThresholdMode mode)
        {
            var savedMode = SymmetrySplitShells.CurrentThresholdMode;
            var mesh = DenseChart();
            try {
                SymmetrySplitShells.CurrentThresholdMode = mode;
                var original = TransferMeshSnapshot.Capture(mesh);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles, true);
                Assert.IsFalse(SymmetrySplitShells.HasUv0Overlap(shells[0], mesh.uv, mesh.triangles));
                var partitions = SpatialPartitioner.PartitionShells(shells, mesh.uv, mesh.triangles, mesh.vertices);
                Assert.IsFalse(partitions[0].hasOverlap);
                Assert.AreEqual(1, partitions[0].partitionCount);
                Assert.AreEqual(0, SymmetrySplitShells.Split(mesh, shells));
                CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(mesh));
            }
            finally { SymmetrySplitShells.CurrentThresholdMode = savedMode; Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PrescribedRotationalSymmetryDoesNotCutADenseCleanTarget()
        {
            var mesh = DenseChart();
            try {
                var original = TransferMeshSnapshot.Capture(mesh);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles, true);
                var parameters = new List<SymmetrySplitShells.SplitParams> {
                    new SymmetrySplitShells.SplitParams { foldCount = 4, axis = 2, center = new Vector3(2, 2, 0) }
                };
                Assert.AreEqual(0, SymmetrySplitShells.SplitWithParams(mesh, shells, parameters));
                CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(mesh));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ActualStackingIsDetectedDespiteDifferentTriangulation()
        {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 1, 3, 1, 2, 3 };
            var shells = UvShellExtractor.Extract(uv, triangles);
            Assert.IsTrue(SymmetrySplitShells.HasUv0Overlap(shells[0], uv, triangles));
        }

        [TestCase(SymmetrySplitShells.ThresholdMode.LegacyFixed)]
        [TestCase(SymmetrySplitShells.ThresholdMode.Adaptive)]
        public void ActualBinaryFoldIsStillSplit(SymmetrySplitShells.ThresholdMode mode)
        {
            var savedMode = SymmetrySplitShells.CurrentThresholdMode;
            var mesh = DenseChart();
            try {
                SymmetrySplitShells.CurrentThresholdMode = mode;
                var uv = mesh.uv; var positions = mesh.vertices;
                for (int i = 0; i < uv.Length; ++i) uv[i].x = Mathf.Abs(positions[i].x - 2) * .001f;
                mesh.uv = uv;
                var shells = UvShellExtractor.Extract(uv, mesh.triangles, true);
                Assert.IsTrue(SymmetrySplitShells.HasUv0Overlap(shells[0], uv, mesh.triangles));
                Assert.Greater(SymmetrySplitShells.Split(mesh, shells), 0);
                Assert.Greater(mesh.vertexCount, positions.Length);
                Assert.AreEqual(2, shells.Count);
                foreach (var shell in shells)
                    Assert.IsFalse(SymmetrySplitShells.HasUv0Overlap(shell, mesh.uv, mesh.triangles));
            }
            finally { SymmetrySplitShells.CurrentThresholdMode = savedMode; Object.DestroyImmediate(mesh); }
        }

        static Mesh DenseChart()
        {
            const int width = 4;
            var p = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            for (int y = 0; y <= width; ++y)
                for (int x = 0; x <= width; ++x) {
                    p.Add(new Vector3(x, y, 0)); uv.Add(new Vector2(x, y) * .001f);
                }
            for (int y = 0; y < width; ++y)
                for (int x = 0; x < width; ++x) {
                    int a = y * (width + 1) + x, b = a + 1, c = b + width + 1, d = a + width + 1;
                    tri.AddRange(new[] { a, b, c, a, c, d });
                }
            var mesh = new Mesh { name = "Dense clean UV chart" };
            mesh.SetVertices(p); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0); mesh.RecalculateNormals();
            return mesh;
        }
    }
}
