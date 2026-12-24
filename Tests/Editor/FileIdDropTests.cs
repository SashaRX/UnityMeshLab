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
            StringAssert.Contains("  m_LODs:\n  - screenRelativeHeight: 0.5\n    renderers: []\n  m_Other", text,
                "a LOD slot of a removed renderer with nothing in its place goes, the group's last level stays");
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

        // Small independent fixtures with literal local IDs: object 8 of instance 1024 is 1032. The expected
        // documents are written out instead of going through the same hierarchy/list discovery as Drop.
        static string OneInstance(string guid)
            => $"%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!1001 &1024\nPrefabInstance:\n"
                + "  m_Modification:\n    m_TransformParent: {fileID: 0}\n    m_Modifications: []\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {guid}, type: 3}}\n";

        [TestCase(1, "GameObject", "m_Component", "component: ", true)]
        [TestCase(4, "Transform", "m_Children", "", true)]
        [TestCase(224, "RectTransform", "m_Children", "", true)]
        [TestCase(1660057539, "SceneRoots", "m_Roots", "", true)]
        [TestCase(114, "MonoBehaviour", "m_Component", "", false)]
        [TestCase(114, "MonoBehaviour", "m_Children", "", false)]
        [TestCase(114, "MonoBehaviour", "m_Roots", "", false)]
        public void OnlyTheActualHierarchyListsRemoveSlots(int type, string document, string field, string itemKey, bool structural)
        {
            string before = OneInstance(Model) + $"--- !u!{type} &2000\n{document}:\n"
                + $"  {field}:\n  - {itemKey}{{fileID: 1032}}\n  - {itemKey}{{fileID: 3000}}\n"
                + $"  untouched: {{fileID: 8, guid: {Other}, type: 3}}\n";
            string expected = before.Replace($"  - {itemKey}{{fileID: 1032}}\n",
                structural ? "" : $"  - {itemKey}{{fileID: 0}}\n");
            var count = new FileIdRebind.Dropped();

            Assert.AreEqual(expected, FileIdRebind.Drop(before, Model, new[] { 8L }, count, out var gone));
            Assert.AreEqual(1, count.cleared);
            CollectionAssert.AreEquivalent(new[] { 1032L }, gone);
            var repeated = new FileIdRebind.Dropped();
            Assert.AreEqual(expected, FileIdRebind.Drop(expected, Model, new[] { 8L }, repeated, out _));
            Assert.IsFalse(repeated.Any, "repeating the cleanup must not remove the next slot");
        }

        [TestCase(1, "GameObject", "m_Component", "component: ")]
        [TestCase(4, "Transform", "m_Children", "")]
        [TestCase(224, "RectTransform", "m_Children", "")]
        [TestCase(1660057539, "SceneRoots", "m_Roots", "")]
        public void AHierarchyFieldNameInANestedMappingKeepsItsSlots(int type, string document, string field, string itemKey)
        {
            string before = OneInstance(Model) + $"--- !u!{type} &2000\n{document}:\n"
                + $"  data:\n    {field}:\n    - {itemKey}{{fileID: 1032}}\n    - {itemKey}{{fileID: 3000}}\n";
            string expected = before.Replace($"    - {itemKey}{{fileID: 1032}}", $"    - {itemKey}{{fileID: 0}}");

            Assert.AreEqual(expected, FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(), out _));
        }

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void ScalarTextStaysByteForByteWhileRealReferencesAreCleared(string newline)
        {
            string textFields = "  quotedLocal: 'Example: {fileID: 1032}'\n"
                + $"  quotedSource: \"Example: {{fileID: 8, guid: {Model}, type: 3}}\"\n"
                + "  escaped: 'It''s text:\n    {fileID: 1032}'\n"
                + "  literal: |-\n    {fileID: 1032}\n"
                + $"    {{fileID: 8, guid: {Model}, type: 3}}\n\n"
                + "  folded: >-\n    {fileID: 1032}\n"
                + $"    {{fileID: 8, guid: {Model}, type: 3}}\n";
            string prefix = OneInstance(Model) + "--- !u!114 &2000\nMonoBehaviour:\n" + textFields;
            string untouched = $"  other: {{fileID: 8, guid: {Other}, type: 3}}\n"
                + "  kept: {fileID: 3000}\n  flag: 17\n";
            string before = prefix + "  local: {fileID: 1032}\n"
                + $"  external: {{fileID: 8, guid: {Model}, type: 3}}\n" + untouched;
            string expected = prefix + "  local: {fileID: 0}\n  external: {fileID: 0}\n" + untouched;
            var count = new FileIdRebind.Dropped();

            Assert.AreEqual(expected.Replace("\n", newline), FileIdRebind.Drop(before.Replace("\n", newline), Model,
                new[] { 8L }, count, out var gone));
            Assert.AreEqual(2, count.cleared, "only the two actual reference mappings");
            CollectionAssert.AreEquivalent(new[] { 1032L }, gone);
        }

        [TestCase("<Target>k__BackingField")]
        [TestCase("цель")]
        public void SerializedFieldNamesWithCompilerCharactersOrUnicodeStillDistinguishTextFromReferences(string field)
        {
            string textFields = $"  single:\n    {field}: 'Example: {{fileID: 1032}}'\n"
                + $"  wrapped:\n    {field}: 'example\n      {{fileID: 8, guid: {Model}, type: 3}}\n      end'\n"
                + $"  block:\n    {field}: |\n      {{fileID: 1032}}\n";
            string prefix = OneInstance(Model) + "--- !u!114 &2000\nMonoBehaviour:\n" + textFields;
            string before = prefix + $"  {field}: {{fileID: 1032}}\n"
                + $"  data:\n    {field}: {{fileID: 8, guid: {Model}, type: 3}}\n";
            string expected = prefix + $"  {field}: {{fileID: 0}}\n  data:\n    {field}: {{fileID: 0}}\n";
            var count = new FileIdRebind.Dropped();

            Assert.AreEqual(expected, FileIdRebind.Drop(before, Model, new[] { 8L }, count, out _));
            Assert.AreEqual(2, count.cleared);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASourcePrefabMentionedInAnOverrideDoesNotOwnTheInstance(bool multiline)
        {
            string text = multiline
                ? $"'example\n        m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}\n        end'"
                : $"'m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}'";
            string before = OneInstance(Other).Replace("    m_Modifications: []\n",
                $"    m_Modifications:\n    - target: {{fileID: 9, guid: {Other}, type: 3}}\n"
                + $"      propertyPath: m_Name\n      value: {text}\n      objectReference: {{fileID: 0}}\n")
                + "--- !u!4 &1032 stripped\nTransform:\n"
                + $"  m_CorrespondingSourceObject: {{fileID: 8, guid: {Other}, type: 3}}\n"
                + "  m_PrefabInstance: {fileID: 1024}\n";
            var count = new FileIdRebind.Dropped();

            Assert.AreEqual(before, FileIdRebind.Drop(before, Model, new[] { 8L }, count, out var gone),
                "the foreign instance, its file IDs and its text override are all unrelated to the removed model");
            Assert.IsEmpty(gone);
            Assert.IsFalse(count.Any);
        }

        [Test]
        public void AScriptsFatherReferenceIsClearedWithoutDeletingTheComponentOrItsObject()
        {
            string before = OneInstance(Model) + "--- !u!1 &2000\nGameObject:\n"
                + "  m_Component:\n  - component: {fileID: 2001}\n  m_Name: Kept\n"
                + "--- !u!114 &2001\nMonoBehaviour:\n  m_GameObject: {fileID: 2000}\n"
                + "  m_Father: {fileID: 1032}\n  data:\n    m_GameObject: {fileID: 1032}\n  flag: 17\n";
            string expected = before.Replace("  m_Father: {fileID: 1032}", "  m_Father: {fileID: 0}")
                .Replace("    m_GameObject: {fileID: 1032}", "    m_GameObject: {fileID: 0}");

            Assert.AreEqual(expected, FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone));
            CollectionAssert.AreEquivalent(new[] { 1032L }, gone);
        }

        [TestCase(4, "Transform")]
        [TestCase(224, "RectTransform")]
        public void ARealChildTakesItsObjectAndComponentsWithIt(int type, string document)
        {
            string prefix = OneInstance(Model);
            const string kept = "--- !u!21 &3000\nMaterial:\n  m_Name: Kept\n";
            string before = prefix + "--- !u!1 &2000\nGameObject:\n  m_Name: Child\n"
                + $"--- !u!{type} &2001\n{document}:\n  m_GameObject: {{fileID: 2000}}\n  m_Father: {{fileID: 1032}}\n"
                + "--- !u!65 &2002\nBoxCollider:\n  m_GameObject: {fileID: 2000}\n" + kept;

            Assert.AreEqual(prefix + kept, FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone));
            CollectionAssert.AreEquivalent(new[] { 1032L, 2000L, 2001L, 2002L }, gone);
        }

        [Test]
        public void AParentFieldInAQuotedOverrideDoesNotDeleteANestedInstance()
        {
            // Field order in a YAML mapping does not change the ownership: the real parent is in m_Modification;
            // the earlier same-name line is only the content of a string override.
            string before = OneInstance(Model) + "--- !u!1001 &2048\nPrefabInstance:\n  m_Modification:\n"
                + $"    m_Modifications:\n    - target: {{fileID: 9, guid: {Other}, type: 3}}\n"
                + "      propertyPath: m_Name\n      value: 'example\n        m_TransformParent: {fileID: 1032}\n        end'\n"
                + "      objectReference: {fileID: 0}\n    m_TransformParent: {fileID: 0}\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}\n"
                + "--- !u!4 &2057 stripped\nTransform:\n  m_PrefabInstance: {fileID: 2048}\n";

            Assert.AreEqual(before, FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone));
            CollectionAssert.AreEquivalent(new[] { 1032L }, gone);
        }

        [Test]
        public void ANestedInstanceUnderTheRemovedTransformTakesItsObjectsWithIt()
        {
            string prefix = OneInstance(Model);
            const string kept = "--- !u!21 &3000\nMaterial:\n  m_Name: Kept\n";
            string before = prefix + "--- !u!1001 &2048\nPrefabInstance:\n  m_Modification:\n"
                + "    m_TransformParent: {fileID: 1032}\n    m_Modifications: []\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}\n"
                + "--- !u!4 &2057 stripped\nTransform:\n  m_PrefabInstance: {fileID: 2048}\n"
                + "--- !u!1 &2058 stripped\nGameObject:\n  m_PrefabInstance: {fileID: 2048}\n" + kept;

            Assert.AreEqual(prefix + kept, FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone));
            CollectionAssert.AreEquivalent(new[] { 1032L, 2048L, 2057L, 2058L }, gone);
        }

        [Test]
        public void ADeletedNestedInstanceTakesItsImplicitObjectsWithIt()
        {
            // The nested prefab's objects no override names have no document here: they leave by the IDs the instance
            // gives them, and a reference to one is cleared as to any removed object.
            string prefix = OneInstance(Model);
            string before = prefix + "--- !u!1001 &2048\nPrefabInstance:\n  m_Modification:\n"
                + "    m_TransformParent: {fileID: 1032}\n    m_Modifications: []\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}\n"
                + "--- !u!114 &3000\nMonoBehaviour:\n  m_Target: {fileID: 2088}\n  m_Kept: {fileID: 3000}\n";
            var asked = new List<string>();
            string after = FileIdRebind.Drop(before, Model, new[] { 8L }, new FileIdRebind.Dropped(),
                guid => { asked.Add(guid); return new[] { 40L, 41L }; }, out var gone);

            Assert.AreEqual(prefix + "--- !u!114 &3000\nMonoBehaviour:\n  m_Target: {fileID: 0}\n  m_Kept: {fileID: 3000}\n", after);
            CollectionAssert.AreEqual(new[] { Other }, asked);
            CollectionAssert.AreEquivalent(new[] { 1032L, 2048L, 2048L ^ 40, 2048L ^ 41 }, gone);
        }

        [Test]
        public void ASceneObjectStandingForARemovedOneGoesByWhatItStandsFor()
        {
            // A scene names an instance's object by an ID of its own, not by the instance's ID ^ the source's: the stripped
            // document leaves by its m_CorrespondingSourceObject, with a child added under it, and a reference to it is cleared.
            string prefix = OneInstance(Model);
            string stripped = "--- !u!4 &568911917 stripped\nTransform:\n"
                + $"  m_CorrespondingSourceObject: {{fileID: 8, guid: {Model}, type: 3}}\n"
                + "  m_PrefabInstance: {fileID: 1024}\n  m_PrefabAsset: {fileID: 0}\n";
            const string child = "--- !u!1 &700\nGameObject:\n  m_Component:\n  - component: {fileID: 701}\n  m_Name: AddedInScene\n"
                + "--- !u!4 &701\nTransform:\n  m_GameObject: {fileID: 700}\n  m_Father: {fileID: 568911917}\n";
            const string observer = "--- !u!114 &900\nMonoBehaviour:\n  m_Sources:\n  - sourceTransform: {fileID: 568911917}\n    weight: 0.25\n";

            string after = FileIdRebind.Drop(prefix + stripped + child + observer, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone);

            Assert.AreEqual(prefix + observer.Replace("{fileID: 568911917}", "{fileID: 0}"), after);
            CollectionAssert.AreEquivalent(new[] { 1032L, 568911917L, 700L, 701L }, gone);
        }
    }
}
