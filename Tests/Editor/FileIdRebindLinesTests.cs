// FileIdRebindLinesTests.cs — the drop and the rebind look at a text's lines where they stand and copy only what they
// change: what is at the edges of that (no change, no line end, the first and last line, the largest IDs) stays exact.
using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class FileIdRebindLinesTests
    {
        const string Model = "0123456789abcdef0123456789abcdef";

        static string Drop(string text, params long[] removed)
            => FileIdRebind.Drop(text, Model, removed, new FileIdRebind.Dropped(), out _);

        static string Rebind(string text, params (long from, long to)[] moved)
        {
            var map = new Dictionary<long, long>();
            foreach (var (from, to) in moved) map[from] = to;
            return FileIdRebind.Rewrite(text, Model, map, out _);
        }

        [Test]
        public void ATextWithNothingToChangeIsTheSameText()
        {
            string text = $"%YAML 1.1\r\n--- !u!114 &5\r\nMonoBehaviour:\r\n  a: {{fileID: 7, guid: {Model}, type: 3}}\r\n  b: {{fileID: 5}}\r\n";
            Assert.AreSame(text, Drop(text, 8));
            Assert.AreSame(text, Rebind(text, (8, 9)));
        }

        [TestCase("\n", "")]
        [TestCase("\r\n", "")]
        [TestCase("\n", "\n")]
        [TestCase("\r\n", "\r\n")]
        public void TheLastLineIsCutChangedOrKeptWithOrWithoutItsLineEnd(string newline, string end)
        {
            string head = $"%YAML 1.1{newline}--- !u!1001 &100{newline}PrefabInstance:{newline}  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}{newline}";
            string body = $"--- !u!114 &5{newline}MonoBehaviour:{newline}  a: {{fileID: 7, guid: {Model}, type: 3}}";
            Assert.AreEqual(head + $"--- !u!114 &5{newline}MonoBehaviour:{newline}  a: {{fileID: 0}}" + end, Drop(head + body + end, 7));
            Assert.AreEqual(head + $"--- !u!114 &5{newline}MonoBehaviour:{newline}  a: {{fileID: 9, guid: {Model}, type: 3}}" + end, Rebind(head + body + end, (7, 9)));

            // The document standing for the instance's object 7 is the last thing in the file and leaves it whole.
            string gone = $"--- !u!4 &55 stripped{newline}Transform:{newline}  m_CorrespondingSourceObject: {{fileID: 7, guid: {Model}, type: 3}}{newline}  m_PrefabInstance: {{fileID: 100}}";
            Assert.AreEqual(head.Substring(0, head.Length - newline.Length), Drop(head + gone + end, 7).TrimEnd('\r', '\n'));
        }

        [TestCase(long.MaxValue)]
        [TestCase(long.MinValue)]
        [TestCase(-1L)]
        public void TheLargestAndSmallestIdsAreFollowed(long id)
        {
            string text = $"%YAML 1.1\n--- !u!114 &5\nMonoBehaviour:\n  a: {{fileID: {id}, guid: {Model}, type: 3}}\n";
            Assert.AreEqual(text.Replace(id + ",", "9,"), Rebind(text, (id, 9)));
            Assert.AreEqual(text.Replace($"{{fileID: {id}, guid: {Model}, type: 3}}", "{fileID: 0}"), Drop(text, id));
        }

        [TestCase("9223372036854775808")]
        [TestCase("-9223372036854775809")]
        [TestCase("99999999999999999999999")]
        public void ANumberNoObjectHasIsLeftAlone(string number)
        {
            string text = $"%YAML 1.1\n--- !u!114 &{number}\nMonoBehaviour:\n  a: {{fileID: {number}, guid: {Model}, type: 3}}\n  b: {{fileID: {number}}}\n";
            Assert.AreSame(text, Drop(text, 0, 1, long.MaxValue, long.MinValue));
            Assert.AreSame(text, Rebind(text, (0, 9), (long.MaxValue, 9), (long.MinValue, 9)));
        }

        [Test]
        public void EveryReferenceOfALineWithSeveralIsLookedAt()
        {
            string text = $"%YAML 1.1\n--- !u!1001 &100\nPrefabInstance:\n  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}\n" +
                $"--- !u!114 &5\nMonoBehaviour:\n  a: {{x: {{fileID: 3}}, y: 1}}\n  b: {{fileID: {100 ^ 7}}}\n";
            Assert.AreEqual(text.Replace($"b: {{fileID: {100 ^ 7}}}", "b: {fileID: 0}"), Drop(text, 7));
            Assert.AreEqual(text.Replace($"b: {{fileID: {100 ^ 7}}}", $"b: {{fileID: {100 ^ 9}}}"), Rebind(text, (7, 9)));
        }
    }
}
