// CleanupTool.MeshChecks.cs — the Mesh section's check table: one row per check (weld,
// empty channels, degenerate faces, duplicate faces, unused vertices, and the defect rows of
// CleanupTool.MeshDefects.cs), each with its status
// and its own button. A row is checked, fixed and checked again on its own: a fix reads only
// the meshes of its row and re-runs only its row's check, so no full Scan is needed between
// fixes. The rows a fix may have changed keep their numbers, marked out of date. Check only
// reads a row; an explicit Fix rechecks a stale row before editing. Show draws its problems in
// the 3D and UV previews.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool : IUvTool3D, IUvToolBusy
    {
        internal enum MeshCheck
        {
            Weld, EmptyChannels, Degenerate, Duplicates, Unused,
            // The model's FBX file itself (FbxGeometryCleanup): read per file, not per mesh.
            FbxFile,
            // CleanupTool.MeshDefects.cs
            NonFinite, Normals, Edges, Winding, UvArea, EmptySubmeshes, BoneWeights, Placement,
        }
        enum CheckState { NotChecked, Checked, Stale }

        const int MeshCheckCount = 14;
        static readonly MeshCheck[] AllMeshChecks = (MeshCheck[])Enum.GetValues(typeof(MeshCheck));

        // A GUI action run after the current event, so data changes between two events.
        static void Later(EditorApplication.CallbackFunction call) => UiLater.Run(call);

        // ── Table ──

        void DrawMeshCheckTable()
        {
            UiStatus.Note("A red ✗ is an error (it breaks the model in the game, the bake or the import), a yellow ! an observation " +
                "(worth a look, no defect). Fix appears where a safe automatic fix exists; the other rows only check and show.");
            UiStatus.Note("A fix changes a copy of the mesh in this editor session; Overwrite FBX below writes it to the file. Only FBX geometry changes the file at once.");
            foreach (var check in AllMeshChecks)
                DrawMeshCheckRow(check);
            DrawMeshCheckNotes();
        }

        // A row of the table as the shared check row draws it.
        internal UiCheck MeshRow(MeshCheck check)
        {
            var state = StateOf(check);
            bool issues = state != CheckState.NotChecked && HasIssues(check);
            var level = issues ? RowLevel(check) : UiState.Warning;
            return new UiCheck
            {
                Name = RowName(check),
                Tooltip = RowTooltip(check),
                Run = state == CheckState.NotChecked ? UiCheckRun.NotChecked : state == CheckState.Stale ? UiCheckRun.Stale : UiCheckRun.Checked,
                Found = issues ? 1 : 0,
                Level = level,
                Status = issues ? StatusText(check) : null,
                NothingRead = NothingRead,
                StatusTooltip = issues ? LevelTip(level) + FoundWords(check) + RowTooltip(check) : null,
                Shows = Draws(check),
                Shown = shownCheck == check,
                ShowNote = ctx != null && ctx.LodCount > 1 ? RowShowNote : null,
                // Capture this when drawing the button: a later check may find new issues, but that must
                // not turn a click labelled Check into permission to edit the mesh.
                Fixable = OffersFix(check),
                FixTooltip = FixTooltip(check),
                FixLabel = check == MeshCheck.FbxFile ? "Fix in FBX…" : null,
                FixOverwrites = check == MeshCheck.FbxFile,
            };
        }

        void DrawMeshCheckRow(MeshCheck check)
        {
            var row = MeshRow(check);
            var press = UiCheckRow.Draw(row, UiJob.BusyReason ?? MeshFixKeptBy(row));
            DrawMeshLines(check);
            if (press == UiCheckPress.None) return;
            // After this event: the row's data changes between two GUI events, never between the
            // layout and the drawing of one.
            var report = meshReport;
            Later(() =>
            {
                if (meshReport != report) return;
                switch (press)
                {
                    case UiCheckPress.Show: ShowCheck(check); break;
                    case UiCheckPress.Hide: SetShownCheck(null); break;
                    case UiCheckPress.Fix when check == MeshCheck.FbxFile: AskThenFixFbxFiles(); break;
                    default: StartMeshRow(check, press == UiCheckPress.Fix); break;
                }
            });
        }

        // Whether a row's problems have a place on the model to draw.
        static bool Draws(MeshCheck check)
            => check != MeshCheck.EmptyChannels && check != MeshCheck.EmptySubmeshes && check != MeshCheck.Placement
                && check != MeshCheck.FbxFile;

        void DrawMeshCheckNotes()
        {
            if (meshReport == null) return;
            if (StateOf(MeshCheck.Weld) != CheckState.NotChecked)
            {
                var blocked = meshReport.weldCandidates.Where(w => w.hasBlendShapes).ToList();
                if (blocked.Count > 0)
                    UiStatus.Message(UiState.Warning, $"{MeshNames(blocked.Select(w => w.entry))} stay as they are: a mesh with blend shapes would lose them "
                        + "in a weld. Weld it in the DCC and reimport.");
            }
            if (StateOf(MeshCheck.Degenerate) != CheckState.NotChecked)
            {
                string note = KeptFacesNote(meshReport.degenerateEntries, "degenerate triangle(s)");
                if (note.Length > 0) UiStatus.Message(UiState.Warning, note.TrimStart('\n'));
            }
            if (StateOf(MeshCheck.Duplicates) != CheckState.NotChecked)
            {
                string note = KeptFacesNote(meshReport.duplicateEntries, "duplicate face(s)");
                if (note.Length > 0) UiStatus.Message(UiState.Warning, note.TrimStart('\n'));
            }
            if (StateOf(MeshCheck.Unused) != CheckState.NotChecked)
            {
                var blocked = meshReport.unusedVertEntries.Where(u => u.hasBlendShapes).ToList();
                if (blocked.Count > 0)
                    UiStatus.Message(UiState.Warning, $"{blocked.Sum(u => u.count)} unused vertex(es) on {MeshNames(blocked.Select(u => u.entry))} stay: "
                        + "the mesh has blend shapes, whose deltas a removal would break. Remove them in the DCC and reimport.");
            }
            DrawDefectNotes();
            DrawFbxFileNotes();
            if (meshReport.unreadMeshes.Count > 0)
                UiStatus.Message(UiState.Warning,
                    $"{meshReport.unreadMeshes.Count} mesh(es) could not be read and were not checked: " +
                    string.Join(", ", meshReport.unreadMeshes) + ".");
        }

        static string RowName(MeshCheck check) => check switch
        {
            MeshCheck.Weld => WeldSettings.Mode == WeldMode.Strict ? "False seams" : "Weld by position",
            MeshCheck.EmptyChannels => "Empty channels",
            MeshCheck.Degenerate => "Degenerate tris",
            MeshCheck.Duplicates => "Duplicate faces",
            MeshCheck.Unused => "Unused vertices",
            MeshCheck.FbxFile => "FBX geometry",
            _ => DefectRowName(check),
        };

        static string RowTooltip(MeshCheck check) => check switch
        {
            MeshCheck.Weld => WeldSettings.Mode == WeldMode.Strict
                ? "Meshes with false seams: vertices split where every UV, tangent, colour and normal agrees."
                : "Meshes with vertices to weld by position; their UVs follow the kept vertex.",
            MeshCheck.EmptyChannels => "UV channels that are set but all zero, and vertex colours that are all zero (kept: they may be full occlusion).",
            MeshCheck.Degenerate => "Faces without area: a repeated vertex, or three corners on a line.",
            MeshCheck.Duplicates => "A triangle on the same three points as another, facing the same way. The copies overlap in every UV layout, the lightmap included.",
            MeshCheck.Unused => "Vertices no face uses.",
            MeshCheck.FbxFile => "Faults in the model's FBX file that Unity's import hides: a corner on the point of the corner before it "
                + "(a quad that is a triangle), a polygon without area, a polygon repeated on the same points, control points no polygon uses.",
            _ => DefectRowTooltip(check),
        };

        static string FixTooltip(MeshCheck check) => check switch
        {
            MeshCheck.Weld => "Joins these vertices on the model's copies of the meshes, then checks this row again. One Undo step.",
            MeshCheck.EmptyChannels => "Takes the empty UV channels off the model's copies of the meshes, then checks this row again. One Undo step.",
            MeshCheck.Degenerate => "Removes these faces from the model's copies of the meshes, then checks this row again. One Undo step.",
            MeshCheck.Duplicates => "Removes the copies of these faces from the model's copies of the meshes, then checks this row again. One Undo step.",
            MeshCheck.Unused => "Removes these vertices from the model's copies of the meshes, then checks this row again. One Undo step.",
            MeshCheck.FbxFile => "Asks which files to write, then removes these faults from them and imports them again. What stays keeps its polygons, UVs, "
                + "normals, smoothing and weights. Ctrl+Z does not bring the old file back.",
            _ => DefectFixTooltip(check),
        };

        // Short: beside Show and the row's button there is room for a number and a word. In how many meshes it is stands
        // in the tooltip (FoundWords), and which they are under the row.
        string StatusText(MeshCheck check)
        {
            if (IsDefectCheck(check)) return DefectStatus(check);
            switch (check)
            {
                case MeshCheck.Weld:
                    return Meshes(meshReport.weldCandidates.Count);
                case MeshCheck.EmptyChannels:
                {
                    int uvs = meshReport.emptyUvEntries.Sum(e => e.channels.Count);
                    int colours = meshReport.emptyUvEntries.Count(e => e.hasZeroColors);
                    var parts = new List<string>();
                    if (uvs > 0) parts.Add($"{uvs} UV ch");
                    if (colours > 0) parts.Add($"{colours} zero colours");
                    return string.Join(", ", parts) + " in " + Meshes(meshReport.emptyUvEntries.Count);
                }
                case MeshCheck.Degenerate:
                    return Counted(meshReport.degenerateEntries.Sum(d => d.count), "face", "faces");
                case MeshCheck.Duplicates:
                    return Counted(meshReport.duplicateEntries.Sum(d => d.count), "face", "faces");
                case MeshCheck.FbxFile:
                    return FbxFileStatus();
                default:
                    return Counted(meshReport.unusedVertEntries.Sum(u => u.count), "vertex", "vertices");
            }
        }

        // All of what a row found, for its tooltip: "712 open in 3 meshes. ". The rows without Show, and Weld, say so themselves.
        string FoundWords(MeshCheck check)
            => StatusText(check) + (Draws(check) && check != MeshCheck.Weld ? " in " + Meshes(MeshLineCount(check)) : "") + ". ";

        static string Meshes(int n) => n == 1 ? "1 mesh" : $"{UiNumber.Count(n)} meshes";

        static string MeshNames(IEnumerable<MeshEntry> entries) => string.Join(", ", entries
            .Select(e => e.fbxMesh != null ? e.fbxMesh.name : e.renderer != null ? e.renderer.name : "?").Distinct());

        // ── Row state ──

        CheckState StateOf(MeshCheck check) => meshReport?.states[(int)check] ?? CheckState.NotChecked;

        // Capture this when drawing the button. A later check may find new issues, but that
        // must not turn a click labelled Check into permission to edit the mesh.
        bool OffersFix(MeshCheck check) => StateOf(check) != CheckState.NotChecked && CanFix(check);

        bool HasIssues(MeshCheck check)
        {
            if (meshReport == null) return false;
            return check switch
            {
                MeshCheck.Weld => meshReport.weldCandidates.Count > 0,
                MeshCheck.EmptyChannels => meshReport.emptyUvEntries.Count > 0,
                MeshCheck.Degenerate => meshReport.degenerateEntries.Count > 0,
                MeshCheck.Duplicates => meshReport.duplicateEntries.Count > 0,
                MeshCheck.Unused => meshReport.unusedVertEntries.Count > 0,
                MeshCheck.FbxFile => meshReport.fbxFindings.Count > 0 || meshReport.fbxUnread.Count > 0 || meshReport.fbxKept.Count > 0,
                _ => Defects(check).Count > 0,
            };
        }

        // Whether the row holds something this tool fixes: zero colours stay (they may be full
        // occlusion), and faces of a skinned or blend-shape mesh are the DCC's to remove, as its seams are to weld.
        bool CanFix(MeshCheck check)
        {
            if (meshReport == null) return false;
            return check switch
            {
                MeshCheck.Weld => meshReport.weldCandidates.Any(w => !w.hasBlendShapes),
                MeshCheck.EmptyChannels => meshReport.emptyUvEntries.Any(e => e.channels.Count > 0),
                MeshCheck.Degenerate => meshReport.degenerateEntries.Any(d => !d.keepsFaces),
                MeshCheck.Duplicates => meshReport.duplicateEntries.Any(d => !d.keepsFaces),
                MeshCheck.Unused => meshReport.unusedVertEntries.Any(u => !u.hasBlendShapes),
                MeshCheck.FbxFile => WritesFbx && meshReport.fbxFindings.Count > 0,
                // The other defect rows only report: their repair is the DCC's.
                MeshCheck.Normals or MeshCheck.EmptySubmeshes => Defects(check).Any(d => d.fixable),
                _ => false,
            };
        }

        // The other rows a fix may change: a weld or a vertex removal renumbers vertices, a face
        // removal leaves vertices unused and changes edges, winding and submeshes, the strict
        // weld compares every UV and normal, and a stripped UV channel takes its values along.
        static MeshCheck[] Touches(MeshCheck fix) => fix switch
        {
            MeshCheck.Weld => AllMeshChecks,
            MeshCheck.EmptyChannels => new[] { MeshCheck.Weld, MeshCheck.NonFinite, MeshCheck.UvArea },
            MeshCheck.Degenerate => FaceFixTouches,
            MeshCheck.Duplicates => FaceFixTouches,
            MeshCheck.Unused => new[] { MeshCheck.Weld, MeshCheck.EmptyChannels, MeshCheck.NonFinite, MeshCheck.Normals, MeshCheck.BoneWeights },
            MeshCheck.Normals => NormalEditTouches,
            // The file is imported again: every mesh of it may have changed.
            MeshCheck.FbxFile => AllMeshChecks,
            _ => Array.Empty<MeshCheck>(),
        };

        // With the row itself: out of date until it is read again after the fix.
        static IEnumerable<MeshCheck> RowTouches(MeshCheck fix) => Touches(fix).Append(fix);

        static readonly MeshCheck[] FaceFixTouches = new[]
        {
            MeshCheck.Weld, MeshCheck.Degenerate, MeshCheck.Duplicates, MeshCheck.Unused,
            MeshCheck.Normals, MeshCheck.Edges, MeshCheck.Winding, MeshCheck.UvArea, MeshCheck.EmptySubmeshes,
        };

        // A change of the normals or tangents (this table's fix, Recalculate).
        static readonly MeshCheck[] NormalEditTouches = new[] { MeshCheck.Weld, MeshCheck.NonFinite, MeshCheck.Normals };

        // After an edit of the meshes outside the table: the rows it may change are out of date,
        // and the summary and attribute list are read again (no mesh is read for them).
        void AfterMeshEdit(params MeshCheck[] touched)
        {
            if (meshReport == null) return;
            MarkStale(touched);
            if (meshReport.lods.Count > 0) CollectMeshStats();
            RebuildShownShapes();
        }

        void MarkStale(IEnumerable<MeshCheck> checks)
        {
            if (meshReport == null) return;
            foreach (var c in checks)
                if (meshReport.states[(int)c] == CheckState.Checked)
                    meshReport.states[(int)c] = CheckState.Stale;
        }

        // ── Running a row ──

        // Check (the button's label then): the row is read again and nothing changes. Fix: an
        // out-of-date row is read again first, then what this tool can fix is fixed, and the
        // row alone is read once more; the other rows the fix may have changed are out of date.
        // The button runs it as a job (StartMeshRow); this runs it to the end at once.
        internal void RunMeshRow(MeshCheck check, bool fix)
        {
            if (ctx == null) return;
            RunToEnd(MeshRowSteps(check, fix));
        }

        // A job's slices run at once, for the callers that wait for the result.
        static void RunToEnd(IEnumerator<float> steps)
        {
            while (steps.MoveNext())
            {
                // Each MoveNext does a step's work; the progress it yields has no reader here.
            }
        }

        // The button's run: the meshes read and fixed one a frame, never a frozen editor.
        void StartMeshRow(MeshCheck check, bool fix)
        {
            if (ctx == null) return;
            RunMeshJob(new UiJob((fix ? "Fix " : "Check ") + RowName(check))
                .InSlices("Reading meshes", () => MeshRowSteps(check, fix)), RowName(check));
        }

        // ── The job in flight: the hub waits for it before it changes the context ──

        UiJob meshJob;
        readonly List<Action> whenIdle = new List<Action>();

        public bool Busy => meshJob != null && meshJob.IsRunning;

        public void WhenIdle(Action action)
        {
            if (Busy) whenIdle.Add(action);
            else action();
        }

        void RunMeshJob(UiJob job, string what)
        {
            if (Busy) return;
            job.Then((outcome, error) =>
            {
                if (error != null) UvtLog.Error($"[Cleanup] {what} stopped: {error.Message}");
                if (meshJob == job) meshJob = null;
                var waiting = whenIdle.ToArray();
                whenIdle.Clear();
                foreach (var action in waiting)
                {
                    try { action(); }
                    catch (Exception actionError) { UvtLog.Error("[Cleanup] After the job: " + actionError); }
                }
                requestRepaint?.Invoke();
            });
            meshJob = job;
            if (!job.Start()) meshJob = null;
        }

        // Where the bar stands in a fix once the row was read again before it, and when it is read again after it.
        const float CheckedFirst = .3f, CheckedAgain = .7f;

        IEnumerator<float> MeshRowSteps(MeshCheck check, bool fix)
        {
            bool stale = StateOf(check) != CheckState.Checked;
            if (!fix || stale)
            {
                using (var read = CheckRowSteps(check))
                    while (read.MoveNext()) yield return fix ? read.Current * CheckedFirst : read.Current;
            }
            if (fix && CanFix(check))
            {
                var report = meshReport;
                float from = stale ? CheckedFirst : 0f;
                // The files are written one by one: out of date before the first, so that a fix stopped halfway leaves no row
                // saying "checked". A fix of meshes marks its rows when it puts them in place.
                if (check == MeshCheck.FbxFile) MarkStale(RowTouches(check));
                using (var fixing = FixRow(check))
                    while (meshReport == report && fixing.MoveNext()) yield return from + fixing.Current * (CheckedAgain - from);
                // Another scan or another model took over: these rows are gone.
                if (meshReport != report) yield break;
                using (var read = CheckRowSteps(check))
                    while (read.MoveNext()) yield return CheckedAgain + read.Current * (1f - CheckedAgain);
                if (meshReport != report) yield break;
                if (report.lods.Count > 0) CollectMeshStats();
            }

            UvtLog.Info($"[Cleanup] {RowName(check)}: {(HasIssues(check) ? StatusText(check) : "OK")}.");
            // The shown row is read again whichever row was fixed: a fix may change its meshes.
            if (shownCheck != null) RebuildShownShapes();
            requestRepaint?.Invoke();
        }

        // A row read again, a mesh a step. Until the last mesh is read the row is out of date:
        // a run cancelled halfway leaves it so, and its button reads it again first.
        IEnumerator<float> CheckRowSteps(MeshCheck check)
        {
            meshReport ??= new MeshReport();
            var report = meshReport;
            if (report.states[(int)check] == CheckState.Checked) report.states[(int)check] = CheckState.Stale;
            switch (check)
            {
                case MeshCheck.Weld: report.weldCandidates.Clear(); break;
                case MeshCheck.EmptyChannels: report.emptyUvEntries.Clear(); break;
                case MeshCheck.Degenerate: report.degenerateEntries.Clear(); break;
                case MeshCheck.Duplicates: report.duplicateEntries.Clear(); break;
                case MeshCheck.Unused: report.unusedVertEntries.Clear(); break;
                case MeshCheck.FbxFile: report.fbxFindings.Clear(); report.fbxUnread.Clear(); report.fbxKept.Clear(); break;
                default: Defects(check).Clear(); break;
            }
            // The report is checked before each mesh is read: another scan or context took over.
            using (var read = ReadMeshSteps(check))
                while (meshReport == report && read.MoveNext())
                    yield return read.Current;
            if (meshReport != report) yield break;
            report.states[(int)check] = CheckState.Checked;
        }

        // A row's fix, a mesh or a file a step.
        IEnumerator<float> FixRow(MeshCheck check)
        {
            switch (check)
            {
                case MeshCheck.Weld: return FixMeshWeld();
                case MeshCheck.EmptyChannels: return FixMeshStripUvs();
                case MeshCheck.Degenerate: return FixMeshRemoveDegenerate();
                case MeshCheck.Duplicates: return FixMeshRemoveDuplicateFaces();
                case MeshCheck.Unused: return FixMeshRemoveUnusedVertices();
                case MeshCheck.Normals: return FixMeshNormals();
                case MeshCheck.EmptySubmeshes: return FixMeshEmptySubmeshes();
                case MeshCheck.FbxFile: return FixFbxFiles();
                default: return Enumerable.Empty<float>().GetEnumerator();
            }
        }

        // ── Reading the meshes ──

        IEnumerable<MeshEntry> CheckedEntries()
        {
            for (int li = 0; li < ctx.LodCount; li++)
                foreach (var e in ctx.ForLod(li))
                    yield return e;
        }

        // The checks (one, or all for null) on every mesh of the context, yielding the share read.
        IEnumerator<float> ReadMeshSteps(MeshCheck? only)
        {
            // A row that reads no vertex says nothing of the meshes the last read could not read: they stay named.
            if (only == null || ReadsVertices(only.Value)) meshReport.unreadMeshes.Clear();
            var entries = CheckedEntries().ToList();
            // The FBX row reads the model's files, a file a step; the other rows its meshes.
            var meshes = only == MeshCheck.FbxFile ? new List<MeshEntry>() : entries;
            var files = only == null || only == MeshCheck.FbxFile ? ModelFiles(entries) : new List<IGrouping<string, string>>();
            int total = Math.Max(1, meshes.Count + files.Count), done = meshes.Count;
            using (var read = CheckMeshesSteps(meshes, only, total))
                while (read.MoveNext()) yield return read.Current;
            foreach (var file in files)
            {
                using (var read = ReadFbxFile(file.Key, file, done / (float)total))
                    while (read.MoveNext()) yield return read.Current;
                yield return ++done / (float)total;
            }
        }

        // The per-LOD vertex / triangle summary and the attribute list: counts and attribute
        // flags only, which need no readable mesh.
        void CollectMeshStats()
        {
            meshReport.lods.Clear();
            meshReport.attributes.Clear();
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var lodInfo = new LodInfo { lodIndex = li, meshes = new MeshLinesList() };
                foreach (var e in ctx.ForLod(li))
                {
                    var mesh = e.originalMesh ?? e.fbxMesh;
                    if (mesh == null) continue;

                    int verts = mesh.vertexCount;
                    int tris = MeshHygieneUtility.GetTriangleCount(mesh);
                    lodInfo.totalVerts += verts;
                    lodInfo.totalTris += tris;
                    lodInfo.meshes.Add($"{mesh.name}: {UiNumber.Count(verts)} v, {UiNumber.Count(tris)} t");

                    // HasVertexAttribute works even without isReadable.
                    var attrInfo = new MeshAttributeInfo
                    {
                        entry = e,
                        meshName = mesh.name,
                        vertexCount = verts,
                        hasNormals = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal),
                        hasTangents = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent),
                        hasColors = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color),
                        hasUv = new bool[8]
                    };
                    for (int ch = 0; ch < 8; ch++)
                        attrInfo.hasUv[ch] = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch);
                    meshReport.attributes.Add(attrInfo);
                }
                meshReport.lods.Add(lodInfo);
            }

            if (meshReport.lods.Count > 1)
            {
                var lod0 = meshReport.lods[0];
                for (int i = 1; i < meshReport.lods.Count; i++)
                {
                    var l = meshReport.lods[i];
                    l.deltaVerts = l.totalVerts - lod0.totalVerts;
                    l.deltaTris = l.totalTris - lod0.totalTris;
                    meshReport.lods[i] = l;
                }
            }
            WantWhatTheModelHas();
            ListChannels();
        }

        // ── Highlight in the 3D and UV previews ──

        struct ShownShape
        {
            public MeshEntry entry;
            public Mesh mesh;          // the mesh the shape was read from
            public FindingShape shape;
        }

        // So many vertices and indices are read and worked out within the event that asks for them; what goes over it a
        // worker works out, and it is drawn when it is there.
        const int ShapedAtOnce = 20000;

        MeshCheck? shownCheck;
        // The meshes of the shown row, in its order, each with the objects that draw it.
        readonly Dictionary<Mesh, List<MeshEntry>> shownMeshes = new Dictionary<Mesh, List<MeshEntry>>();
        // Those worked out so far: the ones the previews showed since the row was shown or a mesh was changed.
        readonly HashSet<Mesh> shapedMeshes = new HashSet<Mesh>();
        readonly Dictionary<Mesh, PreviewWork<FindingShape>> shapesAtWork = new Dictionary<Mesh, PreviewWork<FindingShape>>();
        readonly List<ShownShape> shownShapes = new List<ShownShape>();
        readonly CleanupShapeMeshes shapeMeshes = new CleanupShapeMeshes();
        bool shapesAsked;

        // What the previews show of the row was looked at, and none of it has a place on its mesh.
        bool NothingToDraw => shownShapes.Count == 0 && shapesAtWork.Count == 0 && (shownMeshes.Count == 0 || shapedMeshes.Count > 0);

        void SetShownCheck(MeshCheck? check)
        {
            shownCheck = check;
            RebuildShownShapes();
            requestRepaint?.Invoke();
        }

        // A row's Show: the previews turn to a mesh with these problems when the one they show has none.
        void ShowCheck(MeshCheck check)
        {
            SetShownCheck(check);
            var isolated = IsolatedGroupKey();
            var entries = shownMeshes.Values.SelectMany(objects => objects).ToList();
            if (entries.Count == 0 || entries.Exists(e => Previewed(e, isolated))) return;
            TurnPreviewsTo(entries[0]);
            BuildShownShapes();
        }

        void ClearShownCheck()
        {
            shownCheck = null;
            DropShownShapes();
        }

        void DropShownShapes()
        {
            foreach (var work in shapesAtWork.Values) work.Dispose();
            shapesAtWork.Clear();
            shapedMeshes.Clear();
            shownMeshes.Clear();
            shownShapes.Clear();
            shapeMeshes.Dispose();
        }

        // The shown row's problems, read again from the meshes as they are now.
        void RebuildShownShapes()
        {
            DropShownShapes();
            if (shownCheck == null) return;
            if (meshReport == null || StateOf(shownCheck.Value) == CheckState.NotChecked || !HasIssues(shownCheck.Value))
            {
                shownCheck = null;
                return;
            }

            var check = shownCheck.Value;
            IEnumerable<MeshEntry> entries = check switch
            {
                MeshCheck.Weld => meshReport.weldCandidates.Select(w => w.entry),
                MeshCheck.Degenerate => meshReport.degenerateEntries.Select(d => d.entry),
                MeshCheck.Duplicates => meshReport.duplicateEntries.Select(d => d.entry),
                MeshCheck.Unused => meshReport.unusedVertEntries.Select(u => u.entry),
                _ when IsDefectCheck(check) => Defects(check).Where(d => d.detail != NotRead).Select(d => d.entry),
                _ => Enumerable.Empty<MeshEntry>(),
            };
            foreach (var e in entries.Distinct())
            {
                var mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null) continue;
                if (!shownMeshes.TryGetValue(mesh, out var objects))
                {
                    objects = new List<MeshEntry>();
                    shownMeshes.Add(mesh, objects);
                }
                objects.Add(e);
            }
            BuildShownShapes();
        }

        // The shown row's meshes that the previews show now and that were not looked at yet. The other levels and groups wait
        // until the previews turn to them: on the root of a level a row may have a thousand meshes.
        List<Mesh> MeshesToShape()
        {
            string isolated = IsolatedGroupKey();
            return shownMeshes.Where(shown => shown.Key != null && !shapedMeshes.Contains(shown.Key) && !shapesAtWork.ContainsKey(shown.Key)
                && shown.Value.Exists(e => Previewed(e, isolated))).Select(shown => shown.Key).ToList();
        }

        void BuildShownShapes()
        {
            if (shownCheck == null || ctx == null) return;
            var check = shownCheck.Value;
            int atOnce = 0;
            foreach (var mesh in MeshesToShape())
            {
                int size = mesh.vertexCount + Enumerable.Range(0, mesh.subMeshCount).Sum(s => (int)mesh.GetIndexCount(s));
                if (atOnce + size <= ShapedAtOnce)
                {
                    atOnce += size;
                    KeepShape(mesh, ReadShape(check, mesh)(CancellationToken.None));
                    continue;
                }
                var work = new PreviewWork<FindingShape>("Cleanup, Show");
                shapesAtWork.Add(mesh, work);
                work.Enqueue(() => ReadShape(check, mesh), shape => KeepShape(mesh, shape));
            }
        }

        // One mesh's problems in two parts: the mesh is read here, and what is handed back touches no Unity object.
        static Func<CancellationToken, FindingShape> ReadShape(MeshCheck check, Mesh mesh)
        {
            if (mesh == null) return _ => null;
            try
            {
                var arrays = MeshArrays.Of(mesh, check);
                return _ => ShapeOf(check, arrays);
            }
            catch (Exception error)
            {
                UvtLog.Warn($"[Cleanup] '{mesh.name}' could not be read, and its problems are not drawn: {error.Message}");
                return _ => null;
            }
        }

        void KeepShape(Mesh mesh, FindingShape shape)
        {
            shapesAtWork.Remove(mesh);
            shapedMeshes.Add(mesh);
            if (shape != null && !shape.IsEmpty)
                foreach (var e in shownMeshes[mesh]) shownShapes.Add(new ShownShape { entry = e, mesh = mesh, shape = shape });
            requestRepaint?.Invoke();
        }

        // The previews may have turned to another level or group since: what is missing there is worked out after this event,
        // which only draws.
        void AskForMissingShapes()
        {
            if (shapesAsked || MeshesToShape().Count == 0) return;
            shapesAsked = true;
            Later(() =>
            {
                shapesAsked = false;
                BuildShownShapes();
            });
        }

        // The mesh group the previews isolate, as they filter their meshes (UvToolHub,
        // UvCanvasView); null when they show every mesh of the preview LOD.
        string IsolatedGroupKey()
        {
            if (canvas == null || canvas.EntriesOverride != null || ctx.IsolatedMeshGroup < 0) return null;
            var keys = ctx.BuildGroupKeys(ctx.PreviewLod);
            return ctx.IsolatedMeshGroup < keys.Count ? keys[ctx.IsolatedMeshGroup] : null;
        }

        bool Previewed(MeshEntry e, string isolated)
        {
            if (e == null || !e.include || e.lodIndex != ctx.PreviewLod) return false;
            return isolated == null || (e.meshGroupKey ?? (e.renderer != null ? e.renderer.name : null)) == isolated;
        }

        public bool Get3DContent(List<MeshViewport3D.Item> items) => false;

        public void OnDraw3D(MeshViewport3D view)
        {
            if (shownCheck == null || ctx == null || meshReport == null) return;
            AskForMissingShapes();
            var isolated = IsolatedGroupKey();
            foreach (var shown in shownShapes)
            {
                if (!Previewed(shown.entry, isolated)) continue;
                var renderer = shown.entry.renderer;
                shapeMeshes.Draw(view, shown.shape, ctx.PreviewMatrix(renderer ? renderer.transform : null));
            }
        }

        // Keep UV selection separate from drawing so mesh correspondence can be verified
        // without a graphics context. Matching vertex counts alone do not imply matching indices.
        bool TryGetShownUvs(UvCanvasView view, ShownShape shown, out Vector2[] uv)
        {
            uv = null;
            // Of a mesh whose Read/Write is off the canvas draws a readable copy, vertex for vertex: what the shape was read
            // from is told by the mesh the context shows, not by that copy.
            var mesh = view.DisplayMesh(ctx, shown.entry);
            if (mesh == null || ctx.DMesh(shown.entry) != shown.mesh || mesh.vertexCount != shown.shape.positions.Length) return false;
            var raw = view.RdUvCached(mesh, ctx.PreviewUvChannel);
            if (raw == null) return false;
            var displayed = view.DisplayUvs(ctx, shown.entry, raw);
            if (displayed == null || displayed.Length != shown.shape.positions.Length) return false;
            uv = displayed;
            return true;
        }

        // The same problems on the UV canvas, at their UVs in the channel shown, where the
        // canvas draws the mesh they were read from (another mesh shown, such as a transfer
        // result, has other vertices and is left alone).
        void DrawShownShapesUv(UvCanvasView view, float cx, float cy, float sz)
        {
            if (shownCheck == null || ctx == null || meshReport == null) return;
            AskForMissingShapes();
            var isolated = IsolatedGroupKey();
            shapeMeshes.Ready = requestRepaint;
            shapeMeshes.ShowLayout((ctx.PreviewCacheVersion, ctx.PreviewUvChannel, view.CurrentPreviewMode));
            foreach (var shown in shownShapes)
            {
                // Only the very mesh the shape was read from: another one (a repack or transfer
                // result) can have as many vertices in another order.
                if (Previewed(shown.entry, isolated) && TryGetShownUvs(view, shown, out var uv))
                    shapeMeshes.DrawUv(view.GlMat, shown.shape, uv, cx, cy, sz);
            }
        }
    }
}
