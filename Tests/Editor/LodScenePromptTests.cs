#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    public class LodScenePromptTests
    {
        Scene previous, scene;
        GameObject item;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            previous = SceneManager.GetActiveScene();
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            item = new GameObject("Unsaved scene prompt regression");
            SceneManager.MoveGameObjectToScene(item, scene);
            Assert.IsTrue(EditorSceneManager.MarkSceneDirty(scene));
        }

        [TearDown]
        public void TearDown()
        {
            if (item != null) Object.DestroyImmediate(item);
            if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
        }

        [Test]
        public void BatchModeLeavesDirtyScenesUnsavedWithoutADialog()
        {
            Assume.That(Application.isBatchMode, "Run with the EditMode batch runner too");
            LodSourceRename.AskToSaveScenes();
            Assert.IsTrue(scene.isDirty);
            Assert.IsEmpty(scene.path);
        }

        [Test]
        public void AnUnattendedJobReportsTheQuestionWithoutADialog()
        {
            var questions = new List<string>();
            IEnumerator<float> Ask()
            {
                LodSourceRename.AskToSaveScenes();
                yield return 1;
            }
            UiJobOutcome? outcome = null;
            var job = new UiJob("Scene prompt regression") { Unattended = questions.Add };
            job.InSlices("Checking dirty scenes", Ask).Then((done, error) => outcome = done);
            CollisionGenerateJobTests.RunToEnd(job);
            Assert.AreEqual(UiJobOutcome.Done, outcome);
            Assert.AreEqual(1, questions.Count);
            Assert.IsTrue(scene.isDirty);
            Assert.IsEmpty(scene.path);
        }
    }
}
#endif
