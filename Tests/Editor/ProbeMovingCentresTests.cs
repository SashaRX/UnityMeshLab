using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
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
            Assert.AreEqual(ProbeRole.Moving, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.MovingCentre));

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
