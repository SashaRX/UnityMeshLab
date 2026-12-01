using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakedCheckTests
    {
        private static readonly Vector3[] Positions =
        {
            new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f), new Vector3(1f, 1f, 1f),
        };

        // Two tetrahedra sharing the face 1-2-3: probe 0 and probe 4 are not neighbours.
        private static void TwoTetrahedra(Vector3[] positions, out int[] indices, out Vector3[] outPositions)
        {
            indices = new[] { 0, 1, 2, 3, 1, 2, 3, 4 };
            outPositions = positions;
        }

        private static SphericalHarmonicsL2 Lit(float value)
        {
            var sh = new SphericalHarmonicsL2();
            for (int channel = 0; channel < 3; channel++)
                sh[channel, 0] = value;
            return sh;
        }

        [Test]
        public void EvenlyLitProbesHaveNoFindings()
        {
            var findings = BakedProbeCheck.Run(Positions, Positions.Select(_ => Lit(1f)).ToArray(), TwoTetrahedra);

            Assert.That(findings, Is.Empty);
        }

        [Test]
        public void BlackProbeIsFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[4] = Lit(0f);

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);

            Assert.That(findings.Select(finding => finding.index), Is.EqualTo(new[] { 4 }));
            Assert.That(findings[0].kind, Is.EqualTo(BakedProbeCheck.Darkness.Zero));
            Assert.That(findings[0].reason, Does.StartWith("exactly 0 0 0"));
        }

        [Test]
        public void ProbeFarDarkerThanItsNeighboursIsFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.05f);

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);

            Assert.That(findings.Select(finding => finding.index), Is.EqualTo(new[] { 0 }));
            Assert.That(findings[0].neighbours, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(findings[0].reason, Does.Contain("20 times darker"));
        }

        [Test]
        public void ProbeALittleDarkerIsNotFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.5f);

            Assert.That(BakedProbeCheck.Run(Positions, baked, TwoTetrahedra), Is.Empty);
        }

        [Test]
        public void MeasuredOnceJudgedAtAnotherThreshold()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.5f);
            var measured = BakedProbeCheck.Measure(Positions, baked, TwoTetrahedra);

            Assert.That(measured.Count, Is.EqualTo(Positions.Length));
            Assert.That(measured.All(probe => probe.reason == null));
            Assert.That(BakedProbeCheck.Judge(measured), Is.Empty);
            var twice = BakedProbeCheck.Judge(measured, darkRatio: .6f);
            Assert.That(twice.Select(finding => finding.index), Is.EqualTo(new[] { 0 }));
            Assert.That(twice[0].reason, Does.Contain("2 times darker"));
            Assert.That(measured[0].reason, Is.Null, "judging leaves the measured probes alone");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FindingIsFiledUnderTheSmallestRoomAroundIt(bool innerFirst)
        {
            var baked = Positions.Select(_ => Lit(0f)).ToArray();
            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);
            var hall = new BakedProbeCheck.Room(11, "Room");
            var closet = new BakedProbeCheck.Room(12, "Room");
            var zones = new[]
            {
                (hall, new Bounds(new Vector3(.5f, .5f, .5f), new Vector3(3f, 3f, 3f))),
                (closet, new Bounds(Vector3.zero, new Vector3(.4f, .4f, .4f))),
            };

            BakedProbeCheck.MapToZones(findings, innerFirst ? zones.Reverse().ToArray() : zones);
            var rooms = BakedProbeCheck.ByZone(findings);
            Assert.That(rooms.Select(row => (row.room.id, row.count)), Is.EqualTo(new[] { (hall.id, 4), (closet.id, 1) }));
            Assert.That(BakedProbeCheck.ShownDark(findings, closet.id, null).Select(f => f.index), Is.EqualTo(new[] { 0 }));

            BakedProbeCheck.MapToZones(findings, System.Array.Empty<(BakedProbeCheck.Room, Bounds)>());
            Assert.That(findings.All(f => f.room.id == BakedProbeCheck.Room.Outside.id));
        }

        [TestCase(false, "B", TestName = "RepeatedRoomAndParentNamesInOneScene")]
        [TestCase(false, "A", TestName = "IdenticalHierarchyPathsInOneScene")]
        [TestCase(true, "A", TestName = "IdenticalPathsInTwoScenesWithTheSameName")]
        public void RoomCountsAndVisibleProbesFollowTheTransform(bool separateScene, string secondRoot)
        {
            var firstScene = EditorSceneManager.NewPreviewScene();
            Scene secondScene = default;
            try
            {
                firstScene.name = "Probe test";
                if (separateScene)
                {
                    secondScene = EditorSceneManager.NewPreviewScene();
                    secondScene.name = firstScene.name;
                    Assert.That(secondScene.name, Is.EqualTo(firstScene.name));
                    Assert.That(secondScene, Is.Not.EqualTo(firstScene));
                }
                var a = RoomTransform(firstScene, "A");
                var b = RoomTransform(separateScene ? secondScene : firstScene, secondRoot);
                var boxes = BakedProbeCheck.IdentifyRooms(new[]
                {
                    (a, new Bounds(Vector3.zero, Vector3.one * 4f)),
                    (b, new Bounds(Vector3.right * 10f, Vector3.one * 4f)),
                });
                var positions = new[] { Vector3.zero, Vector3.right, Vector3.right * 10f + Vector3.up, Vector3.forward * 30f, Vector3.up * 12f };
                var baked = new[] { Lit(0f), Lit(1e-4f), Lit(0f), Lit(0f), Lit(1f) };
                var measured = BakedProbeCheck.Measure(positions, baked, TwoTetrahedra);
                BakedProbeCheck.MapToZones(measured, boxes);
                var findings = BakedProbeCheck.Judge(measured);
                var rooms = BakedProbeCheck.ByZone(findings);
                int outside = BakedProbeCheck.Room.Outside.id;
                Assert.That(rooms.Select(row => (row.room.id, row.count)), Is.EquivalentTo(new[] { (a.GetInstanceID(), 2), (b.GetInstanceID(), 1), (outside, 1) }));
                Assert.That(rooms.Select(row => row.room.label).Distinct().Count(), Is.EqualTo(3));

                int[] Visible(int? id, BakedProbeCheck.Darkness? kind = null) =>
                    BakedProbeCheck.ShownDark(findings, id, kind).Select(f => f.index).ToArray();
                Assert.That(Visible(a.GetInstanceID()), Is.EqualTo(new[] { 0, 1 }));
                Assert.That(Visible(b.GetInstanceID()), Is.EqualTo(new[] { 2 }));
                Assert.That(Visible(outside), Is.EqualTo(new[] { 3 }));
                Assert.That(Visible(null), Is.EqualTo(new[] { 0, 1, 2, 3 }));
                Assert.That(Visible(a.GetInstanceID(), BakedProbeCheck.Darkness.Black), Is.EqualTo(new[] { 1 }));
            }
            finally
            {
                if (secondScene.IsValid()) EditorSceneManager.ClosePreviewScene(secondScene);
                EditorSceneManager.ClosePreviewScene(firstScene);
            }
        }

        private static Transform RoomTransform(Scene scene, string root)
        {
            Transform parent = null;
            foreach (string name in new[] { root, "Building", "Area_0_0" })
            {
                var node = new GameObject(name);
                SceneManager.MoveGameObjectToScene(node, scene);
                node.transform.SetParent(parent, false);
                parent = node.transform;
            }
            return parent;
        }

        [Test]
        public void RoomWithTheOutsideLabelDoesNotSelectOutsideProbes()
        {
            var outside = BakedProbeCheck.Room.Outside;
            var room = new BakedProbeCheck.Room(42, outside.label);
            var findings = new[] { new BakedProbeCheck.Finding { room = room }, new BakedProbeCheck.Finding() };
            Assert.That(BakedProbeCheck.ByZone(findings).Count, Is.EqualTo(2));
            Assert.That(BakedProbeCheck.ShownDark(findings, room.id, null), Is.EqualTo(findings.Take(1)));
            Assert.That(BakedProbeCheck.ShownDark(findings, outside.id, null), Is.EqualTo(findings.Skip(1)));
        }

        [Test]
        public void ExactlyZeroIsToldFromBlackAndFromDarker()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.05f);
            baked[3] = Lit(1e-4f);
            baked[4] = new SphericalHarmonicsL2();

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra).ToDictionary(finding => finding.index);

            Assert.That(findings.Keys, Is.EquivalentTo(new[] { 0, 3, 4 }));
            Assert.That(findings[4].kind, Is.EqualTo(BakedProbeCheck.Darkness.Zero));
            Assert.That(findings[3].kind, Is.EqualTo(BakedProbeCheck.Darkness.Black));
            Assert.That(findings[0].kind, Is.EqualTo(BakedProbeCheck.Darkness.Darker));
            // A probe lit from one side only is not zero, however dark on average.
            var oneSide = new SphericalHarmonicsL2();
            oneSide[0, 1] = .5f;
            Assert.That(BakedProbeCheck.IsZero(oneSide), Is.False);
        }
    }
}
