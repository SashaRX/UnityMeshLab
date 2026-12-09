using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class FbxImportCacheTests
    {
        string folder;

        [SetUp]
        public void SetUp()
        {
            FbxImportCache.Clear();
            FbxImportCache.Enabled = true;
            Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-import-cache-" + Guid.NewGuid().ToString("N")));
        }

        [TearDown]
        public void TearDown()
        {
            FbxImportCache.Clear();
            FbxImportCache.Enabled = true;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        string File(string name, string text, string meta)
        {
            string path = Path.Combine(folder, name);
            System.IO.File.WriteAllText(path, text);
            if (meta != null) System.IO.File.WriteAllText(path + ".meta", meta);
            return path;
        }

        [Test]
        public void TheKeyFollowsTheBytesTheImportSettingsAndWhatIsImported()
        {
            string path = File("a.fbx", "geometry", "isReadable: 0");
            string key = FbxImportCache.Key(path, "tagged");
            Assert.IsNotNull(key);
            Assert.AreEqual(key, FbxImportCache.Key(path, "tagged"), "The same file gives the same key.");
            Assert.AreEqual(key, FbxImportCache.Key(File("b.fbx", "geometry", "isReadable: 0"), "tagged"), "A copy of the file elsewhere reads the same.");
            Assert.AreNotEqual(key, FbxImportCache.Key(path, "uv1-baseline"));
            System.IO.File.WriteAllText(path + ".meta", "isReadable: 1");
            Assert.AreNotEqual(key, FbxImportCache.Key(path, "tagged"), "Other import settings import otherwise.");
            System.IO.File.WriteAllText(path + ".meta", "isReadable: 0");
            System.IO.File.WriteAllText(path, "geometry, saved");
            Assert.AreNotEqual(key, FbxImportCache.Key(path, "tagged"), "A written file is imported again.");
        }

        [Test]
        public void NoKeyWithoutAFileOrWhileOff()
        {
            Assert.IsNull(FbxImportCache.Key(Path.Combine(folder, "missing.fbx"), "tagged"));
            string path = File("a.fbx", "geometry", null);
            Assert.IsNotNull(FbxImportCache.Key(path, "tagged"), "A file without settings still has a key.");
            FbxImportCache.Enabled = false;
            Assert.IsNull(FbxImportCache.Key(path, "tagged"));
            FbxImportCache.Put(null, "value");
            Assert.AreEqual(0, FbxImportCache.Count);
            Assert.IsFalse(FbxImportCache.TryGet(null, out string _));
        }

        [Test]
        public void OnlyTheLastFewAreKept()
        {
            for (int i = 0; i <= FbxImportCache.Capacity; i++) FbxImportCache.Put("k" + i, "v" + i);
            Assert.AreEqual(FbxImportCache.Capacity, FbxImportCache.Count);
            Assert.IsFalse(FbxImportCache.TryGet("k0", out string _), "The oldest goes first.");
            Assert.IsTrue(FbxImportCache.TryGet("k1", out string kept));
            Assert.AreEqual("v1", kept);
            // A look keeps it: the next one in goes past k2, not k1.
            FbxImportCache.Put("k9", "v9");
            Assert.IsTrue(FbxImportCache.TryGet("k1", out string _));
            Assert.IsFalse(FbxImportCache.TryGet("k2", out string _));
            Assert.IsFalse(FbxImportCache.TryGet("k1", out int[] _), "A value of another type is no hit.");
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void ACopyOfATaggedImportSharesNoArray()
        {
            var tag = new FbxChannelWrite.Tagged
            {
                ordinal = 2,
                cornerPositions = new[] { 1f, 2f, 3f },
                normals = new[] { Vector3.up },
                submeshCorners = new[] { new[] { 0, 1, 2 } },
                submeshFaceSizes = new[] { 3 },
            };
            tag.uvs[0] = new[] { Vector2.one };
            var copy = tag.Clone();
            copy.cornerPositions[0] = 9; copy.normals[0] = Vector3.down; copy.submeshCorners[0][0] = 7; copy.uvs[0][0] = Vector2.zero;
            copy.ambiguous = true;
            Assert.AreEqual(1f, tag.cornerPositions[0]);
            Assert.AreEqual(Vector3.up, tag.normals[0]);
            Assert.AreEqual(0, tag.submeshCorners[0][0]);
            Assert.AreEqual(Vector2.one, tag.uvs[0][0]);
            Assert.IsFalse(tag.ambiguous);
            Assert.AreEqual(2, copy.ordinal);
            Assert.IsNull(copy.colors);
        }
#endif
    }
}
