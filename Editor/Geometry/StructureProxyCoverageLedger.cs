using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Accounting is separate from geometric coverage. Replacement support IDs
    /// are not claims that a generated triangle is an original source triangle.</summary>
    internal sealed class StructureProxyCoverageLedger
    {
        internal enum Disposition { NativeReplacement, RawComponentFallback }
        internal sealed class SourceFace
        {
            internal readonly int OwnerId, NodeId, SourceId, LocalId, MaterialId;
            internal readonly string ComponentId;
            internal readonly Disposition TerminalDisposition;
            internal bool RetainedAsBakeDonor => true;
            internal SourceFace(StructureProxySourceComponents.Capture source, int face, string component, Disposition disposition)
            {
                OwnerId = source.Owner(face); NodeId = source.Node(face); SourceId = source.SourceId(face);
                LocalId = source.LocalId(face); MaterialId = source.Material(face); ComponentId = component; TerminalDisposition = disposition;
            }
        }
        internal sealed class OutputFace
        {
            internal readonly int OutputId;
            internal readonly string GeneratingComponentId;
            // -1 is synthetic/replacement support, never an invented face correspondence.
            internal readonly int ExactSourceFaceId;
            internal OutputFace(int outputId, string component, int sourceId)
            { OutputId = outputId; GeneratingComponentId = component; ExactSourceFaceId = sourceId; }
        }
        internal readonly ReadOnlyCollection<SourceFace> SourceFaces;
        internal readonly ReadOnlyCollection<OutputFace> OutputFaces;
        internal StructureProxyCoverageLedger(StructureProxySourceComponents.Inventory inventory,
            List<StructureProxyNativeSurfaceSimplifier.ComponentResult> components, int outputFaceCount)
        {
            var sourceRows = new List<SourceFace>(); var outputRows = new List<OutputFace>();
            var admitted = new HashSet<(int, int)>(); var domains = new HashSet<string>();
            foreach (var result in components) {
                if (!domains.Add(result.Component.Id)) throw new InvalidOperationException("Duplicate component disposition.");
                foreach (int f in result.Component.Faces) {
                    if (!admitted.Add((inventory.Source.Owner(f), inventory.Source.SourceId(f)))) throw new InvalidOperationException("Duplicate source disposition.");
                    sourceRows.Add(new SourceFace(inventory.Source, f, result.Component.Id, result.Disposition));
                }
                for (int i = 0; i < result.ExactSourceIds.Count; ++i)
                    outputRows.Add(new OutputFace(outputRows.Count, result.Component.Id, result.ExactSourceIds[i]));
            }
            if (sourceRows.Count != inventory.Source.FaceCount || outputRows.Count != outputFaceCount || domains.Count != inventory.Components.Count)
                throw new InvalidOperationException("Incomplete source/output disposition ledger.");
            SourceFaces = sourceRows.OrderBy(f => f.OwnerId).ThenBy(f => f.SourceId).ToList().AsReadOnly();
            OutputFaces = outputRows.AsReadOnly();
        }
    }
}
