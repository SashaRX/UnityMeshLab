using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // A moving object's probe: the centre of its renderers not baked into the lightmaps, one per object (an AudioSource stands in
    // for the project's marking component: one in an Editor folder cannot be added), far from the origin
    // in whatever scene is open.
    public sealed class ProbeMovingCentresTests
    {
        private static readonly Vector3 Origin = new Vector3(-6000f, 6000f, -6000f);
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void AnOwnerDeletedAfterFilingItsPartIsNotDereferenced()
        {
            var first = Marked("Gone_Test", null);
            Cube("Body", first, new Vector3(0f, 1f, 0f), Vector3.one);
            var second = Marked("Kept_Test", null);
            Cube("Body", second, new Vector3(4f, 1f, 0f), Vector3.one);
            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            var centres = new List<ProbeMovingCentre>();
            int filed = 0;
            using (var steps = ProbeMovingCentres.FindSteps(SceneManager.GetActiveScene(), rules, .35f, null, () => true, centres))
                while (steps.MoveNext())
                    if (steps.Current == .8f && ++filed == 2)
                        Object.DestroyImmediate(first.gameObject);
            Assert.GreaterOrEqual(filed, 2, "the first owner was filed before the second owner's slice");
            Assert.IsFalse(centres.Any(centre => centre.name == "Gone_Test"));
            Assert.IsTrue(centres.Any(centre => centre.name == "Kept_Test"));
        }

        [Test]
        public void ACentreServesOnlyThePointsOfItsOwnObject()
        {
            var centre = new ProbeMovingCentre { position = Origin, name = "Door_Test", box = new Bounds(Origin, new Vector3(1f, 2f, .1f)) };
            Assert.IsTrue(ProbeMovingCentres.Serves(centre, Origin + new Vector3(.4f, .5f, 0f)));
            Assert.IsFalse(ProbeMovingCentres.Serves(centre, Origin + new Vector3(0f, 0f, .25f)), "a prop behind the wall the door is in, near its centre");
            centre.side = true;
            Assert.IsFalse(ProbeMovingCentres.Serves(centre, Origin));
        }

        [Test]
        public void ACentreMovedByHandIsNoLongerInItsObjectOnPurpose()
        {
            var candidate = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = Origin, name = "Door_Test" }, null);
            var probe = new ProbeDraftEntry
            {
                position = candidate.position, generatedAt = candidate.position, purpose = candidate.purpose,
                origin = ProbeDraftOrigin.Generated, reason = candidate.reason,
            };
            Assert.IsTrue(ProbeMovingCentres.IsCentre(probe));
            probe.position += Vector3.right;
            probe.origin = ProbeDraftOrigin.Moved;
            Assert.IsFalse(ProbeMovingCentres.IsCentre(probe), "where it stands now is checked as any probe's place");
        }

        [Test]
        public void AMarkedObjectGetsOneProbeAtTheCentreOfItsMovingRenderers()
        {
            // A door: its leaf moves, its frame is baked into the lightmaps; a pane in the leaf is a moving object of its own.
            var door = Marked("Door_Test", null);
            var leaf = Cube("Leaf", door, new Vector3(0f, 1.05f, 0f), new Vector3(.9f, 2.1f, .05f));
            var frame = Cube("Frame", door, new Vector3(0f, 2.2f, 0f), new Vector3(1.2f, .1f, .2f));
            GameObjectUtility.SetStaticEditorFlags(frame.gameObject, StaticEditorFlags.ContributeGI);
            var pane = Marked("Pane_Test", door);
            Cube("Glass", pane, new Vector3(0f, 1.5f, .5f), new Vector3(.5f, .5f, .01f));
            // Baked through and through: lit by the lightmaps, no probe.
            var still = Marked("Still_Test", null);
            var stillCube = Cube("Body", still, new Vector3(10f, 1f, 0f), Vector3.one);
            GameObjectUtility.SetStaticEditorFlags(stillCube.gameObject, StaticEditorFlags.ContributeGI);
            // Not marked: no probe however it moves.
            Cube("Loose_Test", null, new Vector3(20f, 1f, 0f), Vector3.one);
            // A mark on the floor gets its probe over it; a holder wider than one object gets none.
            var mark = Marked("Mark_Test", null);
            Cube("Decal", mark, new Vector3(30f, 0f, 0f), new Vector3(3f, 0f, 3f));
            var holder = Marked("Holder_Test", null);
            Cube("A", holder, new Vector3(40f, 1f, 0f), Vector3.one);
            Cube("B", holder, new Vector3(50f, 1f, 0f), Vector3.one);

            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            var skipped = new List<string>();
            var centres = ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f, skipped)
                .Where(centre => (centre.position - Origin).magnitude < 100f).ToList();

            Assert.AreEqual(3, centres.Count, string.Join(", ", centres.Select(centre => centre.name)));
            var doorCentre = centres.Single(centre => centre.name == "Door_Test");
            Assert.AreEqual(0f, (doorCentre.position - leaf.position).magnitude, 1e-3f, "the leaf's centre, not the baked frame's or the pane's");
            Assert.AreEqual(0f, (centres.Single(centre => centre.name == "Pane_Test").position - (Origin + new Vector3(0f, 1.5f, .5f))).magnitude, 1e-3f);
            var markCentre = centres.Single(centre => centre.name == "Mark_Test").position;
            Assert.AreEqual(Origin.y + ProbeMovingCentres.FlatLift, markCentre.y, .01f);
            Assert.IsTrue(skipped.Any(why => why.StartsWith("Holder_Test")), string.Join("; ", skipped));

            // The type by its full name too; no names, no probes.
            rules.centreComponents = new List<string> { typeof(AudioSource).FullName };
            Assert.AreEqual(3, ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f).Count(centre => (centre.position - Origin).magnitude < 100f));
            Assert.IsEmpty(ProbeMovingCentres.Find(SceneManager.GetActiveScene(), new ProbeSceneRules(), .35f));
        }

        // Which object moves, by the names as they are typed in the settings: a built-in component counts as one of the
        // project's own does, and what lies under such an object is part of it.
        [Test]
        public void AnObjectIsPartOfTheMovingOneAboveIt()
        {
            var door = Marked("Door_Parts_Test", null);
            var handle = Cube("Handle", new GameObject("Holder").transform, Vector3.zero, Vector3.one);
            handle.parent.SetParent(door, false);
            var loose = Cube("Loose_Parts_Test", null, Vector3.zero, Vector3.one);

            var movers = new ProbeCentreObjects(new ProbeSceneRules { centreComponents = new List<string> { " ", null, " " + nameof(AudioSource) + " " } });
            Assert.IsTrue(movers.Any);
            Assert.IsTrue(movers.IsOne(door.gameObject));
            Assert.IsFalse(movers.IsOne(handle.gameObject));
            Assert.IsTrue(movers.IsPart(handle));
            Assert.IsTrue(movers.IsPart(door));
            Assert.IsFalse(movers.IsPart(loose));

            var none = new ProbeCentreObjects(new ProbeSceneRules { centreComponents = new List<string> { "" } });
            Assert.IsFalse(none.Any);
            Assert.IsFalse(none.IsPart(handle));
        }

        // Level_Plan's cars: each window a breakable network object of its own (Taz2109_Glass_A..G under one holder, another
        // car's under its doors), each window's centre a probe inside the cabin, and the check's pairs round the car against
        // their light through its body: clumps of 13-17. A model's moving parts are one object, one probe; doors along a
        // corridor are not one model.
        [Test]
        public void TheMovingPartsOfOneModelAreOneObjectWithOneProbe()
        {
            var windows = Track(new GameObject("Cars_Windows_Test")).transform;
            var car = new GameObject("Car_Test").transform;
            car.SetParent(windows, false);
            Transform Glass(string door, Vector3 at, Vector3 size)
            {
                var holder = new GameObject(door).transform;
                holder.SetParent(car, false);
                var glass = Marked(door + "_Window", holder);
                Cube("Pane", glass, at, size);
                return glass;
            }
            Glass("Door_LeftForward", new Vector3(100f, 1.2f, -.8f), new Vector3(.9f, .5f, .02f));
            Glass("Door_LeftBack", new Vector3(101.1f, 1.2f, -.8f), new Vector3(.9f, .5f, .02f));
            Glass("Door_RightForward", new Vector3(100f, 1.2f, .8f), new Vector3(.9f, .5f, .02f));
            Glass("Door_RightBack", new Vector3(101.1f, 1.2f, .8f), new Vector3(.9f, .5f, .02f));
            Glass("Front", new Vector3(99.3f, 1.2f, 0f), new Vector3(.02f, .5f, 1.4f));
            Glass("Back", new Vector3(101.8f, 1.2f, 0f), new Vector3(.02f, .5f, 1.4f));
            var doors = Track(new GameObject("Doors_Test")).transform;
            Cube("Leaf", Marked("Door_A_Test", doors), new Vector3(120f, 1.05f, 0f), new Vector3(.9f, 2.1f, .05f));
            Cube("Leaf", Marked("Door_B_Test", doors), new Vector3(122f, 1.05f, 0f), new Vector3(.9f, 2.1f, .05f));

            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            var skipped = new List<string>();
            var centres = ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f, skipped)
                .Where(centre => (centre.position - Origin).magnitude < 200f && centre.position.x - Origin.x > 90f).ToList();

            var cars = centres.Where(centre => centre.position.x - Origin.x < 110f).ToList();
            Assert.AreEqual(1, cars.Count, string.Join(", ", centres.Select(centre => $"{centre.name} {centre.position - Origin}")));
            Assert.AreEqual(Origin.x + 100.55f, cars[0].position.x, .01f, "the middle of the windows");
            Assert.AreEqual(Origin.z, cars[0].position.z, .01f);
            Assert.IsTrue(skipped.Any(why => why.Contains("moving parts of one object")), string.Join("; ", skipped));
            Assert.AreEqual(2, centres.Count(centre => centre.position.x - Origin.x > 110f), "two doors 2 m apart are two objects");
        }

        [Test]
        public void ALeafInTheBakeGetsAProbeAtEachSideWhereItOpensNotAtItsCentre()
        {
            // A door 1 m wide, 2 m high, 5 cm thick on a hinge at its edge, lit by the probes and in the bake, a pane in it that
            // is not: a probe at the centre would be in the leaf's shade in the bake.
            var door = Marked("HingedDoor_Test", null);
            var hinge = Hinge(door, new Vector3(-.5f, 0f, 0f));
            InTheBake(Cube("Leaf", hinge, new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, .05f)));
            Cube("Pane", hinge, new Vector3(0f, 1.5f, 0f), new Vector3(.4f, .4f, .01f));
            // A leaf that slides: no hinge, its sides straight off its middle.
            var sliding = Marked("SlidingDoor_Test", null);
            InTheBake(Cube("Slab", sliding, new Vector3(20f, 1f, 0f), new Vector3(2f, 2f, .1f)));
            // A hinged leaf with a wall on one side: that side comes in towards the leaf, out of the wall.
            var walled = Marked("WalledDoor_Test", null);
            InTheBake(Cube("Leaf", Hinge(walled, new Vector3(39.5f, 0f, 0f)), new Vector3(40f, 1f, 0f), new Vector3(1f, 2f, .05f)));
            Cube("Wall_Test", null, new Vector3(40f, 1f, .45f), new Vector3(3f, 3f, .3f));

            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            var skipped = new List<string>();
            var centres = ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f, skipped)
                .Where(centre => (centre.position - Origin).magnitude < 100f).ToList();

            float sweep = ProbeMovingCentres.SweepMiddle;
            void Sides(string name, params Vector3[] expected)
            {
                var found = centres.Where(centre => centre.name == name).ToList();
                Assert.IsTrue(found.All(centre => centre.side), name);
                Assert.AreEqual(expected.Length, found.Count, $"{name}: {string.Join(", ", found.Select(centre => centre.position - Origin))}");
                foreach (var at in expected)
                    Assert.IsTrue(found.Any(centre => (centre.position - Origin - at).magnitude < 1e-3f),
                        $"{name}: no probe at {at}, found {string.Join(", ", found.Select(centre => centre.position - Origin))}");
            }
            // The middle of the quarter the leaf sweeps to each side, at the height of its middle; nothing at its centre.
            Sides("HingedDoor_Test", new Vector3(-.5f + sweep, 1f, -sweep), new Vector3(-.5f + sweep, 1f, sweep));
            Assert.IsTrue(skipped.Any(why => why.StartsWith("HingedDoor_Test: the centre of its other renderers is in a leaf")), string.Join("; ", skipped));
            Sides("SlidingDoor_Test", new Vector3(20f, 1f, -ProbeMovingCentres.MaxSide), new Vector3(20f, 1f, ProbeMovingCentres.MaxSide));
            // The wall's face is .3 m off: the side steps in by .1 m till it is out of it.
            Sides("WalledDoor_Test", new Vector3(39.5f + sweep, 1f, -sweep), new Vector3(39.5f + sweep, 1f, sweep - .2f));

            var side = ProbeMovingCentres.Candidate(centres.First(centre => centre.side), null);
            Assert.AreEqual(ProbeCandidatePurpose.MovingCentre, side.purpose);
            StringAssert.StartsWith("A side of a leaf of", side.reason);

            // Out of the bake the same leaf keeps its one probe at the centre.
            var loose = Marked("LooseDoor_Test", null);
            Cube("Leaf", Hinge(loose, new Vector3(59.5f, 0f, 0f)), new Vector3(60f, 1f, 0f), new Vector3(1f, 2f, .05f));
            var looseCentres = ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f).Where(centre => centre.name == "LooseDoor_Test").ToList();
            Assert.AreEqual(1, looseCentres.Count);
            Assert.IsFalse(looseCentres[0].side);
            Assert.AreEqual(0f, (looseCentres[0].position - (Origin + new Vector3(60f, 1f, 0f))).magnitude, 1e-3f);
        }

        [Test]
        public void TheOpenSpacesMovingCentresAreReplacedByItsNextResultAndTheRoomsStay()
        {
            var draft = Track(ProbeDraft.Create(SceneManager.GetActiveScene().path));
            var inRoom = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(1f, 1f, 1f), name = "Door" }, "Area_A");
            var street = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(9f, 1f, 9f), name = "Kiosk" }, null);
            draft.TakeResult(new[] { inRoom });
            draft.TakeResult(new[] { street }, openSpace: true);
            Assert.AreEqual(2, draft.probes.Count);
            Assert.IsTrue(ProbeDraft.OfOpenSpace(street.purpose, street.zone));
            Assert.IsFalse(ProbeDraft.OfOpenSpace(inRoom.purpose, inRoom.zone));
            Assert.AreEqual(ProbeClass.Moving, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.MovingCentre));

            var moved = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(12f, 1f, 9f), name = "Kiosk" }, null);
            draft.TakeResult(new[] { moved }, openSpace: true);
            CollectionAssert.AreEquivalent(new[] { inRoom.position, moved.position }, draft.probes.Select(probe => probe.position));
        }

        private Transform Marked(string name, Transform parent)
        {
            var gameObject = new GameObject(name);
            if (parent == null)
                Track(gameObject);
            gameObject.transform.SetParent(parent, false);
            gameObject.AddComponent<AudioSource>();
            return gameObject.transform;
        }

        private static Transform Hinge(Transform parent, Vector3 at)
        {
            var hinge = new GameObject("Hinge").transform;
            hinge.SetParent(parent, false);
            hinge.position = Origin + at;
            return hinge;
        }

        // Lit by the probes and in the bake: Contribute GI, Receive GI from the probes.
        private static void InTheBake(Transform leaf)
        {
            GameObjectUtility.SetStaticEditorFlags(leaf.gameObject, StaticEditorFlags.ContributeGI);
            leaf.GetComponent<MeshRenderer>().receiveGI = ReceiveGI.LightProbes;
        }

        private Transform Cube(string name, Transform parent, Vector3 at, Vector3 size)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            if (parent == null)
                Track(cube);
            cube.name = name;
            cube.transform.SetParent(parent, false);
            cube.transform.position = Origin + at;
            cube.transform.localScale = size;
            return cube.transform;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
