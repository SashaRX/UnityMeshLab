// CleanupTool.Findings.cs — what the tab found, line by line: a finding of the scene, collider
// and material checks with its tick and what Fix does about it, and under a row of the mesh
// checks the meshes it is about, each with Show, which also turns the previews to its LOD. And
// the meshes a fix changed that no file holds yet.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // ── Not saved yet ──

        string IUvToolSave.SaveNote =>
            "Saves what is on this model's meshes into its FBX. Only this keeps a mesh fixed here: saving the scene does not. " +
            "A result another tab still holds is saved from that tab.";

        // This tab has no export of its own: the hub offers the save whenever the model has an FBX.
        string IUvToolSave.SaveBlockedBy => null;

        // Counted on Layout: Layout and Repaint draw the same lines.
        int unsavedMeshes;

        // Why a button that changes meshes is off while new UV2 waits for a save; read on Layout as well. Null: none waits.
        string newUv2Held;

        // The fix of a check row that changes meshes. The button is Check until something was found, and a check changes nothing.
        string MeshFixKeptBy(UiCheck row) => UiCheckRow.OffersFix(row) ? newUv2Held : null;

        /// <summary>
        /// A save takes the mesh a new UV2 was made on before the one the model shows, so a change made to a mesh meanwhile
        /// is not in the file, or takes the old UV2 back into it. The words for the user; null when no mesh holds new UV2.
        /// </summary>
        internal static string NewUv2Held(List<MeshEntry> entries)
        {
            for (int i = 0; i < (entries?.Count ?? 0); i++)
                if (entries[i] != null && entries[i].HasNewUv2)
                    return "The model has new UV2 that is not saved, and a save would write it without this change. Save it or discard it in UV2 Transfer first.";
            return null;
        }

        void DrawUnsavedMeshes()
        {
            if (Event.current.type == EventType.Layout)
            {
                // Without a file the changed copies are the scene's own meshes, which it saves.
                unsavedMeshes = ctx.SourceFbxPath != null ? UnsavedMeshes(ctx.MeshEntries) : 0;
                newUv2Held = NewUv2Held(ctx.MeshEntries);
            }
            if (unsavedMeshes == 0) return;
            UiStatus.Line(UiState.Warning, $"{Meshes(unsavedMeshes)} changed, not saved yet: Overwrite FBX keeps {(unsavedMeshes == 1 ? "it" : "them")}. Saving the scene does not.",
                "A mesh of an FBX is changed on a copy that lives in this editor session. When the scene is saved it goes back to the file's own mesh; " +
                "Overwrite FBX or Export New FBX writes the copy into a file.");
        }

        /// <summary>The meshes of FBX files that the model shows changed, as copies only this editor session holds.</summary>
        internal static int UnsavedMeshes(List<MeshEntry> entries)
        {
            int count = 0;
            for (int i = 0; i < (entries?.Count ?? 0); i++)
            {
                var entry = entries[i];
                if (entry?.sceneEditMesh != null && entry.fbxMesh != null && entry.sceneEditMesh != entry.fbxMesh
                    && !EditorUtility.IsPersistent(entry.sceneEditMesh)) count++;
            }
            return count;
        }

        // ── Findings with a tick ──

        // The tick has no words of its own on screen: the guide knows it by these.
        const string TakeLabel = "Tick";
        const string TakeTip = "With the tick, Fix mends this line. Without it, Fix leaves it as it is.";

        // What the last fix of a row could not mend, with the reason; null when nothing stayed.
        string sceneStayed, colliderStayed, materialStayed;
        // The focused line of each list (the keys move it, Space ticks it); -1: none yet.
        int sceneFocus = -1, colliderFocus = -1, materialFocus = -1;

        // The findings of a row, each with what Fix does about it and a tick where it does anything.
        void DrawFindings<T>(string keys, List<T> findings, ref int focus, Func<T, UiState> level, Func<T, string> more = null)
            where T : ICleanupFinding
        {
            if (findings.Count == 0) return;
            for (int i = 0; i < LinesShown(keys, findings.Count); i++)
            {
                var finding = findings[i];
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(keys, scope.rect)) focus = i;
                    if (i == focus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                    var width = GUILayout.Width(UiTheme.CheckWidth);
                    if (finding.Repair == null) GUILayout.Label(GUIContent.none, width);
                    else
                    {
                        bool take = GUILayout.Toggle(!finding.LeftOut, UiContent.Temp("", TakeTip), width);
                        UiLandmarks.MarkLast(TakeLabel, TakeTip);
                        if (take == finding.LeftOut)
                        {
                            finding.LeftOut = !take;
                            findings[i] = finding;
                        }
                    }
                    var state = level(finding);
                    string tip = LevelTip(state) + (finding.Repair == null ? "There is no automatic fix for it." : "") + more?.Invoke(finding);
                    UiStatus.Line(state, CleanupFindings.Line(finding), tip);
                }
            }

            DrawMoreLines(keys, findings.Count);

            if (TickKey(keys, findings.Count, ref focus) && findings[focus].Repair != null)
            {
                var focused = findings[focus];
                focused.LeftOut = !focused.LeftOut;
                findings[focus] = focused;
                UiKeys.Use(keys);
                requestRepaint?.Invoke();
            }
        }

        static string Lines(int n) => n == 1 ? "1 line stays" : n + " lines stay";

        /// <summary>What a fix that did not mend everything says; null when it did.</summary>
        internal static string StayedWords(int stayed)
            => stayed == 0 ? null : $"{Lines(stayed)} after the fix: it could not mend what the object has. The Console may say why.";

        /// <summary>The same for a fix written to a prefab whose copy in the scene still shows the problem.</summary>
        internal static string StayedOnInstanceWords(int stayed, string prefab)
            => stayed == 0 ? null : $"{Lines(stayed)} after the fix: the copy in the scene has a value of its own over {prefab}'s. "
                + $"Choose Instance in \"{FixSceneOperation.Name} to\" above, then press Fix again.";

        // ── The meshes under a row of the mesh checks ──

        // So many meshes stand under a row before the rest is asked for.
        const int FewMeshes = 5;

        // The rows whose every mesh is listed.
        readonly HashSet<MeshCheck> allMeshesListed = new HashSet<MeshCheck>();

        void DrawMeshLines(MeshCheck check)
        {
            if (StateOf(check) == CheckState.NotChecked || !HasIssues(check)) return;
            int shown = allMeshesListed.Contains(check) ? int.MaxValue : FewMeshes;
            if (check == MeshCheck.FbxFile)
            {
                foreach (var f in meshReport.fbxFindings.Take(shown))
                    UiStatus.Line(RowLevel(check), $"{System.IO.Path.GetFileName(f.path)}, {f.mesh}: {f.plan.Words()}", f.path);
                DrawMoreMeshes(check, meshReport.fbxFindings.Count);
                return;
            }

            foreach (var (entry, found, level) in MeshLines(check).Take(shown)) DrawMeshLine(check, entry, found, level);
            DrawMoreMeshes(check, MeshLineCount(check));
            if (shownCheck == check && NothingToDraw)
                UiStatus.Note("There is nothing to draw: these problems have no place on the model.");
        }

        void DrawMeshLine(MeshCheck check, MeshEntry entry, string found, UiState level)
        {
            string lod = ctx.LodCount > 1 ? "LOD" + entry.lodIndex + " " : "";
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(level, $"{lod}{EntryName(entry)}: {found}", RowTooltip(check));
                bool draws = Draws(check);
                if (UiActions.Row(draws ? "Show" : "Ping",
                        draws ? "Highlight this mesh's problems in the 3D and UV previews of this window, and its object in the Hierarchy." +
                                (lod == "" ? "" : " When the previews show another level, they turn to " + lod.TrimEnd() + HeldNote)
                            : "Highlight the object in the Hierarchy.", UiTheme.RowButtonWidth))
                    Later(() => ShowMesh(check, entry));
            }
        }

        // What Show does to the levels shown (TurnPreviewsTo), said on its buttons: the Scene view stays held after it.
        const string HeldNote = " and the Scene view is held on it until you press Auto above the canvas.";
        const string RowShowNote = " When the previews show a level without these problems, they turn to the first that has them" + HeldNote;

        void DrawMoreMeshes(MeshCheck check, int count)
        {
            if (count <= FewMeshes) return;
            bool all = allMeshesListed.Contains(check);
            if (!MoreChip(ref all, $"Show All {count} Meshes", "List every mesh this row is about, or only the first ones.")) return;
            if (all) allMeshesListed.Add(check);
            else allMeshesListed.Remove(check);
        }

        // One mesh of a row: its problems drawn, the previews turned to it, its object pinged.
        void ShowMesh(MeshCheck check, MeshEntry entry)
        {
            if (meshReport == null || ctx == null) return;
            if (Draws(check))
            {
                TurnPreviewsTo(entry);
                if (shownCheck != check) SetShownCheck(check);
                else BuildShownShapes();
            }
            if (entry.renderer != null) EditorGUIUtility.PingObject(entry.renderer.gameObject);
            requestRepaint?.Invoke();
        }

        // The LOD the canvas and the Scene view show; a part of the model shown alone gives way when it is another one.
        void TurnPreviewsTo(MeshEntry entry)
        {
            if (entry.lodIndex >= 0 && entry.lodIndex < ctx.LodCount && ctx.PreviewLod != entry.lodIndex)
            {
                ctx.PreviewLod = entry.lodIndex;
                ctx.HoldSceneLod(entry.lodIndex);
            }
            if (Previewed(entry, IsolatedGroupKey())) return;
            ctx.IsolatedMeshGroup = -1;
            ctx.IsolatedMeshGroupKey = null;
        }

        int MeshLineCount(MeshCheck check) => check switch
        {
            MeshCheck.Weld => meshReport.weldCandidates.Count,
            MeshCheck.EmptyChannels => meshReport.emptyUvEntries.Count,
            MeshCheck.Degenerate => meshReport.degenerateEntries.Count,
            MeshCheck.Duplicates => meshReport.duplicateEntries.Count,
            MeshCheck.Unused => meshReport.unusedVertEntries.Count,
            _ => Defects(check).Count,
        };

        // Each mesh of a row with what was found in it, made as they are drawn: a level's root has thousands.
        IEnumerable<(MeshEntry entry, string found, UiState level)> MeshLines(MeshCheck check)
        {
            var level = RowLevel(check);
            switch (check)
            {
                case MeshCheck.Weld:
                    return meshReport.weldCandidates.Select(w => (w.entry, (WeldSettings.Mode == WeldMode.Strict ? "false seams" : "vertices to weld") + KeptForShapes(w.hasBlendShapes), level));
                case MeshCheck.EmptyChannels:
                    return meshReport.emptyUvEntries.Select(e => (e.entry, string.Join(", ",
                        e.channels.Select(ch => "UV" + ch).Concat(e.hasZeroColors ? new[] { "zero colours, kept" } : Array.Empty<string>())), level));
                case MeshCheck.Degenerate:
                    return meshReport.degenerateEntries.Select(d => (d.entry, Faces(d), level));
                case MeshCheck.Duplicates:
                    return meshReport.duplicateEntries.Select(d => (d.entry, Faces(d), level));
                case MeshCheck.Unused:
                    return meshReport.unusedVertEntries.Select(u => (u.entry, Counted(u.count, "vertex", "vertices") + KeptForShapes(u.hasBlendShapes), level));
                default:
                    return Defects(check).Select(d => (d.entry, DefectWords(check, d), DefectLevel(check, d, level)));
            }
        }

        static string KeptForShapes(bool hasBlendShapes) => hasBlendShapes ? ", kept: the mesh has blend shapes" : "";

        static string Faces(DegenerateEntry d) => Counted(d.count, "face", "faces") + (d.keepsFaces ? ", kept: the mesh is skinned or has blend shapes" : "");

        static string Counted(int n, string one, string many) => $"{UiNumber.Count(n)} {(n == 1 ? one : many)}";

        // The rows that count an error and an observation apart (RowLevel) do so mesh by mesh too.
        static UiState DefectLevel(MeshCheck check, DefectEntry d, UiState row)
            => check == MeshCheck.Edges || check == MeshCheck.UvArea || check == MeshCheck.BoneWeights ? Level(d.count > 0) : row;

        static string DefectWords(MeshCheck check, DefectEntry d)
        {
            var parts = new List<string>();
            switch (check)
            {
                case MeshCheck.NonFinite: return $"{Counted(d.count, "vertex", "vertices")} ({d.detail})";
                case MeshCheck.Normals: return d.detail;
                case MeshCheck.Winding: return Counted(d.count, "face", "faces");
                case MeshCheck.EmptySubmeshes: return Counted(d.count, "empty submesh", "empty submeshes") + (d.detail != null ? ", " + d.detail : "");
                case MeshCheck.Edges:
                    if (d.count > 0) parts.Add($"{UiNumber.Count(d.count)} non-manifold");
                    if (d.extra > 0) parts.Add($"{UiNumber.Count(d.extra)} open");
                    break;
                case MeshCheck.UvArea:
                    if (d.count > 0) parts.Add(Counted(d.count, "face", "faces") + " in the lightmap UV");
                    if (d.extra > 0) parts.Add($"{UiNumber.Count(d.extra)} in UV0 alone");
                    break;
                case MeshCheck.BoneWeights:
                    if (d.detail == NotRead) return "not read (Read/Write is off)";
                    if (d.count > 0) parts.Add($"{UiNumber.Count(d.count)} not summing to 1");
                    if (d.extra > 0) parts.Add($"{UiNumber.Count(d.extra)} over 4 bones");
                    break;
                default: return d.detail;
            }
            return string.Join(", ", parts);
        }
    }
}
