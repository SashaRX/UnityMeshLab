using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A UV2 transfer measured against a reference that does not come from the transfer. A
    /// level is reduced from LOD0 by the LOD core as far as an error allows, so every vertex
    /// of the level is a LOD0 vertex and LOD0's UV2 at that vertex is the answer the transfer
    /// should give there. The level's UV2 is then withheld and transferred back from LOD0;
    /// each face gets its distance from the reference in texels, and each of the tool's own
    /// checks is counted against that: what it raises on a face that reads the wrong part of
    /// the lightmap, and what it raises on a face that is right.
    ///
    /// Baseline levels keep LOD0's UV0. SyntheticLodStressCases changes that channel and its
    /// seams independently, retaining this reference and each corner's source provenance.
    /// </summary>
    internal static class SyntheticLodReference
    {
        /// <summary>At or under this a face is aligned: the pass limit of <see cref="TransferBenchmark"/>'s reference error.</summary>
        internal const float AlignedTexels = .25f;
        /// <summary>Over this a face reads another place of the lightmap; between the two it is shifted.</summary>
        internal const float WrongRegionTexels = 1f;
        /// <summary>The LOD0 match's limit, a share of the LOD0 UV2 box's diagonal, as <see cref="LightmapUvQuality"/> has it.</summary>
        internal const double LodMatchTolerance = .01;
        /// <summary>What stands for a distance that is not a number, so a row stays plain JSON.</summary>
        internal const float NotFinite = 1e9f;
        /// <summary>
        /// How many times a face's gap to LOD0, in texels, the candidate with a gap allowance adds
        /// to <see cref="WrongRegionTexels"/>. A point that lies off LOD0 projects onto it with
        /// about that much play, so the nearest LOD0 point's UV2 is not exact there. 2 came out
        /// of the offline comparison on the synthetic shapes (EXPERIMENTS.md); not tuned on furniture.
        /// </summary>
        internal const float GapAllowanceFactor = 2f;
        /// <summary>
        /// The least dot of a LOD0 face's normal with a level face's for the two to be one side
        /// of one surface. Where parts touch (a board's end on another board's side) the nearest
        /// LOD0 point may lie on the neighbour; under this it is passed over for the nearest
        /// point that faces the same way. 0.25 is what the offline check used (EXPERIMENTS.md).
        /// </summary>
        internal const float FacingNormalDot = .25f;
        /// <summary>
        /// The most of the LOD0 match the texture's slide may explain, as a share of the
        /// lightmap's side: 4 texels at 512, 16 at 2048. A slide of a reduced level that is
        /// right stays under a texel of a 512 lightmap on nine faces of ten on the furniture of
        /// the game; a lightmap that followed a mirrored UV0 shell, or a UV0 that was itself
        /// moved, slides hundreds. Without the limit the remainder takes those for slides that
        /// explain the mismatch and misses them (EXPERIMENTS.md, the real furniture run of PR 906).
        /// </summary>
        internal const float SlideExplainsAtMost = 1f / 128;

        /// <summary>
        /// The error each level may make, as a share of LOD0's diagonal. The LOD core takes a
        /// level as light as its error allows (a ratio is only a ceiling there), so the error is
        /// what sets the levels apart. LOD Gen's defaults (one pixel at each level's entry
        /// height on a 1080 screen) allow LOD1 to LOD4 about 0.2 to 1.5 % of the model's size.
        /// </summary>
        internal static readonly float[] DefaultErrors = { .002f, .005f, .01f, .02f };

        /// <summary>The control: LOD0 as its own target.</summary>
        internal const string Lod0 = "lod0";
        /// <summary>A level whose vertices stand where LOD0's do: its reference is exact.</summary>
        internal const string Kept = "kept";
        /// <summary>
        /// A level as LOD Gen makes it by default: a kept vertex is moved to hold the shape, and
        /// takes its UV0 and UV2 from the LOD0 vertex it was. The reference is then the UV2 LOD
        /// Gen itself gives the level, not a point of LOD0's surface.
        /// </summary>
        internal const string Moved = "moved";

        internal enum Truth : byte
        {
            Aligned,
            Shifted,
            WrongRegion,
            /// <summary>The face's corners come from different LOD0 lightmap charts: it has no reference.</summary>
            SplitReference,
            /// <summary>The face is collapsed or turned over in the reference itself: the reduction's fault, not the transfer's.</summary>
            FoldedReference
        }

        /// <summary>One transfer to measure: LOD0 with its UV2, and a target whose right UV2 is known.</summary>
        internal sealed class Case
        {
            public string name;
            /// <summary>How the target was made: <see cref="Lod0"/>, <see cref="Kept"/> or <see cref="Moved"/>.</summary>
            public string profile;
            /// <summary>Independent change to the target; never changes the reference UV2.</summary>
            public string scenario = "baseline";
            /// <summary>Public fixture family, or "corpus"; never a private model name.</summary>
            public string geometry = "unspecified";
            /// <summary>The error the level was allowed, as a share of LOD0's diagonal; 0 for LOD0 transferred onto itself.</summary>
            public float allowedError;
            public LodSurface source;
            public int[] sourceTriangles;
            public Vector3[] positions, normals;
            public Vector2[] uv0, reference;
            public int[] triangles, vertexSource;
            /// <summary>
            /// An independently reviewed, frozen target atlas, with no invented donor map.
            /// Only the opt-in furniture experiment sets this for manually authored LODs.
            /// </summary>
            public bool independentReference;
            /// <summary>What the LOD core says of the level; null for LOD0 itself.</summary>
            public LodLevel level;
            /// <summary>The error the level made, as a share of LOD0's diagonal.</summary>
            public float reachedError;
        }

        [Serializable]
        internal sealed class CheckTally
        {
            public string check;
            /// <summary>False for a check the tool does not have yet: it is not counted in what the tool's checks catch.</summary>
            public bool existing;
            /// <summary>False when this sample has no inputs for the check, rather than a clean result.</summary>
            public bool available = true;
            public int raised, onWrongRegion, onShifted, onAligned;
        }

        [Serializable]
        internal sealed class Row
        {
            public int schema = 2;
            public string status, model, group, profile, level, error;
            public string scenario = "baseline", sampleKind = "transfer", injection = "none";
            public string geometry = "unspecified";
            /// <summary>Optional furniture experiment provenance; absent on older captures.</summary>
            public string modelHash, sourceMeshHash, targetMeshHash, caseHash, referenceHash;
            public string family, truthSource, sourceAtlasMode, unityVersion, packageHead;
            public bool thinPanel, independentUv0;
            public int requestedResolution;
            public bool diagnosticsAvailable, autoTuneAvailable = true;
            public int injectedFaces;
            public bool[] faceInjected;
            /// <summary>The error the level was allowed and the one it made, as shares of LOD0's diagonal; 0 for LOD0 onto itself.</summary>
            public float allowedError, reachedError;
            public int atlasSide, sourceTriangles, triangles;
            public string limit, released;
            public int faces, measured, aligned, shifted, wrongRegion, splitReference, foldedReference, notFinite;
            public float worstTexels, rmsTexels;
            public int wrongCaughtByAny, wrongMissedByAll, shiftedMissedByAll, alignedRaisedByAny;
            public CheckTally[] checks;
            public bool autoTunePerfect;
            public int shellsRejected, verticesTransferred, verticesTotal;
            public double milliseconds;
            /// <summary>Per face, only when asked for: the distance from the reference, the distance from the nearest LOD0 point's UV2, the face's gap to LOD0 in texels, the truth and the checks raised (a bit per entry of <see cref="checks"/>).</summary>
            public float[] faceTexels, faceProjectionTexels, faceGapTexels;
            /// <summary>Per face, only when asked for, <see cref="LodMatchSplit"/>: the LOD0 match at the nearest LOD0 point that faces the same way, the gap there, how far the texture itself has slid there in lightmap texels, and what of the match the slide does not explain.</summary>
            public float[] faceFacingTexels, faceFacingGapTexels, faceSlideTexels, faceRemainderTexels;
            public int[] faceTruth, faceChecks;
            public int fileCount, caseCount, errorCount;
        }

        /// <summary>The faces' distances from the reference and what each comes to.</summary>
        internal sealed class FaceTruth
        {
            public float[] texels;
            public Truth[] truth;
            public int measured, aligned, shifted, wrongRegion, splitReference, foldedReference, notFinite;
            public float worstTexels, rmsTexels;
        }

        /// <summary>LOD0 as its own target: the transfer has nothing to find, every vertex is where it was.</summary>
        internal static Case Identity(LodSurface source, string name)
        {
            RequireChannels(source);
            var same = new int[source.positions.Length];
            for (int v = 0; v < same.Length; v++) same[v] = v;
            return new Case {
                name = name, profile = Lod0, source = source, sourceTriangles = source.AllTriangles(),
                positions = (Vector3[])source.positions.Clone(), normals = (Vector3[])source.normals?.Clone(),
                uv0 = (Vector2[])source.uv0.Clone(), reference = (Vector2[])source.uv2.Clone(),
                triangles = source.AllTriangles(), vertexSource = same
            };
        }

        /// <summary>
        /// The levels the LOD core makes of <paramref name="source"/>, one per entry of
        /// <paramref name="errors"/> (shares of its diagonal), each reduced from LOD0 as LOD
        /// Gen's level of that number would be, with lightmap seams kept, so a level's UV2 is
        /// LOD0's at each of its vertices. The kept vertices stay where they are unless
        /// <paramref name="moved"/> (see <see cref="Moved"/>). A level that came out no lighter
        /// than the one before is left out and named in <paramref name="skipped"/>.
        /// </summary>
        internal static List<Case> Levels(LodSurface source, string name, float[] errors, List<string> skipped, bool moved = false)
        {
            RequireChannels(source);
            var features = new LodFeatures(source, LodFeatures.Settings.Default, default);
            var distance = LodChain.Distance(source);
            var triangles = source.AllTriangles();
            float diagonal = source.Diagonal;
            var cases = new List<Case>();
            int lightest = source.TriangleCount;
            for (int i = 0; i < errors.Length; i++) {
                var settings = LodChainSettings.Default(1, i + 1);
                settings.ratios = new[] { 1f };
                settings.diagonalError = errors[i];
                // A level taken nearer a ceiling may let lightmap seams go, and its faces
                // across them would have no reference.
                settings.update = moved;
                settings.reachRatio = false;
                var level = LodChain.Run(features, distance, settings)[0];
                string label = name + " at " + (errors[i] * 100).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " %" + (moved ? ", moved" : "");
                if (level?.mesh == null || level.unreduced || level.triangles >= lightest) {
                    skipped?.Add(label + ": no lighter than the level before");
                    continue;
                }
                if (!moved && level.mesh.positions != null) throw new InvalidOperationException(label + ": the level's vertices were moved.");
                lightest = level.triangles;
                var from = level.mesh.vertexSource;
                cases.Add(new Case {
                    name = label, profile = moved ? Moved : Kept, allowedError = errors[i], source = source, sourceTriangles = triangles,
                    positions = level.mesh.Positions(source), normals = level.mesh.normals ?? Pick(source.normals, from),
                    uv0 = Pick(source.uv0, from), reference = Pick(source.uv2, from),
                    triangles = level.mesh.AllTriangles(), vertexSource = (int[])from.Clone(), level = level,
                    reachedError = diagonal > 0 ? level.error / diagonal : 0
                });
            }
            return cases;
        }

        static void RequireChannels(LodSurface source)
        {
            if (source.uv0 == null || source.uv2 == null) throw new ArgumentException("LOD0 needs UV0 and UV2.", nameof(source));
        }

        static T[] Pick<T>(T[] values, int[] from)
        {
            if (values == null) return null;
            var picked = new T[from.Length];
            for (int v = 0; v < from.Length; v++) picked[v] = values[from[v]];
            return picked;
        }

        /// <summary>
        /// A lightmap chart per LOD0 vertex: vertices joined by a triangle, or standing at one
        /// point with one UV2 (a hard edge or a texture seam inside a chart). <paramref name="winding"/>
        /// is each chart's UV2 direction, by area: 1, -1 for a mirrored chart, 0 when it has no area.
        /// </summary>
        internal static int[] Charts(Vector3[] positions, Vector2[] uv2, int[] triangles, out sbyte[] winding)
        {
            var set = new DisjointSet(positions.Length);
            for (int t = 0; t + 2 < triangles.Length; t += 3) {
                set.Union(triangles[t], triangles[t + 1]);
                set.Union(triangles[t], triangles[t + 2]);
            }
            var first = new Dictionary<(int, int, int, int, int), int>(positions.Length);
            for (int v = 0; v < positions.Length; v++) {
                var key = (Bits(positions[v].x), Bits(positions[v].y), Bits(positions[v].z), Bits(uv2[v].x), Bits(uv2[v].y));
                if (first.TryGetValue(key, out int other)) set.Union(v, other);
                else first.Add(key, v);
            }
            var charts = set.Labels(out int count);
            var area = new double[count];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                area[charts[triangles[t]]] += SignedArea(uv2[triangles[t]], uv2[triangles[t + 1]], uv2[triangles[t + 2]]);
            winding = new sbyte[count];
            for (int c = 0; c < count; c++) winding[c] = (sbyte)(area[c] > 0 ? 1 : area[c] < 0 ? -1 : 0);
            return charts;
        }

        // Adding zero turns -0 into 0, so a point reached from two sides has one key.
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value + 0f);

        static double SignedArea(Vector2 a, Vector2 b, Vector2 c) =>
            (((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x)) * .5;

        /// <summary>The distance between two lightmap points in texels of a <paramref name="width"/> by <paramref name="height"/> atlas.</summary>
        internal static float Texels(Vector2 a, Vector2 b, int width, int height)
        {
            double x = ((double)a.x - b.x) * width, y = ((double)a.y - b.y) * height;
            double distance = Math.Sqrt(x * x + y * y);
            return double.IsNaN(distance) || double.IsInfinity(distance) ? float.PositiveInfinity : (float)distance;
        }

        /// <summary>
        /// Each face of <paramref name="target"/> against the reference: its farthest corner in
        /// texels, and what that comes to. A face without a usable reference is set apart, not
        /// counted as an error of the transfer.
        /// </summary>
        internal static FaceTruth Measure(Case target, Vector2[] uv, int width, int height)
        {
            if (uv == null || uv.Length != target.positions.Length) throw new ArgumentException("One UV per vertex of the target is needed.", nameof(uv));
            if (target.reference == null || target.reference.Length != target.positions.Length)
                throw new ArgumentException("One frozen reference UV per vertex is needed.", nameof(target));
            var charts = ReferenceCharts(target, out var winding);
            int faces = target.triangles.Length / 3;
            var result = new FaceTruth { texels = new float[faces], truth = new Truth[faces] };
            double squares = 0;
            int finite = 0;
            for (int f = 0; f < faces; f++) {
                int a = target.triangles[f * 3], b = target.triangles[f * 3 + 1], c = target.triangles[f * 3 + 2];
                int chart = charts[a];
                if (chart != charts[b] || chart != charts[c]) {
                    result.truth[f] = Truth.SplitReference; ++result.splitReference; continue;
                }
                double area = SignedArea(target.reference[a], target.reference[b], target.reference[c]);
                // A reviewed manual atlas is held to its own charts' direction: a face turned
                // over inside its chart lies over its neighbour, and is no reference either.
                if (area == 0 || double.IsNaN(area) || double.IsInfinity(area)
                    || winding[chart] == 0 || (area > 0) != (winding[chart] > 0)) {
                    result.truth[f] = Truth.FoldedReference; ++result.foldedReference; continue;
                }
                float worst = Math.Max(Texels(uv[a], target.reference[a], width, height),
                    Math.Max(Texels(uv[b], target.reference[b], width, height), Texels(uv[c], target.reference[c], width, height)));
                ++result.measured;
                if (float.IsInfinity(worst)) {
                    result.texels[f] = NotFinite; result.truth[f] = Truth.WrongRegion; ++result.wrongRegion; ++result.notFinite; continue;
                }
                result.texels[f] = worst;
                result.worstTexels = Math.Max(result.worstTexels, worst);
                squares += (double)worst * worst; ++finite;
                if (worst <= AlignedTexels) { result.truth[f] = Truth.Aligned; ++result.aligned; }
                else if (worst <= WrongRegionTexels) { result.truth[f] = Truth.Shifted; ++result.shifted; }
                else { result.truth[f] = Truth.WrongRegion; ++result.wrongRegion; }
            }
            result.rmsTexels = finite > 0 ? (float)Math.Sqrt(squares / finite) : 0;
            return result;
        }

        /// <summary>
        /// Chart ids at target vertices. Generated levels use exact source provenance; a
        /// reviewed manual atlas uses its own frozen chart topology. It never assigns a
        /// source triangle by the nearest/facing metric being evaluated.
        /// <paramref name="winding"/> is each chart's UV2 direction: LOD0's for a generated
        /// level, the manual atlas's own otherwise.
        /// </summary>
        internal static int[] ReferenceCharts(Case target, out sbyte[] winding)
        {
            if (target.independentReference)
                return Charts(target.positions, target.reference, target.triangles, out winding);
            var sourceCharts = Charts(target.source.positions, target.source.uv2, target.sourceTriangles, out winding);
            var charts = new int[target.positions.Length];
            for (int v = 0; v < charts.Length; v++) charts[v] = sourceCharts[target.vertexSource[v]];
            return charts;
        }

        /// <summary>
        /// The LOD0 match of <see cref="LightmapUvQuality"/> face by face: three points inside
        /// each face, the nearest LOD0 point to each within 1 % of LOD0's diagonal, and how far
        /// the face's UV2 there is from LOD0's. <paramref name="share"/> is the farthest of the
        /// three as a share of the LOD0 UV2 box's diagonal (what the tool compares with
        /// <see cref="LodMatchTolerance"/>), <paramref name="texels"/> the same in texels; a
        /// point with no LOD0 surface in reach makes both infinite. A face without area is 0.
        /// </summary>
        internal static void LodMatch(Case target, Vector2[] uv, int width, int height, out float[] share, out float[] texels)
            => LodMatch(target, uv, width, height, out share, out texels, out _);

        /// <summary>
        /// The same, and <paramref name="gapTexels"/>: how far the face lies off LOD0, in texels
        /// of LOD0's lightmap there. It is the farthest of the three points from its nearest
        /// LOD0 point, times the mean texel density (texels per unit of length) of the LOD0
        /// triangles they landed on. A face on LOD0's surface has 0; so has one with no LOD0
        /// surface in reach, where the match itself is infinite.
        /// </summary>
        internal static void LodMatch(Case target, Vector2[] uv, int width, int height, out float[] share, out float[] texels,
            out float[] gapTexels)
        {
            var source = target.source;
            int faces = target.triangles.Length / 3;
            share = new float[faces]; texels = new float[faces]; gapTexels = new float[faces];
            var bvh = new TriangleBvh(source.positions, target.sourceTriangles);
            Vector3 low = source.positions[0], high = low;
            foreach (var p in source.positions) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
            float reach = Math.Max(1e-7f, (high - low).magnitude * .01f);
            Vector2 min = source.uv2[0], max = min;
            foreach (var p in source.uv2) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            double scale = Math.Max(1e-20, (max - min).magnitude);
            for (int f = 0; f < faces; f++) {
                int a = target.triangles[f * 3], b = target.triangles[f * 3 + 1], c = target.triangles[f * 3 + 2];
                Vector3 pa = target.positions[a], pb = target.positions[b], pc = target.positions[c];
                if (!(Vector3.Cross(pb - pa, pc - pa).sqrMagnitude > 0)) continue;
                double gap = 0, density = 0;
                for (int sample = 0; sample < 3; sample++) {
                    float wa = sample == 0 ? .6f : .2f, wb = sample == 1 ? .6f : .2f, wc = sample == 2 ? .6f : .2f;
                    var hit = bvh.FindNearest(pa * wa + pb * wb + pc * wc, reach);
                    if (hit.triangleIndex < 0) { share[f] = texels[f] = float.PositiveInfinity; gap = 0; break; }
                    int t = hit.triangleIndex * 3;
                    int sa = target.sourceTriangles[t], sb = target.sourceTriangles[t + 1], sc = target.sourceTriangles[t + 2];
                    var here = uv[a] * wa + uv[b] * wb + uv[c] * wc;
                    var expected = source.uv2[sa] * hit.barycentric.x + source.uv2[sb] * hit.barycentric.y + source.uv2[sc] * hit.barycentric.z;
                    float distance = Texels(here, expected, width, height);
                    if (float.IsInfinity(distance)) { share[f] = texels[f] = float.PositiveInfinity; gap = 0; break; }
                    share[f] = Math.Max(share[f], (float)((here - expected).magnitude / scale));
                    texels[f] = Math.Max(texels[f], distance);
                    gap = Math.Max(gap, Math.Sqrt(Math.Max(0f, hit.distSq)));
                    density += TexelDensity(source.positions[sa], source.positions[sb], source.positions[sc],
                        source.uv2[sa], source.uv2[sb], source.uv2[sc], width, height) / 3;
                }
                double allowance = gap * density;
                gapTexels[f] = double.IsNaN(allowance) || double.IsInfinity(allowance) ? 0 : (float)allowance;
            }
        }

        /// <summary>The LOD0 match of a face taken apart, a value per face; see <see cref="LodMatchSplit"/>.</summary>
        internal sealed class MatchSplit
        {
            /// <summary>The LOD0 match in texels at the nearest LOD0 point that faces the same way; infinite with no LOD0 surface in reach.</summary>
            public float[] texels;
            /// <summary>The face's gap to that LOD0 point in texels of LOD0's lightmap there.</summary>
            public float[] gapTexels;
            /// <summary>How far the texture (UV0) on the face stands from LOD0's texture at that point, in texels of LOD0's lightmap; 0 without UV0.</summary>
            public float[] slideTexels;
            /// <summary>The part of <see cref="texels"/> the slide does not explain; <see cref="texels"/> itself without UV0.</summary>
            public float[] remainderTexels;
        }

        /// <summary>
        /// The LOD0 match read in two parts, for the two things that raise it on a face that is
        /// right. Parts that touch: the nearest LOD0 point may lie on the neighbouring part, so
        /// each of the three points takes the nearest LOD0 point whose face normal has a dot of
        /// at least <see cref="FacingNormalDot"/> with the level face's (the plain nearest point
        /// when no such face is in reach). A level whose texture has slid: on a reduced level
        /// the UV0 at a point is not LOD0's UV0 at the nearest LOD0 point, and a UV2 that
        /// follows the level's vertices slides along with it. The slide is that UV0 difference
        /// taken through the hit LOD0 triangle's own UV0 to UV2 map, in texels; the remainder is
        /// the match with the slide taken off, never more than the match itself. A UV2 that
        /// moved together with the texture has a slide and no remainder; one that moved alone
        /// has the remainder. A LOD0 triangle without area in UV0 explains nothing, and no
        /// slide explains more than <see cref="SlideExplainsAtMost"/> of the lightmap's side:
        /// the remainder is never under the match less that much.
        /// </summary>
        internal static MatchSplit LodMatchSplit(Case target, Vector2[] uv, int width, int height)
        {
            var source = target.source;
            int faces = target.triangles.Length / 3, sourceFaces = target.sourceTriangles.Length / 3;
            var split = new MatchSplit {
                texels = new float[faces], gapTexels = new float[faces], slideTexels = new float[faces], remainderTexels = new float[faces]
            };
            var bvh = new TriangleBvh(source.positions, target.sourceTriangles);
            var sourceNormals = new Vector3[sourceFaces];
            for (int t = 0; t < sourceFaces; t++)
                sourceNormals[t] = UnitNormal(source.positions[target.sourceTriangles[t * 3]], source.positions[target.sourceTriangles[t * 3 + 1]],
                    source.positions[target.sourceTriangles[t * 3 + 2]]);
            Vector3 low = source.positions[0], high = low;
            foreach (var p in source.positions) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
            float reach = Math.Max(1e-7f, (high - low).magnitude * .01f);
            bool textured = source.uv0 != null && target.uv0 != null;
            double slideLimit = SlideExplainsAtMost * Math.Max(width, height);
            for (int f = 0; f < faces; f++) {
                int a = target.triangles[f * 3], b = target.triangles[f * 3 + 1], c = target.triangles[f * 3 + 2];
                Vector3 pa = target.positions[a], pb = target.positions[b], pc = target.positions[c];
                if (!(Vector3.Cross(pb - pa, pc - pa).sqrMagnitude > 0)) continue;
                var normal = UnitNormal(pa, pb, pc);
                double gap = 0, density = 0;
                for (int sample = 0; sample < 3; sample++) {
                    float wa = sample == 0 ? .6f : .2f, wb = sample == 1 ? .6f : .2f, wc = sample == 2 ? .6f : .2f;
                    var point = pa * wa + pb * wb + pc * wc;
                    var hit = bvh.FindNearestNormalFiltered(point, normal, sourceNormals, FacingNormalDot, reach);
                    if (hit.triangleIndex < 0) hit = bvh.FindNearest(point, reach);
                    int t = hit.triangleIndex * 3;
                    var here = uv[a] * wa + uv[b] * wb + uv[c] * wc;
                    float distance = float.PositiveInfinity;
                    int sa = 0, sb = 0, sc = 0;
                    var expected = Vector2.zero;
                    if (hit.triangleIndex >= 0) {
                        sa = target.sourceTriangles[t]; sb = target.sourceTriangles[t + 1]; sc = target.sourceTriangles[t + 2];
                        expected = source.uv2[sa] * hit.barycentric.x + source.uv2[sb] * hit.barycentric.y + source.uv2[sc] * hit.barycentric.z;
                        distance = Texels(here, expected, width, height);
                    }
                    if (float.IsInfinity(distance)) {
                        split.texels[f] = split.remainderTexels[f] = float.PositiveInfinity; split.slideTexels[f] = 0; gap = 0;
                        break;
                    }
                    double rest = distance;
                    if (textured) {
                        var texture = target.uv0[a] * wa + target.uv0[b] * wb + target.uv0[c] * wc;
                        var lod0Texture = source.uv0[sa] * hit.barycentric.x + source.uv0[sb] * hit.barycentric.y + source.uv0[sc] * hit.barycentric.z;
                        if (TextureSlide(source.uv0[sa], source.uv0[sb], source.uv0[sc], source.uv2[sa], source.uv2[sb], source.uv2[sc],
                                texture, lod0Texture, width, height, out double slideX, out double slideY)) {
                            double x = ((double)here.x - expected.x) * width - slideX, y = ((double)here.y - expected.y) * height - slideY;
                            rest = Math.Max(Math.Min(rest, Math.Sqrt(x * x + y * y)), distance - slideLimit);
                            split.slideTexels[f] = Math.Max(split.slideTexels[f], (float)Math.Sqrt(slideX * slideX + slideY * slideY));
                        }
                    }
                    split.texels[f] = Math.Max(split.texels[f], distance);
                    split.remainderTexels[f] = Math.Max(split.remainderTexels[f], (float)rest);
                    gap = Math.Max(gap, Math.Sqrt(Math.Max(0f, hit.distSq)));
                    density += TexelDensity(source.positions[sa], source.positions[sb], source.positions[sc],
                        source.uv2[sa], source.uv2[sb], source.uv2[sc], width, height) / 3;
                }
                double allowance = gap * density;
                split.gapTexels[f] = double.IsNaN(allowance) || double.IsInfinity(allowance) ? 0 : (float)allowance;
            }
            return split;
        }

        /// <summary>
        /// A UV0 step on one LOD0 triangle as the UV2 step it makes there, in texels: the
        /// triangle's own UV0 to UV2 map applied to <paramref name="texture"/> minus
        /// <paramref name="lod0Texture"/>. False for a triangle without area in UV0, or a step
        /// that is not a number.
        /// </summary>
        internal static bool TextureSlide(Vector2 ta, Vector2 tb, Vector2 tc, Vector2 la, Vector2 lb, Vector2 lc,
            Vector2 texture, Vector2 lod0Texture, int width, int height, out double x, out double y)
        {
            x = y = 0;
            double e1x = (double)tb.x - ta.x, e1y = (double)tb.y - ta.y, e2x = (double)tc.x - ta.x, e2y = (double)tc.y - ta.y;
            double det = e1x * e2y - e1y * e2x;
            double scale = Math.Sqrt((e1x * e1x + e1y * e1y) * (e2x * e2x + e2y * e2y));
            if (!(Math.Abs(det) > 1e-9 * scale) || !(scale > 0)) return false;
            double dx = (double)texture.x - lod0Texture.x, dy = (double)texture.y - lod0Texture.y;
            double s = (dx * e2y - dy * e2x) / det, t = (e1x * dy - e1y * dx) / det;
            x = (s * ((double)lb.x - la.x) + t * ((double)lc.x - la.x)) * width;
            y = (s * ((double)lb.y - la.y) + t * ((double)lc.y - la.y)) * height;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y)) { x = y = 0; return false; }
            return true;
        }

        /// <summary>A triangle's unit normal taken in doubles, so a small triangle keeps one; zero for a triangle without area.</summary>
        static Vector3 UnitNormal(Vector3 a, Vector3 b, Vector3 c)
        {
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)c.x - a.x, vy = (double)c.y - a.y, vz = (double)c.z - a.z;
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            double length = Math.Sqrt(x * x + y * y + z * z);
            return length > 0 ? new Vector3((float)(x / length), (float)(y / length), (float)(z / length)) : Vector3.zero;
        }

        /// <summary>Texels per unit of length on one LOD0 triangle: the root of its lightmap area in texels over its area. 0 for a triangle without area.</summary>
        internal static double TexelDensity(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc, int width, int height)
        {
            double area = Vector3.Cross(b - a, c - a).magnitude * .5;
            if (!(area > 0)) return 0;
            double ux = ((double)ub.x - ua.x) * width, uy = ((double)ub.y - ua.y) * height;
            double vx = ((double)uc.x - ua.x) * width, vy = ((double)uc.y - ua.y) * height;
            return Math.Sqrt(Math.Abs(ux * vy - uy * vx) * .5 / area);
        }

        /// <summary>
        /// The candidate with a gap allowance: the LOD0 match in texels is over
        /// <see cref="WrongRegionTexels"/> plus <see cref="GapAllowanceFactor"/> times the face's
        /// gap to LOD0 in texels. A face with no LOD0 surface in reach is raised.
        /// </summary>
        internal static bool OverGapAllowance(float projectionTexels, float gapTexels)
            => !(projectionTexels <= WrongRegionTexels + GapAllowanceFactor * gapTexels);

        /// <summary>
        /// Each check counted against the truth, and the faces no check of the tool raises.
        /// <paramref name="checks"/> pairs a name with what it raises per face; a name that
        /// holds a colon is a part of the check before it (one validator issue) and one that
        /// starts with "candidate" is not in the tool yet: neither is counted in "any".
        /// </summary>
        internal static void Tally(Row row, FaceTruth truth, IReadOnlyList<(string name, bool[] raised)> checks, bool perFace,
            ISet<string> unavailable = null)
        {
            int faces = truth.truth.Length;
            row.faces = faces; row.measured = truth.measured; row.aligned = truth.aligned; row.shifted = truth.shifted;
            row.wrongRegion = truth.wrongRegion; row.splitReference = truth.splitReference; row.foldedReference = truth.foldedReference;
            row.notFinite = truth.notFinite; row.worstTexels = truth.worstTexels; row.rmsTexels = truth.rmsTexels;
            row.checks = new CheckTally[checks.Count];
            var any = new bool[faces];
            var bits = perFace ? new int[faces] : null;
            for (int k = 0; k < checks.Count; k++) {
                var (name, raised) = checks[k];
                if (raised.Length != faces) throw new ArgumentException(name + " does not have a value per face.", nameof(checks));
                bool part = name.IndexOf(':') >= 0, existing = !name.StartsWith("candidate", StringComparison.Ordinal);
                var tally = new CheckTally { check = name, existing = existing, available = unavailable == null || !unavailable.Contains(name) };
                row.checks[k] = tally;
                if (!tally.available) continue;
                for (int f = 0; f < faces; f++) {
                    if (!raised[f]) continue;
                    if (bits != null && k < 31) bits[f] |= 1 << k;
                    if (existing && !part) any[f] = true;
                    ++tally.raised;
                    if (truth.truth[f] == Truth.WrongRegion) ++tally.onWrongRegion;
                    else if (truth.truth[f] == Truth.Shifted) ++tally.onShifted;
                    else if (truth.truth[f] == Truth.Aligned) ++tally.onAligned;
                }
            }
            for (int f = 0; f < faces; f++) {
                if (truth.truth[f] == Truth.WrongRegion) { if (any[f]) ++row.wrongCaughtByAny; else ++row.wrongMissedByAll; }
                else if (truth.truth[f] == Truth.Shifted && !any[f]) ++row.shiftedMissedByAll;
                else if (truth.truth[f] == Truth.Aligned && any[f]) ++row.alignedRaisedByAny;
            }
            if (!perFace) return;
            row.faceTexels = truth.texels; row.faceChecks = bits;
            row.faceTruth = new int[faces];
            for (int f = 0; f < faces; f++) row.faceTruth[f] = (int)truth.truth[f];
        }

        /// <summary>
        /// Transfers LOD0's UV2 onto <paramref name="target"/> the way the corpus audit does
        /// (no hints from an earlier level, the result clamped to the unit square) and counts
        /// the tool's checks against the reference. The meshes it makes for the transfer are
        /// destroyed before it returns.
        /// </summary>
        internal static Row Run(Case target, int atlasWidth, int atlasHeight, bool perFace = false)
        {
            var source = target.source;
            Mesh sourceMesh = null, targetMesh = null;
            try {
                sourceMesh = ToMesh("SyntheticReference_LOD0", source.positions, source.normals, source.uv0, source.uv2, target.sourceTriangles);
                targetMesh = ToMesh("SyntheticReference_Target", target.positions, target.normals, target.uv0, null, target.triangles);
                var watch = Stopwatch.StartNew();
                var result = GroupedShellTransfer.TransferWithDiagnostics(targetMesh, sourceMesh, null, null, atlasWidth, atlasHeight, null);
                double milliseconds = watch.Elapsed.TotalMilliseconds;
                var uv = result.uv2;
                if (uv == null || uv.Length != target.positions.Length) throw new InvalidOperationException("The transfer returned no UV2 for " + target.name + ".");
                XatlasRepack.ClampUvsToUnit(uv);
                var row = Evaluate(target, targetMesh, uv, result, atlasWidth, atlasHeight, perFace);
                row.milliseconds = milliseconds;
                return row;
            }
            finally {
                if (sourceMesh != null) UnityEngine.Object.DestroyImmediate(sourceMesh);
                if (targetMesh != null) UnityEngine.Object.DestroyImmediate(targetMesh);
            }
        }

        /// <summary>
        /// Measures a frozen reference or a deliberately corrupted copy, without running a
        /// transfer. UV2 is deliberately not clamped: an out-of-bounds control must reach the
        /// validator. These rows never contribute to the transfer's missed-share stop rule.
        /// </summary>
        internal static Row RunControl(Case target, Vector2[] uv, int atlasWidth, int atlasHeight,
            string injection = "none", bool perFace = false)
        {
            Mesh mesh = null;
            try {
                mesh = ToMesh("SyntheticReference_Control", target.positions, target.normals, target.uv0, null, target.triangles);
                var row = Evaluate(target, mesh, uv, null, atlasWidth, atlasHeight, perFace);
                row.sampleKind = injection == "none" ? "reference" : "injected";
                row.injection = injection;
                var affected = perFace ? new bool[row.faces] : null;
                for (int f = 0; f < row.faces; f++) {
                    bool changed = false;
                    for (int c = 0; c < 3; c++) {
                        int v = target.triangles[f * 3 + c];
                        changed |= uv[v].x != target.reference[v].x || uv[v].y != target.reference[v].y;
                    }
                    if (changed) ++row.injectedFaces;
                    if (affected != null) affected[f] = changed;
                }
                row.faceInjected = affected;
                return row;
            }
            finally { if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>
        /// Re-evaluates the actual existing checks on a supplied UV2. Reference controls have
        /// no transfer diagnostics: shell status and the validator's per-source-shell stretch
        /// cannot be inferred from an oracle and are explicitly unavailable.
        /// </summary>
        static Row Evaluate(Case target, Mesh mesh, Vector2[] uv, GroupedShellTransfer.TransferResult result,
            int atlasWidth, int atlasHeight, bool perFace)
        {
            var row = new Row {
                status = "measured", profile = target.profile, scenario = target.scenario, geometry = target.geometry, level = target.name,
                allowedError = target.allowedError, reachedError = target.reachedError, atlasSide = atlasWidth,
                sourceTriangles = target.sourceTriangles.Length / 3, triangles = target.triangles.Length / 3,
                diagnosticsAvailable = result != null, autoTuneAvailable = result != null
            };
            if (target.level != null) {
                row.limit = target.level.limit.ToString(); row.released = target.level.released.ToString();
            }
            var truth = Measure(target, uv, atlasWidth, atlasHeight);
            int faces = truth.truth.Length;
            var validation = TransferValidator.Validate(mesh, uv, result);
            // Validate does not call this existing check. Without it Overlap is always zero.
            TransferValidator.DetectUv2Overlaps(mesh, uv, validation, result, log: false);
            var quality = TransferUvQuality.Measure(target.positions, target.triangles, uv, Vector2.one, Matrix4x4.identity);
            LodMatch(target, uv, atlasWidth, atlasHeight, out var share, out var projection, out var gap);
            var split = LodMatchSplit(target, uv, atlasWidth, atlasHeight);
            if (result != null) {
                row.shellsRejected = result.shellsRejected; row.verticesTransferred = result.verticesTransferred; row.verticesTotal = result.verticesTotal;
                float coverage = result.verticesTotal > 0 ? (float)result.verticesTransferred / result.verticesTotal : 0;
                row.autoTunePerfect = AutoTuneScore.From(new[] { (quality, AutoTuneScore.GeometryDegenerateFaces(mesh, Matrix4x4.identity)) },
                    0, result.shellsRejected, result.shellsOverlapFixed, coverage).Perfect;
            }
            var checks = new List<(string, bool[])> { ("validator", Raised(faces, f => validation.perTriangle[f] != TransferValidator.TriIssue.None)) };
            foreach (TransferValidator.TriIssue issue in Enum.GetValues(typeof(TransferValidator.TriIssue)))
                if (issue != TransferValidator.TriIssue.None)
                    checks.Add(("validator:" + issue, Raised(faces, f => (validation.perTriangle[f] & issue) != 0)));
            checks.Add(("shell-status", Raised(faces, f => result != null && ShellRaised(result, f))));
            checks.Add(("stretch", Raised(faces, f => quality.faceAnisotropy[f] > AutoTuneScore.PerfectAnisotropy)));
            checks.Add(("lod0-match", Raised(faces, f => share[f] > LodMatchTolerance)));
            checks.Add(("candidate:lod0-match-1-texel", Raised(faces, f => projection[f] > WrongRegionTexels)));
            checks.Add(("candidate:lod0-match-1-texel-gap", Raised(faces, f => OverGapAllowance(projection[f], gap[f]))));
            checks.Add(("candidate:lod0-match-facing-gap", Raised(faces, f => OverGapAllowance(split.texels[f], split.gapTexels[f]))));
            checks.Add(("candidate:lod0-remainder-gap", Raised(faces, f => OverGapAllowance(split.remainderTexels[f], split.gapTexels[f]))));
            var unavailable = result == null ? new HashSet<string> { "shell-status", "validator:Stretched" } : null;
            Tally(row, truth, checks, perFace, unavailable);
            if (perFace) {
                row.faceProjectionTexels = projection; row.faceGapTexels = gap;
                row.faceFacingTexels = split.texels; row.faceFacingGapTexels = split.gapTexels;
                row.faceSlideTexels = split.slideTexels; row.faceRemainderTexels = split.remainderTexels;
                for (int f = 0; f < faces; f++) {
                    if (float.IsInfinity(projection[f])) projection[f] = NotFinite;
                    if (float.IsInfinity(split.texels[f])) split.texels[f] = NotFinite;
                    if (float.IsInfinity(split.remainderTexels[f])) split.remainderTexels[f] = NotFinite;
                }
            }
            return row;
        }

        /// <summary>A measured row as one line of a test's output: the truth, then each check as caught of wrong, raised on aligned.</summary>
        internal static string Describe(Row row)
        {
            var text = new System.Text.StringBuilder();
            text.Append(FormattableString.Invariant($"{row.level}: {row.triangles} of {row.sourceTriangles} triangles"));
            if (row.limit != null) text.Append(FormattableString.Invariant($" (stopped by {row.limit}, error {row.reachedError:P2} of the diagonal)"));
            text.Append(FormattableString.Invariant($"; measured {row.measured}, aligned {row.aligned}, shifted {row.shifted}, wrong region {row.wrongRegion}"));
            text.Append(FormattableString.Invariant($", no reference {row.splitReference + row.foldedReference}; worst {row.worstTexels:G4} texels, rms {row.rmsTexels:G3}"));
            text.Append(FormattableString.Invariant($"; wrong caught {row.wrongCaughtByAny}, missed by all {row.wrongMissedByAll}"));
            text.Append(FormattableString.Invariant($", shifted missed {row.shiftedMissedByAll}, aligned raised {row.alignedRaisedByAny}; auto-tune perfect "));
            text.Append(row.autoTuneAvailable ? row.autoTunePerfect.ToString() : "unavailable").Append(';');
            foreach (var check in row.checks ?? Array.Empty<CheckTally>())
                if (check.raised > 0) text.Append(FormattableString.Invariant($" {check.check} {check.onWrongRegion}/{check.onShifted}/{check.onAligned}/{check.raised}"));
            return text.ToString();
        }

        static bool[] Raised(int faces, Func<int, bool> raised)
        {
            var values = new bool[faces];
            for (int f = 0; f < faces; f++) values[f] = raised(f);
            return values;
        }

        /// <summary>The face's shell came out of the transfer as anything but accepted (or the transfer did not say).</summary>
        static bool ShellRaised(GroupedShellTransfer.TransferResult result, int face)
        {
            if (result.faceToTargetShell == null || result.targetShellStatus == null || face >= result.faceToTargetShell.Length) return true;
            int shell = result.faceToTargetShell[face];
            return shell < 0 || shell >= result.targetShellStatus.Length || result.targetShellStatus[shell] != GroupedShellTransfer.ShellStatus.Accepted;
        }

        static Mesh ToMesh(string name, Vector3[] positions, Vector3[] normals, Vector2[] uv0, Vector2[] uv2, int[] triangles)
        {
            var mesh = new Mesh { name = name, indexFormat = positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = positions;
            if (normals != null) mesh.normals = normals;
            if (uv0 != null) mesh.uv = uv0;
            if (uv2 != null) mesh.uv2 = uv2;
            mesh.triangles = triangles;
            return mesh;
        }
    }
}
