// VertexColorBakingTool.Save.cs — the end of the Baking tab's results: which baked meshes are only in memory, mesh by
// mesh, since a save or an Apply may take a part of them; why a save is off; and what a save came to, in words under
// Apply, with what is kept of it. A file that already held the result counts as saved as one just written does.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class VertexColorBakingTool
    {
        // ── What of a bake is only in memory ──

        // The meshes whose result was baked or changed since it was last saved, or applied where there is no file.
        readonly HashSet<Mesh> aoUnsaved = new HashSet<Mesh>();
        // How many of them go into an FBX and how many are only in the scene: told apart when the set or the model changes,
        // never while drawing.
        int aoUnsavedInFbx, aoUnsavedInScene;

        // A collision mesh is never saved: its values are of no result anyone waits for.
        void MarkUnsaved(IEnumerable<Mesh> meshes)
        {
            foreach (var mesh in meshes)
                if (mesh != null && !MeshNaming.IsCollision(mesh.name)) aoUnsaved.Add(mesh);
            CountUnsaved();
        }

        void TakeAsSaved(IEnumerable<Mesh> meshes)
        {
            aoUnsaved.ExceptWith(meshes);
            CountUnsaved();
        }

        void CountUnsaved()
        {
            aoUnsavedInFbx = aoUnsavedInScene = 0;
            if (aoUnsaved.Count == 0) return;
            var inFbx = new HashSet<Mesh>();
            foreach (var e in ActiveEntries())
                if (e != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(e.fbxMesh)))
                    foreach (var mesh in ResultMeshesOf(e)) inFbx.Add(mesh);
            aoUnsavedInFbx = aoUnsaved.Count(inFbx.Contains);
            aoUnsavedInScene = aoUnsaved.Count - aoUnsavedInFbx;
        }

        static IEnumerable<Mesh> ResultMeshesOf(MeshEntry e) =>
            new[] { e.originalMesh, e.repackedMesh, e.transferredMesh, e.fbxMesh }.Where(mesh => mesh != null);

        /// <summary>
        /// What is left to do with a result of <paramref name="all"/> meshes, <paramref name="inFbx"/> of them not saved
        /// into their FBX files yet and <paramref name="inScene"/>, of no FBX, not applied; null when nothing is.
        /// </summary>
        internal static string UnsavedWords(int inFbx, int inScene, int all)
        {
            int left = inFbx + inScene;
            if (left == 0) return null;
            string part = left < all ? $" ({left} of {Meshes(all)})" : "";
            if (inScene == 0) return $"Not saved yet{part}: Overwrite FBX below saves it.";
            if (inFbx == 0) return $"Not applied yet{part}: Apply writes it into the meshes of the scene.";
            return $"Not saved yet{part}: Overwrite FBX below saves the meshes that come from an FBX file, Apply writes the others into the scene.";
        }

        // ── Why a save is off ──

        public string SaveBlockedBy
        {
            get
            {
                if (OnTextures) return $"Save the texture with '{TexturePanel.SaveLabel}' above.";
                if (BakeInFlight) return "Wait for the bake to end.";
                if (bakeKind == BakeKind.AO)
                {
                    if (!HoldsSaveResult) return "Nothing baked yet.";
                    if (!AdjustSettled) return AdjustBlockedBy;
                    if (!ActiveEntries().Any(IsSaveEntry))
                        return applySelectedRendererOnly ? "Selected Object Only is on, and the selected object has no result."
                            : "Every mesh with a result is left out: " + TickWords;
                }
                else if (layerFailed) return "The stack could not be worked out: the Console says why.";
                else if (layerInUse) { if (!LayerColorsReady) return "Wait for the stack to be worked out."; }
                else if (!ActiveEntries().Any(IsSaveEntry)) return "Change the stack first: a save writes what the preview shows.";
                return hierarchyMode ? "None of the FBX files of these meshes is ticked, or they have none."
                    : "These meshes come from no FBX file: Apply writes into the meshes of the scene.";
            }
        }

        // Where a mesh left out is ticked again.
        string TickWords => hierarchyMode ? "tick one in the Meshes list." : "tick one in UV2 Transfer.";

        // ── A save, from the press of the button to its end ──

        // What a save was asked to write, looked at again when it ends: the model or the settings may be others by then.
        sealed class AskedSave
        {
            internal BakeKind kind;
            // The models' own files, not new ones.
            internal bool overwritten;
            // The result handed to the save: the window stays live meanwhile, and one adjusted since is not what was saved.
            internal Dictionary<Mesh, float[]> values;
            internal string stackText;
            // The models' own files the result goes into, each with the baked meshes whose values it takes.
            internal readonly Dictionary<string, List<Mesh>> files = new Dictionary<string, List<Mesh>>(StringComparer.OrdinalIgnoreCase);
            // One submesh of a mesh is written: the mesh's result stays unsaved.
            internal bool submeshOnly;
            // The stack's colours that go into each file, with the ones they were worked out over; the record they are kept
            // in and the name it is kept under.
            internal readonly List<(string file, List<string> keys, Color[] before, Color[] after)> colours =
                new List<(string, List<string>, Color[], Color[])>();
            internal VertexColorsBefore coloursBefore;
            internal string stackKey;
            // The unsaved edits in the scene that take them too, each with the object showing it.
            internal readonly List<(Mesh mesh, Renderer shownBy)> edits = new List<(Mesh, Renderer)>();
        }

        AskedSave AskSave(IEnumerable<MeshEntry> entries, bool overwriteSource)
        {
            var asked = new AskedSave
            {
                kind = bakeKind, overwritten = overwriteSource, submeshOnly = applySelectedRendererOnly && applySelectedSubmeshOnly,
                values = bakedFinalAO, stackText = layerStackText,
            };
            foreach (var entry in entries)
            {
                string path = AssetDatabase.GetAssetPath(entry.fbxMesh);
                if (SidecarStore.IsFbxPath(path) && !asked.files.ContainsKey(path)) asked.files[path] = new List<Mesh>();
            }
            if (bakeKind == BakeKind.AO)
            {
                foreach (var entry in ActiveEntries().Where(IsSaveEntry))
                    if (asked.files.TryGetValue(AssetDatabase.GetAssetPath(entry.fbxMesh), out var meshes) && SaveSeed(entry, out _) is Mesh seed)
                        meshes.Add(seed);
            }
            else if (LayerColorsReady && layerModel != null) AskColours(asked);
            return asked;
        }

        /// <summary>What a save of <paramref name="files"/> FBX files came to, in a line; <paramref name="unsaved"/> meshes of the result are in no file yet.</summary>
        internal static (UiState state, string text) SavedOutcome(MeshAssetOperations.ToolSaveEnd end, int files, bool overwritten, int unsaved)
        {
            int saved = end.FilesReached;
            if (saved == 0)
                return end.cancelled ? (UiState.Skipped, "Not saved: the save was cancelled, no file was changed.")
                    : (UiState.Error, "Not saved: " + (files == 1 ? "the FBX file was not written." : "no FBX file was written.") + " The Console says why.");
            var said = new List<string>();
            var put = end.written.Concat(end.unfinished).ToList();
            if (put.Count > 0)
                said.Add(overwritten ? "Saved into " + FileNames(put) + "."
                    : put.Count == 1 ? "Saved into a new FBX file. The model's own file did not change."
                    : $"Saved into {put.Count} new FBX files. The models' own files did not change.");
            if (end.upToDate.Count > 0)
                said.Add(FileNames(end.upToDate) + (put.Count == 0 ? " already held this result: nothing had to be written." : " already held it."));
            if (end.unfinished.Count > 0) said.Add($"An import setting of {FileNames(end.unfinished)} could not be set: the Console says which.");
            if (saved < files) said.Add($"Files left as they were: {files - saved}. They were unticked in the question, or the Console says why.");
            if (unsaved > 0) said.Add($"Not saved yet: the result of {Meshes(unsaved)}.");
            return (end.unfinished.Count > 0 || saved < files || unsaved > 0 ? UiState.Warning : UiState.Ok, string.Join(" ", said));
        }

        const int NamedFiles = 3;

        static string FileNames(IReadOnlyList<string> paths) => string.Join(", ", paths.Take(NamedFiles).Select(System.IO.Path.GetFileName)) +
            (paths.Count > NamedFiles ? $" and {paths.Count - NamedFiles} more" : "");

        // What the save put into a file, or found there already, is no longer only in memory: that and nothing else.
        void SaveEnded(AskedSave asked, MeshAssetOperations.ToolSaveEnd end)
        {
            if (asked.kind == BakeKind.AO)
            {
                // An adjustment makes the values anew (AdjustResult), or is still at it.
                if (!asked.submeshOnly && AdjustSettled && ReferenceEquals(asked.values, bakedFinalAO))
                    TakeAsSaved(end.saved.SelectMany(path => asked.files.TryGetValue(path, out var meshes) ? meshes : Enumerable.Empty<Mesh>()));
            }
            else if (asked.overwritten) LayersSaved(asked, end.saved);
            applyOutcome = SavedOutcome(end, asked.files.Count, asked.overwritten, asked.kind == BakeKind.AO ? aoUnsaved.Count : 0);
            Repaint();
        }
    }
}
