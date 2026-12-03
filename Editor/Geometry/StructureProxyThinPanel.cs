using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Opt-in reconstruction of one measured, minimal quad. This is not an arbitrary
    /// source-mesh fallback: two valid coplanar faces must prove one convex four-corner footprint.</summary>
    internal static class StructureProxyThinPanel
    {
        internal const string Kind = "MeasuredSourceQuad", Role = "SourceBackedPlanarPanel";
        internal static bool IsCandidate(StructureProxyInstancePrimitiveCandidate candidate) =>
            candidate.IsSourceBackedPanel || candidate.Kind == Kind || candidate.StructuralRole == Role;

        internal static bool TryBuild(StructureProxyInput input, int owner, List<int> faces,
            StructureProxySettings settings, CancellationToken token,
            out StructureProxyInstancePrimitiveCandidate candidate, out string reason)
        {
            token.ThrowIfCancellationRequested(); candidate = null; reason = "requires exactly two source faces";
            if (settings?.Persistent == null || !settings.Persistent.SupplementInstancePrimitives || faces == null || faces.Count != 2) return false;
            if (input?.Positions == null || input.Owners == null || owner < 0 || owner >= input.Owners.Length ||
                input.Indices == null || input.FaceOwners == null || input.SourceTriangleIds == null ||
                input.FaceLocalTriangleIds == null || input.SourceTriangleIds.Length != input.Indices.Length / 3 ||
                input.FaceLocalTriangleIds.Length != input.SourceTriangleIds.Length || input.FaceOwners.Length != input.SourceTriangleIds.Length)
            { reason = "missing source/local-face provenance"; return false; }
            int ownerFaces = 0; foreach (int id in input.FaceOwners) if (id == owner) ownerFaces++;
            if (ownerFaces != 2 || faces[0] == faces[1]) return false;
            var points = new List<Vector3>(); var indices = new int[6]; var sourceIds = new int[2]; var normals = new Vector3[2];
            float area = 0;
            for (int f = 0; f < 2; f++) {
                int face = faces[f];
                if (face < 0 || face >= input.FaceOwners.Length || input.FaceOwners[face] != owner ||
                    input.SourceTriangleIds[face] < 0 || input.FaceLocalTriangleIds[face] < 0)
                { reason = "invalid source-face ownership"; return false; }
                sourceIds[f] = input.SourceTriangleIds[face];
                for (int c = 0; c < 3; c++) {
                    int index = input.Indices[face * 3 + c];
                    if (index < 0 || index >= input.Positions.Length) { reason = "invalid source vertex"; return false; }
                    var point = input.Positions[index];
                    if (!Finite(point.x) || !Finite(point.y) || !Finite(point.z)) { reason = "nonfinite source vertex"; return false; }
                    int corner = points.FindIndex(p => p.Equals(point));
                    if (corner < 0) { corner = points.Count; points.Add(point); }
                    indices[f * 3 + c] = corner;
                }
                var cross = Vector3.Cross(points[indices[f * 3 + 1]] - points[indices[f * 3]], points[indices[f * 3 + 2]] - points[indices[f * 3]]);
                if (!Finite(cross.magnitude) || cross.magnitude <= 2e-10f) { reason = "degenerate source triangle"; return false; }
                area += cross.magnitude * .5f; normals[f] = cross.normalized;
            }
            if (sourceIds[0] == sourceIds[1] || input.FaceLocalTriangleIds[faces[0]] == input.FaceLocalTriangleIds[faces[1]])
            { reason = "duplicate source/local-face identity"; return false; }
            if (points.Count != 4 || !TryBoundary(indices, out var boundary)) { reason = "not one connected four-corner footprint"; return false; }
            var bounds = new Bounds(points[0], Vector3.zero); foreach (var point in points) bounds.Encapsulate(point);
            float tolerance = Mathf.Max(1e-6f, bounds.size.magnitude * 1e-6f);
            if (Vector3.Dot(normals[0], normals[1]) < .999999f) { reason = "inconsistent or nonplanar normals"; return false; }
            foreach (var point in points) if (Mathf.Abs(Vector3.Dot(point - points[0], normals[0])) > tolerance)
            { reason = "nonplanar footprint"; return false; }
            var u = (points[boundary[1]] - points[boundary[0]]).normalized; var v = Vector3.Cross(normals[0], u);
            var polygon = new Vector2[4];
            for (int i = 0; i < 4; i++) polygon[i] = Project(points[boundary[i]] - points[0], u, v);
            float minimumWidth = float.MaxValue;
            for (int i = 0; i < 4; i++) {
                var edge = polygon[(i + 1) % 4] - polygon[i]; var next = polygon[(i + 2) % 4] - polygon[(i + 1) % 4];
                if (Cross(edge, next) <= tolerance * tolerance) { reason = "nonconvex or collapsed footprint"; return false; }
                var across = new Vector2(-edge.y, edge.x).normalized; float lo = float.MaxValue, hi = float.MinValue;
                foreach (var point in polygon) { float t = Vector2.Dot(point, across); lo = Mathf.Min(lo, t); hi = Mathf.Max(hi, t); }
                minimumWidth = Mathf.Min(minimumWidth, hi - lo);
            }
            if (area < Mathf.Max(settings.MinimumComponentArea, settings.CellSize * settings.CellSize) ||
                minimumWidth < Mathf.Max(settings.CellSize * .5f, tolerance * 4))
            { reason = "insufficient measured area or width"; return false; }
            // Reconstruct the proven quadrilateral with its measured diagonal. Fresh buffers contain
            // only its four corners and two faces, retaining exact captured coordinates and winding.
            candidate = new StructureProxyInstancePrimitiveCandidate {
                OwnerId = owner, IsSourceBackedPanel = true, Kind = Kind, StructuralRole = Role,
                Positions = points.ToArray(), Indices = indices, Normals = new[] { normals[0], normals[0], normals[0], normals[0] },
                InputTriangleIndices = faces.ToArray(), SourceTriangleIds = sourceIds,
                TriangleInputTriangleIndices = new[] { new[] { faces[0] }, new[] { faces[1] } },
                HasContinuousSurfaceErrorBound = true, ContinuousSurfaceErrorUpperBound = 0,
                SampledCaptureSurfaceErrorUpperBound = 0 };
            reason = "measured connected planar quad; exact captured footprint and one-to-one face provenance";
            return true;
        }

        internal static bool Validate(StructureProxyInstancePrimitiveCandidate candidate, StructureProxyInput input,
            StructureProxySettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (candidate == null || !candidate.IsSourceBackedPanel || candidate.Kind != Kind || candidate.StructuralRole != Role ||
                candidate.InputTriangleIndices == null || candidate.SourceTriangleIds == null || candidate.Positions == null ||
                candidate.Indices == null || candidate.TriangleInputTriangleIndices == null || !candidate.HasContinuousSurfaceErrorBound ||
                candidate.ContinuousSurfaceErrorUpperBound != 0 || candidate.SampledCaptureSurfaceErrorUpperBound != 0 ||
                candidate.MeasuredParts != null || candidate.HasMeasuredProfile || candidate.IsMeasuredSlab) return false;
            if (!TryBuild(input, candidate.OwnerId, new List<int>(candidate.InputTriangleIndices), settings, token, out var expected, out _)) return false;
            if (candidate.Positions.Length != 4 || candidate.Indices.Length != 6 || candidate.SourceTriangleIds.Length != 2 ||
                candidate.TriangleInputTriangleIndices.Length != 2) return false;
            for (int i = 0; i < 4; i++) if (!candidate.Positions[i].Equals(expected.Positions[i])) return false;
            for (int i = 0; i < 6; i++) if (candidate.Indices[i] != expected.Indices[i]) return false;
            for (int i = 0; i < 2; i++) if (candidate.SourceTriangleIds[i] != expected.SourceTriangleIds[i] ||
                candidate.TriangleInputTriangleIndices[i] == null || candidate.TriangleInputTriangleIndices[i].Length != 1 ||
                candidate.TriangleInputTriangleIndices[i][0] != expected.InputTriangleIndices[i]) return false;
            return true;
        }

        // Screen the complete projected footprint, not merely centroid rays. Clip each retained
        // triangle to the outward half-space, then reject positive-area overlap with the quad.
        // This conservative screen also sees supports appended earlier in this assembly call.
        internal static bool ProxyVisible(StructureProxyInstancePrimitiveCandidate panel, List<Vector3> positions,
            List<int> indices, float epsilon, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!TryBoundary(panel.Indices, out var boundary)) return false;
            var origin = panel.Positions[0]; var a = panel.Positions[panel.Indices[0]];
            var n = Vector3.Cross(panel.Positions[panel.Indices[1]] - a, panel.Positions[panel.Indices[2]] - a).normalized;
            var u = (panel.Positions[boundary[1]] - panel.Positions[boundary[0]]).normalized; var v = Vector3.Cross(n, u);
            var quad = new Vector2[4]; for (int i = 0; i < 4; i++) quad[i] = Project(panel.Positions[boundary[i]] - origin, u, v);
            for (int f = 0; f < indices.Count; f += 3) {
                token.ThrowIfCancellationRequested(); var projected = new List<Vector3>(3);
                for (int c = 0; c < 3; c++) { var p = positions[indices[f + c]] - origin; projected.Add(new Vector3(Vector3.Dot(p,u),Vector3.Dot(p,v),Vector3.Dot(p,n))); }
                var front = ClipDepth(projected, epsilon); if (front.Count < 3) continue;
                var polygon = new List<Vector2>(); foreach (var p in front) polygon.Add(new Vector2(p.x,p.y));
                for (int edge = 0; edge < 4 && polygon.Count >= 3; edge++) polygon = ClipEdge(polygon, quad[edge], quad[(edge+1)%4]);
                double twiceArea = 0; for (int i = 0; i < polygon.Count; i++) twiceArea += Cross(polygon[i],polygon[(i+1)%polygon.Count]);
                if (Math.Abs(twiceArea) > Math.Max(2.0 * epsilon * epsilon, 1e-10)) return false;
            }
            return true;
        }

        // This is only a narrowly proved redundant-panel omission, not a global source-error
        // certificate. Plane grouping and contour tolerance never create omission permission.
        internal static float BackingAllowance(StructureProxySettings settings)
        {
            var p = settings?.Persistent; if (p == null) return 0;
            float limit = float.MaxValue; bool enabled = false;
            if (p.EnableCoarseShell) {
                if (!Finite(p.MaximumCoarseShellSurfaceError) || p.MaximumCoarseShellSurfaceError < 0) return 0;
                enabled = true; limit = Mathf.Min(limit, p.MaximumCoarseShellSurfaceError);
            }
            if (p.EnableBoundedBoundaryCleanup) {
                if (!Finite(p.MaximumBoundedBoundarySurfaceError) || p.MaximumBoundedBoundarySurfaceError < 0) return 0;
                enabled = true; limit = Mathf.Min(limit, p.MaximumBoundedBoundarySurfaceError);
            }
            if (!enabled || !Finite(settings.PlaneDistanceTolerance) || !Finite(settings.ContourTolerance) ||
                settings.PlaneDistanceTolerance < 0 || settings.ContourTolerance < 0) return 0;
            return Mathf.Min(limit, Mathf.Min(settings.PlaneDistanceTolerance, settings.ContourTolerance));
        }

        internal static bool CoveredByRetainedSurface(StructureProxyInstancePrimitiveCandidate panel,
            List<Vector3> positions, List<int> indices, float allowance, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); if (!(allowance > 0) || !Finite(allowance)) return false;
            var slots = new Dictionary<Vector3,int>(); var points = new List<Vector3>(); var welded = new int[positions.Count];
            for (int i=0;i<positions.Count;i++) {
                token.ThrowIfCancellationRequested(); var point=positions[i];
                if (!slots.TryGetValue(point,out int slot)) { slot=points.Count;slots.Add(point,slot);points.Add(point); }
                welded[i]=slot;
            }
            var edges = new Dictionary<(int,int),List<int>>();
            for (int f=0;f<indices.Count;f+=3) {
                token.ThrowIfCancellationRequested();
                var triangle = new[] { positions[indices[f]], positions[indices[f+1]], positions[indices[f+2]] };
                if (Covers(panel,triangle,new[]{0,1,2},new[]{0,1,2},allowance)) return true;
                for (int c=0;c<3;c++) {
                    int a=welded[indices[f+c]],b=welded[indices[f+(c+1)%3]];if(a==b)continue;
                    var key=(Math.Min(a,b),Math.Max(a,b));
                    if(!edges.TryGetValue(key,out var faces))edges.Add(key,faces=new List<int>());faces.Add(f);
                }
            }
            foreach(var pair in edges) {
                token.ThrowIfCancellationRequested();if(pair.Value.Count!=2)continue;
                var corners=new List<Vector3>();var pairIndices=new int[6];
                for(int f=0;f<2;f++)for(int c=0;c<3;c++) {
                    var point=positions[indices[pair.Value[f]+c]];int index=corners.FindIndex(p=>p.Equals(point));
                    if(index<0){index=corners.Count;corners.Add(point);}pairIndices[f*3+c]=index;
                }
                if(corners.Count!=4||!TryBoundary(pairIndices,out var boundary))continue;
                if(Covers(panel,corners.ToArray(),pairIndices,boundary,allowance))return true;
            }
            return false;
        }

        static bool Covers(StructureProxyInstancePrimitiveCandidate panel, Vector3[] retained, int[] triangles,
            int[] boundary, double allowance)
        {
            var a=new D3(retained[triangles[0]]);var raw=D3.Cross(new D3(retained[triangles[1]])-a,new D3(retained[triangles[2]])-a);
            double length=Math.Sqrt(D3.Dot(raw,raw));if(!(length>1e-12)||double.IsInfinity(length))return false;var normal=raw*(1/length);
            var pa=new D3(panel.Positions[panel.Indices[0]]);var pn=D3.Cross(new D3(panel.Positions[panel.Indices[1]])-pa,new D3(panel.Positions[panel.Indices[2]])-pa);
            double pl=Math.Sqrt(D3.Dot(pn,pn));if(!(pl>0)||D3.Dot(normal,pn*(1/pl))<.999)return false;
            for(int f=3;f<triangles.Length;f+=3) {
                var x=new D3(retained[triangles[f]]);var faceNormal=D3.Cross(new D3(retained[triangles[f+1]])-x,new D3(retained[triangles[f+2]])-x);
                double faceLength=Math.Sqrt(D3.Dot(faceNormal,faceNormal));
                if(!(faceLength>1e-12)||D3.Dot(faceNormal*(1/faceLength),normal)<.999999 ||
                    D3.Dot(faceNormal*(1/faceLength),pn*(1/pl))<.999)return false;
            }
            double scale=1,offPlane=0;
            foreach(var point in retained){var q=new D3(point)-a;scale=Math.Max(scale,Math.Sqrt(D3.Dot(q,q)));offPlane=Math.Max(offPlane,Math.Abs(D3.Dot(q,normal)));}
            // A pair is coplanar only to numeric precision. Reserve its complete vertex residual
            // in the distance allowance: barycentric interpolation then bounds the actual second
            // face, rather than incorrectly treating its projection as the retained surface.
            if(offPlane>scale*1e-6)return false;
            for(int i=0;i<boundary.Length;i++) {
                var p=new D3(retained[boundary[i]]);var q=new D3(retained[boundary[(i+1)%boundary.Length]]);var r=new D3(retained[boundary[(i+2)%boundary.Length]]);
                if(D3.Dot(D3.Cross(q-p,r-q),normal)<=scale*scale*1e-14)return false;
            }
            double roundoff=scale*1e-12;
            foreach(var point in panel.Positions) {
                var p=new D3(point);
                if(Math.Abs(D3.Dot(p-a,normal))+offPlane+roundoff>allowance)return false;
                for(int edge=0;edge<boundary.Length;edge++) {
                    var x=new D3(retained[boundary[edge]]);var y=new D3(retained[boundary[(edge+1)%boundary.Length]]);
                    double side=D3.Dot(D3.Cross(y-x,p-x),normal);
                    // No outward footprint tolerance. Near-boundary nonzero roundoff declines
                    // redundancy; exact boundary contact remains valid for measured equal quads.
                    if(side<0 || side>0 && side<scale*scale*1e-13)return false;
                }
            }
            return true;
        }

        readonly struct D3
        {
            readonly double x,y,z;
            internal D3(Vector3 p){x=p.x;y=p.y;z=p.z;}
            D3(double x,double y,double z){this.x=x;this.y=y;this.z=z;}
            public static D3 operator -(D3 a,D3 b)=>new D3(a.x-b.x,a.y-b.y,a.z-b.z);
            public static D3 operator *(D3 a,double b)=>new D3(a.x*b,a.y*b,a.z*b);
            internal static double Dot(D3 a,D3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;
            internal static D3 Cross(D3 a,D3 b)=>new D3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);
        }

        static List<Vector3> ClipDepth(List<Vector3> polygon, float depth)
        {
            var output = new List<Vector3>(); var previous = polygon[polygon.Count-1]; float pd = previous.z-depth;
            foreach (var point in polygon) {
                float d = point.z-depth;
                if ((d >= 0) != (pd >= 0)) output.Add(previous + (point-previous) * (pd/(pd-d)));
                if (d >= 0) output.Add(point); previous=point; pd=d;
            }
            return output;
        }
        static List<Vector2> ClipEdge(List<Vector2> polygon, Vector2 a, Vector2 b)
        {
            var output = new List<Vector2>(); var previous = polygon[polygon.Count-1]; float pd = Cross(b-a,previous-a);
            foreach (var point in polygon) {
                float d = Cross(b-a,point-a);
                if ((d >= 0) != (pd >= 0)) output.Add(previous + (point-previous) * (pd/(pd-d)));
                if (d >= 0) output.Add(point); previous=point; pd=d;
            }
            return output;
        }
        static bool TryBoundary(int[] indices, out int[] boundary)
        {
            boundary = null; if (indices == null || indices.Length != 6) return false;
            var counts = new Dictionary<(int,int),int>(); var directed = new Dictionary<(int,int),(int,int)>();
            for (int f=0;f<6;f+=3) for (int c=0;c<3;c++) {
                int a=indices[f+c],b=indices[f+(c+1)%3]; if(a==b)return false;
                var key=(Math.Min(a,b),Math.Max(a,b)); counts.TryGetValue(key,out int count);counts[key]=count+1;
                if(count==0)directed[key]=(a,b);else if(directed[key]!=(b,a))return false;
            }
            var next = new Dictionary<int,int>(); int shared=0;
            foreach(var pair in counts) {
                if(pair.Value==2){shared++;continue;} if(pair.Value!=1)return false;
                var edge=directed[pair.Key];if(next.ContainsKey(edge.Item1))return false;next.Add(edge.Item1,edge.Item2);
            }
            if(shared!=1||next.Count!=4||!next.ContainsKey(0))return false;
            boundary=new int[4];int current=0;var seen=new HashSet<int>();
            for(int i=0;i<4;i++){if(!seen.Add(current)||!next.TryGetValue(current,out int after))return false;boundary[i]=current;current=after;}
            return current==0;
        }
        static Vector2 Project(Vector3 p, Vector3 u, Vector3 v) => new Vector2(Vector3.Dot(p,u),Vector3.Dot(p,v));
        static float Cross(Vector2 a, Vector2 b) => a.x*b.y-a.y*b.x;
        static bool Finite(float value) => !float.IsNaN(value)&&!float.IsInfinity(value);
    }
}
