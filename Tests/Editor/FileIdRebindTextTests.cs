using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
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

        [Test]
        public void APresetThatHoldsAnObjectOfTheModelFollowsIt()
        {
            Assert.IsTrue(FileIdRebind.Indexed("Assets/Props/Seat.preset"), "a preset is among the files read for a model's change");
            string before = $@"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!181963792 &2655988077585873504
Preset:
  m_TargetType:
    m_NativeTypeID: 64
  m_Properties:
  - target: {{fileID: 0}}
    propertyPath: m_Convex
    value: 1
    objectReference: {{fileID: 0}}
  - target: {{fileID: 0}}
    propertyPath: m_Mesh
    value: 
    objectReference: {{fileID: 77, guid: {Model}, type: 3}}
";
            CollectionAssert.AreEqual(new[] { 77L }, FileIdRebind.AllIdsIn(FileIdRebind.Naming.Reference, before)[Model]);
            Assert.AreEqual(before.Replace("fileID: 77,", "fileID: 99,"), FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [77] = 99 }, out _));
            Assert.AreEqual(before.Replace($"{{fileID: 77, guid: {Model}, type: 3}}", "{fileID: 0}"),
                FileIdRebind.Drop(before, Model, new[] { 77L }, new FileIdRebind.Dropped(), out _));
        }

        // A model's object as Unity numbers it: 19 digits take a line with a GUID past 80 columns, where Unity breaks it.
        const long Door = 5512345678901234567, DoorNow = -8679921383154817045, Lamp = 4412345678901234567;
        // The object of instance 1000 that stands for Door, by its ID before and after the move.
        const long DoorHere = 5512345678901233775, DoorNowHere = 543450653699957763;

        static string Broken(long id, long here, string guid = Model) => $@"%YAML 1.1
--- !u!1001 &1000
PrefabInstance:
  m_Modification:
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: {id}, guid: {guid},
        type: 3}}
      propertyPath: m_LocalPosition.x
      value: 1
      objectReference: {{fileID: 0}}
    - target: {{fileID: {id}, guid: {guid},
        type: 3}}
      propertyPath: m_LocalScale.y
      value: 2
      objectReference: {{fileID: {id}, guid: {guid},
        type: 3}}
    - target: {{fileID: {Lamp}, guid: {guid},
        type: 3}}
      propertyPath: note
      value: 'Example:
        {{fileID: {Door}, guid: {guid},
        type: 3}}'
      objectReference: {{fileID: {here}}}
    m_RemovedComponents:
    - {{fileID: {id}, guid: {guid},
        type: 3}}
  m_SourcePrefab: {{fileID: 100100000, guid: {guid}, type: 3}}
--- !u!4 &{here} stripped
Transform:
  m_CorrespondingSourceObject: {{fileID: {id}, guid: {guid},
    type: 3}}
  m_PrefabInstance: {{fileID: 1000}}
--- !u!114 &9000
MonoBehaviour:
  m_Mesh: {{fileID: {id}, guid: {guid}, type: 3}}
  m_Links:
  - {{fileID: {id}, guid: {guid},
    type: 3}}
  - {{fileID: {Lamp}, guid: {guid},
    type: 3}}
".Replace("\r\n", "\n");

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void AReferenceUnityBrokeOverTwoLinesMovesLikeOneOnOneLine(string newline)
        {
            string before = Broken(Door, DoorHere).Replace("\n", newline), expected = Broken(DoorNow, DoorNowHere).Replace("\n", newline);
            Assert.AreEqual(expected, FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [Door] = DoorNow }, out var inner),
                "every reference takes the new ID and stays broken where it was; the text of the note does not");
            CollectionAssert.AreEquivalent(new Dictionary<long, long> { [DoorHere] = DoorNowHere }, inner);
            Assert.AreEqual(before, FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [31] = 32 }, out _),
                "a file with nothing moved stays as it is, or every scene would be written again");
        }

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void AnOverrideUnityBrokeOverTwoLinesIsSeenByTheChecks(string newline)
        {
            string text = Broken(Door, DoorHere).Replace("\n", newline);
            CollectionAssert.AreEqual(new[] { Door, Door }, FileIdRebind.AllIdsIn(FileIdRebind.Naming.Placement, text)[Model], "its place and its scale");
            string scaled = FileIdRebind.DivideScaleValues(text, Model, new[] { Door }, 4f, new List<string>());
            Assert.AreEqual(text.Replace("m_LocalScale.y" + newline + "      value: 2", "m_LocalScale.y" + newline + "      value: 0.5"), scaled);
        }

        // A script's fields: behind a name of some fifty letters the line passes 80 columns with the ID already, and Unity breaks
        // it before the GUID.
        static string BehindALongName(string door, string newline) => string.Join(newline, "%YAML 1.1", "--- !u!114 &9000", "MonoBehaviour:",
            "  <MeshOfTheDoorThatIsShownWhenItStandsOpen>k__BackingField: " + door,
            "  <MeshOfTheLampThatHangsAboveTheDoorOutside>k__BackingField: {fileID: " + Lamp + ",", "    guid: " + Model + ", type: 3}",
            "  <MeshOfAnotherModelBesideTheDoorAtTheFront>k__BackingField: {fileID: " + Door + ",", "    guid: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa, type: 3}",
            "  m_Enabled: 1", "");

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void AReferenceUnityBrokeBeforeItsGuidMovesAndIsDroppedToo(string newline)
        {
            string Held(long id) => BehindALongName("{fileID: " + id + "," + newline + "    guid: " + Model + ", type: 3}", newline);
            string before = Held(Door);
            CollectionAssert.AreEqual(new[] { Door, Lamp }, FileIdRebind.AllIdsIn(FileIdRebind.Naming.Reference, before)[Model], "seen by the checks");
            Assert.AreEqual(Held(DoorNow), FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [Door] = DoorNow }, out _),
                "the one of another model with the same ID stays");
            var count = new FileIdRebind.Dropped();
            Assert.AreEqual(BehindALongName("{fileID: 0}", newline), FileIdRebind.Drop(before, Model, new[] { Door }, count, out _));
            Assert.AreEqual(1, count.cleared);
        }

        [Test]
        public void TheSizeSetOnALodGroupOfTheModelGrowsAndNoOtherValueDoes()
        {
            string Set(long id, string property, string value) => $@"    - target: {{fileID: {id}, guid: {Model}, type: 3}}
      propertyPath: {property}
      value: {value}
      objectReference: {{fileID: 0}}
".Replace("\r\n", "\n");
            string Overrides(string size, string y) => "    m_Modifications:\n" + Set(21, "m_Size", size) + Set(21, "m_LocalReferencePoint.y", y)
                + Set(21, "m_FadeMode", "1") + Set(22, "m_Size", "3") + Set(21, "m_LocalReferencePoint.x", "no number");
            var unread = new List<string>();
            Assert.AreEqual(Overrides("7.5", "-1.25"), FileIdRebind.GrowLodGroupValues(Overrides("3", "-0.5"), Model, new[] { 21L }, 2.5f, unread));
            CollectionAssert.AreEqual(new[] { "no number" }, unread);
        }

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void ATextThatReadsLikeAnOverrideKeepsItsNumbers(string newline)
        {
            string target = $"{{fileID: 21, guid: {Model}, type: 3}}";
            string Text(string value) => string.Join(newline, "%YAML 1.1", "--- !u!114 &9000", "MonoBehaviour:", "  m_Note: 'as in", "",
                "    target: " + target, "    propertyPath: m_Size", "    value: 3", "", "    of the prefab'", "--- !u!1001 &1000", "PrefabInstance:", "  m_Modification:",
                "    m_Modifications:", "    - target: " + target, "      propertyPath: m_Size", "      value: " + value, "      objectReference: {fileID: 0}", "");
            Assert.AreEqual(Text("6"), FileIdRebind.GrowLodGroupValues(Text("3"), Model, new[] { 21L }, 2f, new List<string>()));
        }

        [TestCase("\n")]
        [TestCase("\r\n")]
        public void AReferenceUnityBrokeOverTwoLinesIsDroppedWhole(string newline)
        {
            string expected = $@"%YAML 1.1
--- !u!1001 &1000
PrefabInstance:
  m_Modification:
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: {Lamp}, guid: {Model},
        type: 3}}
      propertyPath: note
      value: 'Example:
        {{fileID: {Door}, guid: {Model},
        type: 3}}'
      objectReference: {{fileID: 0}}
    m_RemovedComponents: []
  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}
--- !u!114 &9000
MonoBehaviour:
  m_Mesh: {{fileID: 0}}
  m_Links:
  - {{fileID: 0}}
  - {{fileID: {Lamp}, guid: {Model},
    type: 3}}
".Replace("\r\n", "\n").Replace("\n", newline);
            var count = new FileIdRebind.Dropped();
            string after = FileIdRebind.Drop(Broken(Door, DoorHere).Replace("\n", newline), Model, new[] { Door }, count, out var gone);
            Assert.AreEqual(expected, after, "no half of a reference is left behind");
            Assert.AreEqual(3, count.overrides, "two overrides and the entry of the removed component");
            Assert.AreEqual(3, count.cleared);
            CollectionAssert.AreEquivalent(new[] { DoorHere }, gone);
        }

        // A component whose text Unity saved without quotes and wrapped where a word begins with one: the quote that opens the
        // line below opens no string. Two documents after it name the model too.
        static string Wrapped(string quote, long id) => $@"%YAML 1.1
--- !u!114 &9001
MonoBehaviour:
  m_Note: some words long enough for Unity to go on with them in the line below
    {quote}cause a line has eighty columns
  m_Mesh: {{fileID: {id}, guid: {Model}, type: 3}}
--- !u!4 &9100
Transform:
  m_Father: {{fileID: 0}}
--- !u!114 &9200
MonoBehaviour:
  m_Mesh: {{fileID: {id}, guid: {Model}, type: 3}}
".Replace("\r\n", "\n");

        [TestCase("'", "\n")]
        [TestCase("\"", "\n")]
        [TestCase("'", "\r\n")]
        public void AQuoteAtTheStartOfAWrappedLineHidesNothingAfterIt(string quote, string newline)
        {
            string before = Wrapped(quote, 21).Replace("\n", newline);
            Assert.AreEqual(Wrapped(quote, 22).Replace("\n", newline),
                FileIdRebind.Rewrite(before, Model, new Dictionary<long, long> { [21] = 22 }, out _), "every reference below the text moves");
        }

        // The component with the wrapped text hangs on an object that left: it goes, the documents below it stay.
        [TestCase("'")]
        [TestCase("\"")]
        public void AQuoteAtTheStartOfAWrappedLineTakesNoOtherDocumentWithIt(string quote)
        {
            string instance = $"%YAML 1.1\n--- !u!1001 &1024\nPrefabInstance:\n  m_Modification:\n    m_TransformParent: {{fileID: 0}}\n  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}\n"
                + "--- !u!1 &1032 stripped\nGameObject:\n  m_PrefabInstance: {fileID: 1024}\n";
            string note = $"--- !u!114 &700\nMonoBehaviour:\n  m_GameObject: {{fileID: 1032}}\n  m_Note: some words long enough for Unity to go on below\n    {quote}cause of that\n";
            const string rest = "--- !u!1 &800\nGameObject:\n  m_Name: Kept\n--- !u!4 &801\nTransform:\n  m_GameObject: {fileID: 800}\n";

            string after = FileIdRebind.Drop(instance + note + rest, Model, new[] { 8L }, new FileIdRebind.Dropped(), out var gone);

            StringAssert.DoesNotContain("&700", after);
            StringAssert.EndsWith(rest, after);
            CollectionAssert.DoesNotContain(gone, 800L);
        }

        [Test]
        public void ADocumentEndsAStringThatNothingClosed()
        {
            const string text = "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n  m_Note: 'never closed\n--- !u!114 &2\nMonoBehaviour:\n  m_Mesh: {fileID: 21, guid: " + Model + ", type: 3}\n";
            StringAssert.Contains("fileID: 22,", FileIdRebind.Rewrite(text, Model, new Dictionary<long, long> { [21] = 22 }, out _));
        }
    }
}
