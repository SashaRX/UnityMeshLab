using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class HybridFinitePlaneReducerFixtures
    {
#if HYBRID_FINITE_PLANE_FIXTURE_MAIN
        static void Main() { Console.WriteLine("Finite planar fixtures passed: " + Run()); }
#endif
        internal static int Run()
        {
            int checks = 0;
            var plane = Grid(false, false);
            var original = (int[])plane.Indices.Clone();
            var reduced = HybridFinitePlaneReducer.Reduce(plane, 2000000);
            Check(reduced.Accepted && reduced.Indices.Length == 6 && reduced.Certificate.Passed, "plane reduces to two certified triangles", ref checks);
            Check(reduced.WorkUsed <= 2000000, "bounded accounted work", ref checks);
            Check(Equal(original, plane.Indices), "input remains unchanged", ref checks);
            var notch = HybridFinitePlaneReducer.Reduce(Grid(true, false), 2000000);
            Check(notch.Accepted && notch.Indices.Length == 12 && notch.Certificate.Passed, "concave notch preserved as four triangles", ref checks);
            var hole = HybridFinitePlaneReducer.Reduce(Grid(false, true), 2000000);
            Check(!hole.Accepted && hole.Reason.Contains("loops"), "hole remains RAW", ref checks);
            var opposed = Grid(false, false);
            int n = opposed.Indices.Length;
            var doubled = new int[n * 2]; Array.Copy(opposed.Indices, doubled, n);
            for (int i = 0; i < n; i += 3) { doubled[n+i] = doubled[i]; doubled[n+i+1] = doubled[i+2]; doubled[n+i+2] = doubled[i+1]; }
            opposed = Input(opposed.Positions, doubled);
            Check(!HybridFinitePlaneReducer.Reduce(opposed, 2000000).Accepted, "opposing layers rejected", ref checks);
            var overlap = Grid(false, false);
            var repeated = new int[overlap.Indices.Length * 2];
            Array.Copy(overlap.Indices, repeated, overlap.Indices.Length); Array.Copy(overlap.Indices, 0, repeated, overlap.Indices.Length, overlap.Indices.Length);
            Check(!HybridFinitePlaneReducer.Reduce(Input(overlap.Positions, repeated), 2000000).Accepted, "same-winding duplicate layer rejected", ref checks);
            Check(!HybridFinitePlaneReducer.Reduce(plane, 0).Accepted, "zero budget rejected", ref checks);
            Check(!HybridFinitePlaneReducer.Reduce(plane, -1).Accepted, "negative budget rejected", ref checks);
            var cancelled = new CancellationToken(true); bool threw = false;
            try { HybridFinitePlaneReducer.Reduce(plane, 2000000, cancelled); } catch (OperationCanceledException) { threw = true; }
            Check(threw, "cancel propagates without accepting", ref checks);
            var warped = Grid(false, false); warped.Positions[5].z = 0.000001f;
            Check(!HybridFinitePlaneReducer.Reduce(warped, 2000000).Accepted, "tiny nonplanarity rejected exactly", ref checks);
            var mixed = Grid(false, false); mixed.FaceMaterials[0] = 1;
            Check(!HybridFinitePlaneReducer.Reduce(mixed, 2000000).Accepted, "mixed material rejected", ref checks);
            var reversed = Grid(false, false);
            for (int i=0;i<reversed.Indices.Length;i+=3) { int t=reversed.Indices[i+1]; reversed.Indices[i+1]=reversed.Indices[i+2]; reversed.Indices[i+2]=t; }
            Check(HybridFinitePlaneReducer.Reduce(reversed, 2000000).Accepted, "consistent reversed winding preserved", ref checks);
            var tilted = Grid(false, false);
            for (int i=0;i<tilted.Positions.Length;++i) { var p=tilted.Positions[i]; tilted.Positions[i]=new Vector3(p.x,p.y,p.x+2*p.y); }
            Check(HybridFinitePlaneReducer.Reduce(tilted, 2000000).Accepted, "non-axis exact plane accepted", ref checks);
            var oversized = Input(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0)}, new int[4097*3]);
            var capped=HybridFinitePlaneReducer.Reduce(oversized, 2000000);
            Check(!capped.Accepted && capped.Reason.Contains("cap"), "production face cap enforced before inventory", ref checks);
            var limited=HybridFinitePlaneReducer.Reduce(plane, 600);
            Check(!limited.Accepted && limited.WorkUsed<=600, "bounded proof exhaustion rejects", ref checks);
            var signed = Grid(false,false); var exploded=new Vector3[signed.Indices.Length]; var explodedIndices=new int[exploded.Length];
            for(int i=0;i<exploded.Length;++i) { var p=signed.Positions[signed.Indices[i]]; p.z=(i/3)%2==0?0f:BitConverter.Int32BitsToSingle(int.MinValue); exploded[i]=p; explodedIndices[i]=i; }
            Check(!HybridFinitePlaneReducer.Reduce(Input(exploded,explodedIndices),2000000).Accepted,"signed-zero disconnected wedge ambiguity stays RAW",ref checks);
            return checks;
        }
        static void Check(bool value, string message, ref int count) { if (!value) throw new InvalidOperationException("Hybrid finite plane fixture: " + message); ++count; }
        static bool Equal(int[] a, int[] b) { if (a.Length != b.Length) return false; for (int i=0;i<a.Length;++i) if(a[i]!=b[i]) return false; return true; }
        static StructureProxyInput Grid(bool notch, bool hole)
        {
            var points = new Vector3[16]; for (int y=0;y<4;++y) for(int x=0;x<4;++x) points[y*4+x]=new Vector3(x,y,0);
            var indices = new List<int>();
            for(int y=0;y<3;++y) for(int x=0;x<3;++x) {
                if (notch && x==2 && y==2 || hole && x==1 && y==1) continue;
                int a=y*4+x,b=a+1,c=a+5,d=a+4; indices.AddRange(new[]{a,b,c,a,c,d});
            }
            return Input(points, indices.ToArray());
        }
        static StructureProxyInput Input(Vector3[] positions,int[] indices)
        {
            int count=indices.Length/3; var ids=new int[count]; for(int i=0;i<count;++i) ids[i]=i;
            return new StructureProxyInput {Positions=positions,Indices=indices,FaceOwners=new int[count],FaceMaterials=new int[count],SourceTriangleIds=ids};
        }
    }
}



