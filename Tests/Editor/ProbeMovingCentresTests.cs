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

        [TestCase(2f, false)]
        [TestCase(10f, false)]
        [TestCase(2f, true)]
        [TestCase(10f, true)]
        public void AnExcludedChildDoesNotMoveOrSuppressItsOwnersProbe(float excludedX, bool excludeSubtree)
        {
            var owner = Marked("ExcludedChildOwner_Test", null);
            var kept = Cube("Kept", owner, Vector3.zero, Vector3.one);
            var excluded = Cube("Excluded", owner, new Vector3(excludedX, 0f, 0f), Vector3.one);
            var excludedRoot = excludeSubtree ? ParentOf(excluded, owner) : excluded;
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(excludedRoot);
            var rules = CentreRules().WithAreas(areas);
            var skipped = new List<string>();

            var centres = FindCentres(rules, skipped);

            Assert.AreEqual(1, centres.Count, string.Join("; ", skipped));
            Assert.AreEqual(owner.name, centres[0].name);
            Assert.AreEqual(0f, (centres[0].position - kept.position).magnitude, 1e-3f,
                "an excluded child must neither shift the centre nor make the owner exceed MaxSize");
            Assert.IsFalse(skipped.Any(why => why.StartsWith(owner.name)), string.Join("; ", skipped));
            // A centre is intentionally inside the remaining moving body, even though it has a collider.
            Physics.SyncTransforms();
            Assert.AreEqual(centres[0].position, kept.GetComponent<BoxCollider>().ClosestPoint(centres[0].position));
            var candidate = ProbeMovingCentres.Candidate(centres[0], "Area_A");
            Assert.AreEqual(ProbeCandidatePurpose.MovingCentre, candidate.purpose);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, candidate.status);
            Assert.AreEqual(centres[0].position, candidate.position);
            Assert.AreEqual(candidate.position, candidate.found);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnIgnoredNamespaceOnAChildDoesNotEnlargeItsOwnersBounds(bool ignoreSubtree)
        {
            var owner = Marked("IgnoredChildOwner_Test", null);
            var kept = Cube("Kept", owner, Vector3.zero, Vector3.one);
            var ignored = Cube("Tooling", owner, new Vector3(10f, 0f, 0f), Vector3.one);
            var ignoredRoot = ignoreSubtree ? ParentOf(ignored, owner) : ignored;
            // Reuse a runtime test component: Unity cannot add a MonoBehaviour from the Editor tests' assembly.
            ignoredRoot.gameObject.AddComponent<PrepareTestSurface>();
            var rules = CentreRules();
            rules.ignoredNamespaces = new List<string> { typeof(PrepareTestSurface).Namespace };

            var centres = FindCentres(rules);

            Assert.AreEqual(1, centres.Count);
            Assert.AreEqual(owner.name, centres[0].name);
            Assert.AreEqual(0f, (centres[0].position - kept.position).magnitude, 1e-3f);
        }

        [Test]
        public void AnOwnerWithAllItsRenderersExcludedHasNoProbeOrOversizeDiagnostic()
        {
            var owner = Marked("AllExcludedOwner_Test", null);
            var first = Cube("A", owner, Vector3.zero, Vector3.one);
            var subtree = ParentOf(first, owner);
            Cube("B", subtree, new Vector3(10f, 0f, 0f), Vector3.one);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(subtree);
            var skipped = new List<string>();

            Assert.IsEmpty(FindCentres(CentreRules().WithAreas(areas), skipped));
            Assert.IsFalse(skipped.Any(why => why.StartsWith(owner.name)), string.Join("; ", skipped));
        }

        [Test]
        public void ExcludingAnOwnerAlsoExcludesItsNestedMovingObjects()
        {
            var owner = Marked("ExcludedOwner_Test", null);
            Cube("Body", owner, Vector3.zero, Vector3.one);
            var nested = Marked("ExcludedNested_Test", owner);
            Cube("Pane", nested, new Vector3(3f, 0f, 0f), Vector3.one);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(owner);

            Assert.IsEmpty(FindCentres(CentreRules().WithAreas(areas)));
        }

        [Test]
        public void AChildExcludedFromANestedMovingObjectDoesNotAffectEitherOwner()
        {
            var door = Marked("FilteredDoor_Test", null);
            var leaf = Cube("Leaf", door, Vector3.zero, Vector3.one);
            var pane = Marked("FilteredPane_Test", door);
            var glass = Cube("Glass", pane, new Vector3(3f, 0f, 0f), Vector3.one);
            var excluded = Cube("ExcludedPanePart", pane, new Vector3(13f, 0f, 0f), Vector3.one);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(excluded);

            var centres = FindCentres(CentreRules().WithAreas(areas));

            Assert.AreEqual(2, centres.Count);
            Assert.AreEqual(0f, (centres.Single(centre => centre.name == door.name).position - leaf.position).magnitude, 1e-3f);
            Assert.AreEqual(0f, (centres.Single(centre => centre.name == pane.name).position - glass.position).magnitude, 1e-3f);
        }

        [Test]
        public void TheReferenceRootAndItsNestedMovingObjectsHaveNoProbes()
        {
            var reference = Marked("MovingReferenceRoot_Test", null);
            Cube("ReferenceBody", reference, Vector3.zero, Vector3.one);
            var nested = Marked("NestedReference_Test", reference);
            Cube("ReferenceChild", nested, new Vector3(3f, 0f, 0f), Vector3.one);
            var rules = CentreRules();
            rules.referenceRoot = reference.name;

            Assert.IsEmpty(FindCentres(rules));
        }

        [Test]
        public void AnExcludedBoxStillRejectsTheFilteredCentre()
        {
            var owner = Marked("BoxExcludedOwner_Test", null);
            var kept = Cube("Kept", owner, Vector3.zero, Vector3.one);
            var excluded = Cube("Excluded", owner, new Vector3(2f, 0f, 0f), Vector3.one);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(excluded);
            areas.ExcludedBoxes.Add(new Bounds(kept.position, Vector3.one * .5f));

            Assert.IsEmpty(FindCentres(CentreRules().WithAreas(areas)),
                "spatial exclusions still apply after the centre is computed from eligible renderers");
        }

        [Test]
        public void TheOpenSpacesMovingCentresAreReplacedByItsNextResultAndTheRoomsStay()
        {
            var draft = Track(ProbeDraft.Create(SceneManager.GetActiveScene().path));
            var inRoom = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(1f, 1f, 1f), name = "Door" }, "Area_A");
            var neighbour = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(21f, 1f, 1f), name = "Pane" }, "Area_B");
            var street = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(9f, 1f, 9f), name = "Kiosk" }, null);
            draft.TakeResult(new[] { inRoom, neighbour });
            draft.TakeResult(new[] { street }, openSpace: true);
            Assert.AreEqual(3, draft.probes.Count);
            Assert.IsTrue(ProbeDraft.OfOpenSpace(street.purpose, street.zone));
            Assert.IsFalse(ProbeDraft.OfOpenSpace(inRoom.purpose, inRoom.zone));
            Assert.AreEqual(ProbeRole.Moving, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.MovingCentre));

            var moved = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(12f, 1f, 9f), name = "Kiosk" }, null);
            draft.TakeResult(new[] { moved }, openSpace: true);
            CollectionAssert.AreEquivalent(new[] { inRoom.position, neighbour.position, moved.position }, draft.probes.Select(probe => probe.position));

            // Recalculating one room likewise keeps both the street's centre and the neighbouring room's.
            var movedDoor = ProbeMovingCentres.Candidate(new ProbeMovingCentre { position = new Vector3(2f, 1f, 1f), name = "Door" }, "Area_A");
            var roomBox = new Bounds(new Vector3(2f, 2f, 2f), new Vector3(4f, 4f, 4f));
            draft.TakeResult(new[] { movedDoor }, rooms: new[] { (room: "Area_A", box: roomBox) });
            CollectionAssert.AreEquivalent(new[] { movedDoor.position, neighbour.position, moved.position }, draft.probes.Select(probe => probe.position));
        }

        private static ProbeSceneRules CentreRules() =>
            new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };

        private static List<ProbeMovingCentre> FindCentres(ProbeSceneRules rules, List<string> skipped = null) =>
            ProbeMovingCentres.Find(SceneManager.GetActiveScene(), rules, .35f, skipped)
                .Where(centre => (centre.position - Origin).magnitude < 100f).ToList();

        private static Transform ParentOf(Transform child, Transform owner)
        {
            var parent = new GameObject("FilteredSubtree").transform;
            parent.SetParent(owner, false);
            child.SetParent(parent, true);
            return parent;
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
