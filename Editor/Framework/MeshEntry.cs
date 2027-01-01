// MeshEntry.cs — Per-renderer mesh state shared across all tools.

using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Per-renderer mesh state shared across all tools.
    /// Created by <see cref="UvToolContext.Refresh"/> when a LODGroup is selected.
    /// Working meshes are destroyed by <see cref="UvToolHub.OnDisable"/> and
    /// <c>UvTransferWorkflow.ResetWorkingCopies</c>.
    /// </summary>
    public class MeshEntry
    {
        internal MeshEntry PreviewCopy(Mesh displayMesh)
        {
            var copy = (MeshEntry)MemberwiseClone();
            copy.originalMesh = displayMesh;
            copy.repackedMesh = copy.transferredMesh = null;
            copy.forwardUvReference = null;
            return copy;
        }

        /// <summary>
        /// A copy of the entry as it is now, for a job that reads it over several frames: a change the tab
        /// makes to the entry meanwhile (its Include box) does not reach the copy. The meshes are shared.
        /// </summary>
        internal MeshEntry Snapshot() => (MeshEntry)MemberwiseClone();

        public int lodIndex;
        public Renderer renderer;

        /// <summary>
        /// Channels a tool wrote into this entry's mesh for a save (Vertex AO's channel): they go
        /// into the file as edits, never compared with <see cref="fbxMesh"/>, which the tool's
        /// Apply may have changed in memory (its dirty mark gone with a Save Project).
        /// </summary>
        internal FbxExportIntent writtenChannels;
        public MeshFilter meshFilter;

        /// <summary>
        /// Working copy of the mesh. Initially == <see cref="fbxMesh"/>.
        /// Replaced with a modified copy after weld or symmetry-split steps.
        /// Destroyed on reset only when it differs from fbxMesh (i.e. was cloned).
        /// </summary>
        public Mesh originalMesh;
        internal ForwardUvReference forwardUvReference;

        /// <summary>UV0 is temporary planar data, awaiting a real unwrap.</summary>
        public bool draftUv => MeshUvState.IsDraft(originalMesh);

        /// <summary>
        /// The imported FBX asset mesh — owned by the Unity asset database.
        /// Never destroyed by the tool. Set once during Refresh, never changes.
        /// Used as the restore target when pipeline state is reset.
        /// </summary>
        public Mesh fbxMesh;

        /// <summary>
        /// An edit of the renderer's mesh made through a tool with Undo (Cleanup's weld,
        /// degenerate removal, channel strip, …) and assigned to the renderer as its new mesh;
        /// null while the renderer shows its imported mesh. It is the entry's
        /// <see cref="Baseline"/>: pipeline working copies start from it and reset to it, never
        /// to <see cref="fbxMesh"/>. Only Undo destroys it, or a save that wrote its geometry
        /// into the file (the renderer then takes the written mesh); a save of channels alone
        /// leaves it, as the only record of its faces. <see cref="fbxMesh"/> stays the imported
        /// mesh, so a save can write the edited faces into the FBX; a reimport moves that
        /// reference and leaves the edit in place. <see cref="SceneEditRegistry"/> keeps the
        /// link between the two for every context of the editor session.
        /// </summary>
        public Mesh sceneEditMesh;

        /// <summary>The mesh the renderer shows when no tool result is applied: the scene edit, else the imported mesh.</summary>
        public Mesh Baseline => sceneEditMesh != null ? sceneEditMesh : fbxMesh;

        /// <summary>The mesh the tools work from: the entry's own, or the file's when that one is gone (Unity's own null, which ?? does not see).</summary>
        internal Mesh InputMesh => originalMesh != null ? originalMesh : fbxMesh;

        public bool include = true;

        /// <summary>
        /// Background texture for the UV canvas when the entry has no renderer to take
        /// a material from: tool-made meshes (the Remesh &amp; Bake result shows its
        /// baked base color). Not owned by the entry.
        /// </summary>
        public Texture previewTexture;

        /// <summary>Pipeline step flag — true after UV0 false-seam welding. Prevents re-running the step. Reset on ResetWorkingCopies.</summary>
        public bool wasWelded;
        /// <summary>Pipeline step flag — true after edge-seam welding. Prevents re-running the step. Reset on ResetWorkingCopies.</summary>
        public bool wasEdgeWelded;
        /// <summary>Pipeline step flag — true after symmetry-split. Prevents re-running the step. Reset on ResetWorkingCopies.</summary>
        public bool wasSymmetrySplit;

        /// <summary>
        /// UV2-repacked mesh for the source LOD. Null until the Repack step runs.
        /// Destroyed on pipeline reset or window close.
        /// </summary>
        public Mesh repackedMesh;
        /// <summary>
        /// Resolved xatlas dimensions used to produce <see cref="repackedMesh"/>.
        /// Zero when UV2 came from an existing asset rather than this repack run.
        /// </summary>
        public uint repackedAtlasWidth;
        public uint repackedAtlasHeight;
        internal uint diagnosticPackedAtlasWidth, diagnosticPackedAtlasHeight;

        /// <summary>
        /// UV2-transferred mesh for target LODs. Null until the Transfer step runs.
        /// Destroyed on pipeline reset or window close.
        /// </summary>
        public Mesh transferredMesh;
        /// <summary>Experimental reverse atlas ancestry, valid for the current result only.</summary>
        internal string reverseTransferJson;

        /// <summary>The entry holds a new UV2 no file has yet: packed, or from the source LOD.</summary>
        internal bool HasNewUv2 => repackedMesh != null || transferredMesh != null;

        /// <summary>
        /// The run that made the new UV2, a later run the higher number: a file keeps one mesh for all its copies, and of
        /// their UV2s a save writes the one made last (<see cref="MeshInstances.SaveTakes"/>). Without a new UV2, the run
        /// that dropped the one before.
        /// </summary>
        internal int uv2Run;

        /// <summary>The Transfer's own settings its last new UV2 from the source LOD was made with; null when none was, or by Reverse UV.</summary>
        internal string transferSettings;

        /// <summary>
        /// Whether a save of the model takes this mesh: it is ticked, or it holds something no file has yet. A save ends
        /// by releasing every working mesh, so a result left out of it because its mesh was unticked after it was made
        /// would be lost with nobody told.
        /// </summary>
        internal bool TakenBySave => include || HasNewUv2 || writtenChannels != FbxExportIntent.None;

        /// <summary>The state of a transfer solver that is gone; always null.</summary>
        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public TargetTransferState transferState;

        // ── Pipeline diagnostic outputs (cleared on reset) ──
        public GroupedShellTransfer.TransferResult shellTransferResult;
        public TransferValidator.ValidationReport validationReport;

        /// <summary>
        /// Everything Repack, Transfer and Reverse UV left on the entry goes: the meshes with the new UV2, the atlas they
        /// were packed for, how the shells were matched and what the check found. The working mesh and what the weld and
        /// the symmetry split did to it stay (<see cref="originalMesh"/>).
        /// </summary>
        internal void DropUv2Results()
        {
            if (transferredMesh != null) Object.DestroyImmediate(transferredMesh);
            if (repackedMesh != null) Object.DestroyImmediate(repackedMesh);
            transferredMesh = repackedMesh = null;
            repackedAtlasWidth = repackedAtlasHeight = 0;
            diagnosticPackedAtlasWidth = diagnosticPackedAtlasHeight = 0;
            shellTransferResult = null;
            validationReport = null;
            reverseTransferJson = null;
            forwardUvReference = null;
        }

        public bool hasExistingUv2;
        /// <summary>
        /// Name with LOD/COL suffixes stripped — used to isolate source/target
        /// matching when multiple sub-mesh groups share the same LODGroup.
        /// </summary>
        public string meshGroupKey;
    }

    public struct ShellUvHit
    {
        public MeshEntry meshEntry;
        public int shellId;
        public int faceIndex;
        public Vector2 uvHit;
        public Vector3 barycentric;
    }

    public class PreviewShellData
    {
        internal Vector3[] positions;
        internal TriangleBvh2D uvBvh;
        public List<UvShell> shells;
        public Dictionary<int, int> faceToShell;
        public Dictionary<int, UvShell> shellById;
        internal Dictionary<int, int> colorKeys;
        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public Bounds[] shellBounds;
        public int[] triangles;
        public Vector2[] uvs;
    }

    public class FaceToShellCache
    {
        readonly Dictionary<long, int[]> faceToShellByMeshAndChannel = new Dictionary<long, int[]>();

        public void Clear() => faceToShellByMeshAndChannel.Clear();

        public int[] GetFaceToShell(Mesh mesh, int channel, Vector2[] uv, int[] triangles)
        {
            if (mesh == null || uv == null || triangles == null) return null;
            long key = (((long)mesh.SessionId()) << 8) ^ (uint)channel;
            if (faceToShellByMeshAndChannel.TryGetValue(key, out var cached))
                return cached;

            var faceToShell = UvTopology.FaceToShell(uv, triangles);
            faceToShellByMeshAndChannel[key] = faceToShell;
            return faceToShell;
        }
    }
}
