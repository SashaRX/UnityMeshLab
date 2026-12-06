using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The walls of a hole whose UV0 sits on one trim-sheet texel: a square tube with no UV
    // area. Projected onto one plane by the repack, two of its walls fell to lines and the
    // chart got a fifteenth of the model's texel density (Ventilation_Cabinet_Hole_A).
    public sealed class UvCollapsedShellCutsTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        // Four 1 m x 0.5 m walls around a 1 m square hole, each two triangles, corners shared;
        // and a 1 m square plate beside it with an ordinary UV0, for the density to compare with.
        Mesh TubeAndPlate(bool collapsedTube)
        {
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            var square = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1) };
            for (int i = 0; i < 4; ++i)
            {
                vertices.Add(square[i]); vertices.Add(square[i] + Vector3.up * .5f);
                uv.Add(collapsedTube ? new Vector2(.5f, .5f) : new Vector2(i / 4f, 0));
                uv.Add(collapsedTube ? new Vector2(.5f, .5f) : new Vector2(i / 4f, .5f));
            }
            for (int i = 0; i < 4; ++i)
            {
                int a = i * 2, b = (i + 1) % 4 * 2;
                triangles.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
            }
            if (!collapsedTube)
            {
                // An unrolled tube needs its seam: the last wall ends on vertices of its own.
                vertices.Add(square[0]); vertices.Add(square[0] + Vector3.up * .5f);
                uv.Add(new Vector2(1, 0)); uv.Add(new Vector2(1, .5f));
                triangles.RemoveRange(18, 6);
                triangles.AddRange(new[] { 6, 7, 8, 8, 7, 9 });
            }
            int p = vertices.Count;
            vertices.AddRange(new[] { new Vector3(3, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 0, 1), new Vector3(3, 0, 1) });
            uv.AddRange(new[] { new Vector2(2, 0), new Vector2(3, 0), new Vector2(3, 1), new Vector2(2, 1) });
            triangles.AddRange(new[] { p, p + 2, p + 1, p, p + 3, p + 2 });
            var mesh = new Mesh { name = "Hole_LOD0" };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void ACollapsedTubeIsCutIntoItsWallsAndNothingElseIs()
        {
            var tube = TubeAndPlate(collapsedTube: true);
            var plan = UvCollapsedShellCuts.Find(tube.uv, tube.triangles, tube.vertices);
            Assert.AreEqual(1, plan.shells, "the tube is the one shell cut");
            Assert.AreEqual(3, plan.cuts, "one piece per wall");
            for (int wall = 0; wall < 4; ++wall)
                Assert.AreEqual(plan.regions[wall * 2], plan.regions[wall * 2 + 1], "a wall's two faces stay together");
            Assert.AreEqual(4, plan.regions.Take(8).Distinct().Count());

            var open = TubeAndPlate(collapsedTube: false);
            Assert.AreEqual(0, UvCollapsedShellCuts.Find(open.uv, open.triangles, open.vertices).cuts, "a tube with a UV0 is left to ARAP");
            Assert.IsNull(UvCollapsedShellCuts.CopyForRepack(open));

            // A flat plate on one texel faces one way: its projection keeps it, no cut.
            var plate = new Mesh { name = "Plate" }; owned.Add(plate);
            plate.SetVertices(new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, 0, 1), Vector3.forward });
            plate.SetUVs(0, Enumerable.Repeat(new Vector2(.3f, .3f), 4).ToList());
            plate.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            Assert.AreEqual(0, UvCollapsedShellCuts.Find(plate.uv, plate.triangles, plate.vertices).cuts);
        }

        // The hole's walls of Ventilation_Cabinet_Hole_A LOD0 as the pipeline's weld leaves them
        // (one shell: the walls joined at their corners): a 0.67 m square tube 0.12 m deep with
        // bevelled corners and a lip, every vertex on one UV0 texel. Its principal plane is the
        // square's, across which the walls fall to lines.
        static readonly string HoleVertices = "0;0;0 -2.92454985E-08;-0.669059038;0 0.329159945;2.98023224E-08;0 0.333307147;-0.004147172;0 " +
            "0.333307117;-0.6649118;0 0.329159915;-0.669059038;0 -0.329159975;2.98023224E-08;0.117923141 -0.333307177;-0.004147172;0.117923141 " +
            "-0.3376778;-0.004147172;0.122070313 -0.329159975;0.00394549966;0.122070313 -0.333307147;-0.004147172;0 -0.329159945;2.98023224E-08;0 " +
            "-0.3333072;-0.6649118;0.117923141 -0.32916;-0.669059038;0.117923141 -0.32916;-0.6730045;0.122070313 -0.337677836;-0.6649118;0.122070313 " +
            "-0.329159975;-0.669059038;0 -0.333307177;-0.6649118;0 0.333307117;-0.004147172;0.117923141 0.329159915;2.98023224E-08;0.117923141 " +
            "0.3291599;-0.669059038;0.117923141 0.3333071;-0.6649118;0.117923141 -8.902944E-09;0;0.117923141 -3.81484426E-08;-0.669059038;0.117923141";
        static readonly string HoleFaces = "6,9,8 6,8,7 6,7,10 6,10,11 7,17,10 7,12,17 12,16,17 12,13,16 12,14,13 12,15,14 19,22,0 19,0,2 " +
            "6,11,0 6,0,22 18,19,2 18,2,3 18,3,4 18,4,21 20,21,4 20,4,5 5,1,23 5,23,20 16,13,23 16,23,1";

        // The hole's walls and, beside them, a 0.5 m square plate with an ordinary UV0, for the density to compare with.
        Mesh HoleAndPlate()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var vertices = HoleVertices.Split(' ').Select(t => t.Split(';').Select(x => float.Parse(x, inv)).ToArray())
                .Select(c => new Vector3(c[0], c[1], c[2])).ToList();
            var uv = Enumerable.Repeat(new Vector2(.6071125f, .528609f), vertices.Count).ToList();
            var triangles = HoleFaces.Split(' ').SelectMany(t => t.Split(',').Select(int.Parse)).ToList();
            int p = vertices.Count;
            vertices.AddRange(new[] { new Vector3(2, 0, 0), new Vector3(2.5f, 0, 0), new Vector3(2.5f, .5f, 0), new Vector3(2, .5f, 0) });
            uv.AddRange(new[] { new Vector2(0, 0), new Vector2(.5f, 0), new Vector2(.5f, .5f), new Vector2(0, .5f) });
            triangles.AddRange(new[] { p, p + 2, p + 1, p, p + 3, p + 2 });
            var mesh = new Mesh { name = "Ventilation_Cabinet_Hole_A_LOD0" };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void TheCutHoleWallsTakeTheModelsDensityWithoutOverlap()
        {
            var uncut = Densities(HoleAndPlate(), cut: false, out _);
            var cut = Densities(HoleAndPlate(), cut: true, out int overlapPairs);
            Assert.Less(uncut, .5, "the uncut walls are the defect this guards (fallen to lines on the square's plane)");
            Assert.That(cut, Is.InRange(.5, 2.0), "the walls take about the plate's density");
            Assert.AreEqual(0, overlapPairs, "no piece of the walls lies over another");
        }

        // The walls' UV2 density (UV2 area / 3D area) against the plate's, after the repack.
        double Densities(Mesh mesh, bool cut, out int overlapPairs)
        {
            owned.Add(mesh);
            if (cut)
            {
                var copy = UvCollapsedShellCuts.CopyForRepack(mesh);
                Assert.IsNotNull(copy); owned.Add(copy);
                mesh = copy;
            }
            var result = XatlasRepack.RepackSingle(mesh, RepackOptions.Default);
            Assert.IsTrue(result.ok, result.error);
            var uv2 = new List<Vector2>(); mesh.GetUVs(1, uv2);
            var positions = mesh.vertices; var triangles = mesh.triangles;
            double Density(IEnumerable<int> faces)
            {
                double uvArea = 0, area3D = 0;
                foreach (int f in faces)
                {
                    int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                    uvArea += Mathf.Abs((uv2[b].x - uv2[a].x) * (uv2[c].y - uv2[a].y) - (uv2[c].x - uv2[a].x) * (uv2[b].y - uv2[a].y)) * .5;
                    area3D += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5;
                }
                return uvArea / area3D;
            }
            int wallFaces = triangles.Length / 3 - 2;
            double plate = Density(new[] { wallFaces, wallFaces + 1 });
            var atlas = UvAtlasDiagnostics.Measure(UvAtlasDiagnostics.ShellGeometry(Enumerable.Range(0, wallFaces).ToList(), triangles, v => uv2[v]),
                System.Threading.CancellationToken.None, comparisonBudget: 100000);
            overlapPairs = atlas.pairs;
            return Density(Enumerable.Range(0, wallFaces)) / plate;
        }

        // Univer_Interior_doors.002 (SM_Univer_A_Interior_Blocking), as in the FBX: a door frame whose
        // four walls each lie on a rectangle of one trim-sheet texel, and from each wall a strip of
        // three faces extruded on, its UV0 the wall's edge (no UV area, 0.3-0.6 m² each). Per
        // corner: control point and UV0; Unity's import splits a point by its UV0.
        static readonly string FramePoints = "1.799778;1.723038;0.2332678 1.799718;-1.816618;0.2332678 -2.12811;1.723038;0.2332678 " +
            "-2.128169;-1.816618;0.2332678 -1.759729;1.723038;-0.5673966 1.799778;1.723038;-0.5673959 " +
            "1.793619;-1.081262;-0.5729098 -1.759732;-1.062079;-0.5673966 -2.142646;1.37964;0.6262317 " +
            "-2.099722;1.816618;0.6262317 -2.015668;1.37964;0.121769 -1.972744;1.816618;0.121769 " +
            "2.142645;1.37964;0.6262317 2.142645;1.816618;0.6262317 2.142645;1.37964;0.121769 2.142645;1.816618;0.121769 " +
            "-1.759729;1.274447;-0.5673966 -1.866662;1.381379;-0.6262319 3.410364;1.3882;0.6262317 " +
            "3.28925;1.808059;0.6262317 3.410364;1.3882;0.121769 3.28925;1.808059;0.121769 4.153223;1.564468;0.6262317 " +
            "3.904483;1.923743;0.6262317 4.153223;1.564468;0.121769 3.904483;1.923743;0.121769 5.247899;2.162474;0.605051 " +
            "4.999159;2.521748;0.605051 5.247899;2.162474;0.1005883 4.999159;2.521748;0.1005883";
        static readonly string FrameFaces = "2:0.993328214;0.776586533,3:0.993328214;0.776885569,1:0.992996395;0.776885569,0:0.992996395;0.776586533 " +
            "5:0.992996395;0.777775645,4:0.9932971;0.777775645,2:0.993328214;0.777843297,0:0.992996395;0.777843297 " +
            "16:0.993296921;0.781070054,17:0.993305981;0.781079113,4:0.99329704;0.781108022,5:0.992996395;0.781108618 " +
            "8:0.992996395;0.774140418,10:0.993007123;0.774097741,14:0.993358433;0.774097741,12:0.993358433;0.774140418 " +
            "11:0.993344069;0.77448076,9:0.993354797;0.774523437,13:0.992996395;0.774523437,15:0.992996395;0.77448076 " +
            "10:0.993347645;0.774523497,11:0.993344009;0.774560392,15:0.992996395;0.774560392,14:0.992996395;0.774523497 " +
            "9:0.993354797;0.774443984,8:0.993358433;0.774480879,12:0.992996395;0.774480879,13:0.992996395;0.774443984 " +
            "16:0.993296921;0.781070054,5:0.992996395;0.781108618,6:0.992996395;0.780871749,7:0.993296504;0.780872703 " +
            "15:0.992996395;0.77448076,13:0.992996395;0.774523437,19:0.992996395;0.774523437,21:0.992996395;0.77448076 " +
            "13:0.992996395;0.774443984,12:0.992996395;0.774480879,18:0.992996395;0.774480879,19:0.992996395;0.774443984 " +
            "12:0.993358433;0.774140418,14:0.993358433;0.774097741,20:0.993358433;0.774097741,18:0.993358433;0.774140418 " +
            "14:0.992996395;0.774523497,15:0.992996395;0.774560392,21:0.992996395;0.774560392,20:0.992996395;0.774523497 " +
            "20:0.992996395;0.774523497,21:0.992996395;0.774560392,25:0.992996395;0.774560392,24:0.992996395;0.774523497 " +
            "21:0.992996395;0.77448076,19:0.992996395;0.774523437,23:0.992996395;0.774523437,25:0.992996395;0.77448076 " +
            "19:0.992996395;0.774443984,18:0.992996395;0.774480879,22:0.992996395;0.774480879,23:0.992996395;0.774443984 " +
            "18:0.993358433;0.774140418,20:0.993358433;0.774097741,24:0.993358433;0.774097741,22:0.993358433;0.774140418 " +
            "25:0.992996395;0.77448076,23:0.992996395;0.774523437,27:0.992996395;0.774523437,29:0.992996395;0.77448076 " +
            "23:0.992996395;0.774443984,22:0.992996395;0.774480879,26:0.992996395;0.774480879,27:0.992996395;0.774443984 " +
            "22:0.993358433;0.774140418,24:0.993358433;0.774097741,28:0.993358433;0.774097741,26:0.993358433;0.774140418 " +
            "24:0.992996395;0.774523497,25:0.992996395;0.774560392,29:0.992996395;0.774560392,28:0.992996395;0.774523497";

        // The frame as imported (a vertex per point and UV0, quads as two triangles); the faces of
        // the extruded strips (no UV0 area) listed in stripFaces.
        Mesh DoorFrame(out List<int> stripFaces)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var points = FramePoints.Split(' ').Select(t => t.Split(';').Select(x => float.Parse(x, inv)).ToArray())
                .Select(c => new Vector3(c[0], c[1], c[2])).ToArray();
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            var vertexOf = new Dictionary<(int, Vector2), int>();
            stripFaces = new List<int>();
            int polygonIndex = 0;
            foreach (string polygon in FrameFaces.Split(' '))
            {
                var corners = polygon.Split(',').Select(c =>
                {
                    var parts = c.Split(':'); var t = parts[1].Split(';');
                    var key = (int.Parse(parts[0]), new Vector2(float.Parse(t[0], inv), float.Parse(t[1], inv)));
                    if (!vertexOf.TryGetValue(key, out int v))
                    {
                        vertexOf.Add(key, v = vertices.Count);
                        vertices.Add(points[key.Item1]); uv.Add(key.Item2);
                    }
                    return v;
                }).ToArray();
                // The file's last twelve polygons are the strips.
                bool strip = polygonIndex++ >= 8;
                for (int k = 1; k + 1 < corners.Length; ++k)
                {
                    if (strip) stripFaces.Add(triangles.Count / 3);
                    triangles.AddRange(new[] { corners[0], corners[k], corners[k + 1] });
                }
            }
            var mesh = new Mesh { name = "Univer_Interior_doors.002" };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ADoorFramesExtrudedStripsTakeTheFramesDensity(bool relativeWeld)
        {
            // The pipeline's order: the UV0 edge weld, the collapsed cuts, the repack. With the weld
            // of v1.2.235 (gaps up to 0.002 of UV0 joined) the four walls became one ring with their
            // strips; the strips' faces got no chart and almost no lightmap.
            var frame = DoorFrame(out var stripFaces);
            Assert.AreEqual(24, stripFaces.Count, "twelve quads of the strips, as two triangles each");
            var welded = Uv0Analyzer.UvEdgeWeld(frame, relativeToEdges: relativeWeld);
            if (welded != frame) owned.Add(welded);
            var mesh = UvCollapsedShellCuts.CopyForRepack(welded) ?? welded;
            if (mesh != welded) owned.Add(mesh);
            var result = XatlasRepack.RepackSingle(mesh, RepackOptions.Default);
            Assert.IsTrue(result.ok, result.error);
            var uv2 = new List<Vector2>(); mesh.GetUVs(1, uv2);
            var positions = mesh.vertices; var triangles = mesh.triangles;
            // The weld and the cuts keep the triangles in order: a strip face is the same face after them.
            Assert.AreEqual(frame.triangles.Length, triangles.Length);
            double Density(IEnumerable<int> faces)
            {
                double uvArea = 0, area3D = 0;
                foreach (int f in faces)
                {
                    int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                    uvArea += Mathf.Abs((uv2[b].x - uv2[a].x) * (uv2[c].y - uv2[a].y) - (uv2[c].x - uv2[a].x) * (uv2[b].y - uv2[a].y)) * .5;
                    area3D += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5;
                }
                return uvArea / area3D;
            }
            var strips = new HashSet<int>(stripFaces);
            var others = Enumerable.Range(0, triangles.Length / 3).Where(f => !strips.Contains(f)).ToList();
            double ratio = Density(stripFaces) / Density(others);
            var atlas = UvAtlasDiagnostics.Measure(UvAtlasDiagnostics.ShellGeometry(Enumerable.Range(0, triangles.Length / 3).ToList(), triangles, v => uv2[v]),
                System.Threading.CancellationToken.None, comparisonBudget: 100000, collectConflicts: true);
            TestContext.WriteLine($"relativeWeld={relativeWeld}: strip density {ratio:F3} of the rest, overlap pairs {atlas.pairs}, " +
                $"coverage {XatlasRepack.ComputeUv2CoverageFraction(uv2.ToArray(), triangles):F3}, pair area {atlas.pairAreaSum:G3}");
            string Face(int f)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                double uvArea = ((double)uv2[b].x - uv2[a].x) * ((double)uv2[c].y - uv2[a].y) - ((double)uv2[c].x - uv2[a].x) * ((double)uv2[b].y - uv2[a].y);
                return $"f{f}(poly {f / 2}{(strips.Contains(f) ? " strip" : "")}, a3 {Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5:F3}, uv {uvArea * .5:G3}, " +
                    $"[{uv2[a].x:F4},{uv2[a].y:F4}][{uv2[b].x:F4},{uv2[b].y:F4}][{uv2[c].x:F4},{uv2[c].y:F4}])";
            }
            foreach (var (a, b) in atlas.conflicts.Take(20)) TestContext.WriteLine($"  overlap {Face(a)} x {Face(b)}");
            if (!relativeWeld)
            {
                Assert.Less(ratio, .5, "the defect this guards: the strips' faces got almost no lightmap");
                return;
            }
            Assert.That(ratio, Is.InRange(.5, 2.0), "the strips take about the frame's density");
            Assert.AreEqual(0, atlas.pairs, "no face lies over another");
        }
    }
}
