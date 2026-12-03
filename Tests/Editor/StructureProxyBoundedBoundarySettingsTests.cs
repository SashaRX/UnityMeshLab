using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyBoundedBoundarySettingsTests
    {
        static RemeshSettings Settings() => new RemeshSettings { sourceShape=RemeshShape.StructureProxy,
            structureProxy=new StructureProxySettings { Algorithm=StructureProxyAlgorithm.PersistentEnvelope } };
        [TestCase("{}")]
        [TestCase("{\"structureProxy\":{\"Algorithm\":1,\"Persistent\":{\"RecoverSourceTransitions\":true}}}")]
        public void LegacySettingsKeepBoundedBoundaryCleanupDisabled(string json)
        {
            var s=RemeshSettings.FromSavedJson(json);
            Assert.IsFalse(s.structureProxy.Persistent.EnableBoundedBoundaryCleanup);
            Assert.AreEqual(.055f,s.structureProxy.Persistent.MaximumBoundedBoundarySurfaceError);
        }
        [TestCase(0f)]
        [TestCase(.012f)]
        [TestCase(.055f)]
        public void ExplicitBoundaryAllowanceRoundTripsWithoutChangingOtherLimits(float error)
        {
            var s=Settings();s.structureProxy.Persistent.EnableBoundedBoundaryCleanup=true;
            s.structureProxy.Persistent.MaximumBoundedBoundarySurfaceError=error;
            s.structureProxy.ContourTolerance=.02f;s.structureProxy.PlaneDistanceTolerance=.01f;
            var copy=RemeshSettings.FromSavedJson(JsonUtility.ToJson(s));
            Assert.IsTrue(copy.structureProxy.Persistent.EnableBoundedBoundaryCleanup);
            Assert.AreEqual(error,copy.structureProxy.Persistent.MaximumBoundedBoundarySurfaceError);
            Assert.AreEqual(.02f,copy.structureProxy.ContourTolerance);Assert.AreEqual(.01f,copy.structureProxy.PlaneDistanceTolerance);
            Assert.AreEqual(5000,copy.structureProxy.MaxTriangleCount);Assert.AreEqual(s.StructureProxyKey,copy.StructureProxyKey);
        }
        [Test]
        public void BoundaryPolicyInvalidatesOnlyPersistentPreparationKeys()
        {
            foreach(var stage in new[]{RemeshPipeline.Stage.Prepare,RemeshPipeline.Stage.Remesh,RemeshPipeline.Stage.Simplify}) {
                var s=Settings();string old=RemeshPipeline.Key(stage,s,null);
                s.structureProxy.Persistent.EnableBoundedBoundaryCleanup=true;
                Assert.AreNotEqual(old,RemeshPipeline.Key(stage,s,null));old=RemeshPipeline.Key(stage,s,null);
                s.structureProxy.Persistent.MaximumBoundedBoundarySurfaceError=.054999f;
                Assert.AreNotEqual(old,RemeshPipeline.Key(stage,s,null));
                foreach(var shape in new[]{RemeshShape.LOD0,RemeshShape.BoundingBox,RemeshShape.Hull,RemeshShape.StructureProxy}) {
                    s=Settings();s.sourceShape=shape;s.structureProxy.Algorithm=StructureProxyAlgorithm.PlanarReconstruction;
                    old=RemeshPipeline.Key(stage,s,null);s.structureProxy.Persistent.EnableBoundedBoundaryCleanup=true;
                    s.structureProxy.Persistent.MaximumBoundedBoundarySurfaceError=.02f;
                    Assert.AreEqual(old,RemeshPipeline.Key(stage,s,null));
                }
            }
        }
    }
}
