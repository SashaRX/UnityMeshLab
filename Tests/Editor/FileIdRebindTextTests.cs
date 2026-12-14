using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class FileIdRebindTextTests
    {
        const string Model = "0123456789abcdef0123456789abcdef";
        const string Other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void DropThenRebindKeepsTextWhileUpdatingRealReferences(string newline)
        {
            string before = $@"%YAML 1.1
--- !u!1001 &1000
PrefabInstance:
  m_Modification:
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: 77, guid: {Model}, type: 3}}
      propertyPath: note
      value: 'Example: {{fileID: 77, guid: {Model}, type: 3}} / {{fileID: 933}}'
      objectReference: {{fileID: 40, guid: {Model}, type: 3}}
    - target: {{fileID: 77, guid: {Model}, type: 3}}
      propertyPath: wrapped
      value: 'Example:
        {{fileID: 933}}
        {{fileID: 77, guid: {Model}, type: 3}}'
      objectReference: {{fileID: 0}}
    - target: {{fileID: 77, guid: {Model}, type: 3}}
      propertyPath: block
      value: >-
        {{fileID: 933}}
        {{fileID: 77, guid: {Model}, type: 3}}
      objectReference: {{fileID: 933}}
  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}
--- !u!4 &933 stripped
Transform:
  m_CorrespondingSourceObject: {{fileID: 77, guid: {Model}, type: 3}}
  m_PrefabInstance: {{fileID: 1000}}
--- !u!114 &9000
MonoBehaviour:
  m_GameObject: {{fileID: 0}}
  local: {{fileID: 933}}
  kept: {{fileID: 88, guid: {Model}, type: 3}}
  foreign: {{fileID: 77, guid: {Other}, type: 3}}
";
            // Literal expectations are independent of the production ID calculation and YAML matching.
            string expected = $@"%YAML 1.1
--- !u!1001 &1000
PrefabInstance:
  m_Modification:
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: 99, guid: {Model}, type: 3}}
      propertyPath: note
      value: 'Example: {{fileID: 77, guid: {Model}, type: 3}} / {{fileID: 933}}'
      objectReference: {{fileID: 0}}
    - target: {{fileID: 99, guid: {Model}, type: 3}}
      propertyPath: wrapped
      value: 'Example:
        {{fileID: 933}}
        {{fileID: 77, guid: {Model}, type: 3}}'
      objectReference: {{fileID: 0}}
    - target: {{fileID: 99, guid: {Model}, type: 3}}
      propertyPath: block
      value: >-
        {{fileID: 933}}
        {{fileID: 77, guid: {Model}, type: 3}}
      objectReference: {{fileID: 907}}
  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}
--- !u!4 &907 stripped
Transform:
  m_CorrespondingSourceObject: {{fileID: 99, guid: {Model}, type: 3}}
  m_PrefabInstance: {{fileID: 1000}}
--- !u!114 &9000
MonoBehaviour:
  m_GameObject: {{fileID: 0}}
  local: {{fileID: 907}}
  kept: {{fileID: 88, guid: {Model}, type: 3}}
  foreign: {{fileID: 77, guid: {Other}, type: 3}}
";
            before = before.Replace("\r\n", "\n").Replace("\n", newline);
            expected = expected.Replace("\r\n", "\n").Replace("\n", newline);
            var count = new FileIdRebind.Dropped();
            string dropped = FileIdRebind.Drop(before, Model, new HashSet<long> { 40 }, count, out _);
            string after = FileIdRebind.Rewrite(dropped, Model, new Dictionary<long, long> { [77] = 99 }, out var inner);

            Assert.AreEqual(expected, after, "Only actual reference values and the moved object's header change");
            Assert.AreEqual(1, count.cleared);
            Assert.AreEqual(1, inner.Count);
            Assert.AreEqual(907, inner[933]);
            string again = FileIdRebind.Drop(after, Model, new HashSet<long> { 40 }, new FileIdRebind.Dropped(), out _);
            Assert.AreEqual(after, FileIdRebind.Rewrite(again, Model, new Dictionary<long, long> { [77] = 99 }, out _),
                "A second cleanup/rebind leaves text, identities and overrides unchanged");
        }

        [Test]
        public void TextNamingAnotherSourceCannotRebindAForeignInstancesLocalIds()
        {
            string text = $@"%YAML 1.1
--- !u!1001 &1000
PrefabInstance:
  m_Modification:
    m_Modifications:
    - target: {{fileID: 77, guid: {Other}, type: 3}}
      propertyPath: note
      value: 'm_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}'
      objectReference: {{fileID: 933}}
  m_SourcePrefab: {{fileID: 100100000, guid: {Other}, type: 3}}
--- !u!4 &933 stripped
Transform:
  m_CorrespondingSourceObject: {{fileID: 77, guid: {Other}, type: 3}}
  m_PrefabInstance: {{fileID: 1000}}
";
            Assert.AreEqual(text, FileIdRebind.Rewrite(text, Model, new Dictionary<long, long> { [77] = 99 }, out var inner));
            Assert.IsEmpty(inner, "The displayed text is not the instance's source asset");
        }

        [TestCase("<Target>k__BackingField", "<Text>k__BackingField", "<Block>k__BackingField", "<Inline>k__BackingField")]
        [TestCase("цель", "описание", "блок", "строка")]
        public void SerializedUnicodeAndAutoPropertyFieldsKeepTheirReferenceAndTextSemantics(
            string referenceKey, string textKey, string blockKey, string inlineKey)
        {
            string before = $@"%YAML 1.1
--- !u!114 &9000
MonoBehaviour:
  m_GameObject: {{fileID: 0}}
  {referenceKey}: {{fileID: 77, guid: {Model}, type: 3}}
  {textKey}: 'Example:
    {{fileID: 77, guid: {Model}, type: 3}}'
  {blockKey}: |
    {{fileID: 77, guid: {Model}, type: 3}}
  {inlineKey}: 'Example: {{fileID: 77, guid: {Model}, type: 3}}'
";
            string expected = $@"%YAML 1.1
--- !u!114 &9000
MonoBehaviour:
  m_GameObject: {{fileID: 0}}
  {referenceKey}: {{fileID: 99, guid: {Model}, type: 3}}
  {textKey}: 'Example:
    {{fileID: 77, guid: {Model}, type: 3}}'
  {blockKey}: |
    {{fileID: 77, guid: {Model}, type: 3}}
  {inlineKey}: 'Example: {{fileID: 77, guid: {Model}, type: 3}}'
";
            Assert.AreEqual(expected, FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [77] = 99 }, out var inner));
            Assert.IsEmpty(inner);
        }
    }
}
