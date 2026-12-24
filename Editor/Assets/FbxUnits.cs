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
// the same faces, normals, UVs, colours, bones' bind poses and blend shapes. A mesh whose vertices Unity numbers anew passes
// when every face is found again with the same corners and nothing keeps data by the vertices' numbers (a sidecar). One difference that can be seen and the file stays as it
// was, with the reason. The copies are compared uncompressed: a model imported with Mesh Compression has its normals rounded
// anew at the import, by no more than the compression rounded them before. The file is written whole or not at all, over the very bytes the conversion was made from.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What a conversion to metres changes in a model's import without it being seen.</summary>
    [Flags]
    internal enum FbxUnitsNotes
    {
        None = 0,
        /// <summary>The lightmap UV Unity generates at the import is laid out anew: a baked light no longer fits it.</summary>
        LightmapUv = 1,
        /// <summary>A mesh's vertices have other numbers.</summary>
        Renumbered = 2,
    }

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
            if (NamesTheFile(importer.userData, full))
                return "another tool of the project keeps a hash of the file in its import settings (.meta) and would no longer know the model";
            return FbxGeometryCleanup.ReadOnlyReason(path, UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path)?.source,
                File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0);
        }

        /// <summary>
        /// Whether <paramref name="userData"/> (what other tools keep with a model's import settings) holds a hash of the file at
        /// <paramref name="full"/>: such a tool goes by the file's bytes, and drops what it knows of a file with others.
        /// </summary>
        internal static bool NamesTheFile(string userData, string full)
        {
            // The shortest hash looked for, a Base64 MD5, has 24 characters.
            if (string.IsNullOrEmpty(userData) || userData.Length < 24 || !File.Exists(full)) return false;
            byte[] bytes = File.ReadAllBytes(full);
            foreach (string name in new[] { "MD5", "SHA1", "SHA256" })
            {
                using var algorithm = System.Security.Cryptography.HashAlgorithm.Create(name);
                byte[] hash = algorithm.ComputeHash(bytes);
                if (userData.IndexOf(BitConverter.ToString(hash).Replace("-", ""), StringComparison.OrdinalIgnoreCase) >= 0
                    || userData.Contains(Convert.ToBase64String(hash))) return true;
            }
            return false;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// Converts the FBX at <paramref name="assetPath"/> to metres and reimports it, <paramref name="graph"/> being its scene as
        /// planned. <paramref name="sliced"/>: the file work on a worker (<see cref="UiJob.Wait"/>), each import a step of its own.
        /// <paramref name="done"/> hears null once it is written, else why the file was left as it was; stopped before that, the file
        /// is as it was. <paramref name="note"/> hears of what changes without being seen: a
        /// lightmap UV that Unity generates laid out anew, vertices numbered anew.
        /// </summary>
        internal static IEnumerator<float> WriteSteps(string assetPath, FbxSceneGraph graph, Action<string> done, Action<FbxUnitsNotes> note, bool sliced)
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
                var needs = new FbxTempImport.Needs { uncompressed = true, viewpoints = true };
                UiJob.UnityCall("importing a copy of the model");
                was = FbxChannelWrite.ImportTrial(first, assetPath, needs);
                yield return .3f;
                UiJob.UnityCall("importing the copy in metres");
                now = FbxChannelWrite.ImportTrial(second, assetPath, needs);
                yield return .5f;
                bool generated = (AssetImporter.GetAtPath(assetPath) as ModelImporter)?.generateSecondaryUV ?? false;
                var notes = FbxUnitsNotes.None;
                // A sidecar keeps a lightmap UV by the vertices' numbers.
                bool numbered = SidecarStore.Exists(assetPath);
                string difference = null;
                using (var compare = CompareSteps(was, now, generated, numbered, d => difference = d, n => notes |= n))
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
                }, giveUp: () => File.Exists(full) && FbxPolygonSplitFile.SourceFingerprint(full) != stamp);
                UiJob.UnityCall("importing the model in metres");
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                note?.Invoke(notes);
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
        /// the positions at each import: another layout is no refusal, <paramref name="note"/> hears of it, and of vertices numbered anew, unless
        /// something keeps data by their numbers (<paramref name="numbered"/>): then they are a difference.
        /// </summary>
        internal static IEnumerator<float> CompareSteps(string was, string now, bool generated, bool numbered, Action<string> found, Action<FbxUnitsNotes> note)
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
                if (pair.Value is GameObject at && (Moved(at.transform, ((GameObject)after[pair.Key]).transform, reach)
                    ?? Viewpoint(at, (GameObject)after[pair.Key])) is string moved)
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
                if (Difference(mesh, (Mesh)after[meshes[m].Key], reach, generated, numbered, out var notes) is string difference)
                {
                    found($"the mesh '{mesh.name}' {difference}");
                    yield break;
                }
                if (notes != FbxUnitsNotes.None) note?.Invoke(notes);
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

        /// <summary>What a camera or a light of <paramref name="was"/> would show otherwise on <paramref name="now"/>; null for nothing.</summary>
        internal static string Viewpoint(GameObject was, GameObject now)
        {
            bool Same(float a, float b) => Mathf.Abs(a - b) <= 1e-3f * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b));
            bool camera = was.TryGetComponent(out Camera a), light = was.TryGetComponent(out Light l);
            if (camera != now.TryGetComponent(out Camera b) || light != now.TryGetComponent(out Light m)) return "would have another camera or light";
            if (camera && !(Same(a.nearClipPlane, b.nearClipPlane) && Same(a.farClipPlane, b.farClipPlane)))
                return $"would have its camera's clipping planes at {F(b.nearClipPlane)} and {F(b.farClipPlane)} m, not {F(a.nearClipPlane)} and {F(a.farClipPlane)}";
            if (camera && !(a.orthographic == b.orthographic && Same(a.fieldOfView, b.fieldOfView) && Same(a.orthographicSize, b.orthographicSize)))
                return "would have its camera see another part of the scene";
            return !light || l.type == m.type && Same(l.range, m.range) && Same(l.intensity, m.intensity) && Same(l.spotAngle, m.spotAngle) ? null : "would have its light shine otherwise";
        }

        /// <summary>
        /// What of <paramref name="now"/> differs from <paramref name="was"/> by more than rounding, in words; null for the same
        /// mesh. Its places may lie <paramref name="reach"/> apart. Vertices numbered anew are no difference where every face
        /// is found again, unless something keeps data by their numbers (<paramref name="numbered"/>). A normal counts only on a face with area: elsewhere it shows nothing.
        /// </summary>
        internal static string Difference(Mesh was, Mesh now, float reach, bool generated, bool numbered, out FbxUnitsNotes notes)
        {
            string difference = InOrder(was, now, reach, generated, out notes);
            // Bones and blend shapes go by the vertices' numbers as well.
            if (difference == null || numbered || was.subMeshCount != now.subMeshCount || was.bindposes.Length + now.bindposes.Length > 0
                || was.blendShapeCount + now.blendShapeCount > 0) return difference;
            if (!SameFaces(was, now, reach, generated, out bool laidOut)) return difference;
            notes = FbxUnitsNotes.Renumbered | (laidOut ? FbxUnitsNotes.LightmapUv : FbxUnitsNotes.None);
            return null;
        }

        // What a corner of a face shows: its normal, its colour and its UVs, one list a channel (empty: it has none).
        sealed class Corners
        {
            public readonly Vector3[] places, normals;
            public readonly Color32[] colours;
            public readonly List<Vector4>[] uvs = new List<Vector4>[8];

            public Corners(Mesh mesh)
            {
                places = mesh.vertices;
                normals = mesh.normals;
                colours = mesh.colors32;
                for (int channel = 0; channel < uvs.Length; channel++)
                {
                    uvs[channel] = new List<Vector4>();
                    mesh.GetUVs(channel, uvs[channel]);
                }
            }

            public bool HasWhat(Corners other) => normals.Length > 0 == other.normals.Length > 0 && colours.Length > 0 == other.colours.Length > 0
                && Enumerable.Range(0, uvs.Length).All(c => uvs[c].Count > 0 == other.uvs[c].Count > 0);

            // Whether corner a of this mesh shows what corner b of the other does; skipUv: a channel left out, -1 for none.
            public bool Same(int a, Corners other, int b, float reach, bool shown, int skipUv)
            {
                if (!Near(places[a], other.places[b], reach)) return false;
                if (shown && normals.Length > 0 && Vector3.Angle(normals[a], other.normals[b]) > 1f) return false;
                if (colours.Length > 0 && !colours[a].Equals(other.colours[b])) return false;
                for (int channel = 0; channel < uvs.Length; channel++)
                    if (channel != skipUv && uvs[channel].Count > 0 && (uvs[channel][a] - other.uvs[channel][b]).sqrMagnitude > ValueTolerance * ValueTolerance) return false;
                return true;
            }
        }

        // Whether each face of one mesh is found in the other, in the same submesh, turned the same way, with the same corners,
        // whatever the numbers of its vertices and its place in the list.
        static bool SameFaces(Mesh was, Mesh now, float reach, bool generated, out bool laidOut)
        {
            laidOut = false;
            Corners a = new Corners(was), b = new Corners(now);
            if (!a.HasWhat(b)) return false;
            // A face's middle lies as near the other's as its corners do, so in its cell or in one beside it.
            float cell = Mathf.Max(reach * 4f, 1e-4f);
            for (int s = 0; s < was.subMeshCount; s++)
            {
                var topology = was.GetTopology(s);
                if (topology != now.GetTopology(s) || topology != MeshTopology.Triangles && topology != MeshTopology.Quads) return false;
                int[] faces = was.GetTriangles(s), others = now.GetTriangles(s);
                if (faces.Length != others.Length) return false;
                var byCell = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
                for (int f = 0; f < others.Length; f += 3)
                {
                    var at = Cell(b.places, others, f, cell);
                    if (!byCell.TryGetValue(at, out var list)) byCell[at] = list = new List<int>(1);
                    list.Add(f);
                }
                for (int f = 0; f < faces.Length; f += 3)
                {
                    bool shown = MeshGeometry.HasArea(a.places[faces[f]], a.places[faces[f + 1]], a.places[faces[f + 2]]);
                    var at = Cell(a.places, faces, f, cell);
                    if (Take(byCell, at, o => SameFace(a, faces, f, b, others, o, reach, shown, -1))) continue;
                    if (!generated || !Take(byCell, at, o => SameFace(a, faces, f, b, others, o, reach, shown, 1))) return false;
                    laidOut = true;
                }
            }
            return true;
        }

        static Vector3Int Cell(Vector3[] places, int[] faces, int f, float cell)
            => Vector3Int.FloorToInt((places[faces[f]] + places[faces[f + 1]] + places[faces[f + 2]]) / 3f / cell);

        // Takes the first face that fits out of the cells around, so that it stands for one face only.
        static bool Take(Dictionary<Vector3Int, List<int>> byCell, Vector3Int at, Predicate<int> fits)
        {
            for (int n = 0; n < 27; n++)
            {
                if (!byCell.TryGetValue(at + new Vector3Int(n % 3 - 1, n / 3 % 3 - 1, n / 9 - 1), out var list)) continue;
                int found = list.FindIndex(fits);
                if (found < 0) continue;
                list.RemoveAt(found);
                return true;
            }
            return false;
        }

        static bool SameFace(Corners a, int[] faces, int f, Corners b, int[] others, int o, float reach, bool shown, int skipUv)
        {
            for (int turn = 0; turn < 3; turn++)
            {
                bool same = true;
                for (int c = 0; c < 3 && same; c++) same = a.Same(faces[f + c], b, others[o + (c + turn) % 3], reach, shown, skipUv);
                if (same) return true;
            }
            return false;
        }

        // The vertices compared one by one, in their order.
        static string InOrder(Mesh was, Mesh now, float reach, bool generated, out FbxUnitsNotes notes)
        {
            notes = FbxUnitsNotes.None;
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
                notes = FbxUnitsNotes.LightmapUv;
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
