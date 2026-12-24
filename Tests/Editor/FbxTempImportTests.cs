using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
{
    public sealed class FbxTempImportTests
    {
        const string Source =
@"fileFormatVersion: 2
guid: 0123456789abcdef0123456789abcdef
ModelImporter:
  serializedVersion: 22200
  externalObjects:
  - first:
      type: UnityEngine:Material
    second: {fileID: 2100000, guid: fedcba9876543210fedcba9876543210, type: 2}
  materials:
    materialImportMode: 2
  animations:
    importAnimation: 1
  meshes:
    meshCompression: 3
    addColliders: 1
    importVisibility: 1
    importCameras: 1
    importLights: 1
    isReadable: 0
    generateSecondaryUV: 1
";

        [Test]
        public void TheCopysMetaTakesANewGuidAndTheNeededSettings()
        {
            string text = FbxTempImport.MetaText(Source.Replace("\r\n", "\n"), new FbxTempImport.Needs { uncompressed = true, noSecondaryUv = true },
                "11111111111111111111111111111111");
            StringAssert.Contains("\nguid: 11111111111111111111111111111111\n", text);
            StringAssert.Contains("guid: fedcba9876543210fedcba9876543210", text, "a reference's GUID is not the asset's");
            StringAssert.Contains("    materialImportMode: 0\n", text);
            StringAssert.Contains("    importAnimation: 0\n", text);
            StringAssert.Contains("    meshCompression: 0\n", text);
            StringAssert.Contains("    isReadable: 1\n", text);
            StringAssert.Contains("    generateSecondaryUV: 0\n", text);
        }

        [Test]
        public void ACopyWithAnimationImportsEveryKeyOfIt_AlsoWhereTheSourceLeavesItOut()
        {
            var needs = new FbxTempImport.Needs { uncompressed = true, viewpoints = true, animation = true };
            string text = FbxTempImport.MetaText(Source, needs, "11111111111111111111111111111111");
            StringAssert.Contains("importAnimation: 1", text);
            StringAssert.Contains("importVisibility: 1", text);
            StringAssert.Contains("meshCompression: 0", text);
            StringAssert.Contains("importAnimation: 0", FbxTempImport.MetaText(Source, default, "11111111111111111111111111111111"));
            string Rig(int animation, int type) => FbxTempImport.MetaText(Source.Replace("importAnimation: 1", $"importAnimation: {animation}\n    animationCompression: 3")
                + $"  animationType: {type}\n", needs, "11111111111111111111111111111111");
            StringAssert.Contains("importAnimation: 1", Rig(0, 0));
            StringAssert.Contains("animationCompression: 0", Rig(0, 0));
            StringAssert.Contains("animationType: 2", Rig(0, 0), "a rig of None plays nothing");
            StringAssert.Contains("animationType: 3", Rig(1, 3), "a rig that plays stays the one it is");
        }

        [Test]
        public void TheCopyLeavesOutWhatItsMeshesDoNotNeed()
        {
            string text = FbxTempImport.MetaText(Source.Replace("\r\n", "\n"), default, "11111111111111111111111111111111");
            StringAssert.Contains("    addColliders: 0\n", text);
            StringAssert.Contains("    importVisibility: 0\n", text);
            StringAssert.Contains("    importCameras: 0\n", text);
            StringAssert.Contains("    importLights: 0\n", text);
        }

        [Test]
        public void TheFieldsSetAreNamedAndOnesNotFoundAreNot()
        {
            var carried = new System.Collections.Generic.HashSet<string>();
            FbxTempImport.MetaText(Source.Replace("\r\n", "\n"), new FbxTempImport.Needs { uncompressed = true, noSecondaryUv = true },
                "11111111111111111111111111111111", carried);
            CollectionAssert.IsSupersetOf(carried, new[] { "isReadable", "meshCompression", "generateSecondaryUV", "materialImportMode", "addColliders" });
            CollectionAssert.DoesNotContain(carried, "importConstraints", "a field the source's .meta does not have is not carried");
        }

        [Test]
        public void TheSourcesCompressionAndLightmapUvsStayUnlessNeeded()
        {
            string text = FbxTempImport.MetaText(Source.Replace("\r\n", "\n"), default, "11111111111111111111111111111111");
            StringAssert.Contains("    meshCompression: 3\n", text);
            StringAssert.Contains("    generateSecondaryUV: 1\n", text);
            StringAssert.Contains("    isReadable: 1\n", text);
        }

        [Test]
        public void AMetaWithoutItsGuidLineGivesNothing()
        {
            Assert.IsNull(FbxTempImport.MetaText("fileFormatVersion: 2\nModelImporter:\n", default, "11111111111111111111111111111111"));
        }
    }
}
