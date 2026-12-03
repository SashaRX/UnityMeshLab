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
        /// <summary>A complete retained domain, with a stable unique identity. Input arrays must
        /// remain stable during a call; the captured contract never retains these arrays.</summary>
        internal readonly struct NeighborMesh
        {
            internal readonly string Id;
            internal readonly Vector3[] Vertices;
            internal readonly int[] Indices;
            internal NeighborMesh(string id, Vector3[] vertices, int[] indices)
            { Id = id; Vertices = vertices; Indices = indices; }
        }

        sealed class NamedMesh
        {
            internal readonly string Id;
            internal readonly Triangle[] Triangles;
            internal NamedMesh(string id, Triangle[] triangles) { Id = id; Triangles = triangles; }
        }

        sealed class NeighborContract
        {
            internal readonly NamedMesh Mesh;
            internal readonly List<Segment> Contacts;
            internal readonly bool NearPair;
            internal NeighborContract(NamedMesh mesh, List<Segment> contacts, bool nearPair)
            { Mesh = mesh; Contacts = contacts; NearPair = nearPair; }
        }

        /// <summary>Detached, immutable exact snapshot of replacement-to-retained interfaces.
        /// Retained-to-retained interactions and retained self-validity are not certified here;
        /// the caller must separately certify any retained edits and supply the complete assembly.
        /// This is not a source surface, aperture, material or publication certificate.</summary>
        internal sealed class ReplacementContract
        {
            readonly Triangle[] original;
            readonly NeighborContract[] neighbors;
            readonly Q nearDistance;

            internal ReplacementContract(Vector3[] vertices, int[] indices, NeighborMesh[] retained,
                float distance, Budget budget)
            {
                nearDistance = Q.FromFloat(distance);
                original = ReadMesh(vertices, indices, budget);
                var boundary = ReplacementBoundary(original, budget);
                var meshes = ReadReplacementNeighbors(retained, budget);
                var complete = CompleteRetained(meshes, budget);
                var retainedBoundary = FindBoundary(complete, budget);
                neighbors = new NeighborContract[meshes.Length];
                for (int i = 0; i < meshes.Length; ++i) {
                    var contacts = ReplacementContacts(original, boundary, meshes[i].Triangles,
                        complete, retainedBoundary, nearDistance, budget, out bool near);
                    neighbors[i] = new NeighborContract(meshes[i], contacts, near);
                }
            }

            internal void Check(Vector3[] vertices, int[] indices, NeighborMesh[] retained, Budget budget)
            {
                var candidate = ReadMesh(vertices, indices, budget);
                var candidateBoundary = ReplacementBoundary(candidate, budget);
                var current = ReadReplacementNeighbors(retained, budget);
                if (current.Length != neighbors.Length) throw new Rejected("Current retained domain identities differ from the frozen assembly.");
                for (int i = 0; i < current.Length; ++i) {
                    budget.Step();
                    if (!StringComparer.Ordinal.Equals(current[i].Id, neighbors[i].Mesh.Id))
                        throw new Rejected("Current retained domain identities differ from the frozen assembly.");
                }
                var complete = CompleteRetained(current, budget);
                var retainedBoundary = FindBoundary(complete, budget);
                bool candidateUnchanged = SameReplacementMesh(original, candidate, budget);
                for (int i = 0; i < current.Length; ++i) {
                    var frozen = neighbors[i];
                    var contacts = ReplacementContacts(candidate, candidateBoundary, current[i].Triangles,
                        complete, retainedBoundary, nearDistance, budget, out bool near);
                    foreach (var contact in frozen.Contacts) {
                        budget.Step();
                        if (!CoversReplacementContact(contact, contacts, budget))
                            throw new Rejected("Lost baseline contact with retained domain " + current[i].Id + ".");
                    }
                    foreach (var contact in contacts) {
                        budget.Step();
                        if (!CoversReplacementContact(contact, frozen.Contacts, budget))
                            throw new Rejected("New contact with retained domain " + current[i].Id + ".");
                    }
                    // Deliberately conservative v1: an AABB near pair is never permission to
                    // enlarge a gap. Any mesh change on either side freezes the whole pair.
                    // This includes exact-contact pairs: touching at one point or span does not
                    // prove that an approximate seam elsewhere in those triangles is unchanged.
                    // Zero distance still guards closed AABB overlap; it never disables the guard.
                    if ((frozen.NearPair || near) && (!candidateUnchanged ||
                        !SameReplacementMesh(frozen.Mesh.Triangles, current[i].Triangles, budget)))
                        throw new Rejected("Changed geometry affects a conservative near-contact pair with retained domain " + current[i].Id + ".");
                }
            }
        }

        internal static Result CaptureReplacementContract(Vector3[] originalVertices, int[] originalIndices,
            NeighborMesh[] frozenNeighbors, float nearDistance, int maxWork, CancellationToken token,
            out ReplacementContract contract)
        {
            contract = null;
            if (maxWork <= 0) return new Result(false, 0, "Invalid work budget.");
            if (float.IsNaN(nearDistance) || float.IsInfinity(nearDistance) || nearDistance < 0)
                return new Result(false, 0, "Invalid near-contact guard distance.");
            var budget = new Budget(maxWork, token);
            try {
                budget.Step(0);
                var snapshot = new ReplacementContract(originalVertices, originalIndices, frozenNeighbors, nearDistance, budget);
                budget.Step(0);
                contract = snapshot;
                return new Result(true, budget.Used, string.Empty);
            }
            catch (Rejected ex) { return new Result(false, budget.Used, ex.Message); }
            catch (InvalidOperationException ex) when (ex.InnerException is Rejected) {
                return new Result(false, budget.Used, ex.InnerException.Message);
            }
        }

        internal static Result CertifyReplacement(ReplacementContract contract, Vector3[] candidateVertices,
            int[] candidateIndices, NeighborMesh[] currentNeighbors, int maxWork, CancellationToken token = default)
        {
            if (contract == null) return new Result(false, 0, "Missing frozen replacement contract.");
            if (maxWork <= 0) return new Result(false, 0, "Invalid work budget.");
            var budget = new Budget(maxWork, token);
            try {
                budget.Step(0);
                contract.Check(candidateVertices, candidateIndices, currentNeighbors, budget);
                budget.Step(0);
                return new Result(true, budget.Used, string.Empty);
            }
            catch (Rejected ex) { return new Result(false, budget.Used, ex.Message); }
            catch (InvalidOperationException ex) when (ex.InnerException is Rejected) {
                return new Result(false, budget.Used, ex.InnerException.Message);
            }
        }

        static Boundary ReplacementBoundary(Triangle[] mesh, Budget budget)
        {
            ValidateCandidate(mesh, budget);
            var boundary = FindBoundary(mesh, budget);
            if (boundary.Nonmanifold.Count != 0) throw new Rejected("Replacement domain has a nonmanifold edge.");
            return boundary;
        }

        static NamedMesh[] ReadReplacementNeighbors(NeighborMesh[] meshes, Budget budget)
        {
            if (meshes == null) throw new Rejected("Missing complete retained domain list.");
            if (meshes.Length > MaximumCells) throw new Rejected("Retained domain cell budget exhausted.");
            var result = new NamedMesh[meshes.Length];
            var identities = new HashSet<string>(StringComparer.Ordinal);
            int vertices = 0, triangles = 0;
            for (int i = 0; i < meshes.Length; ++i) {
                budget.Step(); var mesh = meshes[i];
                if (string.IsNullOrEmpty(mesh.Id) || mesh.Id.Length > MaximumCells || !identities.Add(mesh.Id))
                    throw new Rejected("Missing, excessive or duplicate retained domain identity.");
                if (mesh.Vertices == null || mesh.Indices == null || mesh.Vertices.Length > MaximumCells - vertices ||
                    mesh.Indices.Length / 3 > MaximumCells - triangles)
                    throw new Rejected("Retained geometry cell budget exhausted or missing geometry.");
                vertices += mesh.Vertices.Length; triangles += mesh.Indices.Length / 3;
                result[i] = new NamedMesh(mesh.Id, ReadMesh(mesh.Vertices, mesh.Indices, budget));
            }
            Array.Sort(result, (a, b) => { budget.Step(); return StringComparer.Ordinal.Compare(a.Id, b.Id); });
            return result;
        }

        static Triangle[] CompleteRetained(NamedMesh[] meshes, Budget budget)
        {
            var triangles = new List<Triangle>();
            foreach (var mesh in meshes)
                foreach (var triangle in mesh.Triangles) { budget.Step(); triangles.Add(triangle); }
            return triangles.ToArray();
        }

        static List<Segment> ReplacementContacts(Triangle[] candidate, Boundary candidateBoundary,
            Triangle[] neighbor, Triangle[] complete, Boundary retainedBoundary, Q nearDistance,
            Budget budget, out bool nearPair)
        {
            var contacts = new List<Segment>(); nearPair = false;
            foreach (var first in candidate)
                foreach (var second in neighbor) {
                    budget.Step();
                    nearPair |= ReplacementBoxesNear(first, second, nearDistance, budget);
                    var contact = Intersect(first, second, budget);
                    if (contact == null) continue;
                    if (contact.Area) throw new Rejected("Positive-area replacement/retained overlap.");
                    if (!Covered(contact.Span, candidateBoundary.Edges, budget) ||
                        !Covered(contact.Span, retainedBoundary.Edges, budget))
                        throw new Rejected("Replacement contact is not on the boundary of both complete meshes.");
                    ValidateExistingContact(contact.Span, complete, retainedBoundary, budget);
                    if (contacts.Count >= MaximumCells) throw new Rejected("Replacement contact cell budget exhausted.");
                    contacts.Add(contact.Span);
                }
            return contacts;
        }

        static bool CoversReplacementContact(Segment contact, List<Segment> union, Budget budget)
        {
            if (!contact.A.Equals(contact.B)) return Covered(contact, union, budget);
            foreach (var span in union) {
                budget.Step();
                if (span.A.Equals(span.B) ? span.A.Equals(contact.A) : Contains(span, contact.A)) return true;
            }
            return false;
        }

        static bool SameReplacementMesh(Triangle[] first, Triangle[] second, Budget budget)
        {
            budget.Step(); if (first.Length != second.Length) return false;
            for (int i = 0; i < first.Length; ++i)
                for (int j = 0; j < 3; ++j) {
                    budget.Step(); if (!first[i].Points[j].Equals(second[i].Points[j])) return false;
                }
            return true;
        }

        static bool ReplacementBoxesNear(Triangle first, Triangle second, Q distance, Budget budget)
        {
            // Exact rational differences of the original float extrema avoid rounding the
            // expansion inwards. False positives only freeze more geometry; they never admit it.
            budget.Step();
            return Q.FromDouble(first.MinX) - Q.FromDouble(second.MaxX) <= distance &&
                Q.FromDouble(second.MinX) - Q.FromDouble(first.MaxX) <= distance &&
                Q.FromDouble(first.MinY) - Q.FromDouble(second.MaxY) <= distance &&
                Q.FromDouble(second.MinY) - Q.FromDouble(first.MaxY) <= distance &&
                Q.FromDouble(first.MinZ) - Q.FromDouble(second.MaxZ) <= distance &&
                Q.FromDouble(second.MinZ) - Q.FromDouble(first.MaxZ) <= distance;
        }
    }
}
