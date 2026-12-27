using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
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
        // the extruded strips (no UV0 area) listed in stripFaces. With quads, as imported with Keep
        // Quads (the tool turns it on for an FBX it re-saves): the walls and the strips each a Quads
        // submesh, their triangles in the same order.
        Mesh DoorFrame(out List<int> stripFaces, bool quads = false)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var points = FramePoints.Split(' ').Select(t => t.Split(';').Select(x => float.Parse(x, inv)).ToArray())
                .Select(c => new Vector3(c[0], c[1], c[2])).ToArray();
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            var vertexOf = new Dictionary<(int, Vector2), int>();
            var quadsOf = new[] { new List<int>(), new List<int>() };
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
                quadsOf[strip ? 1 : 0].AddRange(corners);
                for (int k = 1; k + 1 < corners.Length; ++k)
                {
                    if (strip) stripFaces.Add(triangles.Count / 3);
                    triangles.AddRange(new[] { corners[0], corners[k], corners[k + 1] });
                }
            }
            var mesh = new Mesh { name = "Univer_Interior_doors.002" };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv);
            if (quads)
            {
                mesh.subMeshCount = 2;
                mesh.SetIndices(quadsOf[0], MeshTopology.Quads, 0);
                mesh.SetIndices(quadsOf[1], MeshTopology.Quads, 1);
                CollectionAssert.AreEqual(triangles, mesh.triangles, "Unity splits a quad as the fixture does: (a, b, c), (a, c, d)");
            }
            else mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void ADoorFramesExtrudedStripsAreCutOffItsWalls()
        {
            var frame = DoorFrame(out var stripFaces);
            var plan = UvCollapsedShellCuts.Find(frame.uv, frame.triangles, frame.vertices);
            Assert.AreEqual(4, plan.strips, "one strip off each wall");
            var strips = new HashSet<int>(stripFaces);
            var walls = Enumerable.Range(0, frame.triangles.Length / 3).Where(f => !strips.Contains(f)).ToList();
            var wallRegions = new HashSet<int>(walls.Select(f => plan.regions[f]));
            Assert.IsFalse(stripFaces.Any(f => wallRegions.Contains(plan.regions[f])), "no strip face stays with a wall");
            for (int f = 0; f < walls.Count; f += 2)
                Assert.AreEqual(plan.regions[walls[f]], plan.regions[walls[f + 1]], "a wall's quad stays whole");
        }

        [Test]
        public void ACollapsedBevelBetweenHealthyFacesIsNotCut()
        {
            // A 1 m floor quad, a 0.1 m bevel up to a wall quad; the bevel's UV0 is the floor's edge.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(0, .1f, 1.1f), new Vector3(1, .1f, 1.1f), new Vector3(0, 1.1f, 1.1f), new Vector3(1, 1.1f, 1.1f),
            };
            var uv = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 2), new Vector2(1, 2),
            };
            // The bevel's far vertices have the floor edge's UV0 but positions of their own: vertices of their own.
            var floorAndBevel = new[] { 0, 3, 2, 0, 2, 1, 3, 4, 5, 3, 5, 2 };
            var wall = new[] { 4, 6, 7, 4, 7, 5 };
            var bevel = UvCollapsedShellCuts.Find(uv, floorAndBevel.Concat(wall).ToArray(), positions);
            Assert.AreEqual(0, bevel.cuts, "a bevel between the floor and the wall is left to the bevel recovery");
            var lip = UvCollapsedShellCuts.Find(uv, floorAndBevel, positions);
            Assert.AreEqual(1, lip.strips, "without the wall it is a lip extruded from the floor");
            Assert.AreEqual(1, lip.cuts);
            Assert.AreNotEqual(lip.regions[0], lip.regions[2]);
            Assert.AreEqual(lip.regions[2], lip.regions[3]);
        }

        [Test]
        public void AShellMostlyCollapsedBetweenHealthyFacesIsCutByItsNormals()
        {
            // A speck of UV0 (0.0001 m a texel): a 0.1 m floor strip, a 1 m wall-high bevel up to a 0.1 m
            // ledge facing sideways. The bevel's UV0 is a line, the floor's and the ledge's are stretched
            // ten times but not collapsed, and the bevel holds most of the area (Univer_Interior_Core).
            const float s = 1e-4f;
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(0, 1, 0), new Vector3(.1f, 0, 0), new Vector3(.1f, 1, 0),
                new Vector3(.3f, 0, 1), new Vector3(.3f, 1, 1), new Vector3(.3f, 0, 1.1f), new Vector3(.3f, 1, 1.1f),
            };
            var uv = new[]
            {
                new Vector2(.5f, .5f), new Vector2(.5f, .5f + s), new Vector2(.5f + s, .5f), new Vector2(.5f + s, .5f + s),
                new Vector2(.5f + s, .5f), new Vector2(.5f + s, .5f + s), new Vector2(.5f + 2 * s, .5f), new Vector2(.5f + 2 * s, .5f + s),
            };
            var floor = new[] { 0, 1, 3, 0, 3, 2 };
            var bevel = new[] { 2, 3, 5, 2, 5, 4 };
            var ledge = new[] { 4, 5, 7, 4, 7, 6 };
            var triangles = floor.Concat(bevel).Concat(ledge).ToArray();
            var shell = UvShellExtractor.Extract(uv, triangles).Single();
            var uvFlat = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            Assert.IsFalse(XatlasRepack.IsCollapsed(shell, triangles, positions, uvFlat), "the floor and the ledge have UV area");

            var plan = UvCollapsedShellCuts.Find(uv, triangles, positions);
            Assert.AreEqual(1, plan.shells);
            Assert.AreEqual(plan.regions[0], plan.regions[1], "the floor stays whole");
            Assert.AreEqual(plan.regions[2], plan.regions[3], "the bevel stays whole");
            Assert.AreNotEqual(plan.regions[0], plan.regions[2], "the floor faces 79° away from the bevel");
            var normals = MeshGeometry.FaceNormals(positions, triangles);
            float cosMax = Mathf.Cos(UvCollapsedShellCuts.MaxAngle * Mathf.Deg2Rad);
            foreach (var piece in Enumerable.Range(0, 6).GroupBy(f => plan.regions[f]))
                foreach (int f in piece)
                    Assert.That(piece.Max(g => Vector3.Angle(normals[f], normals[g])), Is.LessThanOrEqualTo(2 * UvCollapsedShellCuts.MaxAngle),
                        "each piece faces one way");
            Assert.That(Vector3.Dot(normals[2], normals[0]), Is.LessThan(cosMax));
        }

        [Test]
        public void ACutMeshKeepsItsQuadSubmeshes()
        {
            // A model whose FBX the tool re-saves is imported with its quads: a floor and the lip
            // extruded from it (its UV0 the floor's edge) as quads, and a plate as triangles.
            var mesh = new Mesh { name = "Lip_LOD0" }; owned.Add(mesh);
            mesh.SetVertices(new List<Vector3>
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(0, .1f, 1.1f), new Vector3(1, .1f, 1.1f),
                new Vector3(3, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 0, 1), new Vector3(3, 0, 1),
            });
            mesh.SetUVs(0, new List<Vector2>
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                new Vector2(0, 1), new Vector2(1, 1),
                new Vector2(2, 0), new Vector2(3, 0), new Vector2(3, 1), new Vector2(2, 1),
            });
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 3, 2, 1, 3, 4, 5, 2 }, MeshTopology.Quads, 0);
            mesh.SetTriangles(new[] { 6, 8, 7, 6, 9, 8 }, 1);

            var copy = UvCollapsedShellCuts.CopyForRepack(mesh);
            Assert.IsNotNull(copy, "the lip is cut off the floor");
            owned.Add(copy);
            Assert.AreEqual(2, copy.subMeshCount);
            Assert.AreEqual(MeshTopology.Quads, copy.GetTopology(0), "no cut parts a quad's two triangles");
            Assert.AreEqual(8, copy.GetIndexCount(0));
            Assert.AreEqual(MeshTopology.Triangles, copy.GetTopology(1));
            Assert.AreEqual(6, copy.GetIndexCount(1));
            Assert.AreEqual(mesh.vertexCount + 2, copy.vertexCount, "the lip's edge on vertices of its own");
            CollectionAssert.AreEqual(mesh.triangles.Select(v => mesh.vertices[v]).ToArray(), copy.triangles.Select(v => copy.vertices[v]).ToArray(),
                "every face keeps its place and its corners");
        }

        [Test]
        public void ACutKeepsEverySubmeshAndVertexAttribute()
        {
            // Three submeshes: a floor and the lip extruded from it as quads; a plate as triangles;
            // a quad whose second triangle has its UV0 on an edge of the first, out to a corner of
            // its own, so the cut parts the quad's triangles and that submesh becomes triangles.
            var positions = new List<Vector3>
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(0, .1f, 1.1f), new Vector3(1, .1f, 1.1f),
                new Vector3(3, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 0, 1), new Vector3(3, 0, 1),
                new Vector3(6, 0, 0), new Vector3(7, 0, 0), new Vector3(7, 0, 1), new Vector3(6, .2f, 1),
            };
            var uv0 = new List<Vector2>
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                new Vector2(0, 1), new Vector2(1, 1),
                new Vector2(2, 0), new Vector2(3, 0), new Vector2(3, 1), new Vector2(2, 1),
                new Vector2(4, 0), new Vector2(5, 0), new Vector2(5, 1), new Vector2(4.5f, 0),
            };
            int n = positions.Count;
            var mesh = new Mesh { name = "Mixed_LOD0" }; owned.Add(mesh);
            mesh.SetVertices(positions);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(2, Enumerable.Range(0, n).Select(i => new Vector4(i, -i, i * .5f, 1)).ToList());
            mesh.SetColors(Enumerable.Range(0, n).Select(i => new Color32((byte)(i * 10), (byte)(255 - i), 7, 200)).ToList());
            mesh.SetNormals(Enumerable.Range(0, n).Select(i => new Vector3(0, 1, i * .01f).normalized).ToList());
            mesh.SetTangents(Enumerable.Range(0, n).Select(i => new Vector4(1, 0, 0, i % 2 == 0 ? 1 : -1)).ToList());
            mesh.subMeshCount = 3;
            mesh.SetIndices(new[] { 0, 3, 2, 1, 3, 4, 5, 2 }, MeshTopology.Quads, 0);
            mesh.SetTriangles(new[] { 6, 8, 7, 6, 9, 8 }, 1);
            mesh.SetIndices(new[] { 10, 12, 11, 13 }, MeshTopology.Quads, 2);
            // Unity splits (10, 12, 11, 13) into (10, 12, 11) and (10, 11, 13): the second has its UV0 on the edge 10-11.

            var plan = UvCollapsedShellCuts.Find(mesh.uv, mesh.triangles, mesh.vertices);
            // The half quad's collapsed triangle holds half its area and faces away from the other:
            // cut as a mostly collapsed shell rather than as a strip, the same two pieces.
            Assert.AreEqual(2, plan.cuts, "the lip and the half quad are each cut off");
            var copy = UvCollapsedShellCuts.CopyForRepack(mesh);
            Assert.IsNotNull(copy);
            owned.Add(copy);

            Assert.AreEqual(3, copy.subMeshCount, "every submesh (material slot) stays, in its order");
            Assert.AreEqual(MeshTopology.Quads, copy.GetTopology(0), "no cut parts these quads");
            Assert.AreEqual(8, copy.GetIndexCount(0));
            Assert.AreEqual(MeshTopology.Triangles, copy.GetTopology(1));
            Assert.AreEqual(6, copy.GetIndexCount(1));
            Assert.AreEqual(MeshTopology.Triangles, copy.GetTopology(2), "a quad parted by a cut becomes its two triangles");
            Assert.AreEqual(6, copy.GetIndexCount(2));
            for (int sub = 0; sub < 3; ++sub)
                Assert.AreEqual(mesh.GetTriangles(sub).Length, copy.GetTriangles(sub).Length, $"submesh {sub} keeps its faces");

            // Every corner keeps every attribute of its vertex (UV1 is the cut's own channel, which the repack writes over).
            var from = mesh.triangles; var to = copy.triangles;
            Assert.AreEqual(from.Length, to.Length);
            var sourceUv2 = new List<Vector4>(); mesh.GetUVs(2, sourceUv2);
            var copyUv2 = new List<Vector4>(); copy.GetUVs(2, copyUv2);
            var sourceColors = mesh.colors32; var copyColors = copy.colors32;
            var sourceNormals = mesh.normals; var copyNormals = copy.normals;
            var sourceTangents = mesh.tangents; var copyTangents = copy.tangents;
            var sourceUv0 = mesh.uv; var copyUv0 = copy.uv;
            var sourcePositions = mesh.vertices; var copyPositions = copy.vertices;
            for (int i = 0; i < from.Length; ++i)
            {
                int a = from[i], b = to[i];
                Assert.AreEqual(sourcePositions[a], copyPositions[b], $"corner {i}: position");
                Assert.AreEqual(sourceUv0[a], copyUv0[b], $"corner {i}: UV0");
                Assert.AreEqual(sourceUv2[a], copyUv2[b], $"corner {i}: UV2");
                Assert.AreEqual(sourceColors[a], copyColors[b], $"corner {i}: colour");
                Assert.AreEqual(sourceNormals[a], copyNormals[b], $"corner {i}: normal");
                Assert.AreEqual(sourceTangents[a], copyTangents[b], $"corner {i}: tangent");
            }
            Assert.AreEqual(n + 2 + 2, copy.vertexCount, "the lip's edge and the half quad's diagonal on vertices of their own");
        }

        [UnityTest]
        public IEnumerator PiecesFoundOnAWorkerAreCutAsInTheCall([Values(false, true)] bool doorFrame)
        {
            var mesh = doorFrame ? DoorFrame(out _, true) : HoleAndPlate();
            var expected = UvCollapsedShellCuts.CopyForRepack(mesh);
            Assert.IsNotNull(expected); owned.Add(expected);
            var task = UvCollapsedShellCuts.CopyForRepackAsync(mesh, true);
            while (!task.IsCompleted) yield return null;
            var actual = task.GetAwaiter().GetResult();
            Assert.IsNotNull(actual); owned.Add(actual);
            CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(expected), TransferMeshSnapshot.Capture(actual));
        }

        // A plate of quads that share no vertex, each a shell to look at.
        Mesh LooseQuads(int side)
        {
            var positions = Enumerable.Range(0, side * side).SelectMany(q => new[] { Vector3.zero, Vector3.right, new Vector3(1, 0, 1), Vector3.forward }
                .Select(corner => corner + new Vector3(q % side * 2, 0, q / side * 2))).ToArray();
            var mesh = new Mesh { name = "Plate_LOD0", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 }; owned.Add(mesh);
            mesh.vertices = positions;
            mesh.uv = positions.Select(p => new Vector2(p.x, p.z) / (side * 2f)).ToArray();
            mesh.triangles = Enumerable.Range(0, side * side).SelectMany(q => new[] { 0, 2, 1, 0, 3, 2 }.Select(k => q * 4 + k)).ToArray();
            return mesh;
        }

        [UnityTest]
        public IEnumerator ACancelWhileTheCutsAreLookedForEndsTheRepackWithoutAResult()
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            var mesh = LooseQuads(160);
            var go = new GameObject(mesh.name); owned.Add(go);
            var context = new UvToolContext { RepackResolutionMode = ResolutionMode.Manual, AtlasResolution = 128 };
            var entry = new MeshEntry { fbxMesh = mesh, originalMesh = mesh, meshGroupKey = mesh.name,
                meshFilter = go.AddComponent<MeshFilter>(), renderer = go.AddComponent<MeshRenderer>() };
            context.MeshEntries.Add(entry);
            var workflow = new UvTransferWorkflow();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, context);
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            UvProgress.Begin("Repack cancelled while its cuts are looked for", true);
            try
            {
                var task = (Task)typeof(UvTransferWorkflow).GetMethod("ExecRepackCoreImpl", Private)
                    .Invoke(workflow, new object[] { new List<MeshEntry> { entry }, true });
                Assert.IsFalse(task.IsCompleted, "the editor goes on while the cuts are looked for");
                UvProgress.RequestCancel();
                while (!task.IsCompleted) yield return null;
                task.GetAwaiter().GetResult();
            }
            finally { UvProgress.Cancel(); }
            Assert.IsFalse(entry.repackedMesh); Assert.IsFalse(context.HasRepack);
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length, "the work copy is released");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADoorFramesExtrudedStripsTakeTheFramesDensityWithoutOverlap(bool quads)
        {
            // The pipeline's order: the UV0 edge weld, the collapsed cuts, the repack. With the weld
            // of v1.2.235 the walls became one ring with their strips, and the strips' faces got almost
            // no lightmap; with the weld of v1.2.238 two walls stay joined at a corner, and developed
            // from it their strips lay over each other.
            var frame = DoorFrame(out var stripFaces, quads);
            Assert.AreEqual(24, stripFaces.Count, "twelve quads of the strips, as two triangles each");
            var welded = Uv0Analyzer.UvEdgeWeld(frame);
            if (welded != frame) owned.Add(welded);
            var mesh = UvCollapsedShellCuts.CopyForRepack(welded);
            Assert.IsNotNull(mesh, "the strips are cut off");
            owned.Add(mesh);
            Assert.AreEqual(frame.subMeshCount, mesh.subMeshCount, "the submeshes (the materials) stay");
            for (int sub = 0; sub < frame.subMeshCount; ++sub)
            {
                Assert.AreEqual(frame.GetTopology(sub), mesh.GetTopology(sub), "no cut parts a quad's two triangles");
                Assert.AreEqual(frame.GetIndexCount(sub), mesh.GetIndexCount(sub));
            }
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
                System.Threading.CancellationToken.None, comparisonBudget: 100000);
            Assert.That(ratio, Is.InRange(.5, 2.0), "the strips take about the frame's density");
            Assert.AreEqual(0, atlas.pairs, "no face lies over another");
        }
    }
}
