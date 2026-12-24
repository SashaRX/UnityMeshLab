using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // Files a project saved when the namespace was SashaRX.UnityMeshLab: Unity finds the class by the script's GUID and
    // not by the name the file also holds, so they are read as before.
    public sealed class OldNamespaceFilesTests
    {
        const string Folder = "Assets/MeshLabOldNamespaceTests";

        [SetUp]
        public void MakeFolder() => AssetDatabase.CreateFolder("Assets", "MeshLabOldNamespaceTests");

        [TearDown]
        public void DeleteFolder() => AssetDatabase.DeleteAsset(Folder);

        // The file as the old version wrote it, with the class under its old name.
        static void WriteOldName(string file, string type)
        {
            string text = File.ReadAllText(file);
            string old = Regex.Replace(text, @"m_EditorClassIdentifier:[^\r\n]*",
                "m_EditorClassIdentifier: SashaRX.UnityMeshLab.Editor::SashaRX.UnityMeshLab." + type);
            Assert.AreNotEqual(text, old, "the file names its class");
            File.WriteAllText(file, old);
        }

        [Test]
        public void ASidecarOfTheOldNamespaceIsRead()
        {
            const string crate = Folder + "/Crate.fbx";
            SidecarStore.SaveEntries(crate, new[] { new MeshUv2Entry { meshName = "Crate" }, new MeshUv2Entry { meshName = "Lid" } });
            string sidecar = SidecarStore.PathFor(crate);
            // Written beside the first, so that nothing of it is in memory yet.
            string old = Folder + "/Old_uv2data.asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(sidecar, old));
            WriteOldName(old, nameof(Uv2DataAsset));
            AssetDatabase.ImportAsset(old, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

            var read = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(old);

            Assert.IsNotNull(read, "the sidecar still has its class");
            CollectionAssert.AreEqual(new[] { "Crate", "Lid" }, read.entries.Select(entry => entry.meshName).ToArray());
        }

        [Test]
        public void ProjectSettingsOfTheOldNamespaceAreRead()
        {
            string file = Folder + "/MeshLabSettings.asset";
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            try
            {
                settings.savePath = "Assets/Kept/Output";
                InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { settings }, file, true);
            }
            finally { Object.DestroyImmediate(settings); }
            WriteOldName(file, nameof(MeshLabProjectSettings));

            var read = InternalEditorUtility.LoadSerializedFileAndForget(file);
            try
            {
                Assert.AreEqual(1, read.Length);
                Assert.IsInstanceOf<MeshLabProjectSettings>(read[0]);
                Assert.AreEqual("Assets/Kept/Output", ((MeshLabProjectSettings)read[0]).savePath);
            }
            finally { foreach (var one in read) Object.DestroyImmediate(one); }
        }
    }
}
