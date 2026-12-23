using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // What a save changes in one FBX, as the overwrite question words it per file.
    public class FbxSaveChangesTests
    {
        [TearDown]
        public void ForgetAnswer() => FbxOverwritePrompt.Answer = null;

        [Test]
        public void ChannelsAreNamedShortAndNoneSaysNothing()
        {
            Assert.AreEqual("UV2, colours", FbxSaveChanges.Channels(FbxExportIntent.UV2 | FbxExportIntent.VertexColors));
            Assert.AreEqual("normals, tangents", FbxSaveChanges.Channels(FbxExportIntent.Normals | FbxExportIntent.Tangents));
            Assert.IsNull(FbxSaveChanges.Channels(FbxExportIntent.Collision));
            Assert.AreEqual("UV1 · LOD hierarchy rebuilt", FbxSaveChanges.OfIntent(FbxExportIntent.UV1 | FbxExportIntent.Hierarchy));
        }

        [Test]
        public void NewLodsAreARunOfLevels()
        {
            Assert.AreEqual("LOD1–2 added", FbxSaveChanges.Lods(new[] { "Box_LOD2", "Box_LOD1", "Crate_LOD1" }));
            Assert.AreEqual("LOD3 added", FbxSaveChanges.Lods(new[] { "Box_LOD3" }));
            Assert.AreEqual("LOD1, LOD3 added", FbxSaveChanges.Lods(new[] { "Box_LOD1", "Box_LOD3" }));
            Assert.AreEqual("2 LODs added", FbxSaveChanges.Lods(new[] { "Box_LOD1", "Box" }));
            Assert.IsNull(FbxSaveChanges.Lods(new string[0]));
        }

        [Test]
        public void LodsThatTakeTheFilesOwnSayReplaced()
        {
            Assert.AreEqual("LOD1–2 replaced", FbxSaveChanges.Lods(new[] { "Box_LOD1", "Box_LOD2" }, "replaced"));
            Assert.AreEqual("LOD1, LOD3 replaced", FbxSaveChanges.Lods(new[] { "Box_LOD1", "Box_LOD3" }, "replaced"));
            Assert.AreEqual("1 LOD replaced", FbxSaveChanges.Lods(new[] { "Box" }, "replaced"));
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void ALevelIsReplacedOnlyWhereItsNameStandsBesideItsSource()
        {
            var model = new GameObject("Crate");
            var mesh = new Mesh { name = "Box_LOD0" };
            try
            {
                Transform Child(Transform parent, string name)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(parent);
                    return child;
                }
                var branch = Child(model.transform, "Body");
                Child(branch, "Box_LOD0").gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                Child(branch, "Box_LOD1");
                // The same name in another branch is another node: the save leaves it.
                Child(model.transform, "Box_LOD2");
                using var plan = new FbxStructurePlan();
                plan.lods.Add(new FbxStructurePlan.NewLod { name = "Box_LOD1", sourceName = "Box_LOD0" });
                plan.lods.Add(new FbxStructurePlan.NewLod { name = "Box_LOD2", sourceName = "Box_LOD0" });

                FbxStructureWrite.NoteTakenPlaces(plan, model.transform);
                Assert.IsTrue(plan.lods[0].takesPlace);
                Assert.IsFalse(plan.lods[1].takesPlace);
                Assert.AreEqual("LOD1 replaced · LOD2 added", FbxSaveChanges.Of(plan, FbxExportIntent.None));
            }
            finally
            {
                Object.DestroyImmediate(model);
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(FbxExportIntent.None, true, false, "_lods")]
        [TestCase(FbxExportIntent.None, true, true, "_lods")]
        [TestCase(FbxExportIntent.None, false, true, "_collision")]
        [TestCase(FbxExportIntent.None, false, false, "_new")]
        [TestCase(FbxExportIntent.UV1, true, true, "_uv")]
        [TestCase(FbxExportIntent.VertexColors, false, true, "_vcolor")]
        public void ANewFileOfTheFullSaveIsNamedAfterWhatTheSaveFound(FbxExportIntent channels, bool lods, bool collision, string suffix) =>
            Assert.AreEqual(suffix, MeshAssetOperations.NewFileSuffix(channels, lods, collision));
#endif

        [Test]
        public void CollisionCountsWhatIsWrittenAndWhatLeaves()
        {
            Assert.AreEqual("collision +3 / −1", FbxSaveChanges.Collision(3, 1));
            Assert.AreEqual("collision +2", FbxSaveChanges.Collision(2, 0));
            Assert.AreEqual("collision −1", FbxSaveChanges.Collision(0, 1));
            Assert.IsNull(FbxSaveChanges.Collision(0, 0));
        }

        [Test]
        public void ASidecarCountsAHullPerMesh()
        {
            var data = UnityEngine.ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Box", positionOffsets = new[] { 0, 8, 16 } });
                data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Lid", positionOffsets = new[] { 0 } });
                data.collisionRemovals = new CollisionRemovals();
                data.collisionRemovals.handMade.Add("Box_COL");
                Assert.AreEqual("collision +4 / −1", FbxSaveChanges.OfCollision(data));
            }
            finally { UnityEngine.Object.DestroyImmediate(data); }
        }

        [Test]
        public void AReducedSourceLevelSaysThatItsFullMeshGoes()
        {
            string words = FbxSaveChanges.Reduced("Crate_LOD0", 900, 300);
            Assert.AreEqual("'Crate_LOD0' 900 → 300 tris: the full mesh leaves the file", words);
        }

        [Test]
        public void EmptyPartsAreLeftOut()
        {
            Assert.AreEqual("UV2 · LOD1 added", FbxSaveChanges.Join("UV2", null, "", "LOD1 added"));
            Assert.IsNull(FbxSaveChanges.Join(null, ""));
        }

        [Test]
        public void EachRowCarriesItsFilesChangesAndAFileListedTwiceJoinsThem()
        {
            FbxOverwriteChoice offered = null;
            FbxOverwritePrompt.Answer = choice => { offered = choice; return choice.All(); };
            FbxOverwritePrompt.Ask("Overwrite FBX", "UV2", new[]
            {
                ("Assets/A.fbx", 2, "UV2"), ("Assets/A.fbx", 1, "collision +1"), ("Assets/B.fbx", 1, (string)null),
            });
            Assert.AreEqual("UV2 · collision +1", offered.rows.Single(r => r.FileName == "A.fbx").changes);
            Assert.IsNull(offered.rows.Single(r => r.FileName == "B.fbx").changes);
        }

        [Test]
        public void TheOldAskGivesEveryRowTheSameWords()
        {
            FbxOverwriteChoice offered = null;
            FbxOverwritePrompt.Answer = choice => { offered = choice; return choice.All(); };
            FbxOverwritePrompt.Ask("Overwrite FBX", "normals", new[] { ("Assets/A.fbx", -1), ("Assets/B.fbx", -1) }, changes: "normals");
            Assert.IsTrue(offered.rows.All(r => r.changes == "normals"));
        }
    }
}
