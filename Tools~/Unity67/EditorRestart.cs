// Only copied to the disposable project used for the two restart phases.
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public class EditorRestart
    {
        const string Saved = "Library/scene-preview-id.txt";
        const string Path = "Assets/EditorRestart.unity";
        const string Arguments = "{\"models\":[\"scene:SM_CommandCrate\"],\"recipe\":\"built-in\",\"only\":[\"Colliders\"]}";

        static Dictionary<string, object> Ask(string command, string json)
        {
            var answer = JsonText.ParseObject(MeshLabAgent.Run(command, json));
            if ((string)answer["state"] != "running") return answer;
            CollisionGenerateJobTests.Pump(UiJob.Current);
            return JsonText.ParseObject(MeshLabAgent.Status((string)answer["run"]));
        }

        static GameObject Cube(string name)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            return cube;
        }

        static string Preview()
        {
            var answer = Ask("prepare.preview", Arguments);
            Assert.AreEqual("done", answer["state"], JsonText.Write(answer));
            return (string)answer["run"];
        }

        static string Session(string id) =>
            (string)((Dictionary<string, object>)CommandRuns.Record(id)["kept"])["scene_session"];

        static Dictionary<string, object> Apply(string id) => Ask("prepare.apply", "{\"preview\":\"" + id + "\"}");

        [UnityTest]
        public IEnumerator WriteBeforeRestart()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = Cube("SM_CommandCrate");
            Cube("SM_CommandCrate_COL").transform.SetParent(root.transform, false);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, Path));
            File.WriteAllText(Saved, Preview());
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();

            string id = File.ReadAllText(Saved);
            Assert.AreEqual(Session(id), Session(Preview()));
            var applied = Apply(id);
            Assert.AreEqual("done", applied["state"], JsonText.Write(applied));
            Assert.AreEqual(1, GameObject.Find("SM_CommandCrate").GetComponentsInChildren<Collider>(true).Length);
            // Leave a fresh, unapplied preview on disk. Discard the preceding test's unsaved change.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.OpenScene(Path);
            File.WriteAllText(Saved, Preview());
        }

        [Test]
        public void ReadAfterRestart()
        {
            EditorSceneManager.OpenScene(Path);
            string id = File.ReadAllText(Saved);
            string current = Preview();
            Assert.AreNotEqual(Session(id), Session(current));
            var result = Apply(id);
            Assert.AreEqual("refused", result["state"], JsonText.Write(result));
            StringAssert.Contains("editor session", (string)result["error"]);
            Assert.AreEqual(0, GameObject.Find("SM_CommandCrate").GetComponentsInChildren<Collider>(true).Length);
            var fresh = Apply(current);
            Assert.AreEqual("done", fresh["state"], JsonText.Write(fresh));
            Assert.AreEqual(1, GameObject.Find("SM_CommandCrate").GetComponentsInChildren<Collider>(true).Length);
        }
    }
}
