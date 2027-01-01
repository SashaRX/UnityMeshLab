using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static partial class ReverseUvTransfer
    {
        // What the description of a projection reads of a mesh, taken on the editor thread.
        readonly struct DescribedMesh
        {
            internal readonly Vector3[] positions;
            internal readonly Vector2[] uv0;
            internal readonly int[] indices;
            internal DescribedMesh(Mesh mesh) {positions=mesh.vertices;uv0=mesh.uv;indices=mesh.triangles;}
        }

        internal static GroupedShellTransfer.TransferResult DescribeForwardProjection(Mesh target,Mesh source,int[] sources)
            =>DescribeForwardProjection(new DescribedMesh(target),target.uv2,new DescribedMesh(source),sources,CancellationToken.None);

        /// <summary>The same description, its shells and overlaps measured on a worker with <paramref name="useAsync"/>.</summary>
        internal static Task<GroupedShellTransfer.TransferResult> DescribeForwardProjectionAsync(Mesh target,Mesh source,int[] sources,
            bool useAsync,CancellationToken token=default)
        {
            var described=new DescribedMesh(target);var donor=new DescribedMesh(source);var uv=target.uv2;
            return RunForwardCpuWork(t=>DescribeForwardProjection(described,uv,donor,sources,t),useAsync,token);
        }

        static GroupedShellTransfer.TransferResult DescribeForwardProjection(DescribedMesh target,Vector2[] uv,DescribedMesh source,
            int[] sources,CancellationToken token)
        {
            var shells=UvShellExtractor.Extract(target.uv0,target.indices);
            var donorShells=UvShellExtractor.Extract(source.uv0,source.indices);
            var donorPositions=source.positions;
            var positions=target.positions;var indices=target.indices;
            var coverage=MeshGeometry.FaceVertexCoverage(indices,positions.Length,sources);
            var result=new GroupedShellTransfer.TransferResult {
                uv2=uv,vertexToSourceShell=sources,verticesTotal=coverage.total,verticesTransferred=coverage.transferred,
                targetShellToSourceShell=new int[shells.Count],targetShellMethod=new int[shells.Count],
                targetShellCentroids=new Vector3[shells.Count],targetShellMatchDistSqr=new float[shells.Count],
                targetShellStatus=new GroupedShellTransfer.ShellStatus[shells.Count],targetShellIssues=new int[shells.Count],
                faceToTargetShell=new int[indices.Length/3]
            };
            foreach(var shell in shells)
            {
                token.ThrowIfCancellationRequested();
                int id=shell.shellId;
                var labels=shell.vertexIndices.Select(v=>sources[v]).Where(v=>v>=0).GroupBy(v=>v)
                    .OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).ToArray();
                int donor=labels.Length==0?-1:labels[0].Key;
                result.targetShellToSourceShell[id]=donor;
                result.targetShellMethod[id]=labels.Length>1?2:0;
                if(donor<0) ++result.shellsUnmatched;else ++result.shellsMatched;
                if(labels.Length>1) ++result.shellsMerged;else ++result.shellsInterpolation;
                result.targetShellCentroids[id]=shell.vertexIndices.Aggregate(Vector3.zero,(sum,v)=>sum+positions[v])/shell.vertexIndices.Count;
                if(donor>=0)
                {
                    var group=donorShells[donor];
                    var center=group.vertexIndices.Aggregate(Vector3.zero,(sum,v)=>sum+donorPositions[v])/group.vertexIndices.Count;
                    result.targetShellMatchDistSqr[id]=(result.targetShellCentroids[id]-center).sqrMagnitude;
                }
                var quality=TransferCandidateQuality.Measure(shell,indices,positions,shell.vertexIndices.ToDictionary(v=>v,v=>uv[v]));
                int issues=Math.Max(quality.issues,quality.stretchedFaces+quality.invalidFaces);
                if(quality.overlapPairs>0 || !quality.overlapScanComplete) issues=Math.Max(issues,1);
                result.targetShellIssues[id]=issues;
                result.targetShellStatus[id]=donor<0?GroupedShellTransfer.ShellStatus.Unmatched:
                    issues==0?GroupedShellTransfer.ShellStatus.Accepted:
                    issues<=shell.faceIndices.Count*.3?GroupedShellTransfer.ShellStatus.Degraded:GroupedShellTransfer.ShellStatus.Poor;
                if(GroupedShellTransfer.CollapsedToPoint(shell,indices,positions,uv)) ++result.shellsCollapsedToPoint;
                foreach(int face in shell.faceIndices) result.faceToTargetShell[face]=id;
            }
            return result;
        }

        // What a recovery reads: clean inputs, the donor's faces within the stretch bound with
        // their charts, and the target its faces are projected from.
        sealed class ForwardDonor : IDisposable
        {
            internal bool unusable;
            internal ReverseUvInputs inputs;
            internal List<int> validFaces;
            // The original source's shell of each of its faces.
            internal int[] sourceFaceShells;
            Mesh donorMesh;
            Surface[] donor;
            // Captured on the editor thread: Unity mesh accessors are main-thread only.
            Surface target;

            static int[] FaceShells(Vector2[] uv,int[] triangles)
            {
                var faceShells=new int[triangles.Length/3];
                foreach(var shell in UvShellExtractor.Extract(uv,triangles)) foreach(int f in shell.faceIndices) faceShells[f]=shell.shellId;
                return faceShells;
            }

            /// <summary>Contacts the legacy layout already has, as ordered face pairs;
            /// null when that audit is incomplete.</summary>
            internal static HashSet<(int,int)> LegacyContacts(Vector2[] legacyUv,int[] indices,CancellationToken token,TransferPerformanceProfile performance)
            {
                UvAtlasDiagnostics.Report report;
                using(performance?.Accumulated("Forward seam contact audits"))
                    report=UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv=legacyUv,indices=indices,
                        charts=new int[legacyUv.Length]},token,comparisonBudget:2000000,collectConflicts:true);
                return report.complete?new HashSet<(int,int)>(report.conflicts.Select(p=>(Math.Min(p.a,p.b),Math.Max(p.a,p.b)))):null;
            }

            // Meshes are read and copied here, on the editor thread; what works through
            // the donor's faces runs on a worker when asynchronous.
            internal async Task Prepare(Mesh source,Mesh target,int resolution,Matrix4x4 renderedFrame,bool useAsync,CancellationToken token)
            {
                inputs=await ReverseUvInputs.PrepareAsync(new[] {new Level {lod=1,inputs=new[] {new Input {mesh=source,key=source.name}}},
                    new Level {lod=0,inputs=new[] {new Input {mesh=target,key=target.name}}}},useAsync,token);
                var cleanSource=inputs.levels[0].inputs[0].mesh;
                var vertices=cleanSource.vertices;var indices=cleanSource.triangles;var uv=cleanSource.uv2;
                if (uv.Length!=vertices.Length) {unusable=true;return;}
                var cleanFaces=inputs.levels[0].inputs[0].sourceFaces;
                var valid=new List<int>(); var faces=new List<int>();
                await RunForwardCpuWork(cancellation=>
                {
                    for(int t=0;t<indices.Length;t+=3)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (ForwardAnisotropy(vertices[indices[t]],vertices[indices[t+1]],vertices[indices[t+2]],
                            uv[indices[t]],uv[indices[t+1]],uv[indices[t+2]],renderedFrame)<=4)
                        {valid.Add(indices[t]);valid.Add(indices[t+1]);valid.Add(indices[t+2]);faces.Add(cleanFaces[t/3]);}
                    }
                },useAsync,token);
                validFaces=faces;
                if (valid.Count==0) {unusable=true;return;}
                donorMesh=UnityEngine.Object.Instantiate(cleanSource);
                donorMesh.subMeshCount=1;donorMesh.triangles=valid.ToArray();
                donor=Capture(new Level {lod=1,inputs=new[] {new Input {mesh=donorMesh,key=source.name}}},Vector3.zero);
                this.target=Capture(inputs.levels[1],Vector3.zero)[0];
                var sourceUv=source.uv;var sourceTriangles=source.triangles;
                await RunForwardCpuWork(cancellation=>
                {
                    int next=0;
                    foreach(var s in donor)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        for(int i=0;i<s.indices.Length;++i) s.pixels[i]=uv[s.indices[i]]*resolution;
                        AssignCharts(s,Enumerable.Range(0,s.faces.Length).ToArray(),ref next);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    sourceFaceShells=FaceShells(sourceUv,sourceTriangles);
                },useAsync,token);
            }

            /// <summary>The target's faces on the donor, with their corners snapped once. Changes the
            /// captured target, so it runs once.</summary>
            internal Surface ProjectTarget(Options options,CancellationToken token)
            {
                List<Chart> charts;
                using (options.performance?.Accumulated("Projection donor charts")) charts=Charts(donor);
                long queries=0;
                ProjectInitial(donor,new[] {target},charts,options,ref queries,token);
                return target;
            }

            public void Dispose()
            {
                if (donorMesh) UnityEngine.Object.DestroyImmediate(donorMesh);
                inputs?.Dispose();
            }
        }

        internal static Task RunForwardCpuWork(Action<CancellationToken> work,bool useAsync,CancellationToken token)
            =>RunForwardCpuWork<object>(t=>{work(t);return null;},useAsync,token);

        internal static async Task<T> RunForwardCpuWork<T>(Func<CancellationToken,T> work,bool useAsync,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!useAsync) return work(token);
            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
            var worker=Task.Run(()=>work(cancellation.Token),cancellation.Token);
            while(!worker.IsCompleted)
            {
                if(UvProgress.CancelRequested) cancellation.Cancel();
                // Await worker completion before releasing any owned mesh data.
                await Task.WhenAny(worker,Task.Delay(25,CancellationToken.None));
            }
            var result=await worker;
            // Work that ended without another look at its token: a cancelled run makes nothing of it.
            if(UvProgress.CancelRequested) cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
            return result;
        }

        // Transform edges rather than absolute positions: translation must not
        // introduce Float32 cancellation into the rendered stretch comparison.
        static double ForwardAnisotropy(Vector3 p,Vector3 q,Vector3 r,Vector2 a,Vector2 b,Vector2 c,Matrix4x4 renderedFrame)
            => TriangleAnisotropy(p,q,r,a,b,c,renderedFrame);
    }
}
