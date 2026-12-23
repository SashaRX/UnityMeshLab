// LightProbesDebug.cs — the Light Probes tab's Debug fold (Show Debug UI): the run as its author looks at it. In the tab,
// what the Scene view shows of the run's space (a layer of the voxel grid, what of it, the candidates), the key to the
// layer's colours, the run's numbers and the places not enclosed; in the Scene view, the layer as a textured quad, the
// grid's box, the openings and every candidate with the rejected ones. Drawn instead of the result; nothing here changes
// anything.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        // ── Debug (Show Debug UI): the run as its author looks at it. A layer of the voxel grid, the openings, every candidate with
        // the rejected ones, and the run's numbers. Drawn instead of the result; nothing here changes anything. ──

        // One entry of the key to the voxel layer's colours: a swatch and its longest name.
        const float LegendWidth = UiTheme.FieldWidth;

        bool showDebug, debugScene, sliceOnTop, debugRejected = true, debugCandidates = true, debugUsePoints;
        ProbeSliceLayers sliceShow = ProbeSliceLayers.All;
        int sliceLayer;
        bool sliceDirty = true;
        Texture2D slice;
        Material sliceMaterial;
        List<string> debugStats;
        // The air's layers (an open space's run): a layer drawn as a mesh of the cells round the Scene view's pivot.
        const float AirReach = 80f, AirRedraw = 20f;
        bool debugAir, airByVolume, airDirty = true;
        int airLayer;
        Mesh airMesh;
        Vector3 airPivot;
        ProbeRunResult airOf;

        ProbeAirField DebugAir => result?.Outdoor?.Air;

        bool AirInScene => DebugUi.Enabled && debugAir && DebugAir != null;
        ProbeRunResult debugStatsOf;

        // Rooms calculated one at a time leave only the last room's space: there is no one grid to show.
        bool DebugHasSpace => result != null && result.Rooms == null && result.Analysis != null;

        bool DebugInScene => DebugUi.Enabled && debugScene && DebugHasSpace;

        void DrawDebugPanel()
        {
            if (!UiSection.Debug(ref showDebug, "Debug: the voxel grid, every candidate, the run's numbers"))
                return;
            if (DebugHasSpace)
                DrawDebugSpace();
            else if (DebugAir != null)
                DrawDebugAir();
            else
                UiStatus.Note(result.Outdoor != null ? "The open ground is not voxelised: there is no grid to show. The numbers below are of the run."
                    : "The rooms were calculated one at a time: there is no one voxel grid to show. The numbers below are of the whole run.");
            DrawDebugNumbers();
        }

        // What the Scene view shows of the run's space instead of the result: the layer, what of it, the candidates.
        void DrawDebugSpace()
        {
            var grid = result.Analysis.Grid;
            EditorGUI.BeginChangeCheck();
            debugScene = UiFields.Check("Show in Scene view", "Instead of the result: a horizontal layer of the voxel grid, the openings between rooms, "
                + "the places not enclosed and every candidate.", debugScene);
            using (new EditorGUI.DisabledScope(!debugScene))
            {
                sliceLayer = UiFields.IntSlider($"Layer (y {UiNumber.Of(ProbeDebugView.LayerHeight(grid, sliceLayer), "0.00")} m)",
                    "The height of the slice, in cells from the bottom of the grid", sliceLayer, 0, grid.SizeY - 1);
                using (new EditorGUILayout.HorizontalScope())
                {
                    SliceChip(ProbeSliceLayers.Geometry, "Geometry", "The cells geometry stands in, by what it is");
                    SliceChip(ProbeSliceLayers.Free, "Free", "The cells nothing stands in");
                    SliceChip(ProbeSliceLayers.Reachable, "Player", "The cells the player can be in");
                    SliceChip(ProbeSliceLayers.Leaks, "Not enclosed", "The places free space runs out of a room through");
                    SliceChip(ProbeSliceLayers.Portals, "Openings", "The openings between two rooms");
                    GUILayout.FlexibleSpace();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiActions.Chip(ref debugCandidates, "Candidates", "Every candidate of the run, in the colour of what it is for; click one to read its check");
                    UiActions.Chip(ref debugRejected, "Rejected", "Small red spheres: candidates a check turned down; click one to read why");
                    UiActions.Chip(ref debugUsePoints, "Problem places", "Outside the probes (orange) and with light from behind a wall (red)");
                    UiActions.Chip(ref sliceOnTop, "On top", "Draw the slice over the scene's geometry");
                    GUILayout.FlexibleSpace();
                }
            }
            if (EditorGUI.EndChangeCheck())
            {
                // The Scene view shows the draft or the debug view; an empty draft is shown while it is edited.
                if (debugScene)
                {
                    state.showDraft = false;
                    editDraft = false;
                }
                sliceDirty = true;
                SceneView.RepaintAll();
            }
            if (debugScene)
                DrawSliceLegend();
        }

        // The open space's air: which layer of it the Scene view shows, by light or by volume, under the result's probes.
        void DrawDebugAir()
        {
            var air = DebugAir;
            EditorGUI.BeginChangeCheck();
            debugAir = UiFields.Check("Air layers in Scene view", "Under the result: a layer of the air over the ground, each cell in the colour of its light. "
                + "The layers follow the floors; the cells round the view's pivot are drawn.", debugAir);
            using (new EditorGUI.DisabledScope(!debugAir))
            {
                airLayer = UiFields.IntSlider($"Layer ({UiNumber.Of(air.LayerHeight(airLayer), "0.00")} m over the floor)",
                    "The height of the slice over the floors, in layers", airLayer, 0, Mathf.Max(0, air.Layers.Length - 1));
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiActions.Chip(ref airByVolume, "Volumes", "A shade per volume: the bodies of air of one light, told apart");
                    UiActions.Chip(ref sliceOnTop, "On top", "Draw the layer over the scene's geometry");
                    GUILayout.FlexibleSpace();
                }
            }
            if (EditorGUI.EndChangeCheck())
            {
                airDirty = true;
                SceneView.RepaintAll();
            }
            if (!debugAir)
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (ProbeAirLight light in Enum.GetValues(typeof(ProbeAirLight)))
                    UiStatus.Swatch(ProbePalette.Air(light), ProbeAirField.Words(light), "The cells of the air that stand in this light");
                GUILayout.FlexibleSpace();
            }
        }

        // The run's numbers, the places not enclosed with a button that frames each, and the candidate clicked in the Scene view.
        void DrawDebugNumbers()
        {
            if (debugStats == null || debugStatsOf != result)
            {
                debugStats = ProbeDebugView.Stats(result);
                debugStatsOf = result;
            }
            foreach (string line in debugStats)
                UiStatus.Note(line);
            if (DebugHasSpace)
            {
                foreach (var leak in result.Analysis.Leaks.Take(12))
                    StepRow("debug/leak/" + leak.bounds.center, $"Not enclosed, {leak.zone}: {UiNumber.Count(leak.cells)} cells, "
                        + $"{UiNumber.Of(leak.bounds.size.x, "0.00")}×{UiNumber.Of(leak.bounds.size.y, "0.00")}×{UiNumber.Of(leak.bounds.size.z, "0.00")} m", new[] { leak.bounds.center });
            }
            if (selected >= 0 && selected < result.Candidates.Count)
                UiSection.Draw(null, () => UiStatus.Note(ProbeDebugView.Describe(result.Candidates[selected], selected)));
        }

        void SliceChip(ProbeSliceLayers layer, string label, string tooltip)
        {
            bool on = (sliceShow & layer) != 0;
            if (UiActions.Chip(ref on, label, tooltip))
                sliceShow = on ? sliceShow | layer : sliceShow & ~layer;
        }

        // The key to the layer's colours, in as many rows as the pane's width asks for.
        static void DrawSliceLegend()
        {
            var legend = ProbeDebugView.Legend;
            int perRow = Mathf.Max(1, Mathf.FloorToInt(UiColumns.ResultWidth / LegendWidth));
            for (int first = 0; first < legend.Length; first += perRow)
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = first; i < Math.Min(first + perRow, legend.Length); i++)
                        using (new EditorGUILayout.HorizontalScope(GUILayout.Width(LegendWidth)))
                        {
                            UiStatus.Swatch(ProbePalette.Solid(legend[i].color), legend[i].name);
                            GUILayout.FlexibleSpace();
                        }
                    GUILayout.FlexibleSpace();
                }
        }

        void ReleaseDebug()
        {
            if (slice != null)
                UnityEngine.Object.DestroyImmediate(slice);
            if (sliceMaterial != null)
                UnityEngine.Object.DestroyImmediate(sliceMaterial);
            if (airMesh != null)
                UnityEngine.Object.DestroyImmediate(airMesh);
            airMesh = null;
            airDirty = true;
            slice = null;
            sliceMaterial = null;
            sliceDirty = true;
        }

        void DrawDebugScene(SceneView sv)
        {
            var space = result.Analysis;
            var grid = space.Grid;
            if (Event.current.type == EventType.Repaint)
            {
                DrawSlice(space);
                Handles.color = ProbePalette.Faint;
                var size = new Vector3(grid.SizeX, grid.SizeY, grid.SizeZ) * grid.CellSize;
                using (new Handles.DrawingScope(Matrix4x4.Rotate(grid.Rotation)))
                    Handles.DrawWireCube(grid.Origin + size * .5f, size);
                if ((sliceShow & ProbeSliceLayers.Leaks) != 0)
                {
                    Handles.color = ProbePalette.Unenclosed;
                    foreach (var leak in space.Leaks)
                        Handles.DrawWireCube(leak.bounds.center, leak.bounds.size + Vector3.one * grid.CellSize);
                }
                if ((sliceShow & ProbeSliceLayers.Portals) != 0)
                {
                    Handles.color = ProbePalette.Opening;
                    foreach (var portal in space.Portals)
                    {
                        using (new Handles.DrawingScope(Matrix4x4.Rotate(grid.Rotation)))
                            Handles.DrawWireCube(portal.localBounds.center, portal.localBounds.size);
                        Handles.Label(portal.bounds.center, $"{space.Zones[portal.zoneA].name}\n↔ {space.Zones[portal.zoneB].name}", EditorStyles.helpBox);
                    }
                }
                if (state.compareReference)
                    DrawReference();
                if (debugUsePoints)
                    DrawProblemPoints(result.Layout, Sight.Of(this, sv));
            }
            if (debugCandidates)
                DrawDebugCandidates(sv);
        }

        // The layer as a textured quad in the grid's own axes, turned into the world.
        void DrawSlice(ProbeSpaceAnalysis space)
        {
            var grid = space.Grid;
            if (slice == null || slice.width != grid.SizeX || slice.height != grid.SizeZ)
            {
                if (slice != null)
                    UnityEngine.Object.DestroyImmediate(slice);
                slice = new Texture2D(grid.SizeX, grid.SizeZ, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                sliceDirty = true;
            }
            if (sliceDirty)
            {
                slice.SetPixels32(ProbeDebugView.Slice(space, sliceLayer, sliceShow));
                slice.Apply(false);
                sliceDirty = false;
            }
            if (sliceMaterial == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null)
                    return;
                sliceMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            sliceMaterial.mainTexture = slice;
            sliceMaterial.SetInt("unity_GUIZTestMode", (int)(sliceOnTop ? UnityEngine.Rendering.CompareFunction.Always : UnityEngine.Rendering.CompareFunction.LessEqual));
            sliceMaterial.SetPass(0);
            float y = ProbeDebugView.LayerHeight(grid, sliceLayer);
            float x0 = grid.Origin.x, z0 = grid.Origin.z, x1 = x0 + grid.SizeX * grid.CellSize, z1 = z0 + grid.SizeZ * grid.CellSize;
            GL.PushMatrix();
            GL.Begin(GL.QUADS);
            GL.Color(Color.white);
            GL.TexCoord2(0f, 0f); GL.Vertex(grid.Rotation * new Vector3(x0, y, z0));
            GL.TexCoord2(1f, 0f); GL.Vertex(grid.Rotation * new Vector3(x1, y, z0));
            GL.TexCoord2(1f, 1f); GL.Vertex(grid.Rotation * new Vector3(x1, y, z1));
            GL.TexCoord2(0f, 1f); GL.Vertex(grid.Rotation * new Vector3(x0, y, z1));
            GL.End();
            GL.PopMatrix();
        }

        // A layer of the air as coloured squares at the cells' own heights: the mesh is made again when the layer, the
        // colouring or the result changes, or the view's pivot has moved off by AirRedraw.
        void DrawAirLayer(SceneView sv)
        {
            var air = DebugAir;
            if (air.Layers.Length == 0)
                return;
            if (airMesh == null || airDirty || airOf != result || (sv.pivot - airPivot).sqrMagnitude > AirRedraw * AirRedraw)
                BuildAirMesh(air, Mathf.Clamp(airLayer, 0, air.Layers.Length - 1), sv.pivot);
            if (sliceMaterial == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null)
                    return;
                sliceMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            sliceMaterial.mainTexture = Texture2D.whiteTexture;
            sliceMaterial.SetInt("unity_GUIZTestMode", (int)(sliceOnTop ? UnityEngine.Rendering.CompareFunction.Always : UnityEngine.Rendering.CompareFunction.LessEqual));
            sliceMaterial.SetPass(0);
            Graphics.DrawMeshNow(airMesh, Matrix4x4.identity);
        }

        void BuildAirMesh(ProbeAirField air, int layer, Vector3 pivot)
        {
            if (airMesh == null)
                airMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            airMesh.Clear();
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var indices = new List<int>();
            float half = air.CellSize * .46f;
            foreach (int cell in air.Layers[layer])
            {
                var at = air.Centers[cell];
                float dx = at.x - pivot.x, dz = at.z - pivot.z;
                if (dx * dx + dz * dz > AirReach * AirReach)
                    continue;
                var color = ProbePalette.AirCell(air.Cells[cell].light, air.Cells[cell].volume, airByVolume);
                int first = vertices.Count;
                vertices.Add(new Vector3(at.x - half, at.y, at.z - half));
                vertices.Add(new Vector3(at.x - half, at.y, at.z + half));
                vertices.Add(new Vector3(at.x + half, at.y, at.z + half));
                vertices.Add(new Vector3(at.x + half, at.y, at.z - half));
                for (int corner = 0; corner < 4; corner++)
                {
                    colors.Add(color);
                    indices.Add(first + corner);
                }
            }
            airMesh.SetVertices(vertices);
            airMesh.SetColors(colors);
            airMesh.SetIndices(indices, MeshTopology.Quads, 0);
            airPivot = pivot;
            airOf = result;
            airDirty = false;
        }

        // Every candidate: accepted by what it is for, the neighbours' context ones grey, rejected ones small and red; a line to
        // where a moved one was found and a dotted one between the two of a pair.
        void DrawDebugCandidates(SceneView sv)
        {
            var candidates = result.Candidates;
            bool repaint = Event.current.type == EventType.Repaint;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                bool rejected = candidate.status == ProbeCandidateStatus.Rejected;
                if (rejected && !debugRejected)
                    continue;
                float size = HandleUtility.GetHandleSize(candidate.position) * (candidate.status == ProbeCandidateStatus.Accepted ? .12f : .07f);
                Handles.color = rejected ? ProbePalette.Rejected
                    : candidate.status == ProbeCandidateStatus.Context ? ProbePalette.Context
                    : ProbeDebugView.PurposeColor(candidate.purpose);
                if (Handles.Button(candidate.position, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    selected = i;
                    RequestRepaint?.Invoke();
                }
                if (!repaint)
                    continue;
                if (candidate.status == ProbeCandidateStatus.Ambiguous)
                {
                    Handles.color = ProbePalette.Ambiguous;
                    Handles.DrawWireDisc(candidate.position, sv.camera.transform.forward, size * 1.3f, 2f);
                }
                if (candidate.pair > i && candidate.pair < candidates.Count && !rejected && candidates[candidate.pair].status != ProbeCandidateStatus.Rejected)
                {
                    Handles.color = ProbePalette.Pair;
                    Handles.DrawDottedLine(candidate.position, candidates[candidate.pair].position, 3f);
                }
                if ((candidate.position - candidate.found).sqrMagnitude > 1e-6f)
                {
                    Handles.color = ProbePalette.Faint;
                    Handles.DrawLine(candidate.found, candidate.position);
                }
            }
            if (!repaint || selected < 0 || selected >= candidates.Count)
                return;
            var chosen = candidates[selected];
            Handles.color = ProbePalette.Marked;
            Handles.DrawWireDisc(chosen.position, Vector3.up, .15f, 2f);
            Handles.Label(chosen.position + Vector3.up * .2f, $"#{selected} {chosen.purpose}\n{chosen.check}", EditorStyles.helpBox);
        }
    }
}
