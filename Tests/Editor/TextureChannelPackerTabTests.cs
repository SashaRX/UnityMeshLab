using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>What the Texture Packer tab says and does around the packing: whose images stand in the slots, and what a changed file means.</summary>
    public class TextureChannelPackerTabTests
    {
        TextureChannelPackerPanel panel;
        string folder;

        [SetUp]
        public void Open()
        {
            folder = Path.Combine(Path.GetTempPath(), "MeshLabPackerTab-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            panel = ScriptableObject.CreateInstance<TextureChannelPackerPanel>();
            Set(panel, "outputFolder", folder);
            Set(panel, "widthIndex", 0);
            Set(panel, "heightIndex", 0);
        }

        [TearDown]
        public void Close()
        {
            if (panel != null) UnityEngine.Object.DestroyImmediate(panel);
            Directory.Delete(folder, true);
        }

        [Test]
        public void ImagesOfTheLastModelAreNamedWhenAnotherModelGivesTheName()
        {
            Call(panel, "TakeModelName", "Crate");
            Drop("albedo", "crate.tga");
            Assert.IsNull(Call(panel, "ForeignImages"), "the images are for the name they were dropped under");

            Call(panel, "TakeModelName", "Barrel");
            Assert.AreEqual("Images are from Crate, the name is now Barrel.", Call(panel, "ForeignImages"));

            Drop("albedo", "barrel.tga");
            Assert.IsNull(Call(panel, "ForeignImages"), "an image dropped under the new name is the new model's");
        }

        [Test]
        public void ImagesDroppedBeforeTheFirstModelAreForIt()
        {
            Drop("albedo", "crate.tga");
            Call(panel, "TakeModelName", "Crate");
            Assert.IsNull(Call(panel, "ForeignImages"));
            Call(panel, "TakeModelName", "Barrel");
            StringAssert.Contains("Crate", (string)Call(panel, "ForeignImages"));
        }

        [Test]
        public void KeepingTheImagesEndsTheWarning()
        {
            Call(panel, "TakeModelName", "Crate");
            Drop("mrca", "mask.tga");
            Call(panel, "TakeModelName", "Barrel");
            Call(panel, "KeepImages");
            Assert.IsNull(Call(panel, "ForeignImages"));
        }

        [Test]
        public void ClearingTheSlotsLeavesNothingIncludedAndNothingToRead()
        {
            Drop("albedo", "a.tga");
            Drop("mrca", "b.tga");
            Drop("normal", "c.tga");
            Call(panel, "ClearSlots");
            foreach (string field in new[] { "albedo", "mrca", "normal" })
            {
                object output = Get(panel, field);
                Assert.IsFalse((bool)Field(output, "enabled"), field);
                Assert.IsEmpty((string)Field(Field(output, "rgb"), "path"), field);
            }
            Assert.IsEmpty((HashSet<string>)Get(panel, "pendingSources"));
            StringAssert.Contains("Nothing is included", (string)Call(panel, "SaveBlockedBy"));
        }

        [Test]
        public void ATypedNameStaysWhenAnotherModelIsSelected()
        {
            Drop("albedo", "a.tga");
            Call(panel, "TypeName", "MyName");
            Assert.IsFalse((bool)Get(panel, "followFbx"), "the next selection would replace the typed name");
            Assert.AreEqual("MyName", Get(panel, "textureName"));
            Assert.IsNull(Call(panel, "ForeignImages"), "the name was typed for the images that are there");
        }

        [Test]
        public void AFolderChosenByHandStaysToo()
        {
            Call(panel, "ChooseFolder", "");
            Assert.IsTrue((bool)Get(panel, "followFbx"), "a cancelled choice changes nothing");
            Call(panel, "ChooseFolder", Path.GetTempPath());
            Assert.IsFalse((bool)Get(panel, "followFbx"));
        }

        // The whole path is cut in the field before the folder itself, the one name the user looks for.
        [Test]
        public void AFolderOfTheProjectIsWrittenFromTheProjectOnAndAnyOtherAsItIs()
        {
            string project = Path.GetFullPath(folder), props = Path.Combine(project, "Assets", "Props");
            Assert.AreEqual("Assets/Props", TextureChannelPackerPanel.FolderWords(props, project));
            Assert.AreEqual("Assets", TextureChannelPackerPanel.FolderWords(project + "/Assets", project));
            Assert.AreEqual(project, TextureChannelPackerPanel.FolderWords(project, project), "the project's own folder has no shorter name");
            Assert.AreEqual(project + "Old", TextureChannelPackerPanel.FolderWords(project + "Old", project), "a neighbour whose name only starts the same");
            Assert.AreEqual(props, TextureChannelPackerPanel.FullFolder("Assets/Props", project), "typed as it is shown");
            Assert.AreEqual(props, TextureChannelPackerPanel.FullFolder(props, project));

            Call(panel, "ChooseFolder", "Assets");
            Assert.AreEqual(Path.GetFullPath(Application.dataPath), Get(panel, "outputFolder"), "the save writes to the whole path");
        }

        // The picture stands under the button, most often past the pane's edge: it is scrolled in once, as it is made.
        [UnityTest]
        public IEnumerator APreviewJustMadeIsTheOneToScrollTo()
        {
            Write(Path.Combine(folder, "a.tga"), new Color32(1, 2, 3, 4));
            Drop("mrca", "a.tga");
            yield return Until(() => !panel.Working);
            Assert.IsNull(Get(panel, "previewMade"));
            Call(panel, "BuildPreview", Get(panel, "mrca"));
            Assert.AreSame(Get(panel, "mrca"), Get(panel, "previewMade"));
            Call(panel, "ClearPreviews");
            Assert.IsNull(Get(panel, "previewMade"), "a picture that is gone has no place");
        }

        [Test]
        public void TakingTheLastImageOutTakesTheTextureOutOfTheSave()
        {
            Drop("albedo", "a.tga");
            object output = Get(panel, "albedo");
            Assert.IsTrue((bool)Field(output, "enabled"));
            Call(panel, "EmptySlot", output, Field(output, "rgb"));
            Assert.IsFalse((bool)Field(output, "enabled"));
        }

        [Test]
        public void ATextureIncludedWithoutAnImageIsNamed()
        {
            SetField(Get(panel, "mrca"), "enabled", true);
            Assert.AreEqual("Mask (MRCA) has no image: drop one or untick Included.", Call(panel, "SaveBlockedBy"));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Mask \\(MRCA\\) has no image"));
            Call(panel, "SaveEnabled");
            StringAssert.Contains("Mask (MRCA) has no image", (string)Get(panel, "error"));
            Assert.IsNull(Get(panel, "saveTask"));
        }

        [Test]
        public void TheAlphaValueStandsOnlyWhereItCounts()
        {
            object output = Get(panel, "albedo");
            object alpha = ((Array)Field(output, "slots")).GetValue(3);
            Assert.IsFalse((bool)Call(panel, "AlphaFromRgb", output, alpha), "with no RGB image the value fills the alpha");
            Drop("albedo", "a.tga");
            Assert.IsTrue((bool)Call(panel, "AlphaFromRgb", output, alpha));
            SetField(output, "sourceAlpha", false);
            Assert.IsFalse((bool)Call(panel, "AlphaFromRgb", output, alpha));
        }

        [Test]
        public void AnObjectWithNoFbxSaysSoAndALightSaysNothing()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var light = new GameObject("Lamp", typeof(Light));
            try
            {
                object[] arguments = { cube, null };
                Assert.IsNull(Method("ModelOf").Invoke(null, arguments));
                StringAssert.StartsWith("Select an FBX", (string)arguments[1]);
                arguments = new object[] { light, null };
                Assert.IsNull(Method("ModelOf").Invoke(null, arguments));
                Assert.IsEmpty((string)arguments[1]);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cube);
                UnityEngine.Object.DestroyImmediate(light);
            }
        }

        [UnityTest]
        public IEnumerator AnImagePaintedOverIsReadAgainAndTheSaveGoesOn()
        {
            string source = Path.Combine(folder, "paint.tga");
            var before = new Color32(10, 20, 30, 40);
            var after = new Color32(200, 150, 100, 50);
            Write(source, before);
            Set(panel, "textureName", "Chair");
            Drop("albedo", "paint.tga");
            yield return Until(() => ((ICollection<string>)Get(panel, "pendingSources")).Count == 0);

            Write(source, after);
            // The two writes may fall into one tick of the disk's clock; a painter's never do.
            File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddSeconds(5));
            Call(panel, "SaveEnabled");
            Assert.IsNull(Get(panel, "saveTask"), "the old picture must not be saved");
            Assert.IsTrue(panel.Working);
            StringAssert.Contains("then saving", panel.WorkWords);
            Assert.AreEqual("paint.tga changed on disk: read again.", Get(panel, "changedNote"));

            yield return Until(() => !panel.Working);
            Assert.IsEmpty((string)Get(panel, "error"));
            Assert.AreEqual("paint.tga changed on disk: read again.", Get(panel, "changedNote"), "the note stays after the save");
            var saved = TexturePackingImage.DecodeTga(File.ReadAllBytes(Path.Combine(folder, "T_Chair_Albedo.tga")));
            Assert.AreEqual(after, saved.Pixels[0]);
        }

        [UnityTest]
        public IEnumerator AFileThatIsGoneKeepsWhatWasReadOfIt()
        {
            string source = Path.Combine(folder, "gone.tga");
            Write(source, new Color32(1, 2, 3, 4));
            Drop("albedo", "gone.tga");
            yield return Until(() => ((ICollection<string>)Get(panel, "pendingSources")).Count == 0);
            File.Delete(source);
            Assert.IsEmpty((ICollection)Method("ChangedOnDisk").Invoke(null, new[] { Call(panel, "FilesAsRead", true) }));
        }

        [UnityTest]
        public IEnumerator AnImageWithoutAnAlphaPutIntoAlphaIsReadByItsRed()
        {
            Write(Path.Combine(folder, "grey.tga"), new Color32(90, 90, 90, 255));
            Write(Path.Combine(folder, "cutout.tga"), new Color32(10, 20, 30, 40));
            object alpha = AlphaSlot("mrca");
            Call(panel, "Assign", Get(panel, "mrca"), alpha, Path.Combine(folder, "grey.tga"));
            Assert.AreEqual(3, Field(alpha, "channel"), "nothing is known of the image before it is read");
            yield return Until(() => !panel.Working);
            Assert.AreEqual(0, Field(alpha, "channel"));
            Assert.AreEqual("This image has no alpha: its R is read.", AlphaWords(alpha));

            Call(panel, "Assign", Get(panel, "mrca"), alpha, Path.Combine(folder, "cutout.tga"));
            yield return Until(() => !panel.Working);
            Assert.AreEqual(3, Field(alpha, "channel"), "the next image has an alpha to read");
            Assert.IsNull(AlphaWords(alpha));
        }

        [UnityTest]
        public IEnumerator AnImageReadAlreadyIsPutIntoAlphaTheSameWay()
        {
            Write(Path.Combine(folder, "grey.tga"), new Color32(90, 90, 90, 255));
            Drop("mrca", "grey.tga");
            yield return Until(() => !panel.Working);
            object alpha = AlphaSlot("albedo");
            Call(panel, "Assign", Get(panel, "albedo"), alpha, Path.Combine(folder, "grey.tga"));
            Assert.AreEqual(0, Field(alpha, "channel"));
        }

        [UnityTest]
        public IEnumerator TheChannelOfASavedSlotAndOneChosenByHandStay()
        {
            string grey = Path.Combine(folder, "grey.tga");
            Write(grey, new Color32(90, 90, 90, 255));
            object saved = AlphaSlot("mrca"), chosen = AlphaSlot("albedo");
            SetField(saved, "path", grey);
            Call(panel, "ReloadSources");
            Call(panel, "Assign", Get(panel, "albedo"), chosen, grey);
            Call(panel, "ReadChannel", chosen, 2);
            yield return Until(() => !panel.Working);
            Assert.AreEqual(3, Field(saved, "channel"), "a slot kept from before is packed as it was");
            Assert.AreEqual("This image has no alpha: the channel is white.", AlphaWords(saved), "and says what that comes to");
            Assert.AreEqual(2, Field(chosen, "channel"));
            Assert.IsNull(AlphaWords(chosen));
        }

        [UnityTest]
        public IEnumerator ACancelledSecondReadingSaysNothingOfAFileReadAgain()
        {
            string source = Path.Combine(folder, "paint.tga");
            Write(source, new Color32(1, 2, 3, 4));
            Drop("albedo", "paint.tga");
            yield return Until(() => !panel.Working);
            Call(panel, "ReadAgain", new List<string> { source });
            StringAssert.Contains("read again", (string)Get(panel, "changedNote"));
            panel.CancelWork();
            Assert.IsFalse(panel.Working);
            Assert.IsEmpty((string)Get(panel, "changedNote"));
            Assert.AreEqual(1, ((ICollection)Get(panel, "loaded")).Count, "the picture read before is still the slot's");
        }

        [UnityTest]
        public IEnumerator AnImageWhoseReadingWasCancelledSaysHowToReadIt()
        {
            Write(Path.Combine(folder, "a.tga"), new Color32(1, 2, 3, 4));
            Drop("albedo", "a.tga");
            panel.CancelWork();
            var failure = Assert.Throws<TargetInvocationException>(() => Call(panel, "BuildPreview", Get(panel, "albedo")));
            StringAssert.Contains("a.tga is not read yet: press Read Files Again", failure.InnerException.Message);
            Call(panel, "ReloadSources");
            yield return Until(() => !panel.Working);
            Assert.DoesNotThrow(() => Call(panel, "BuildPreview", Get(panel, "albedo")));
        }

        [Test]
        public void AnAlphaIsOneOnlyWhereSomePixelIsNotWhite()
        {
            var white = new Color32(1, 2, 3, 255);
            Assert.IsTrue(new TexturePackingImage(2, 1, new[] { white, white }).Opaque);
            Assert.IsFalse(new TexturePackingImage(2, 1, new[] { white, new Color32(1, 2, 3, 254) }).Opaque);
        }

        object AlphaSlot(string outputField) => ((Array)Field(Get(panel, outputField), "slots")).GetValue(3);

        // What the row says of the image it holds.
        string AlphaWords(object slot)
        {
            object source = ((IDictionary)Get(panel, "loaded"))[Field(slot, "path")];
            return (string)Method("AlphaWords").Invoke(null, new[] { slot, Field(source, "image") });
        }

        void Drop(string outputField, string file)
        {
            object output = Get(panel, outputField);
            object slot = (bool)Field(output, "split") ? ((Array)Field(output, "slots")).GetValue(0) : Field(output, "rgb");
            Call(panel, "Assign", output, slot, Path.Combine(folder, file));
        }

        static void Write(string path, Color32 pixel)
        {
            using (var stream = File.Create(path))
                new TexturePackingImage(1, 1, new[] { pixel }).WriteTgaRle(stream);
        }

        static IEnumerator Until(Func<bool> done)
        {
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!done())
            {
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "The tab's work did not end.");
                yield return null;
            }
        }

        const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        static MethodInfo Method(string name) => typeof(TextureChannelPackerPanel).GetMethod(name, Any);
        static object Call(TextureChannelPackerPanel panel, string name, params object[] arguments) => Method(name).Invoke(panel, arguments);
        static object Get(TextureChannelPackerPanel panel, string name) => Field(panel, name);
        static void Set(TextureChannelPackerPanel panel, string name, object value) => SetField(panel, name, value);
        static object Field(object instance, string name) => instance.GetType().GetField(name, Any).GetValue(instance);
        static void SetField(object instance, string name, object value) => instance.GetType().GetField(name, Any).SetValue(instance, value);
    }
}
