using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // FileIdRebind.Drop on the text of a prefab variant of a model, as Unity 6 writes it: what the variant set on a removed
    // node leaves it, what it set on a kept node stays.
    public class FileIdDropTests
    {
        const string Model = "0123456789abcdef0123456789abcdef";
        const string Other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const long Instance = 5000;
        const long RemovedGo = 111, RemovedTransform = 112, KeptGo = 221, KeptTransform = 222;

        static long Inner(long id) => (Instance ^ id) & 0x7FFFFFFFFFFFFFFF;

        static string Variant()
        {
            return
$@"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1001 &{Instance}
PrefabInstance:
  m_ObjectHideFlags: 0
  serializedVersion: 2
  m_Modification:
    serializedVersion: 3
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: {RemovedGo}, guid: {Model}, type: 3}}
      propertyPath: m_IsActive
      value: 0
      objectReference: {{fileID: 0}}
    - target: {{fileID: {KeptGo}, guid: {Model}, type: 3}}
      propertyPath: m_Name
      value: 'a long name
        - target: {{fileID: 113, guid: {Model}, type: 3}}
        - {{fileID: 113, guid: {Model}, type: 3}}
        wrapped'
      objectReference: {{fileID: 0}}
    - target: {{fileID: {KeptGo}, guid: {Model}, type: 3}}
      propertyPath: m_TagString
      value: 'm_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}'
      objectReference: {{fileID: 0}}
    - target: {{fileID: {KeptGo}, guid: {Model}, type: 3}}
      propertyPath: m_StaticEditorFlags
      value: 4
      objectReference: {{fileID: {RemovedTransform}, guid: {Model}, type: 3}}
    m_RemovedComponents:
    - {{fileID: 113, guid: {Model}, type: 3}}
    m_RemovedGameObjects: []
    m_AddedGameObjects:
    - targetCorrespondingSourceObject: {{fileID: {RemovedTransform}, guid: {Model}, type: 3}}
      insertIndex: -1
      addedObject: {{fileID: 700}}
    m_AddedComponents:
    - targetCorrespondingSourceObject: {{fileID: {RemovedGo}, guid: {Model}, type: 3}}
      insertIndex: -1
      addedObject: {{fileID: 800}}
    - targetCorrespondingSourceObject: {{fileID: {KeptGo}, guid: {Model}, type: 3}}
      insertIndex: -1
      addedObject: {{fileID: 900}}
  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}
--- !u!1 &{Inner(RemovedGo)} stripped
GameObject:
  m_CorrespondingSourceObject: {{fileID: {RemovedGo}, guid: {Model}, type: 3}}
  m_PrefabInstance: {{fileID: {Instance}}}
  m_PrefabAsset: {{fileID: 0}}
--- !u!4 &{Inner(RemovedTransform)} stripped
Transform:
  m_CorrespondingSourceObject: {{fileID: {RemovedTransform}, guid: {Model}, type: 3}}
  m_PrefabInstance: {{fileID: {Instance}}}
  m_PrefabAsset: {{fileID: 0}}
--- !u!1 &{Inner(KeptGo)} stripped
GameObject:
  m_CorrespondingSourceObject: {{fileID: {KeptGo}, guid: {Model}, type: 3}}
  m_PrefabInstance: {{fileID: {Instance}}}
  m_PrefabAsset: {{fileID: 0}}
--- !u!65 &800
BoxCollider:
  m_GameObject: {{fileID: {Inner(RemovedGo)}}}
  m_Enabled: 1
--- !u!65 &900
BoxCollider:
  m_GameObject: {{fileID: {Inner(KeptGo)}}}
  m_Enabled: 1
--- !u!1 &600
GameObject:
  m_Component:
  - component: {{fileID: 700}}
  - component: {{fileID: 701}}
  m_Name: Added
--- !u!4 &700
Transform:
  m_GameObject: {{fileID: 600}}
  m_Children:
  - {{fileID: 710}}
  m_Father: {{fileID: {Inner(RemovedTransform)}}}
--- !u!54 &701
Rigidbody:
  m_GameObject: {{fileID: 600}}
--- !u!1 &610
GameObject:
  m_Component:
  - component: {{fileID: 710}}
  m_Name: AddedChild
--- !u!4 &710
Transform:
  m_GameObject: {{fileID: 610}}
  m_Children: []
  m_Father: {{fileID: 700}}
--- !u!137 &960
SkinnedMeshRenderer:
  m_GameObject: {{fileID: {Inner(KeptGo)}}}
  m_Bones:
  - {{fileID: 710}}
  - {{fileID: 1, guid: {Other}, type: 3}}
--- !u!114 &970
MonoBehaviour:
  m_GameObject: {{fileID: {Inner(KeptGo)}}}
  m_Enabled: 1
  m_Father: {{fileID: 700}}
  m_Children:
  - {{fileID: 710}}
  - {{fileID: 1, guid: {Other}, type: 3}}
  note: 'see {{fileID: 710}}'
  <Target>k__BackingField: {{fileID: 710}}
  long: 'Example:

    {{fileID: 710}}'
  quoted: ""a \""quote\""
    {{fileID: 710}}""
--- !u!205 &950
LODGroup:
  m_GameObject: {{fileID: {Inner(KeptGo)}}}
  m_LODs:
  - screenRelativeHeight: 0.5
    renderers:
    - renderer: {{fileID: 800}}
  m_Other: {{fileID: 1, guid: {Other}, type: 2}}
";
        }

        [Test]
        public void WhatAVariantSetOnARemovedNodeLeavesItAndTheRestStays()
        {
            var count = new FileIdRebind.Dropped();
            string text = FileIdRebind.Drop(Variant(), Model, new HashSet<long> { RemovedGo, RemovedTransform, 113 }, count, out var gone);

            StringAssert.DoesNotContain($"fileID: {RemovedGo}, guid: {Model}", text, "no override of the removed node");
            StringAssert.DoesNotContain($"fileID: {RemovedTransform}, guid: {Model}", text, "no reference to it");
            StringAssert.DoesNotContain($"&{Inner(RemovedGo)}", text, "its stripped object goes");
            StringAssert.DoesNotContain($"&{Inner(RemovedTransform)}", text);
            foreach (string id in new[] { "&800", "&600", "&700", "&701", "&610", "&710" })
                StringAssert.DoesNotContain(id, text, "what was added to it goes with everything below");
            StringAssert.Contains("m_RemovedComponents: []", text, "an emptied list is written as Unity writes one");
            StringAssert.Contains("m_AddedGameObjects: []", text);
            StringAssert.Contains("m_StaticEditorFlags", text, "an override of a kept node stays");
            StringAssert.Contains($"value: 'a long name\n        - target: {{fileID: 113, guid: {Model}, type: 3}}\n"
                + $"        - {{fileID: 113, guid: {Model}, type: 3}}\n        wrapped'", text,
                "with its value over several lines, text in it that reads like an override or a removed entry kept");
            StringAssert.Contains("objectReference: {fileID: 0}\n    m_RemovedComponents", text, "its reference to the removed node names nothing");
            StringAssert.Contains($"&{Inner(KeptGo)} stripped", text);
            StringAssert.Contains("&900", text, "a component added to a kept node stays");
            StringAssert.Contains("addedObject: {fileID: 900}", text);
            StringAssert.Contains("- renderer: {fileID: 0}", text, "a LOD slot of a removed renderer names nothing");
            StringAssert.Contains($"m_Bones:\n  - {{fileID: 0}}\n  - {{fileID: 1, guid: {Other}, type: 3}}", text,
                "a bone of a deleted object keeps its slot, naming nothing, so the bind poses still pair up");
            StringAssert.Contains($"m_Other: {{fileID: 1, guid: {Other}, type: 2}}", text);
            StringAssert.Contains("&970", text, "a script whose field is named as a Transform's parent is no child: it stays");
            StringAssert.Contains("  m_Father: {fileID: 0}\n", text, "its reference names nothing");
            StringAssert.Contains($"  m_Children:\n  - {{fileID: 0}}\n  - {{fileID: 1, guid: {Other}, type: 3}}", text,
                "a script's list named as a Transform's children keeps its slots");
            StringAssert.Contains("note: 'see {fileID: 710}'", text, "text in a string is no reference");
            StringAssert.Contains("  <Target>k__BackingField: {fileID: 0}", text, "an auto-property's reference names nothing either");
            StringAssert.Contains($"value: 'm_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}'", text,
                "an override's text that reads like the instance's source is kept, and does not hide the real one");
            StringAssert.Contains("  long: 'Example:\n\n    {fileID: 710}'", text, "nor text in a string over several lines");
            StringAssert.Contains("    {fileID: 710}\"", text, "nor in a double-quoted one");
            Assert.AreEqual(2, count.overrides, "the removed node's override and its removed component's entry");
            Assert.AreEqual(2, count.added);
            CollectionAssert.IsSubsetOf(new long[] { Inner(RemovedGo), Inner(RemovedTransform), 600, 700, 701, 610, 710, 800 }, gone);
            CollectionAssert.DoesNotContain(gone, Inner(KeptGo));
            CollectionAssert.DoesNotContain(gone, 900L);
        }

        [Test]
        public void AFileThatDoesNotNameTheModelIsLeftAsItIs()
        {
            string text = Variant().Replace(Model, Other);
            var count = new FileIdRebind.Dropped();
            Assert.AreEqual(text, FileIdRebind.Drop(text, Model, new HashSet<long> { RemovedGo }, count, out var gone));
            Assert.IsFalse(count.Any);
            Assert.IsEmpty(gone);
        }
    }
}
