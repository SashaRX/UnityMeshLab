using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The clips that name a changed node by its path: read from a clip's text, held against the nodes that moved, and
    // found through what the model's users name.
    public sealed class ClipPathsTests
    {
        const string Model = "0123456789abcdef0123456789abcdef", Controller = "11111111111111111111111111111111",
            Override = "22222222222222222222222222222222", Open = "33333333333333333333333333333333",
            Close = "44444444444444444444444444444444", Stranger = "55555555555555555555555555555555";

        string folder;
        bool madeAssets;

        [SetUp]
        public void SetUp()
        {
            madeAssets = !Directory.Exists("Assets");
            folder = "Assets/MeshLabClips_" + Guid.NewGuid().ToString("N") + "~";
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown() => Directory.Delete(madeAssets ? "Assets" : folder, true);

        void Save(string name, string guid, string body)
        {
            string file = folder + "/" + name;
            File.WriteAllText(file, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n" + body);
            File.WriteAllText(file + ".meta", "fileFormatVersion: 2\nguid: " + guid + "\n");
        }

        static string Clip(params string[] paths)
            => "--- !u!74 &7400000\nAnimationClip:\n  m_EulerCurves:\n"
                + string.Concat(paths.Select(p => $"  - curve:\n      m_Curve: []\n    path: {p}\n"))
                + "  m_ClipBindingConstant:\n    genericBindings:\n    - serializedVersion: 2\n      path: 2341553\n      attribute: 4\n";

        static string Names(string guid) => $"--- !u!91 &1\nObject:\n  m_Link: {{fileID: 7400000, guid: {guid}, type: 2}}\n";

        static ClipPaths.Moved Moved(params (string before, string after)[] nodes)
            => new ClipPaths.Moved(nodes.Select(n => n.before), nodes.Where(n => n.after != null).ToDictionary(n => n.before, n => n.after));

        [Test]
        public void AClipsPathsAreReadAsTheNamesTheyStandFor()
        {
            string text = Clip("Frame/Door", "'Frame: old/It''s'", "\"\\u0414\\u0432\\u0435\\u0440\\u044C/\\\"A\\\"\"", "",
                "Frame/A very long name of a node that Unity breaks\n      between two of its words");
            CollectionAssert.AreEquivalent(new[] { "Frame/Door", "Frame: old/It's", "\u0414\u0432\u0435\u0440\u044C/\"A\"",
                "Frame/A very long name of a node that Unity breaks between two of its words" }, ClipPaths.In(text.Split('\n')), "the number under the clip's bindings is no name");
            CollectionAssert.AreEquivalent(new[] { "2341553", "0" }, ClipPaths.In((Clip("2341553") + "  m_PPtrCurves:\n  - curve: []\n    path: 0\n").Split('\n')),
                "a node may be called by a number, and curves may follow the bindings");
        }

        [Test]
        public void APathIsHeldToTheNodesThatMovedFromTheRootBelowItAndAboveIt()
        {
            var moved = Moved((".", "."), ("Frame[0]", "Frame[0]"), ("Frame[0]/Door[0]", "Frame[0]/Door_Left[0]"), ("Lamp%201[0]", null),
                ("Handle[0]", "Handle[0]"), ("Frame[0]/Handle[0]", "Handle[1]"), ("Twin[1]", "Twin[0]"));
            Assert.IsTrue(moved.Any);
            Assert.AreEqual("Frame/Door", moved.At("Frame/Door"));
            Assert.AreEqual("Frame/Door", moved.At("Door"), "an Animator on the frame");
            Assert.AreEqual("Frame/Door", moved.At("House/Frame/Door"), "an Animator above the model");
            Assert.AreEqual("Lamp 1", moved.At("Lamp 1"), "a node that left");
            Assert.IsNull(moved.At("Handle"), "the one at the root stays");
            Assert.AreEqual("Frame/Handle", moved.At("House/Frame/Handle"));
            Assert.IsNull(moved.At("House/Handle"));
            Assert.IsNull(moved.At("Frame"));
            Assert.IsNull(moved.At("Twin"), "another place among its namesakes is the same path to a clip");
            Assert.IsNull(moved.At("Hips/Spine"));
            Assert.IsFalse(Moved(("Frame[0]", "Frame[0]")).Any);
        }

        [Test]
        public void OnlyTheClipsTheModelsUsersPlayAreNamed()
        {
            Save("Door.prefab", "66666666666666666666666666666666", Names(Model) + Names(Override));
            Save("Doors.overrideController", Override, Names(Controller) + Names(Close));
            Save("Doors.controller", Controller, Names(Open));
            Save("Open.anim", Open, Clip("Frame/Door"));
            Save("Close.anim", Close, Clip("Frame"));
            Save("Stranger.anim", Stranger, Clip("Frame/Door"));
            FileIdRebind.ProjectFiles.Read(Model, null, CancellationToken.None);
            var clips = ClipPaths.Of(Model);
            CollectionAssert.AreEqual(new[] { "Close.anim", "Open.anim" }, clips.Select(Path.GetFileName));

            string warning = ClipPaths.Warning(clips, Moved(("Frame[0]", "Frame[0]"), ("Frame[0]/Door[0]", "Frame[0]/Door_Left[0]")), CancellationToken.None);
            StringAssert.Contains("Open.anim' ('Frame/Door')", warning);
            StringAssert.DoesNotContain("Close.anim", warning);
            StringAssert.DoesNotContain("Stranger.anim", warning);
            Assert.IsNull(ClipPaths.Warning(clips, Moved(("Frame[0]", "Frame[0]"), ("Lamp[0]", "Lamp_Old[0]")), CancellationToken.None));
        }
    }
}
