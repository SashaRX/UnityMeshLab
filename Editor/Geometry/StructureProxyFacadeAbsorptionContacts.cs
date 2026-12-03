using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyProfileIntersections
    {
        /// <summary>Deletion-only joint absorption contact gate. Every exact contact between a
        /// removed detail and retained non-backing geometry must also lie on the unchanged backing
        /// surface. This does not certify near-contact gaps, material baking, or global manifoldness.
        /// Positive-area external overlaps reject conservatively. The complete retained list is owned
        /// by the caller; the backing itself is omitted because its geometry stays byte-for-byte.</summary>
        internal static Result CertifyAbsorptionContacts(Vector3[] removedVertices,int[] removedIndices,
            Vector3[] retainedVertices,int[] retainedIndices,Vector3[] wallVertices,int[] wallIndices,
            int maxWork,CancellationToken token = default)
        {
            if (maxWork <= 0) return new Result(false,0,"Invalid work budget.");
            var budget = new Budget(maxWork,token); int removedIndex = -1,retainedIndex = -1;
            try {
                var removed = ReadMesh(removedVertices,removedIndices,budget);
                var retained = ReadMesh(retainedVertices,retainedIndices,budget);
                var wall = ReadMesh(wallVertices,wallIndices,budget);
                for (int i = 0; i < removed.Length; ++i) {
                    removedIndex = i;
                    for (int j = 0; j < retained.Length; ++j) {
                        retainedIndex = j; budget.Step(); var contact = Intersect(removed[i],retained[j],budget);
                        if (contact == null) continue;
                        if (contact.Area) throw new Rejected("Positive-area removed-detail/external-retained overlap.");
                        if (!AbsorptionCoveredBySurface(contact.Span,wall,budget))
                            throw new Rejected("Removed detail has a retained external contact away from its unchanged backing wall.");
                    }
                }
                budget.Step(0); return new Result(true,budget.Used,string.Empty);
            }
            catch (Rejected ex) { return new Result(false,budget.Used,ex.Message,removedIndex,retainedIndex); }
        }
        static bool AbsorptionCoveredBySurface(Segment span,Triangle[] wall,Budget budget)
        {
            var ranges = new List<Range>();
            foreach (var triangle in wall) {
                budget.Step();
                if (!triangle.Distance(span.A).IsZero || !triangle.Distance(span.B).IsZero) continue;
                int axis = FirstAxis(triangle.Normal),orientation = Orient(triangle.Points[0],triangle.Points[1],triangle.Points[2],axis).Sign;
                Q low = 0,high = 1; bool outside = false;
                for (int edge = 0; edge < 3; ++edge) {
                    budget.Step(); var a = triangle.Points[edge]; var b = triangle.Points[(edge+1)%3];
                    Q start = Orient(a,b,span.A,axis)*orientation,end = Orient(a,b,span.B,axis)*orientation,change = end-start;
                    if (change.IsZero) { if (start < 0) { outside = true; break; } }
                    else if (change > 0) low = Max(low,-start/change);
                    else high = Min(high,-start/change);
                    if (low > high) { outside = true; break; }
                }
                if (!outside) ranges.Add(new Range(low,high));
            }
            for (int i = 1; i < ranges.Count; ++i) {
                var item = ranges[i]; int j = i-1;
                while (j >= 0) { budget.Step(); if (ranges[j].Low <= item.Low) break; ranges[j+1] = ranges[j]; --j; }
                ranges[j+1] = item;
            }
            Q covered = 0;
            foreach (var range in ranges) { budget.Step(); if (range.Low > covered) return false; covered = Max(covered,range.High); if (covered >= 1) return true; }
            return false;
        }
    }
}
