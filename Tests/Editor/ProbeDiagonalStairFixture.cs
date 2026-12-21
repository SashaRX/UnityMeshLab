using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Real render meshes and colliders in an additive scene of its own, opened from a generated scene asset and closed
    // unsaved (the test runner's own scene is Untitled and unsaved, and Unity refuses NewScene(Additive) beside such a
    // scene). The shell stays on the world axes; only the flight and its cheeks turn. Rotating the whole room would let
    // ProbeVoxelGrid rotate with it and would not test a diagonal flight.
    internal sealed class ProbeDiagonalStairFixture : IDisposable
    {
        internal const string Zone = "Area_PR974_DiagonalStaircase";
        internal const int Steps = 12;
        internal const float Tread = .3f, Width = 1.8f, Slab = .3f, Landing = 1.2f;
        internal readonly Scene Scene;
        // The generated folder under Assets that holds the fixture's scene asset; removed with the fixture.
        private readonly string _folder;
        internal readonly float Yaw, Rise, LandingThickness;
        internal readonly Vector2 GridShift;
        internal readonly Quaternion Turn;
        internal readonly Vector3 Origin = new Vector3(123f, 30f, 257f);
        internal readonly Vector3 Start;
        internal readonly List<BoxCollider> Colliders = new List<BoxCollider>();
        internal readonly List<BoxCollider> Treads = new List<BoxCollider>();
        internal readonly BoxCollider UpperLanding;
        private readonly Scene _previous;
        private readonly Material _material;
        private readonly Transform _container;
        private Mesh _slabMesh;
        internal int PhysicsRays { get; private set; }
        internal float Length => Steps * Tread;
        internal float Height => Steps * Rise;
        internal Vector3 Forward => Turn * Vector3.forward;

        internal ProbeDiagonalStairFixture(float yaw, float rise, float phaseX = 0f, float phaseZ = 0f, float landingThickness = Slab)
        {
            Yaw = yaw;
            Rise = rise;
            LandingThickness = landingThickness;
            GridShift = new Vector2(phaseX, phaseZ);
            // Move the flight inside the fixed shell. Moving Origin would let AlignedGrid's room anchor follow it and
            // would not change the flight's phase against the room's voxel and structure lattices.
            Start = new Vector3(-2f + phaseX, 0f, -2f + phaseZ);
            Turn = Quaternion.Euler(0f, yaw, 0f);
            _previous = SceneManager.GetActiveScene();
            string name = "MeshLabDiagonalStair_" + Guid.NewGuid().ToString("N");
            _folder = "Assets/" + name;
            try
            {
                AssetDatabase.CreateFolder("Assets", name);
                Scene = OpenGeneratedScene(_folder + "/Stair.unity");
                SceneManager.SetActiveScene(Scene);
                var root = new GameObject(Zone);
                SceneManager.MoveGameObjectToScene(root, Scene);
                root.transform.position = Origin;
                _container = new GameObject("StaticModules").transform;
                _container.SetParent(root.transform, false);
                _material = new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_PR974_Plaster", renderQueue = 2000 };
                float roof = Height + 2.7f;
                Box("Floor", new Vector3(-4f, -.25f, -4f), new Vector3(4f, 0f, 4f));
                Box("Ceiling", new Vector3(-4.25f, roof, -4.25f), new Vector3(4.25f, roof + .25f, 4.25f));
                Box("West", new Vector3(-4.25f, 0f, -4.25f), new Vector3(-4f, roof, 4.25f));
                Box("East", new Vector3(4f, 0f, -4.25f), new Vector3(4.25f, roof, 4.25f));
                Box("South", new Vector3(-4f, 0f, -4.25f), new Vector3(4f, roof, -4f));
                Box("North", new Vector3(-4f, 0f, 4f), new Vector3(4f, roof, 4.25f));
                for (int step = 0; step < Steps; step++)
                {
                    float top = (step + 1) * Rise;
                    Treads.Add(Box($"Tread_{step:00}", new Vector3(-Width * .5f, top - Slab, step * Tread),
                        new Vector3(Width * .5f, top, (step + 1) * Tread), true));
                }
                AddSlopingSlab();
                UpperLanding = Box("UpperLandingSlab", new Vector3(-Width * .5f, Height - LandingThickness, Length),
                    new Vector3(Width * .5f, Height, Length + Landing), true);
                // Ends open into the rest of the room. Their jambs are physical corners; the upper slab has free space below.
                Box("LeftCheek", new Vector3(-Width * .5f - .2f, 0f, -Landing), new Vector3(-Width * .5f, roof, Length + Landing), true);
                Box("RightCheek", new Vector3(Width * .5f, 0f, -Landing), new Vector3(Width * .5f + .2f, roof, Length + Landing), true);
                Physics.SyncTransforms();
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                if (_previous.IsValid() && _previous.isLoaded)
                    SceneManager.SetActiveScene(_previous);
            }
        }

        // An empty scene opened beside the caller's scenes. The same helper as ProbeStructureIntegrationFixture and
        // VisibilityNavMeshTests use: only a generated asset is opened, whatever scene the test runner holds.
        private static Scene OpenGeneratedScene(string path)
        {
            var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(bool) }, null);
            Assert.IsNotNull(create, "The fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool).");
            Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }), "the fixture's scene asset was not created");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            Assert.IsTrue(scene.IsValid() && scene.isLoaded, "the fixture's scene did not open");
            Assert.AreEqual(0, scene.rootCount);
            return scene;
        }

        private BoxCollider Box(string name, Vector3 min, Vector3 max, bool flight = false)
        {
            var node = GameObject.CreatePrimitive(PrimitiveType.Cube);
            SceneManager.MoveGameObjectToScene(node, Scene);
            node.name = name;
            node.transform.SetParent(_container, false);
            node.transform.localPosition = flight ? Start + Turn * ((min + max) * .5f) : (min + max) * .5f;
            node.transform.localRotation = flight ? Turn : Quaternion.identity;
            node.transform.localScale = max - min;
            node.GetComponent<MeshRenderer>().sharedMaterial = _material;
            GameObjectUtility.SetStaticEditorFlags(node, StaticEditorFlags.ContributeGI);
            var collider = node.GetComponent<BoxCollider>();
            Colliders.Add(collider);
            return collider;
        }

        // Closed oblique prism: the treads remain horizontal, but the flight's underside is the real inclined slab. This
        // makes under-flight ray tests exercise inclined triangles as well as the horizontal inter-storey landing.
        private void AddSlopingSlab()
        {
            var vertices = new Vector3[8];
            for (int i = 0; i < vertices.Length; i++)
            {
                float along = (i & 4) == 0 ? 0f : Length;
                vertices[i] = new Vector3((i & 1) == 0 ? -Width * .5f : Width * .5f,
                    along / Length * Height - ((i & 2) == 0 ? Slab : 0f), along);
            }
            var triangles = new List<int>();
            var center = new Vector3(0f, (Height - Slab) * .5f, Length * .5f);
            foreach (var face in new[] { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 },
                         new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } })
            {
                int a = face[0], b = face[1], c = face[2], d = face[3];
                if (Vector3.Dot(Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), vertices[a] - center) < 0f)
                    (b, d) = (d, b);
                triangles.AddRange(new[] { a, b, c, a, c, d });
            }
            _slabMesh = new Mesh { name = "PR974_SlopingFlightSlab", vertices = vertices, triangles = triangles.ToArray() };
            _slabMesh.RecalculateNormals();
            _slabMesh.RecalculateBounds();
            var node = new GameObject("SlopingFlightSlab");
            node.transform.SetParent(_container, false);
            node.transform.localPosition = Start;
            node.transform.localRotation = Turn;
            node.AddComponent<MeshFilter>().sharedMesh = _slabMesh;
            node.AddComponent<MeshRenderer>().sharedMaterial = _material;
            node.AddComponent<MeshCollider>().sharedMesh = _slabMesh;
            GameObjectUtility.SetStaticEditorFlags(node, StaticEditorFlags.ContributeGI);
        }

        internal Vector3 At(float across, float y, float along) => Origin + Start + Turn * new Vector3(across, y, along);

        internal Vector3 Local(Vector3 point) => Quaternion.Inverse(Turn) * (point - Origin - Start);

        internal bool InSolid(Vector3 point)
        {
            var local = Local(point);
            float ramp = local.z / Length * Height;
            if (Mathf.Abs(local.x) < Width * .5f && local.z > 0f && local.z < Length && local.y > ramp - Slab && local.y < ramp)
                return true;
            return Colliders.Any(collider =>
            {
                var at = collider.transform.InverseTransformPoint(point) - collider.center;
                var half = collider.size * .5f;
                return Mathf.Abs(at.x) < half.x - 1e-4f && Mathf.Abs(at.y) < half.y - 1e-4f && Mathf.Abs(at.z) < half.z - 1e-4f;
            });
        }

        internal RaycastHit[] Cast(Vector3 from, Vector3 to)
        {
            PhysicsRays++;
            var delta = to - from;
            return Physics.RaycastAll(from, delta.normalized, delta.magnitude, ~0, QueryTriggerInteraction.Ignore)
                .Where(hit => hit.collider != null && hit.collider.gameObject.scene == Scene).OrderBy(hit => hit.distance).ToArray();
        }

        internal ProbeRunResult Calculate()
        {
            using (var run = new ProbeRun(Scene, new ProbeSceneRules { playerLayer = 0 }, Settings(), new[] { Zone }, Lightmapping.Tetrahedralize))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (run.Advance())
                {
                    Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "Stair run timed out: " + run.Stage);
                    Thread.Sleep(1);
                }
                Assert.IsNull(run.Error, run.Error);
                Assert.IsFalse(run.Cancelled);
                Assert.IsNotNull(run.Result);
                Assert.IsNull(run.Result.Rooms, "the fixture must stay on one grid so every query uses the complete captured geometry");
                Assert.IsNotNull(run.Result.Geometry);
                Assert.IsNotNull(run.Result.Analysis);
                Assert.Greater(run.Result.Colliders.Triangles.Length, 0, "the production run must capture real colliders");
                Assert.Greater(run.Result.Colliders.Meshes, 0, "the sloping slab must be captured as an actual mesh collider");
                Assert.IsTrue(run.Result.Candidates.Any(candidate => candidate.reason != null && candidate.reason.StartsWith(ProbeRoomStructure.Prefix,
                    StringComparison.Ordinal)), "the actual run did not use StructurePlacement");
                var direction = run.Result.Analysis.Grid.Inverse * Forward;
                Assert.Greater(Mathf.Min(Mathf.Abs(direction.x), Mathf.Abs(direction.z)), .2f,
                    "the grid aligned itself with the flight; this would no longer exercise a diagonal staircase");
                if (GridShift != Vector2.zero)
                {
                    var grid = run.Result.Analysis.Grid;
                    Assert.Less(Quaternion.Angle(grid.Rotation, Quaternion.identity), .001f,
                        "the phase cases need the fixed room axes, not a grid following the shifted flight");
                    Assert.AreEqual(Origin.x - 4.25f, grid.Anchor.x, .002f, "the room's x anchor moved with the flight");
                    Assert.AreEqual(Origin.z - 4.25f, grid.Anchor.z, .002f, "the room's z anchor moved with the flight");
                }
                return run.Result;
            }
        }

        internal static ProbeRunSettings Settings() => new ProbeRunSettings { StructurePlacement = true, LightSources = false, ProxyMaxSize = 0f };

        // Independent of the voxel/use-point lattice: three lanes, a non-half tread fraction and heights absent from UseHeights.
        internal List<Sample> Samples(bool includeMouth = false)
        {
            var result = new List<Sample>();
            foreach (float lane in new[] { -.5f, 0f, .5f })
            {
                for (int step = 0; step < Steps; step++)
                    foreach (float height in new[] { .7f, 1.35f })
                        result.Add(new Sample($"tread {step}", At(lane, (step + 1) * Rise + height, (step + .43f) * Tread), (step + 1) * Rise));
                foreach (float height in new[] { .7f, 1.35f })
                {
                    result.Add(new Sample("lower landing", At(lane, height, -.67f), 0f));
                    result.Add(new Sample("upper landing", At(lane, Height + height, Length + .61f), Height));
                }
                result.Add(new Sample("under upper slab", At(lane, .73f, Length + .61f), 0f));
                for (int step = 8; step < Steps; step++)
                    result.Add(new Sample("under flight", At(lane, .61f, (step + .43f) * Tread), 0f));
            }
            // Retain the original 99 points in their original order. These extra points straddle the real slab edge,
            // independent of the sampled outline and of any candidate positions, so a missing mouth is not hidden by a
            // good value at the centre of the landing. Both the air underneath and the upper floor remain exercised.
            if (includeMouth)
                foreach (float lane in new[] { -.5f, 0f, .5f })
                foreach (float height in new[] { .55f, 1.05f })
                {
                    result.Add(new Sample("under slab mouth", At(lane, height, Length + Landing - .27f), 0f));
                    result.Add(new Sample("outside slab mouth", At(lane, height, Length + Landing + .27f), 0f));
                    result.Add(new Sample("upper slab mouth", At(lane, Height + height, Length + Landing - .27f), Height));
                }
            return result;
        }

        internal readonly struct Sample
        {
            internal readonly string Kind;
            internal readonly Vector3 Point;
            internal readonly float Floor;
            internal Sample(string kind, Vector3 point, float floor) { Kind = kind; Point = point; Floor = floor; }
        }

        public void Dispose()
        {
            if (_previous.IsValid() && _previous.isLoaded)
                SceneManager.SetActiveScene(_previous);
            if (Scene.IsValid() && Scene.isLoaded)
                EditorSceneManager.CloseScene(Scene, true);
            if (_material != null)
                Object.DestroyImmediate(_material);
            if (_slabMesh != null)
                Object.DestroyImmediate(_slabMesh);
            if (_folder != null && AssetDatabase.IsValidFolder(_folder))
                AssetDatabase.DeleteAsset(_folder);
            Physics.SyncTransforms();
        }
    }
}
