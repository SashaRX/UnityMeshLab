// FbxPolygonSplitFileTests.cs — the binary split remaps every per-corner and per-point array a
// layer holds, including LayerElementUserData's, which sit one record deeper than other layers',
// and keeps every edge-table entry, including a shared side the table names once per polygon.
// The Weld's point join merges the sides of the points it joins only when their edge values agree.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxPolygonSplitFileTests
    {
        sealed class Record
        {
            public string name; public byte[][] properties; public Record[] children;
            public Record(string name, byte[][] properties, params Record[] children) { this.name = name; this.properties = properties; this.children = children; }
        }

        [Test]
        public void ARepeatedSaveReportsCompletePartialAndRefusedJoinsInOneFile()
        {
            // Two pairs of coincident points. A different normal on a duplicate forbids
            // only that pair from joining (the values live on its control points).
            Record Part(string name, long id, params int[] different)
            {
                var positions = new double[] { 0,0,0, 1,0,0, 1,1,0, 0,0,0, 1,1,0, 0,1,0 };
                var normals = Enumerable.Range(0, 6).SelectMany(i => new double[] { 0, 0, different.Contains(i) ? -1 : 1 });
                return new Record("Geometry", new[] { Long(id), Text(name + "\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, positions.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 3, 4, ~5 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("LayerElementNormal", new[] { Int(0) },
                        new Record("MappingInformationType", new[] { Text("ByVertice") }),
                        new Record("ReferenceInformationType", new[] { Text("Direct") }),
                        new Record("Normals", new[] { ArrayOf('d', 8, normals.SelectMany(BitConverter.GetBytes)) })));
            }

            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, Binary(Part("Full", 1), Part("Partial", 2, 4), Part("Blocked", 3, 3, 4)));
                var counts = new Dictionary<string, int>();
                var names = new[] { "Blocked", "Full", "Partial" };
                Assert.AreEqual(3, FbxPolygonSplitFile.ApplyPointJoins(path, names, false, counts));
                CollectionAssert.AreEqual(new[] { 0, 2, 1 }, names.Select(name => counts[name]));
                byte[] written = File.ReadAllBytes(path);
                foreach (string name in names)
                    Assert.AreEqual(6 - counts[name], ReadArray(written, name, "Vertices", 8, BitConverter.ToDouble).Length / 3);
                Assert.AreEqual(0, FbxPolygonSplitFile.ApplyPointJoins(path, names, false, counts));
                CollectionAssert.AreEqual(new[] { 0, 0, 0 }, names.Select(name => counts[name]));
                CollectionAssert.AreEqual(written, File.ReadAllBytes(path));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinMeasuresItsReachInTheImportsUnits()
        {
            // A file in centimetres: points 0 and 3 are 5e-5 cm apart, which is 5e-7 m in the
            // import, within the Weld's 1e-6. In the file's own numbers they are not.
            string path = Path.GetTempFileName();
            try
            {
                var positions = new double[] { 150,0,0, 151,0,0, 150,1,0, 150.00005,0,0, 150,2,0, 149,0,0 };
                var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, positions.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 3, 4, ~5 }.SelectMany(BitConverter.GetBytes)) }));
                File.WriteAllBytes(path, Binary(geometry));
                var names = new[] { "PartMesh" };
                Assert.AreEqual(0, FbxPolygonSplitFile.ApplyPointJoins(path, names), "a file in the import's units keeps them apart");
                var centimetres = new Dictionary<string, double> { ["PartMesh"] = 100 };
                Assert.AreEqual(1, FbxPolygonSplitFile.ApplyPointJoins(path, names, false, null, centimetres));
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 3, ~4 },
                    ReadArray(File.ReadAllBytes(path), null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinKeepsApartOnlyThePointsOfOnePolygon()
        {
            // Points 0, 1 and 3 sit at one place. 0 and 1 are corners of one triangle (it has
            // no area) and stay two points; 3 joins 0.
            string path = Path.GetTempFileName();
            try
            {
                var positions = new double[] { 0,0,0, 0,0,0, 1,0,0, 0,0,0, 1,1,0, 0,1,0 };
                var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, positions.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 3, 4, ~5 }.SelectMany(BitConverter.GetBytes)) }));
                File.WriteAllBytes(path, Binary(geometry));
                Assert.AreEqual(1, FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }));
                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 3, ~4 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                Assert.AreEqual(5, ReadArray(file, null, "Vertices", 8, BitConverter.ToDouble).Length / 3);
            }
            finally { File.Delete(path); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SplitRemapsUserDataInItsAttributeRecords(bool points)
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabUserDataSplit_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // One quad; the user data has a float and a two-double attribute per corner or per point.
                File.WriteAllBytes(path, Document(points ? "ByControlPoint" : "ByPolygonVertex"));
                if (points)
                    FbxPolygonSplitFile.ApplyUvPoints(path, new Dictionary<string, FbxUvPointSplit> {
                        ["PartMesh"] = new FbxUvPointSplit { sources = new[] { 0, 1, 2, 3, 2 }, corners = new[] { 0, 1, 4, 3 } } });
                else
                    FbxPolygonSplitFile.Apply(path, new Dictionary<string, FbxPolygonSplit> {
                        ["PartMesh"] = new FbxPolygonSplit { sizes = new[] { 3, 3 }, corners = new[] { 0, 1, 2, 0, 2, 3 }, polygons = new[] { 0, 0 } } });
                byte[] file = File.ReadAllBytes(path);
                int[] map = points ? new[] { 0, 1, 2, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
                CollectionAssert.AreEqual(map.Select(i => 10f + i), ReadArray(file, "Weight", "UserData", 4, BitConverter.ToSingle));
                CollectionAssert.AreEqual(map.SelectMany(i => new[] { i + .5, i + .25 }), ReadArray(file, "Offset", "UserData", 8, BitConverter.ToDouble));
                CollectionAssert.AreEqual(points ? new[] { 0, 1, 4, ~3 } : new[] { 0, 1, ~2, 0, 2, ~3 },
                    ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARepeatedSourceEdgeKeepsItsOwnEntryThroughTheSplit(bool points)
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabRepeatedEdgeSplit_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // A quad and a triangle share the side 1-2, and the edge table names it once from
                // each of them; the seam split gives the triangle its own copy of point 2.
                File.WriteAllBytes(path, RepeatedEdgeDocument());
                if (points)
                    FbxPolygonSplitFile.ApplyUvPoints(path, new Dictionary<string, FbxUvPointSplit> {
                        ["PartMesh"] = new FbxUvPointSplit { sources = new[] { 0, 1, 2, 3, 4, 2 }, corners = new[] { 0, 1, 2, 3, 5, 1, 4 } } });
                else
                    FbxPolygonSplitFile.Apply(path, new Dictionary<string, FbxPolygonSplit> {
                        ["PartMesh"] = new FbxPolygonSplit { sizes = new[] { 3, 3, 3 }, corners = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 }, polygons = new[] { 0, 0, 1 } } });
                byte[] file = File.ReadAllBytes(path);
                // Each source edge stays on the corner it started from; the quad's new diagonal is smooth.
                CollectionAssert.AreEqual(points ? new[] { 0, 1, 2, 3, 4, 5, 6 } : new[] { 0, 1, 4, 5, 6, 7, 8, 2 },
                    ReadArray(file, null, "Edges", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(points ? new[] { 10, 11, 12, 13, 14, 15, 16 } : new[] { 10, 11, 12, 13, 14, 15, 16, 1 },
                    ReadArray(file, null, "Smoothing", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(points ? new[] { 0, 1, 2, ~3, 5, 1, ~4 } : new[] { 0, 1, ~2, 0, 2, ~3, 2, 1, ~4 },
                    ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void AWeldJoinKeepsOrMergesDifferingEdgeValues(bool sameSmoothing, bool mergeEdges)
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabWeldJoin_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // Two triangles on a false seam: points 3 and 4 sit on points 0 and 2, and the
                // side 0-2 is listed by each triangle with its own smoothing value (0: hard).
                File.WriteAllBytes(path, FalseSeamDocument(sameSmoothing ? 0 : 1));
                int joined = FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }, mergeEdges);
                byte[] file = File.ReadAllBytes(path);
                var vertices = ReadArray(file, null, "Vertices", 8, BitConverter.ToDouble);
                if (!sameSmoothing && !mergeEdges)
                {
                    // Strict, joining would keep one side's smoothing and lose the other's: the file keeps its points.
                    Assert.AreEqual(0, joined);
                    Assert.AreEqual(18, vertices.Length);
                    return;
                }
                // Merged, the joined side keeps the hard edge.
                Assert.AreEqual(2, joined);
                Assert.AreEqual(12, vertices.Length);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 2, ~3 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 5 }, ReadArray(file, null, "Edges", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { 1, 1, 0, 1, 1 }, ReadArray(file, null, "Smoothing", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinIsNotStoppedByEdgeVisibility()
        {
            // 3ds Max writes a visibility flag per edge, an array of bytes. The two sides of the
            // false seam differ in it (one hidden): the points are joined all the same, strict
            // too, and the side stays visible.
            string path = Path.Combine(Path.GetTempPath(), "MeshLabWeldJoinVisibility_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                File.WriteAllBytes(path, FalseSeamDocument(0, null, null, new byte[] { 1, 1, 0, 1, 1, 1 }));
                Assert.AreEqual(2, FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }));
                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 5 }, ReadArray(file, null, "Edges", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new byte[] { 1, 1, 1, 1, 1 }, ReadArray(file, null, "Visibility", 1, (bytes, at) => bytes[at]));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinKeepsPointsWhoseLargeIntegerValuesDiffer()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabWeldJoinIds_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // Points 0 and 3 coincide with integer values a float cannot tell apart; 2 and 4 agree.
                File.WriteAllBytes(path, FalseSeamDocument(0, null, new[] { 16777216, 5, 7, 16777217, 7, 5 }));
                Assert.AreEqual(1, FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }));
                CollectionAssert.AreEqual(new[] { 16777216, 5, 7, 16777217, 5 },
                    ReadArray(File.ReadAllBytes(path), "LayerElementUserData", "UserData", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinKeepsEachCornersUvs()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabWeldJoinUv_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // The seam's corners carry different UVs; the points join and every corner keeps its own.
                float[] uvs = { 0, 0, 1, 0, 1, 1, .5f, 0, 1, .5f, 0, 1 };
                File.WriteAllBytes(path, FalseSeamDocument(0, uvs));
                var joinedByMesh = new System.Collections.Generic.Dictionary<string, int>();
                Assert.AreEqual(2, FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }, false, joinedByMesh));
                Assert.AreEqual(2, joinedByMesh["PartMesh"], "each mesh reports its own joined points");
                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 2, ~3 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(uvs, ReadArray(file, null, "UV", 4, BitConverter.ToSingle));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AWeldJoinDoesNotChainPastItsTolerance()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabWeldJoinChain_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                // Points 0, 3 and 6 lie 0.8e-6 apart in a row: 3 is within the tolerance (1e-6) of
                // 0, and 6 of 3, but 6 is 1.6e-6 from 0. Only 3 joins 0; 6 keeps its own position.
                const double step = 0.8e-6;
                var vertices = new double[] {
                    0, 0, 0,  1, 0, 0,  1, 1, 0,
                    step, 0, 0,  2, 0, 0,  2, 1, 0,
                    2 * step, 0, 0,  3, 0, 0,  3, 1, 0 };
                var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, vertices.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 3, 4, ~5, 6, 7, ~8 }.SelectMany(BitConverter.GetBytes)) }));
                File.WriteAllBytes(path, Binary(geometry));
                Assert.AreEqual(1, FbxPolygonSplitFile.ApplyPointJoins(path, new[] { "PartMesh" }));
                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 3, ~4, 5, 6, ~7 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                Assert.AreEqual(2 * step, ReadArray(file, null, "Vertices", 8, BitConverter.ToDouble)[15], "the third point keeps its position");
            }
            finally { File.Delete(path); }
        }

        // The array of the first record named <record> after the text <after> (an attribute's name).
        static T[] ReadArray<T>(byte[] file, string after, string record, int size, Func<byte[], int, T> read)
        {
            int at = after == null ? 0 : Find(file, Encoding.ASCII.GetBytes(after), 0);
            byte[] key = new[] { (byte)record.Length }.Concat(Encoding.ASCII.GetBytes(record)).ToArray();
            at = Find(file, key, at) + key.Length; // the record's only property follows its name
            Assert.AreEqual(0, BitConverter.ToInt32(file, at + 5), "the split writes its arrays uncompressed");
            int count = BitConverter.ToInt32(file, at + 1);
            return Enumerable.Range(0, count).Select(i => read(file, at + 13 + i * size)).ToArray();
        }

        static int Find(byte[] file, byte[] key, int from)
        {
            for (int i = from; i + key.Length <= file.Length; ++i)
                if (file.Skip(i).Take(key.Length).SequenceEqual(key)) return i;
            throw new AssertionException($"'{Encoding.ASCII.GetString(key)}' is missing from the split file.");
        }

        static byte[] Document(string mapping)
        {
            const int items = 4; // the quad's points, and its corners
            var userData = new Record("LayerElementUserData", new[] { Int(0) },
                new Record("Version", new[] { Int(101) }),
                new Record("Name", new[] { Text("UserData") }),
                new Record("MappingInformationType", new[] { Text(mapping) }),
                new Record("ReferenceInformationType", new[] { Text("Direct") }),
                new Record("UserDataArray", new byte[0][],
                    new Record("UserDataType", new[] { Text("Float") }),
                    new Record("UserDataName", new[] { Text("Weight") }),
                    new Record("UserData", new[] { ArrayOf('f', 4, Enumerable.Range(0, items).SelectMany(i => BitConverter.GetBytes(10f + i))) })),
                new Record("UserDataArray", new byte[0][],
                    new Record("UserDataType", new[] { Text("Vector2") }),
                    new Record("UserDataName", new[] { Text("Offset") }),
                    new Record("UserData", new[] { ArrayOf('d', 8, Enumerable.Range(0, items).SelectMany(i => BitConverter.GetBytes(i + .5).Concat(BitConverter.GetBytes(i + .25)))) })));
            var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                new Record("Vertices", new[] { ArrayOf('d', 8, new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes)) }),
                new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, 2, ~3 }.SelectMany(BitConverter.GetBytes)) }),
                userData);
            return Binary(geometry);
        }

        // A quad whose corner sits on the point of a neighbour: the cleanup leaves the corner out, and
        // the side that stays in its place keeps the smoothing of the side it was, not a new edge's.
        [TestCase(new double[] { 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, ~3 }, new[] { 0, 2, 1 }, new[] { 10, 13, 12 })]
        [TestCase(new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 0, 0 }, new[] { 0, 1, ~2 }, new[] { 0, 1, 2 }, new[] { 10, 11, 12 })]
        public void ADoubledCornerLeavesItsSideWithTheSmoothingOfTheSideItWas(double[] positions, int[] polygon, int[] edges, int[] smoothing)
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabCleanupEdges_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                var layer = new Record("LayerElementSmoothing", new[] { Int(0) },
                    new Record("Version", new[] { Int(102) }),
                    new Record("Name", new[] { Text("") }),
                    new Record("MappingInformationType", new[] { Text("ByEdge") }),
                    new Record("ReferenceInformationType", new[] { Text("Direct") }),
                    new Record("Smoothing", new[] { ArrayOf('i', 4, new[] { 10, 11, 12, 13 }.SelectMany(BitConverter.GetBytes)) }));
                File.WriteAllBytes(path, Binary(new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, positions.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, 2, ~3 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("Edges", new[] { ArrayOf('i', 4, Enumerable.Range(0, 4).SelectMany(BitConverter.GetBytes)) }),
                    layer)));
                var plan = FbxGeometryCleanup.Plan(positions, new[] { 4 }, new[] { 0, 1, 2, 3 }, null, FbxCleanupFaults.DoubledCorners);
                Assert.AreEqual(1, plan.doubledCorners);

                FbxPolygonSplitFile.ApplyCleanup(path, new Dictionary<string, FbxCleanupPlan> { ["PartMesh"] = plan });

                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(polygon, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(edges, ReadArray(file, null, "Edges", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(smoothing, ReadArray(file, null, "Smoothing", 4, BitConverter.ToInt32), "no side of the triangle is a new smooth edge");
            }
            finally { File.Delete(path); }
        }

        // A point no polygon uses leaves: the skin's own blend weights and a cluster's weights keep
        // the entries of the points that stay, renumbered.
        [Test]
        public void AnUnusedPointLeavesTheSkinsBlendWeightsAndTheClustersWeights()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabCleanupSkin_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                var positions = new double[] { 5, 5, 5, 0, 0, 0, 1, 0, 0, 0, 1, 0 };
                var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, positions.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 1, 2, ~3 }.SelectMany(BitConverter.GetBytes)) }));
                var skin = new Record("Deformer", new[] { Long(2), Text("MeshSkin\0\u0001Deformer"), Text("Skin") },
                    new Record("Indexes", new[] { ArrayOf('i', 4, new[] { 0, 1, 3 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("BlendWeights", new[] { ArrayOf('d', 8, new[] { .1, .2, .4 }.SelectMany(BitConverter.GetBytes)) }));
                var cluster = new Record("Deformer", new[] { Long(3), Text("MeshCluster\0\u0001SubDeformer"), Text("Cluster") },
                    new Record("Indexes", new[] { ArrayOf('i', 4, new[] { 0, 2 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("Weights", new[] { ArrayOf('d', 8, new[] { .5, .6 }.SelectMany(BitConverter.GetBytes)) }));
                Record Link(long child, long parent) => new Record("C", new[] { Text("OO"), Long(child), Long(parent) });
                File.WriteAllBytes(path, Binary(new[] { geometry, skin, cluster }, new[] { Link(2, 1), Link(3, 2) }));
                var plan = FbxGeometryCleanup.Plan(positions, new[] { 3 }, new[] { 1, 2, 3 }, null, FbxCleanupFaults.UnusedPoints);
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, plan.keptPoints);

                FbxPolygonSplitFile.ApplyCleanup(path, new Dictionary<string, FbxCleanupPlan> { ["PartMesh"] = plan });

                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { 0, 2 }, ReadArray(file, "MeshSkin", "Indexes", 4, BitConverter.ToInt32), "old points 1 and 3");
                CollectionAssert.AreEqual(new[] { .2, .4 }, ReadArray(file, "MeshSkin", "BlendWeights", 8, BitConverter.ToDouble));
                CollectionAssert.AreEqual(new[] { 1 }, ReadArray(file, "MeshCluster", "Indexes", 4, BitConverter.ToInt32), "old point 2");
                CollectionAssert.AreEqual(new[] { .6 }, ReadArray(file, "MeshCluster", "Weights", 8, BitConverter.ToDouble));
            }
            finally { File.Delete(path); }
        }

        // A corner given a point of its own for a UV seam deforms as the point it came from: a cluster's entries (each of
        // them, where the file lists a point twice) and the skin's own blend weight go to the new point too.
        [Test]
        public void ANewPointTakesEveryWeightOfItsSourceAndTheSkinsBlendWeight()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabUvPointSkin_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                    new Record("Vertices", new[] { ArrayOf('d', 8, new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 0, 2, ~3 }.SelectMany(BitConverter.GetBytes)) }));
                var skin = new Record("Deformer", new[] { Long(2), Text("MeshSkin\0\u0001Deformer"), Text("Skin") },
                    new Record("Indexes", new[] { ArrayOf('i', 4, new[] { 0, 2 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("BlendWeights", new[] { ArrayOf('d', 8, new[] { .1, .3 }.SelectMany(BitConverter.GetBytes)) }));
                var cluster = new Record("Deformer", new[] { Long(3), Text("MeshCluster\0\u0001SubDeformer"), Text("Cluster") },
                    new Record("Indexes", new[] { ArrayOf('i', 4, new[] { 2, 1, 2 }.SelectMany(BitConverter.GetBytes)) }),
                    new Record("Weights", new[] { ArrayOf('d', 8, new[] { .5, .6, .7 }.SelectMany(BitConverter.GetBytes)) }));
                Record Link(long child, long parent) => new Record("C", new[] { Text("OO"), Long(child), Long(parent) });
                File.WriteAllBytes(path, Binary(new[] { geometry, skin, cluster }, new[] { Link(2, 1), Link(3, 2) }));

                // The second triangle's corner on point 2 takes a point of its own.
                FbxPolygonSplitFile.ApplyUvPoints(path, new Dictionary<string, FbxUvPointSplit> {
                    ["PartMesh"] = new FbxUvPointSplit { sources = new[] { 0, 1, 2, 3, 2 }, corners = new[] { 0, 1, 2, 0, 4, 3 } } });

                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(new[] { 0, 1, ~2, 0, 4, ~3 }, ReadArray(file, null, "PolygonVertexIndex", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { 0, 2, 4 }, ReadArray(file, "MeshSkin", "Indexes", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { .1, .3, .3 }, ReadArray(file, "MeshSkin", "BlendWeights", 8, BitConverter.ToDouble));
                CollectionAssert.AreEqual(new[] { 2, 1, 2, 4, 4 }, ReadArray(file, "MeshCluster", "Indexes", 4, BitConverter.ToInt32));
                CollectionAssert.AreEqual(new[] { .5, .6, .7, .5, .7 }, ReadArray(file, "MeshCluster", "Weights", 8, BitConverter.ToDouble));
            }
            finally { File.Delete(path); }
        }

        // A side listed once for each polygon along it keeps each entry on its own polygon's corner
        // when a cleanup reshapes the mesh around it.
        [Test]
        public void ACleanupKeepsARepeatedSideOnEachPolygonsOwnCorner()
        {
            string path = Path.Combine(Path.GetTempPath(), "MeshLabCleanupRepeatedSide_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                File.WriteAllBytes(path, RepeatedEdgeDocument());
                var plan = new FbxCleanupPlan { polygons = new FbxPolygonSplit { sizes = new[] { 4, 3 }, corners = Enumerable.Range(0, 7).ToArray(), polygons = new[] { 0, 1 } } };

                FbxPolygonSplitFile.ApplyCleanup(path, new Dictionary<string, FbxCleanupPlan> { ["PartMesh"] = plan });

                byte[] file = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(Enumerable.Range(0, 7), ReadArray(file, null, "Edges", 4, BitConverter.ToInt32), "the triangle's entry for side 1-2 stays on the triangle");
                CollectionAssert.AreEqual(Enumerable.Range(10, 7), ReadArray(file, null, "Smoothing", 4, BitConverter.ToInt32));
            }
            finally { File.Delete(path); }
        }

        static byte[] RepeatedEdgeDocument()
        {
            var smoothing = new Record("LayerElementSmoothing", new[] { Int(0) },
                new Record("Version", new[] { Int(102) }),
                new Record("Name", new[] { Text("") }),
                new Record("MappingInformationType", new[] { Text("ByEdge") }),
                new Record("ReferenceInformationType", new[] { Text("Direct") }),
                new Record("Smoothing", new[] { ArrayOf('i', 4, Enumerable.Range(10, 7).SelectMany(BitConverter.GetBytes)) }));
            var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                new Record("Vertices", new[] { ArrayOf('d', 8, new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 2, 0, 0 }.SelectMany(BitConverter.GetBytes)) }),
                new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, 2, ~3, 2, 1, ~4 }.SelectMany(BitConverter.GetBytes)) }),
                new Record("Edges", new[] { ArrayOf('i', 4, Enumerable.Range(0, 7).SelectMany(BitConverter.GetBytes)) }),
                smoothing);
            return Binary(geometry);
        }

        static byte[] FalseSeamDocument(int secondSideSmoothing, float[] cornerUvs = null, int[] pointIds = null, byte[] edgeVisibility = null)
        {
            var smoothing = new Record("LayerElementSmoothing", new[] { Int(0) },
                new Record("Version", new[] { Int(102) }),
                new Record("Name", new[] { Text("") }),
                new Record("MappingInformationType", new[] { Text("ByEdge") }),
                new Record("ReferenceInformationType", new[] { Text("Direct") }),
                new Record("Smoothing", new[] { ArrayOf('i', 4, new[] { 1, 1, 0, secondSideSmoothing, 1, 1 }.SelectMany(BitConverter.GetBytes)) }));
            var geometry = new Record("Geometry", new[] { Long(1), Text("PartMesh\0\u0001Geometry"), Text("Mesh") },
                new Record("Vertices", new[] { ArrayOf('d', 8, new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 0, 0, 1, 1, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes)) }),
                new Record("PolygonVertexIndex", new[] { ArrayOf('i', 4, new[] { 0, 1, ~2, 3, 4, ~5 }.SelectMany(BitConverter.GetBytes)) }),
                new Record("Edges", new[] { ArrayOf('i', 4, Enumerable.Range(0, 6).SelectMany(BitConverter.GetBytes)) }),
                smoothing);
            if (cornerUvs != null)
                geometry.children = geometry.children.Append(new Record("LayerElementUV", new[] { Int(0) },
                    new Record("Version", new[] { Int(101) }),
                    new Record("Name", new[] { Text("UVChannel_1") }),
                    new Record("MappingInformationType", new[] { Text("ByPolygonVertex") }),
                    new Record("ReferenceInformationType", new[] { Text("Direct") }),
                    new Record("UV", new[] { ArrayOf('f', 4, cornerUvs.SelectMany(BitConverter.GetBytes)) }))).ToArray();
            if (edgeVisibility != null)
                geometry.children = geometry.children.Append(new Record("LayerElementVisibility", new[] { Int(0) },
                    new Record("Version", new[] { Int(101) }),
                    new Record("Name", new[] { Text("") }),
                    new Record("MappingInformationType", new[] { Text("ByEdge") }),
                    new Record("ReferenceInformationType", new[] { Text("Direct") }),
                    new Record("Visibility", new[] { ArrayOf('b', 1, edgeVisibility) }))).ToArray();
            if (pointIds != null)
                geometry.children = geometry.children.Append(new Record("LayerElementUserData", new[] { Int(0) },
                    new Record("Version", new[] { Int(100) }),
                    new Record("Name", new[] { Text("Ids") }),
                    new Record("MappingInformationType", new[] { Text("ByControlPoint") }),
                    new Record("ReferenceInformationType", new[] { Text("Direct") }),
                    new Record("UserData", new[] { ArrayOf('i', 4, pointIds.SelectMany(BitConverter.GetBytes)) }))).ToArray();
            return Binary(geometry);
        }

        static byte[] Binary(params Record[] geometry) => Binary(geometry, Array.Empty<Record>());

        static byte[] Binary(Record[] objects, Record[] connections)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\x1a\0")); writer.Write(7400);
            Write(writer, new Record("Objects", new byte[0][], objects));
            Write(writer, new Record("Connections", new byte[0][], connections));
            writer.Write(new byte[13]); writer.Write(Encoding.ASCII.GetBytes("footer"));
            return stream.ToArray();
        }

        static void Write(BinaryWriter writer, Record record)
        {
            long start = writer.BaseStream.Position;
            byte[] name = Encoding.ASCII.GetBytes(record.name);
            writer.Write(0u); writer.Write((uint)record.properties.Length); writer.Write((uint)record.properties.Sum(p => p.Length));
            writer.Write((byte)name.Length); writer.Write(name);
            foreach (var property in record.properties) writer.Write(property);
            foreach (var child in record.children) Write(writer, child);
            if (record.children.Length > 0) writer.Write(new byte[13]);
            long end = writer.BaseStream.Position;
            writer.BaseStream.Position = start; writer.Write((uint)end); writer.BaseStream.Position = end;
        }

        static byte[] Int(int value) => new[] { (byte)'I' }.Concat(BitConverter.GetBytes(value)).ToArray();
        static byte[] Long(long value) => new[] { (byte)'L' }.Concat(BitConverter.GetBytes(value)).ToArray();
        static byte[] Text(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            return new[] { (byte)'S' }.Concat(BitConverter.GetBytes(bytes.Length)).Concat(bytes).ToArray();
        }
        static byte[] ArrayOf(char type, int size, IEnumerable<byte> values)
        {
            byte[] data = values.ToArray();
            return new[] { (byte)type }.Concat(BitConverter.GetBytes(data.Length / size)).Concat(BitConverter.GetBytes(0))
                .Concat(BitConverter.GetBytes(data.Length)).Concat(data).ToArray();
        }
    }
}

namespace SashaRX.UnityMeshLab.Tests
{
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    /// <summary>Which corners get a control point of their own for a nearby lightmap seam.</summary>
    public class FbxUvPointIdentityTests
    {
        [Test]
        public void ACornerOfADiscardedPolygonGetsNoPointOfItsOwn()
        {
            // Point 0 is used by three corners with three nearby UV values; the corners of the
            // last two belong to polygons Unity's import discards.
            var corners = new[] { 0, 1, 2, 0, 3, 4, 0, 5, 6 };
            (double, double, double, double) Signature(int c) => c == 3 ? (0, 0, .001, 0) : c == 6 ? (0, 0, 0, .001) : (0, 0, 0, 0);
            var discarded = new[] { false, false, false, true, true, true, true, true, true };

            var all = FbxSourceDocument.PointUvGroups(corners, Signature);
            Assert.AreEqual(3, all[0].Count);
            var plan = FbxSourceDocument.SplitUvPointIdentities(7, corners, new HashSet<int> { 0 }, Signature);
            Assert.AreEqual(9, plan.sources.Length, "without the mask each value gets a point");

            var kept = FbxSourceDocument.PointUvGroups(corners, Signature, discarded);
            Assert.AreEqual(1, kept[0].Count, "the discarded corners' values make no seam");
            plan = FbxSourceDocument.SplitUvPointIdentities(7, corners, new HashSet<int> { 0 }, Signature, discarded);
            Assert.AreEqual(7, plan.sources.Length);
            CollectionAssert.AreEqual(corners, plan.corners);
        }
    }
#endif
}
