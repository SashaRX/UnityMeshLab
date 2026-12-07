using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Rooms given by a box (ProbeGeometrySnapshot.AssignAreas): the geometry under no room is filed under the box it stands in,
    // triangle by triangle.
    public class ProbeBoxRoomAreasTests
    {
        // A floor 20 m along x, two triangles a metre wide each 10 m long: one in each half.
        static ProbeGeometrySnapshot Floor(string area = null, bool architecture = true, bool moves = false)
        {
            var snapshot = new ProbeGeometrySnapshot();
            var vertices = new[]
            {
                new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector3(10f, 0f, 0f),
                new Vector3(10f, 0f, 0f), new Vector3(10f, 0f, 1f), new Vector3(20f, 0f, 0f),
            };
            int mesh = snapshot.AddMesh(vertices, new[] { new[] { 0, 1, 2, 3, 4, 5 } });
            snapshot.AddInstance(mesh, Matrix4x4.identity, new[] { new ProbeGeometrySource
            {
                path = "Floor", area = area, architecture = architecture, moves = moves,
                kind = architecture ? ProbeGeometryClass.Architecture : ProbeGeometryClass.Furniture,
            } });
            return snapshot;
        }

        static readonly List<(string room, Bounds box)> TwoRooms = new List<(string room, Bounds box)>
        {
            ("Found room 1", new Bounds(new Vector3(4f, 1.5f, 0f), new Vector3(10f, 3.2f, 4f))),
            ("Found room 2", new Bounds(new Vector3(16f, 1.5f, 0f), new Vector3(10f, 3.2f, 4f))),
        };

        static string[] Areas(ProbeGeometrySnapshot snapshot) =>
            snapshot.BuildTriangles(CancellationToken.None).Select(triangle => snapshot.Sources[triangle.source].area).ToArray();

        [Test]
        public void EachTriangleGoesToTheBoxItsMiddleIsIn()
        {
            var snapshot = Floor();
            snapshot.AssignAreas(TwoRooms);
            CollectionAssert.AreEqual(new[] { "Found room 1", "Found room 2" }, Areas(snapshot));
        }

        [Test]
        public void GeometryOfANamedRoomKeepsItsRoom()
        {
            var snapshot = Floor("Area_Kitchen");
            snapshot.AssignAreas(TwoRooms);
            CollectionAssert.AreEqual(new[] { "Area_Kitchen", "Area_Kitchen" }, Areas(snapshot));
        }

        [Test]
        public void OutsideEveryBoxStaysUnderNoRoom()
        {
            var snapshot = Floor();
            snapshot.AssignAreas(new List<(string room, Bounds box)> { TwoRooms[0] });
            CollectionAssert.AreEqual(new[] { "Found room 1", null }, Areas(snapshot));
        }

        [Test]
        public void ALargeStaticPieceTheRulesDidNotNameIsTheFoundRoomsShell()
        {
            var snapshot = Floor(architecture: false);
            snapshot.AssignAreas(TwoRooms);
            var triangles = snapshot.BuildTriangles(CancellationToken.None);
            Assert.IsTrue(triangles.All(triangle => triangle.architecture));
            Assert.IsTrue(triangles.All(triangle => snapshot.Sources[triangle.source].kind == ProbeGeometryClass.Architecture));
        }

        [Test]
        public void AMovingPieceStaysFurniture()
        {
            var snapshot = Floor(architecture: false, moves: true);
            snapshot.AssignAreas(TwoRooms);
            var triangles = snapshot.BuildTriangles(CancellationToken.None);
            Assert.IsTrue(triangles.All(triangle => !triangle.architecture));
            CollectionAssert.AreEqual(new[] { "Found room 1", "Found room 2" }, triangles.Select(triangle => snapshot.Sources[triangle.source].area).ToArray());
        }

        [Test]
        public void NoBoxesChangeNothing()
        {
            var snapshot = Floor();
            int sources = snapshot.Sources.Count;
            snapshot.AssignAreas(null);
            Assert.AreEqual(sources, snapshot.Sources.Count);
            CollectionAssert.AreEqual(new string[] { null, null }, Areas(snapshot));
        }
    }
}
