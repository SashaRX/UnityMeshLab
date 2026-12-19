using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute; EditMode runs one test at a time.
    public sealed class ProbeStructureShellTests
    {
        [Test]
        public void CalculateCapturesStaticModulesAsTheRoomShellAndKeepsPropsAsFurniture()
        {
            using (var fixture = new ProbeStructureIntegrationFixture())
            {
                var room = fixture.CreateRoom("UnruledWorkshop", Vector3.zero);
                var shell = room.transform.Find("StaticModules");
                var shellRenderers = shell.GetComponentsInChildren<MeshRenderer>();
                Assert.AreEqual(6, shellRenderers.Length, "A physical floor, roof and four walls are present.");
                var props = new GameObject("StaticProps");
                props.transform.SetParent(room.transform, false);
                var chair = Cube(props.transform, "Crate", new Vector3(.5f, .4f, .5f), new Vector3(.7f, .8f, .7f),
                    shellRenderers[0].sharedMaterial);
                // Another container of exactly the same name holds only a small exterior prop. A global-name repair
                // would incorrectly classify this mesh as architecture; the inferred shell must use exact transforms.
                var unrelated = new GameObject("StaticModules");
                SceneManager.MoveGameObjectToScene(unrelated, fixture.Scene);
                unrelated.transform.position = Vector3.right * 12f;
                var outsideProp = Cube(unrelated.transform, "ExteriorCrate", Vector3.up * .4f, new Vector3(.7f, .8f, .7f),
                    shellRenderers[0].sharedMaterial);
                Physics.SyncTransforms();
                var region = new Bounds(Vector3.right * 5f, new Vector3(24f, 10f, 10f));
                var before = ProbeSceneCapture.Capture(fixture.Scene, region, fixture.Rules);
                var shellIds = shellRenderers.Select(renderer => renderer.GetInstanceID()).ToArray();
                var oldShell = before.Sources.Where(source => shellIds.Contains(source.rendererId)).ToArray();
                Assert.AreEqual(6, oldShell.Length);
                Assert.IsTrue(oldShell.All(source => source.kind == ProbeGeometryClass.Furniture && !source.architecture),
                    "The control rules deliberately do not name StaticModules.");

                var result = fixture.StartAndFinish();
                Assert.Contains(room.transform, fixture.Scope.StructureRooms.ToList());
                Assert.Contains(shell, fixture.Scope.ShellObjects.ToList());
                Assert.IsFalse(fixture.Scope.ShellObjects.Contains(props.transform));
                Assert.IsFalse(fixture.Scope.ShellObjects.Contains(unrelated.transform));
                var rules = fixture.Rules.WithAreas(fixture.Scope).ForScene(fixture.Scene);
                var after = ProbeSceneCapture.Capture(fixture.Scene, region, rules);
                var capturedShell = after.Sources.Where(source => shellIds.Contains(source.rendererId)).ToArray();
                string roomKey = rules.KeyOf(room.transform);
                Assert.AreEqual(6, capturedShell.Length);
                Assert.IsTrue(capturedShell.All(source => source.kind == ProbeGeometryClass.Architecture
                    && source.architecture && source.area == roomKey), "The actual mesh snapshot must file the room's shell as architecture.");
                foreach (var renderer in new[] { chair, outsideProp })
                {
                    var captured = after.Sources.Where(source => source.rendererId == renderer.GetInstanceID()).ToArray();
                    Assert.IsNotEmpty(captured, "A furniture mesh must still be captured.");
                    Assert.IsTrue(captured.All(source => source.kind == ProbeGeometryClass.Furniture && !source.architecture));
                }
                var roomResult = result.RoomsHalf ?? result;
                Assert.IsTrue(roomResult.Zones.Contains(roomKey), "The actual result must name the detected room.");
                Assert.IsTrue(roomResult.Accepted.Any(probe => probe.zone == roomKey), "The shell must reach a completed room calculation.");
                Assert.IsTrue(roomResult.Layout.Points.Any(point => point.zone == roomKey && string.IsNullOrEmpty(point.name)),
                    "The room calculation must measure player use points, not merely serialize its selection.");
            }
        }

        static MeshRenderer Cube(Transform parent, string name, Vector3 position, Vector3 size, Material material)
        {
            // These objects live exclusively in the fixture's disposable scene, never in a game scene or prefab.
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(parent, false);
            cube.transform.localPosition = position;
            cube.transform.localScale = size;
            var renderer = cube.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(cube, StaticEditorFlags.ContributeGI);
            return renderer;
        }
    }
}
