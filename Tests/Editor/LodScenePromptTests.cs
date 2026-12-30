#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    public class LodScenePromptTests
    {
        Scene scene;
        bool wasDirty;
        string path;
        MethodInfo clearDirty;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            // An untitled scene may already be open in the test runner. Adding an editor scene
            // would itself ask to save it. Borrow its dirty flag only; never save or replace its contents.
            clearDirty = typeof(EditorSceneManager).GetMethod("ClearSceneDirtiness", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(clearDirty, "the fixture must be able to restore the original dirty flag");
            scene = SceneManager.GetActiveScene();
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            wasDirty = scene.isDirty;
            path = scene.path;
            Assert.IsTrue(EditorSceneManager.MarkSceneDirty(scene));
        }

        [TearDown]
        public void TearDown()
        {
            if (!wasDirty && scene.IsValid() && scene.isLoaded)
                clearDirty.Invoke(null, new object[] { scene });
        }

        [Test]
        public void BatchModeLeavesDirtyScenesUnsavedWithoutADialog()
        {
            Assume.That(Application.isBatchMode, "Run with the EditMode batch runner too");
            LodSourceRename.AskToSaveScenes();
            Assert.IsTrue(scene.isDirty);
            Assert.AreEqual(path, scene.path);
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
            Assert.AreEqual(path, scene.path);
        }
    }
}
#endif
