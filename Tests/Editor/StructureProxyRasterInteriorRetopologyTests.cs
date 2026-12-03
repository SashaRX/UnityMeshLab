using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyPlanarUnionTests
    {
        static bool Retopologize(StructureProxyGridMesher.Output input, out int[] indices, out int removed, out int work,
            int quota = 20000000, CancellationToken token = default, Vector3? normal = null, Vector2[] theoretical = null)
            => StructureProxyRasterInteriorRetopology.TryReduce(theoretical ?? input.Positions.Select(p => new Vector2(p.x,p.y)).ToArray(),
                input.Positions, input.Indices, normal ?? Vector3.forward, 3, quota, token, out indices, out removed, out work);

        static HashSet<(Vector3,Vector3)> DirectedBoundary(IReadOnlyList<Vector3> points,IReadOnlyList<int> indices)
        {
            var uses = new Dictionary<(int,int),(int a,int b,int count)>();
            for(int t=0;t<indices.Count;t+=3)for(int k=0;k<3;k++)
            {
                int a=indices[t+k],b=indices[t+(k+1)%3];var key=a<b?(a,b):(b,a);
                if(uses.TryGetValue(key,out var prior))uses[key]=(prior.a,prior.b,prior.count+1);else uses.Add(key,(a,b,1));
            }
            return new HashSet<(Vector3,Vector3)>(uses.Values.Where(e=>e.count==1).Select(e=>(points[e.a],points[e.b])));
        }
        static StructureProxyGridMesher.Output SquareFan() => Fan(new Vector3(1,1,0),new[]{Vector3.zero,new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0)});

        [Test]
        public void RasterRetopologyRemovesOnlyInteriorVertexAndKeepsExactBoundarySegmentation()
        {
            var input=SquareFan();var points=input.Positions.ToArray();var source=input.Indices.ToArray();
            Assert.IsTrue(Retopologize(input,out var indices,out int removed,out int work));
            Assert.AreEqual(1,removed);Assert.AreEqual(6,indices.Length);Assert.Greater(work,0);
            CollectionAssert.AreEqual(points,input.Positions);CollectionAssert.AreEqual(source,input.Indices);
            Assert.IsTrue(DirectedBoundary(points,source).SetEquals(DirectedBoundary(points,indices)));
        }

        [Test]
        public void RasterRetopologyPreservesEveryCollinearBoundaryBreakpoint()
        {
            var input=Fan(new Vector3(1,1,0),new[]{Vector3.zero,new Vector3(1,0,0),new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0)});
            Assert.IsTrue(Retopologize(input,out var indices,out int removed,out _));
            Assert.AreEqual(1,removed);Assert.AreEqual(9,indices.Length);
            Assert.IsTrue(DirectedBoundary(input.Positions,input.Indices).SetEquals(DirectedBoundary(input.Positions,indices)));
            Assert.IsTrue(indices.Contains(input.Positions.IndexOf(new Vector3(1,0,0))));
        }

        [Test]
        public void RasterRetopologyPreservesHoleAndIslandBoundaryEdges()
        {
            var input=GridRings(2,1);var before=DirectedBoundary(input.Positions,input.Indices);
            Assert.IsTrue(Retopologize(input,out var indices,out int removed,out _));
            Assert.Greater(removed,0);Assert.AreEqual(input.Indices.Count-removed*6,indices.Length);
            Assert.IsTrue(before.SetEquals(DirectedBoundary(input.Positions,indices)));
            var output=new StructureProxyGridMesher.Output();output.Positions.AddRange(input.Positions);output.Indices.AddRange(indices);
            Assert.AreEqual(PlanarDoubleArea(input),PlanarDoubleArea(output),0);
        }

        [Test]
        public void RasterRetopologyAcceptsExactlyCoplanarTiltWithoutReprojectingVertices()
        {
            var input=SquareFan();var theoretical=input.Positions.Select(p=>new Vector2(p.x,p.y)).ToArray();
            for(int i=0;i<input.Positions.Count;i++){var p=input.Positions[i];input.Positions[i]=new Vector3(p.x,p.y,p.x+p.y);}
            var original=input.Positions.ToArray();
            Assert.IsTrue(Retopologize(input,out var indices,out int removed,out _,normal:new Vector3(-1,-1,1).normalized,theoretical:theoretical));
            Assert.AreEqual(1,removed);CollectionAssert.AreEqual(original,input.Positions);
            Assert.IsTrue(DirectedBoundary(original,input.Indices).SetEquals(DirectedBoundary(original,indices)));
        }

        [TestCase(.000001f)]
        [TestCase(-.000001f)]
        public void RasterRetopologyRejectsAnyNoncoplanarFloatStar(float displacement)
        {
            var input=SquareFan();int center=input.Positions.IndexOf(new Vector3(1,1,0));input.Positions[center]+=Vector3.forward*displacement;
            Assert.IsFalse(Retopologize(input,out var indices,out int removed,out _));Assert.IsEmpty(indices);Assert.AreEqual(0,removed);
        }

        [Test]
        public void RasterRetopologyDoesNotCreateRuntimeAuditDegenerateEar()
        {
            var input=Fan(new Vector3(1,1,0),new[]{new Vector3(1,-1e-9f,0),new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0),Vector3.zero});
            Assert.IsTrue(Retopologize(input,out var indices,out int removed,out _));Assert.AreEqual(1,removed);
            for(int t=0;t<indices.Length;t+=3)
            {
                var a=input.Positions[indices[t]];var b=input.Positions[indices[t+1]];var c=input.Positions[indices[t+2]];
                Assert.Greater(Vector3.Cross(b-a,c-a).sqrMagnitude,1e-16f);
            }
        }

        [Test]
        public void RasterRetopologyRejectsMultipleCyclesInAnInteriorLink()
        {
            var input=SquareFan();int center=input.Positions.IndexOf(new Vector3(1,1,0));
            int start=input.Positions.Count;input.Positions.AddRange(new[]{new Vector3(-1,-1,0),new Vector3(3,-1,0),new Vector3(3,3,0),new Vector3(-1,3,0)});
            for(int i=0;i<4;i++)input.Indices.AddRange(new[]{center,start+i,start+(i+1)%4});
            Assert.IsFalse(Retopologize(input,out var indices,out int removed,out _));Assert.IsEmpty(indices);Assert.AreEqual(0,removed);
        }

        [Test]
        public void RasterRetopologyQuotaExhaustionAfterPrivateReductionIsAtomic()
        {
            var input=SquareFan();var original=input.Indices.ToArray();
            Assert.IsTrue(Retopologize(input,out _,out _,out int fullWork));
            Assert.IsFalse(Retopologize(input,out var indices,out int removed,out int work,fullWork-1));
            Assert.IsEmpty(indices);Assert.AreEqual(0,removed);Assert.LessOrEqual(work,fullWork-1);
            CollectionAssert.AreEqual(original,input.Indices);
        }

        [TestCase(0)]
        [TestCase(1)]
        public void RasterRetopologyTinyQuotaRetainsOriginal(int quota)
        {
            var input=SquareFan();Assert.IsFalse(Retopologize(input,out var indices,out int removed,out int work,quota));
            Assert.IsEmpty(indices);Assert.AreEqual(0,removed);Assert.LessOrEqual(work,quota);
        }

        [Test]
        public void RasterRetopologyCancellationPropagates()
        {
            var input=SquareFan();Assert.Throws<OperationCanceledException>(()=>Retopologize(input,out _,out _,out _,token:new CancellationToken(true)));
        }

        [Test]
        public void RasterRetopologyNonfiniteCoordinateFailsClosed()
        {
            var input=SquareFan();input.Positions[0]=new Vector3(float.NaN,0,0);
            Assert.IsFalse(Retopologize(input,out var indices,out int removed,out _));Assert.IsEmpty(indices);Assert.AreEqual(0,removed);
        }

        [Test]
        public void RasterRetopologyNeverChangesTheoreticalDomainToRepairWorldGeometry()
        {
            var input=SquareFan();var theoretical=input.Positions.Select(p=>new Vector2(p.x,p.y)).ToArray();
            theoretical[input.Positions.IndexOf(new Vector3(1,1,0))]=new Vector2(3,1);
            Assert.IsFalse(Retopologize(input,out var indices,out int removed,out _,theoretical:theoretical));
            Assert.IsEmpty(indices);Assert.AreEqual(0,removed);
        }
    }
}
