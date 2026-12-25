// ModelUsersTests.cs — the project's files that use a model, read before Fix's plan asks for them: only when the
// model's scene holds something to take out, for that model alone, and the plan finds in them what it finds when it
// goes over the project itself.
using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class ModelUsersTests
    {
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            ModelUsers.Forget();
            AssetDatabase.DeleteAsset(folder);
        }

        // A file's scene of a mesh and a camera beside it.
        static FbxSceneGraph Scene()
        {
            var graph = new FbxSceneGraph();
            graph.Add(new FbxSceneNode { id = 1, name = "Seat", type = "Mesh", geometry = true });
            graph.Add(new FbxSceneNode { id = 2, name = "Back", type = "Mesh", geometry = true });
            graph.Add(new FbxSceneNode { id = 3, name = "Cam", type = "Camera", attribute = "Camera" });
            return graph;
        }

        // An object of the model, by the ID the file that uses it names it by.
        const long Seat = 400012;

        // A prefab standing for the model, and a text asset that refers to an object of it.
        (string model, string user) ModelAndUser()
        {
            string model = folder + "/SM_Bench.prefab", user = folder + "/Yard.asset";
            var root = new GameObject("SM_Bench");
            PrefabUtility.SaveAsPrefabAsset(root, model);
            Object.DestroyImmediate(root);
            File.WriteAllText(user, "%YAML 1.1\n--- !u!114 &970\nMonoBehaviour:\n"
                + $"  seat: {{fileID: {Seat}, guid: {AssetDatabase.AssetPathToGUID(model)}, type: 3}}\n");
            return (model, user);
        }

        static int ReadAhead(string model, FbxSceneGraph graph, FbxSceneFaults faults)
        {
            int steps = 0;
            using var read = ModelUsers.ReadAhead(model, graph, faults, .5f);
            while (read.MoveNext())
            {
                Assert.AreEqual(.5f, read.Current, "the progress stands while the project is read");
                steps++;
            }
            return steps;
        }

        [Test]
        public void ASceneWithNothingToTakeOut_ReadsNoFileOfTheProject()
        {
            var (model, _) = ModelAndUser();
            Assert.AreEqual(0, ReadAhead(model, null, FbxSceneFaults.All), "an ASCII file is not cleaned");
            Assert.AreEqual(0, ReadAhead(model, Scene(), FbxSceneFaults.EmptyDummies), "no empty dummy in it");
            Assert.IsNull(ModelUsers.Of(model));
        }

        [Test]
        public void TheFilesReadAhead_GiveWhatGoingOverTheProjectGives()
        {
            var (model, user) = ModelAndUser();
            string guid = AssetDatabase.AssetPathToGUID(model);
            var ids = new[] { Seat };
            CollectionAssert.AreEqual(new[] { user }, FileIdRebind.References(guid, ids), "found by reading every file");

            Assert.Greater(ReadAhead(model, Scene(), FbxSceneFaults.CamerasAndLights), 0);

            var files = ModelUsers.Of(model);
            Assert.IsNotNull(files);
            CollectionAssert.AreEqual(new[] { user }, files.Users);
            using (FileIdRebind.Use(files)) CollectionAssert.AreEqual(new[] { user }, FileIdRebind.References(guid, ids));
            Assert.IsNull(ModelUsers.Of(user), "read for this model alone");
            ModelUsers.Forget();
            Assert.IsNull(ModelUsers.Of(model));
        }
    }
}
