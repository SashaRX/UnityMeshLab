// FbxUnits.cs — a model's FBX converted to metres with nothing in Unity changing: Prepare's Fix step (the recipe's Convert
// to Metres). Unity converts a file's units at import (Convert Units), so a model exported in centimetres has the right size
// already; converting the file itself divides the lengths in it by what the import multiplied them with, and the import
// then multiplies by one.
//
// The lengths are converted on the file's own records (FbxPolygonSplitFile.ConvertToMetres): nothing is exported again, so
// objects, names, the order of the points, normals, UVs and materials stay as they are, and with them the IDs by
// which prefabs and scenes hold the model's objects and meshes, and the lightmap UV a sidecar keeps by vertex.
//
// That is not taken on trust. Before the file is replaced, a copy of it as it is and the converted one are both imported
// with the model's own settings and compared object by object and vertex by vertex: the same objects and meshes under the
// same IDs, each standing at the same place, turned and scaled alike; the same vertices in the same order at the same positions, with
// the same faces, normals, UVs, colours, bones' bind poses and blend shapes. One difference that can be seen and the file stays as it
// was, with the reason. The file is written whole or not at all, over the very bytes the conversion was made from.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class FbxUnits
    {
        /// <summary>
        /// How far a point may land from where it was: a hundredth of a millimetre, or for a large model that part of its
        /// size a float still tells apart. A number divided by 100 in the file rounds in another place than Unity's product.
        /// </summary>
        internal const float PlaceTolerance = 1e-5f;

        /// <summary>How far a direction, a scale, a UV or a colour may differ: they are not converted, so by rounding alone.</summary>
        const float ValueTolerance = 1e-3f;

        /// <summary>Whether the file is in another unit than metres, as Unity read it.</summary>
        internal static bool Differ(ModelImporter importer) => importer != null && Mathf.Abs(importer.fileScale - 1f) > ModelFileChecks.ScaleTolerance;

        /// <summary>
        /// Why the file of <paramref name="importer"/>, whose scene is <paramref name="graph"/> (null: the file is ASCII), is not
        /// converted; null when it can be. A plan says it before anything is written.
        /// </summary>
        internal static string Refusal(ModelImporter importer, FbxSceneGraph graph)
        {
            if (graph == null) return "it is saved as text (ASCII); export it as a binary FBX";
            if (graph.unitsRefusal != null) return graph.unitsRefusal;
            // With the conversion off, Unity shows the file's own numbers: in metres they would be another size.
            if (!importer.useFileScale) return "Convert Units is off in its import settings, so its size in Unity would change; turn it on first";
            if (Mathf.Abs((float)(graph.unit / 100) - importer.fileScale) > importer.fileScale * ValueTolerance)
                return "Unity reads another unit from it than the file names";
            string path = importer.assetPath;
            string full = AssetFilePath.Physical(path);
            return FbxGeometryCleanup.ReadOnlyReason(path, UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path)?.source,
                File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// Converts the FBX at <paramref name="assetPath"/> to metres and reimports it, <paramref name="graph"/> being its scene as
        /// planned. <paramref name="sliced"/>: the file work on a worker (<see cref="UiJob.Wait"/>), each import a step of its own.
        /// <paramref name="done"/> hears null once it is written, else why the file was left as it was; stopped before that, the file
        /// is as it was. <paramref name="lightmapMoved"/> hears of a lightmap UV that Unity generates and laid out anew.
        /// </summary>
        internal static IEnumerator<float> WriteSteps(string assetPath, FbxSceneGraph graph, Action<string> done, Action lightmapMoved, bool sliced)
        {
            string full = AssetFilePath.Physical(assetPath);
            string scratch = Path.Combine(Path.GetTempPath(), "meshlab-units-" + Guid.NewGuid().ToString("N"));
            string was = null, now = null;
            string converted = Path.Combine(scratch, "converted.fbx");
            byte[] expected = graph.contentHash;
            // The copies the two trial imports take away; the converted file itself stays in the scratch folder.
            string first = Path.Combine(scratch, "was.fbx"), second = Path.Combine(scratch, "now.fbx");
            bool Convert()
            {
                Directory.CreateDirectory(scratch);
                FbxPolygonSplitFile.ConvertToMetres(full, converted, expected);
                File.WriteAllBytes(first, File.ReadAllBytes(full));
                File.Copy(converted, second);
                return true;
            }
            try
            {
                if (sliced)
                {
                    using var wait = UiJob.Wait("Converting the FBX to metres", _ => Convert(), _ => { }, .1f, _ => DropFolder(scratch));
                    while (wait.MoveNext()) yield return wait.Current;
                }
                else Convert();

                // Uncompressed: compression rounds by a mesh's box, which rounds in another place itself.
                var needs = new FbxTempImport.Needs { uncompressed = true };
                was = FbxChannelWrite.ImportTrial(first, assetPath, needs);
                yield return .3f;
                now = FbxChannelWrite.ImportTrial(second, assetPath, needs);
                yield return .5f;
                bool generated = (AssetImporter.GetAtPath(assetPath) as ModelImporter)?.generateSecondaryUV ?? false, moved = false;
                string difference = null;
                using (var compare = CompareSteps(was, now, generated, d => difference = d, () => moved = true))
                    while (compare.MoveNext()) yield return .5f + .2f * compare.Current;
                if (difference != null)
                {
                    done($"in metres its import would differ: {difference}");
                    yield break;
                }

                (long, long) stamp = default;
                bool same = false;
                bool Unchanged()
                {
                    stamp = FbxPolygonSplitFile.SourceFingerprint(full);
                    return FbxPolygonSplitFile.ContentHashOf(full).SequenceEqual(expected);
                }
                if (sliced)
                {
                    using var wait = UiJob.Wait("Checking the FBX", _ => Unchanged(), s => same = s, .75f);
                    while (wait.MoveNext()) yield return wait.Current;
                }
                else same = Unchanged();
                if (!same) throw new IOException("the file was saved by something else meanwhile; run Fix again");
                WholeFile.Write(full, temporary =>
                {
                    File.Copy(converted, temporary, true);
                    if (FbxPolygonSplitFile.SourceFingerprint(full) != stamp) throw new IOException("the file was saved by something else meanwhile; run Fix again");
                });
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                if (moved) lightmapMoved?.Invoke();
                UvtLog.Info($"[FBX Units] '{assetPath}' converted to metres; its size and places in Unity are as they were.");
                done(null);
            }
            finally
            {
                FbxChannelWrite.DropTrial(was);
                FbxChannelWrite.DropTrial(now);
                DropFolder(scratch);
            }
        }

        static void DropFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { UvtLog.Verbose($"[FBX Units] scratch '{folder}' left: {ex.Message}"); }
        }
#endif

        /// <summary>
        /// Compares two imported models, a mesh a step: <paramref name="found"/> hears the first difference that can be seen, in
        /// words; it is not called when there is none. With <paramref name="generated"/> the lightmap UV is Unity's own, laid out from
        /// the positions at each import: another layout is no refusal, <paramref name="lightmapMoved"/> hears of it.
        /// </summary>
        internal static IEnumerator<float> CompareSteps(string was, string now, bool generated, Action<string> found, Action lightmapMoved)
        {
            var before = ById(was);
            var after = ById(now);
            var gone = before.Keys.FirstOrDefault(id => !after.TryGetValue(id, out var other) || other.GetType() != before[id].GetType());
            if (gone != 0 || before.Count != after.Count)
            {
                found(gone != 0 ? $"'{before[gone].name}' would be another object to the prefabs and scenes that use it" : "it would hold more objects");
                yield break;
            }
            float reach = Reach(before.Values.OfType<Mesh>());
            foreach (var pair in before)
                if (pair.Value is GameObject at && Moved(at.transform, ((GameObject)after[pair.Key]).transform, reach) is string moved)
                {
                    // The root takes the name of its file, which differs for the two copies; its place does not.
                    found($"'{at.name}' {moved}");
                    yield break;
                }
            var meshes = before.Where(p => p.Value is Mesh).ToList();
            for (int m = 0; m < meshes.Count; m++)
            {
                yield return (float)m / meshes.Count;
                var mesh = (Mesh)meshes[m].Value;
                if (Difference(mesh, (Mesh)after[meshes[m].Key], reach, generated, out bool laidOut) is string difference)
                {
                    found($"the mesh '{mesh.name}' {difference}");
                    yield break;
                }
                if (laidOut) lightmapMoved?.Invoke();
            }
        }

        static Dictionary<long, UnityEngine.Object> ById(string path)
        {
            var byId = new Dictionary<long, UnityEngine.Object>();
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if ((asset is GameObject || asset is Mesh) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out _, out long id)) byId[id] = asset;
            return byId;
        }

        // The tolerance of a place in a model of these meshes: a large one's floats are coarser.
        static float Reach(IEnumerable<Mesh> meshes)
            => PlaceTolerance * Mathf.Max(1f, meshes.Select(m => Farthest(m.bounds.min, m.bounds.max)).DefaultIfEmpty(0f).Max());

        static float Farthest(Vector3 min, Vector3 max)
            => Mathf.Max(Mathf.Abs(min.x), Mathf.Abs(min.y), Mathf.Abs(min.z), Mathf.Abs(max.x), Mathf.Abs(max.y), Mathf.Abs(max.z));

        static string Moved(Transform was, Transform now, float reach)
        {
            float far = reach * Mathf.Max(1f, Farthest(was.localPosition, was.localPosition));
            if (!Near(was.localPosition, now.localPosition, far)) return $"would move by {F((was.localPosition - now.localPosition).magnitude)} m";
            if (Quaternion.Angle(was.localRotation, now.localRotation) > .05f) return "would be turned";
            float scale = ValueTolerance * Mathf.Max(1f, Farthest(was.localScale, was.localScale));
            return Near(was.localScale, now.localScale, scale) ? null : "would have another scale";
        }

        /// <summary>
        /// What of <paramref name="now"/> differs from <paramref name="was"/> by more than rounding, in words; null for the same
        /// mesh. Its places may lie <paramref name="reach"/> apart. A normal counts only on a face with area: elsewhere it shows nothing.
        /// </summary>
        internal static string Difference(Mesh was, Mesh now, float reach, bool generated, out bool lightmapMoved)
        {
            lightmapMoved = false;
            if (was.vertexCount != now.vertexCount) return $"would have {now.vertexCount} vertices, not {was.vertexCount}";
            if (was.subMeshCount != now.subMeshCount) return "would have other materials";
            var places = was.vertices;
            var placesNow = now.vertices;
            for (int v = 0; v < places.Length; v++)
                if (!Near(places[v], placesNow[v], reach)) return $"would move by {F((places[v] - placesNow[v]).magnitude)} m at a vertex";
            var shown = new bool[places.Length];
            for (int s = 0; s < was.subMeshCount; s++)
            {
                if (was.GetTopology(s) != now.GetTopology(s) || !was.GetIndices(s).SequenceEqual(now.GetIndices(s))) return "would have other faces";
                if (was.GetTopology(s) != MeshTopology.Triangles && was.GetTopology(s) != MeshTopology.Quads) continue;
                var corners = was.GetTriangles(s);
                for (int c = 0; c + 2 < corners.Length; c += 3)
                    if (MeshGeometry.HasArea(places[corners[c]], places[corners[c + 1]], places[corners[c + 2]]))
                        shown[corners[c]] = shown[corners[c + 1]] = shown[corners[c + 2]] = true;
            }
            var normals = was.normals;
            var normalsNow = now.normals;
            if (normals.Length != normalsNow.Length) return "would lose its normals or get some";
            int bent = Enumerable.Range(0, normals.Length).Count(v => shown[v] && Vector3.Angle(normals[v], normalsNow[v]) > 1f);
            if (bent > 0) return $"would be shaded otherwise at {MeshValidation.Plural(bent, "vertex", "vertices")}";
            var uv = new List<Vector4>();
            var uvNow = new List<Vector4>();
            for (int channel = 0; channel < 8; channel++)
            {
                was.GetUVs(channel, uv);
                now.GetUVs(channel, uvNow);
                if (uv.Count == uvNow.Count && !Enumerable.Range(0, uv.Count).Any(v => (uv[v] - uvNow[v]).sqrMagnitude > ValueTolerance * ValueTolerance)) continue;
                if (channel != 1 || !generated) return $"would have another UV{channel}";
                lightmapMoved = true;
            }
            var colours = was.colors32;
            var coloursNow = now.colors32;
            if (colours.Length != coloursNow.Length || Enumerable.Range(0, colours.Length).Any(v => !colours[v].Equals(coloursNow[v]))) return "would have other vertex colours";
            return BonesOrShapes(was, now, reach);
        }

        static string BonesOrShapes(Mesh was, Mesh now, float reach)
        {
            var poses = was.bindposes;
            var posesNow = now.bindposes;
            if (poses.Length != posesNow.Length) return "would have other bones";
            for (int b = 0; b < poses.Length; b++)
            {
                float far = Mathf.Max(1f, ((Vector3)poses[b].GetColumn(3)).magnitude) * reach * 10f;
                for (int e = 0; e < 16; e++)
                {
                    float allowed = e >= 12 ? far : ValueTolerance * Mathf.Max(1f, Mathf.Abs(poses[b][e]));
                    if (Mathf.Abs(poses[b][e] - posesNow[b][e]) > allowed) return "would be bound to its bones otherwise";
                }
            }
            if (was.blendShapeCount != now.blendShapeCount) return "would have other blend shapes";
            Vector3[] moves = new Vector3[was.vertexCount], movesNow = new Vector3[was.vertexCount], normals = new Vector3[was.vertexCount], tangents = new Vector3[was.vertexCount];
            for (int shape = 0; shape < was.blendShapeCount; shape++)
            {
                if (was.GetBlendShapeName(shape) != now.GetBlendShapeName(shape) || was.GetBlendShapeFrameCount(shape) != now.GetBlendShapeFrameCount(shape))
                    return "would have other blend shapes";
                for (int frame = 0; frame < was.GetBlendShapeFrameCount(shape); frame++)
                {
                    was.GetBlendShapeFrameVertices(shape, frame, moves, normals, tangents);
                    now.GetBlendShapeFrameVertices(shape, frame, movesNow, normals, tangents);
                    if (Enumerable.Range(0, moves.Length).Any(v => !Near(moves[v], movesNow[v], reach))) return $"would have another blend shape '{was.GetBlendShapeName(shape)}'";
                }
            }
            return null;
        }

        static bool Near(Vector3 a, Vector3 b, float within)
            => Mathf.Abs(a.x - b.x) <= within && Mathf.Abs(a.y - b.y) <= within && Mathf.Abs(a.z - b.z) <= within;

        static string F(float value) => value.ToString("G3", CultureInfo.InvariantCulture);
    }
}
