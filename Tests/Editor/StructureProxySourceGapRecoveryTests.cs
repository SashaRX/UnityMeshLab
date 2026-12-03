using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxySourceGapRecoveryTests
    {
        static StructureProxySourceGapRecovery.Node Node(float low, float high, int anchor = -1)
        {
            var node = new StructureProxySourceGapRecovery.Node(); node.Owners.Add(0);
            node.Edges.Add((new Vector3(low,0,0), new Vector3(high,0,0)));
            if (anchor >= 0) node.Anchors.Add(anchor, new Vector3(low,0,0));
            return node;
        }
        static bool[] Prove(params StructureProxySourceGapRecovery.Node[] nodes)
            => StructureProxySourceGapRecovery.Supported(nodes, .0001f, .01f, 10000, (a,b) => a != b, CancellationToken.None);

        static StructureProxySourceGapRecovery.Node Sibling(float low, float high, int owner, int assembly, int anchor = -1)
        {
            var node = Node(low, high, anchor); node.Owners.Clear(); node.Owners.Add(owner);
            node.AssemblyId = assembly; return node;
        }

        [Test]
        public void SiblingAssemblyRestoresPositiveIntervalPathBetweenFixedAnchors()
        {
            var left = Sibling(0,1,10,7,0); var middle = Sibling(.95f,1.05f,11,7);
            var right = Sibling(1,2,12,7,1);
            foreach (bool proven in Prove(left,middle,right)) Assert.IsTrue(proven);
            middle.Enabled = false;
            foreach (bool proven in Prove(left,middle,right)) Assert.IsFalse(proven);
        }

        [Test]
        public void SiblingRecoveryHonorsCancellation()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Assert.Throws<OperationCanceledException>(() => StructureProxySourceGapRecovery.Supported(
                    new[] { Sibling(0,2,10,7,0), Sibling(1,2,11,7,1) },
                    .0001f,.01f,10000,(a,b) => a != b,cancellation.Token));
            }
        }

        [Test]
        public void SiblingRecoveryDoesNotPublishPartialProofAfterBudgetExhaustion()
        {
            var result = StructureProxySourceGapRecovery.Supported(
                new[] { Sibling(0,1,10,7,0), Sibling(.95f,1.05f,11,7), Sibling(1,2,12,7,1) },
                .0001f,.01f,1,(a,b) => a != b,CancellationToken.None,out bool exhausted);
            Assert.IsTrue(exhausted);
            foreach (bool proven in result) Assert.IsFalse(proven);
        }

        [Test]
        public void SiblingExactEdgesRestoreAnchoredPath()
        {
            var left = Sibling(0,1,10,7,0); var middle = Sibling(0,1,11,7);
            middle.Edges.Add((Vector3.right,Vector3.right*2));
            var right = Sibling(1,2,12,7,1);
            foreach (bool proven in Prove(left,middle,right)) Assert.IsTrue(proven);
        }

        [TestCase(8)]
        [TestCase(-1)]
        public void DifferentOrAbsentAssemblyCannotBorrowAnchors(int otherAssembly)
        {
            foreach (bool proven in Prove(Sibling(0,2,10,7,0),Sibling(1,2,11,otherAssembly,1)))
                Assert.IsFalse(proven);
        }

        [Test]
        public void OwnerAndAssemblyIdsCannotCollideInExactIndex()
        {
            var left = Sibling(0,1,7,-1,0); var right = Sibling(0,1,10,7,1);
            right.Anchors[1] = Vector3.right;
            foreach (bool proven in Prove(left,right)) Assert.IsFalse(proven);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MixedOwnerDomainCannotLendSiblingScope(bool exact)
        {
            var left = Sibling(0,2,10,7,0); left.Owners.Add(99);
            var right = Sibling(exact ? 0 : 1,2,11,7,1); right.Anchors[1] = Vector3.right;
            foreach (bool proven in Prove(left,right)) Assert.IsFalse(proven);
        }

        [Test]
        public void SiblingPointContactAndSpatialProximityDoNotConnect()
        {
            foreach (bool proven in Prove(Sibling(0,1,10,7,0),Sibling(1,2,11,7,1))) Assert.IsFalse(proven);
            var near = Sibling(0,1,11,7,1); near.Anchors[1] = Vector3.right;
            near.Edges.Clear(); near.Edges.Add((Vector3.up*.001f,Vector3.right+Vector3.up*.001f));
            foreach (bool proven in Prove(Sibling(0,1,10,7,0),near)) Assert.IsFalse(proven);
        }

        [Test]
        public void SiblingWithoutSecondAnchorCannotRecover()
        {
            foreach (bool proven in Prove(Sibling(0,2,10,7,0),Sibling(1,2,11,7))) Assert.IsFalse(proven);
        }

        [TestCase(99)]
        [TestCase(1)]
        public void InvalidOrCyclicAssemblyParentIsRejectedBeforeRecovery(int parent)
        {
            var input = new StructureProxyInput {
                Positions = Array.Empty<Vector3>(), Indices = Array.Empty<int>(),
                FaceOwners = Array.Empty<int>(), FaceMaterials = Array.Empty<int>(), SourceTriangleIds = Array.Empty<int>(),
                Owners = new[] { new StructureProxySourceOwner { NodeId = 2 } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 },
                    new StructureProxySourceNode { ParentId = parent }, new StructureProxySourceNode { ParentId = 1 } }
            };
            Assert.Throws<ArgumentException>(() => StructureProxyPersistentBuilder.ValidateInput(input));
        }

        [Test]
        public void MixedOwnerDomainRetainsOriginalSameOwnerPermission()
        {
            var left = Sibling(0,2,10,7,0); left.Owners.Add(11);
            foreach (bool proven in Prove(left,Sibling(1,2,11,-1,1))) Assert.IsTrue(proven);
        }

        [Test]
        public void RecoveryAssemblyMappingUsesOnlySingleOwnerNonRootDirectParent()
        {
            var input = new StructureProxyInput {
                Owners = new[] { new StructureProxySourceOwner { NodeId = 2 }, new StructureProxySourceOwner { NodeId = 3 } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 }, new StructureProxySourceNode { ParentId = 0 },
                    new StructureProxySourceNode { ParentId = 1 }, new StructureProxySourceNode { ParentId = 1 } }
            };
            var owners = new System.Collections.Generic.HashSet<int> { 0 };
            Assert.AreEqual(1,StructureProxyPersistentBuilder.RecoveryAssemblyId(input,owners));
            owners.Add(1); Assert.AreEqual(-1,StructureProxyPersistentBuilder.RecoveryAssemblyId(input,owners));
            owners.Remove(1); input.Nodes[2].ParentId = 0;
            Assert.AreEqual(-1,StructureProxyPersistentBuilder.RecoveryAssemblyId(input,owners));
            input.Nodes[2].ParentId = -1;
            Assert.AreEqual(-1,StructureProxyPersistentBuilder.RecoveryAssemblyId(input,owners));
            input.Nodes = null;
            Assert.AreEqual(-1,StructureProxyPersistentBuilder.RecoveryAssemblyId(input,owners));
        }

        [Test]
        public void TJunctionIntervalsConnectToTwoFixedPrimaryPlanes()
        {
            var result = Prove(Node(0,4,0),Node(1,2,1));
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]);
        }
        [Test]
        public void DisconnectedIslandCannotBorrowAnchors()
        {
            var result = Prove(Node(0,4,0),Node(1,2,1),Node(6,7));
            Assert.IsTrue(result[0]); Assert.IsFalse(result[2]);
        }
        [Test]
        public void OneContactComponentIsNotSupported()
        {
            foreach (bool proven in Prove(Node(0,4,0),Node(1,2))) Assert.IsFalse(proven);
        }
        [Test]
        public void HoleAndPointContactDoNotConnect()
        {
            foreach (bool proven in Prove(Node(0,1,0),Node(1,2,1),Node(3,4,2))) Assert.IsFalse(proven);
        }
        [Test]
        public void NarrowConnectorCanJoinOnlyOverlappingSourceIntervals()
        {
            var result = Prove(Node(0,1,0),Node(.95f,1.05f),Node(1,2,1));
            foreach (bool proven in result) Assert.IsTrue(proven);
        }
        [Test]
        public void RejectedVisibilityConnectorDisqualifiesBothSidesOnSecondPass()
        {
            var left = Node(0,1,0); var connector = Node(.95f,1.05f); var right = Node(1,2,1);
            foreach (bool proven in Prove(left,connector,right)) Assert.IsTrue(proven);
            connector.Enabled = false;
            foreach (bool proven in Prove(left,connector,right)) Assert.IsFalse(proven);
        }

        [Test]
        public void DifferentOwnersCannotPropagateSupport()
        {
            var other = Node(1,2,1); other.Owners.Clear(); other.Owners.Add(1);
            foreach (bool proven in Prove(Node(0,4,0),other)) Assert.IsFalse(proven);
        }
        [Test]
        public void WorkExhaustionRejectsEntireProof()
        {
            var result = StructureProxySourceGapRecovery.Supported(new[] { Node(0,4,0),Node(1,2,1) },
                .0001f,.01f,1,(a,b) => true,CancellationToken.None);
            foreach (bool proven in result) Assert.IsFalse(proven);
        }
        [Test]
        public void DirectProofSurvivesUnrelatedDenseWorkExhaustion()
        {
            var direct = Node(100,101,0); direct.Anchors.Add(1,new Vector3(101,0,0));
            var nodes = new StructureProxySourceGapRecovery.Node[40]; nodes[0] = direct;
            for (int i = 1; i < nodes.Length; ++i) nodes[i] = Node(0,1,2);
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,10,
                (a,b) => a != b,CancellationToken.None,out bool exhausted);
            Assert.IsTrue(exhausted);
            Assert.IsTrue(result[0], "Independent fixed-anchor proof must survive expansion work exhaustion");
            for (int i = 1; i < result.Length; ++i) Assert.IsFalse(result[i]);
        }

        [Test]
        public void AnchoredComponentIgnoresManyRemoteUnanchoredNodes()
        {
            var nodes = new StructureProxySourceGapRecovery.Node[1003];
            nodes[0] = Node(0,1,0); nodes[1] = Node(.95f,1.05f); nodes[2] = Node(1,2,1);
            for (int i = 3; i < nodes.Length; ++i) nodes[i] = Node(100,101);
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,500,
                (a,b) => a != b,CancellationToken.None,out bool exhausted);
            Assert.IsFalse(exhausted, "Disconnected unanchored density must not consume expansion budget");
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]); Assert.IsTrue(result[2]);
            for (int i = 3; i < result.Length; ++i) Assert.IsFalse(result[i]);
        }

        [Test]
        public void ExhaustionReportsExactBudgetPhaseAndCounters()
        {
            var result = StructureProxySourceGapRecovery.Supported(new[] { Node(0,4,0), Node(1,2,1) },
                .0001f,.01f,1,(a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsTrue(exhausted);
            Assert.AreEqual(2,work.NodeCount); Assert.AreEqual(2,work.AnchorSeeds);
            Assert.AreEqual("global-edge-tree-visits",work.ExhaustionPhase);
            Assert.AreEqual(2,work.EdgeTreeVisits); Assert.AreEqual(0,work.EdgeTests);
            Assert.IsFalse(result[0]); Assert.IsFalse(result[1]);
        }

        [Test]
        public void ScatteredBoundaryEdgesUseSpatialIndexInsteadOfCartesianProduct()
        {
            var left = Node(0,1,0); var right = Node(0,1,1);
            // Same broad bounds, many disjoint edges, contact deliberately last.
            left.Edges.Clear(); right.Edges.Clear();
            for (int i = 0; i < 300; ++i)
            {
                left.Edges.Add((new Vector3(0,i*3,0),new Vector3(1,i*3,0)));
                right.Edges.Add((new Vector3(0,i*3+1,0),new Vector3(1,i*3+1,0)));
            }
            left.Edges.Add((new Vector3(0,1000,0),new Vector3(1,1000,0)));
            right.Edges.Add((new Vector3(0,1000,0),new Vector3(1,1000,0)));
            right.Anchors[1] = new Vector3(1,0,0);
            var result = StructureProxySourceGapRecovery.Supported(new[] { left,right },.0001f,.01f,20000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsFalse(exhausted); Assert.IsTrue(result[0]); Assert.IsTrue(result[1]);
            Assert.Less(work.EdgeTests,100, "Only spatially intersecting edges need interval tests");
        }

        [TestCase(.039f, false)]
        [TestCase(.04f, true)]
        [TestCase(.041f, true)]
        public void ConfiguredAreaFloorControlsNarrowConnectorEligibility(float connectorArea, bool expected)
        {
            var left = Node(0,1,0); var connector = Node(.95f,1.05f); var right = Node(1,2,1);
            connector.Enabled = StructureProxySourceGapRecovery.EligibleArea(connectorArea,.04f);
            foreach (bool proven in Prove(left,connector,right)) Assert.AreEqual(expected,proven);
        }

        [Test]
        public void ProvenComponentSurvivesLaterUnrelatedExpansionExhaustion()
        {
            var nodes = new StructureProxySourceGapRecovery.Node[203];
            nodes[0] = Node(0,1,0); nodes[1] = Node(.95f,1.05f); nodes[2] = Node(1,2,1);
            for (int i = 3; i < nodes.Length; ++i) nodes[i] = Node(100,101,2);
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,1000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted);
            Assert.IsTrue(exhausted);
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]); Assert.IsTrue(result[2]);
            for (int i = 3; i < result.Length; ++i) Assert.IsFalse(result[i], "One-anchor dense component has no qualifying proof");
        }

        [Test]
        public void UnverifiedBridgeDoesNotInheritProvenComponentSupport()
        {
            var left = Node(0,1,0); var right = Node(.5f,1.5f,1); var disconnected = Node(2,3);
            var result = Prove(left,right,disconnected);
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]); Assert.IsFalse(result[2]);
        }

        static StructureProxySourceGapRecovery.Node[] ExactChain(int count)
        {
            var nodes = new StructureProxySourceGapRecovery.Node[count];
            for (int i = 0; i < count; ++i)
            {
                nodes[i] = Node(i,i+1,i == 0 ? 0 : i == count-1 ? 1 : -1);
                if (i+1 < count) nodes[i].Edges.Add((new Vector3(i+1,0,0),new Vector3(i+2,0,0)));
            }
            return nodes;
        }

        [Test]
        public void ExactEdgeChainIsProvenBeforeUnrelatedExpansionExhausts()
        {
            var chain = ExactChain(12); var nodes = new StructureProxySourceGapRecovery.Node[212];
            Array.Copy(chain,nodes,chain.Length);
            for (int i = chain.Length; i < nodes.Length; ++i) nodes[i] = Node(100,101,2);
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,1000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsTrue(exhausted); Assert.Greater(work.ExactEdgeMatches,0);
            for (int i = 0; i < chain.Length; ++i) Assert.IsTrue(result[i]);
            for (int i = chain.Length; i < nodes.Length; ++i) Assert.IsFalse(result[i]);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExactChainCannotCrossRejectedVisibilityOrOwnerMismatch(bool differentOwner)
        {
            var nodes = ExactChain(5);
            foreach (bool supported in Prove(nodes)) Assert.IsTrue(supported);
            if (differentOwner) { nodes[2].Owners.Clear(); nodes[2].Owners.Add(99); }
            else nodes[2].Enabled = false;
            foreach (bool supported in Prove(nodes)) Assert.IsFalse(supported);
        }

        [Test]
        public void ExactChainProducesDeterministicProofAndWorkCounters()
        {
            var nodes = ExactChain(8);
            var first = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,10000,
                (x,y) => x != y,CancellationToken.None,out bool exhaustedA,out var a);
            var second = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,10000,
                (x,y) => x != y,CancellationToken.None,out bool exhaustedB,out var b);
            CollectionAssert.AreEqual(first,second); Assert.AreEqual(exhaustedA,exhaustedB);
            Assert.AreEqual(a.ExactEdgeMatches,b.ExactEdgeMatches); Assert.AreEqual(a.TreeVisits,b.TreeVisits);
        }

        [Test]
        public void PersistentCacheKeyIncludesCurrentReconstructionRevision()
        {
            var settings = new RemeshSettings { sourceShape = RemeshShape.StructureProxy };
            settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
            Assert.That(settings.StructureProxyKey, Does.Contain("|persistent" + StructureProxyPersistentBuilder.Revision));
            Assert.That(settings.StructureProxyKey, Does.Not.Contain("|persistent19|"));
        }

        [Test]
        public void AnchorCoreRetainsConnectingRoofButExcludesDanglingDecorationCycle()
        {
            var nodes = ExactChain(3);
            var branchA = Node(20,21); var branchB = Node(21,22);
            nodes[1].Edges.Add((new Vector3(20,0,0),new Vector3(21,0,0)));
            nodes[1].Edges.Add((new Vector3(22,0,0),new Vector3(23,0,0)));
            branchA.Edges.Add((new Vector3(21,0,0),new Vector3(22,0,0)));
            branchB.Edges.Add((new Vector3(22,0,0),new Vector3(23,0,0)));
            var result = Prove(nodes[0],nodes[1],nodes[2],branchA,branchB);
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]); Assert.IsTrue(result[2]);
            Assert.IsFalse(result[3]); Assert.IsFalse(result[4]);
        }

        [Test]
        public void IncompatiblePrimaryAnchorsDoNotEstablishCore()
        {
            var nodes = ExactChain(4); nodes[3].Anchors.Clear(); nodes[3].Anchors.Add(0,new Vector3(3,0,0));
            foreach (bool supported in Prove(nodes)) Assert.IsFalse(supported);
        }

        [Test]
        public void ExactBucketUsesConcreteOwnerWitnessAndRebuildsWithoutMixedOwnerBridge()
        {
            var a = Node(0,1,0); a.Owners.Clear(); a.Owners.Add(1);
            var bridge = Node(0,1); bridge.Owners.Clear(); bridge.Owners.Add(1); bridge.Owners.Add(2);
            var c = Node(0,1,1); c.Anchors[1] = Vector3.right; c.Owners.Clear(); c.Owners.Add(2);
            var unrelated = Node(0,1); unrelated.Owners.Clear(); unrelated.Owners.Add(3);
            var before = Prove(a,bridge,c,unrelated);
            Assert.IsTrue(before[0]); Assert.IsTrue(before[1]); Assert.IsTrue(before[2]); Assert.IsFalse(before[3]);
            bridge.Enabled = false;
            foreach (bool supported in Prove(a,bridge,c,unrelated)) Assert.IsFalse(supported,
                "Intersecting owner sets are not transitive; no direct A-C edge exists without the bridge");
        }

        [Test]
        public void RepeatedAnchorPathsPublishSharedBlockOnlyOnce()
        {
            const int count = 30; var nodes = new StructureProxySourceGapRecovery.Node[count];
            for (int i = 0; i < count; ++i)
            { nodes[i] = Node(0,1,i); nodes[i].Anchors[i] = new Vector3(i,0,0); }
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,12000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted);
            Assert.IsFalse(exhausted, "Repeated compatible paths must not republish the same block");
            foreach (bool supported in result) Assert.IsTrue(supported);
        }

        [Test]
        public void AlreadyPublishedBlockSkipsRedundantAnchorFactPairs()
        {
            const int count = 40; var nodes = new StructureProxySourceGapRecovery.Node[count];
            for (int i = 0; i < count; ++i)
            { nodes[i] = Node(0,1,i); nodes[i].Anchors[i] = new Vector3(i,0,0); }
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,20000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsFalse(exhausted);
            foreach (bool supported in result) Assert.IsTrue(supported);
            Assert.AreEqual(1,work.CoreAnchorPairs,
                "One complete compatible path proves this block; other occurrence pairs add nothing");
        }

        [Test]
        public void TwoAnchorsAtOneVertexCannotPublishItsDanglingBlock()
        {
            var a = Node(0,1,0); a.Anchors.Add(1,Vector3.right);
            var branch = Node(0,1);
            var result = Prove(a,branch);
            Assert.IsTrue(result[0]); Assert.IsFalse(result[1]);
        }

        [Test]
        public void GlobalEdgeIndexIgnoresOverlappingPatchBoxesWithDisjointBoundaries()
        {
            var nodes = new StructureProxySourceGapRecovery.Node[403];
            nodes[0] = Node(0,1,0); nodes[1] = Node(.95f,1.05f); nodes[2] = Node(1,2,1);
            for (int i = 3; i < nodes.Length; ++i)
            {
                var node = Node(-100,-99); node.Edges.Clear();
                node.Edges.Add((new Vector3(-100,-100-i,0),new Vector3(-99,-100-i,0)));
                node.Edges.Add((new Vector3(99,100+i,0),new Vector3(100,100+i,0)));
                nodes[i] = node;
            }
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,1000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsFalse(exhausted);
            Assert.IsTrue(result[0]); Assert.IsTrue(result[1]); Assert.IsTrue(result[2]);
            for (int i = 3; i < nodes.Length; ++i) Assert.IsFalse(result[i]);
            Assert.Less(work.EdgeTests,20, "Broad patch boxes must not generate unrelated segment comparisons");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GlobalEdgeBroadphaseDoesNotProveTinyGapOrCrossingEdges(bool crossing)
        {
            var a = Node(0,1,0); var b = Node(1.0003f,2,1);
            if (crossing)
            { b.Edges.Clear(); b.Edges.Add((new Vector3(.5f,-1,0),new Vector3(.5f,1,0))); }
            foreach (bool supported in Prove(a,b)) Assert.IsFalse(supported);
        }

        static StructureProxySourceGapRecovery.Node[] NearSeamExactChain()
        {
            var inner = ExactChain(4); var nodes = new StructureProxySourceGapRecovery.Node[6];
            nodes[0] = Node(0,1,0); nodes[5] = Node(3,4,1);
            for (int i = 0; i < inner.Length; ++i)
            {
                inner[i].Anchors.Clear();
                for (int j = 0; j < inner[i].Edges.Count; ++j)
                { var e = inner[i].Edges[j]; var offset = new Vector3(0,.00005f,0); inner[i].Edges[j] = (e.a+offset,e.b+offset); }
                nodes[i+1] = inner[i];
            }
            return nodes;
        }

        [Test]
        public void ApproximateEntryLazilyExpandsPreviouslyUnseededExactComponent()
        {
            var nodes = NearSeamExactChain();
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,10000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsFalse(exhausted); Assert.Greater(work.LazyExactExpansions,0);
            foreach (bool supported in result) Assert.IsTrue(supported);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LazyExactComponentCannotCrossDisabledOrWrongOwnerConnector(bool wrongOwner)
        {
            var nodes = NearSeamExactChain();
            if (wrongOwner) { nodes[2].Owners.Clear(); nodes[2].Owners.Add(99); }
            else nodes[2].Enabled = false;
            foreach (bool supported in Prove(nodes)) Assert.IsFalse(supported);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ExactClosureAtNearEntrySurvivesQueuedExpansionStarvation(int rejectedConnector)
        {
            var chain = NearSeamExactChain();
            if (rejectedConnector == 1) chain[2].Enabled = false;
            if (rejectedConnector == 2) { chain[2].Owners.Clear(); chain[2].Owners.Add(99); }
            var nodes = new StructureProxySourceGapRecovery.Node[chain.Length + 1];
            Array.Copy(chain,nodes,chain.Length);
            // This initial anchor is queued ahead of all newly reached chain nodes.
            // Its disjoint edges consume the expansion budget before their dequeue.
            var busy = Node(100,101,2); nodes[chain.Length] = busy;
            for (int i = 0; i < 1000; ++i)
                busy.Edges.Add((new Vector3(100+i*2,10,0),new Vector3(101+i*2,10,0)));
            var result = StructureProxySourceGapRecovery.Supported(nodes,.0001f,.01f,1000,
                (a,b) => a != b,CancellationToken.None,out bool exhausted,out var work);
            Assert.IsTrue(exhausted);
            Assert.Greater(work.LazyExactExpansions,0);
            Assert.LessOrEqual(work.VisitedNodes,3,"No inner node may have reached the front of the approximate queue");
            for (int i = 0; i < chain.Length; ++i) Assert.AreEqual(rejectedConnector == 0,result[i]);
            Assert.IsFalse(result[chain.Length]);
        }

        [Test]
        public void CancellationStopsProof()
        {
            Assert.Throws<OperationCanceledException>(() => StructureProxySourceGapRecovery.Supported(
                new[] { Node(0,4,0),Node(1,2,1) },.0001f,.01f,10000,(a,b) => true,new CancellationToken(true)));
        }
    }
}
