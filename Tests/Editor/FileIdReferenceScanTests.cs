using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FileIdReferenceScanTests
    {
        const string Target = "0123456789abcdef0123456789abcdef";
        const string Other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        [Test]
        public void TargetedScanMatchesPreviousRegexOnMixedReferences()
        {
            var text = new StringBuilder();
            for (int i = 0; i < 25000; i++)
            {
                text.Append("m_Mesh: {fileID: ").Append(i).Append(", guid: ").Append(Other).Append(", type: 3}\n");
                if (i % 997 == 0) text.Append("  target: {fileID: -").Append(i).Append(", guid: ").Append(Target).Append(", type: 3}\n");
            }
            foreach (string value in new[] { "0", "00001", "-42", "9223372036854775807", "-9223372036854775808", "9223372036854775808", "-9223372036854775809", "+1", "--1", "x1", "", "١٢" })
                text.Append("fileID: ").Append(value).Append(", guid: ").Append(Target).Append("\n");
            text.Append("not-fileID: 8, guid: ").Append(Target).Append("\n");
            text.Append("fileID: 2, guid: ").Append(Target).Append("abc\n");
            string input = text.ToString();
            var expected = Regex.Matches(input, @"fileID: (-?\d+), guid: ([0-9a-f]{32})")
                .Cast<Match>().Where(m => m.Groups[2].Value == Target && long.TryParse(m.Groups[1].Value, out _))
                .Select(m => long.Parse(m.Groups[1].Value)).ToArray();
            CollectionAssert.AreEqual(expected, FileIdRebind.ReferencedIds(input, Target).ToArray());
        }

        [Test]
        public void InvalidGuidDoesNotMatchARealReference()
        {
            string text = "fileID: 10, guid: " + Target;
            Assert.IsEmpty(FileIdRebind.ReferencedIds(text, Target.Substring(0, 31)));
            Assert.IsEmpty(FileIdRebind.ReferencedIds(text, Target.ToUpperInvariant()));
        }
    }
}
