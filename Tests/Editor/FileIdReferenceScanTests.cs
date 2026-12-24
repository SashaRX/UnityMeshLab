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

        static long[] Named(FileIdRebind.Naming naming, string text, string guid)
            => FileIdRebind.AllIdsIn(naming, text).TryGetValue(guid, out var ids) ? ids : new long[0];

        [Test]
        public void TheScanFindsWhatAPatternOfAReferenceDoesInMixedText()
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
            CollectionAssert.AreEqual(expected, Named(FileIdRebind.Naming.Reference, input, Target));
        }

        [Test]
        public void OnePassOverATextNamesEachAssetByItself()
        {
            var text = new StringBuilder("%YAML 1.1\n");
            for (int i = 0; i < 400; i++)
            {
                string guid = i % 3 == 0 ? Target : Other;
                text.Append("  - target: {fileID: ").Append(i).Append(", guid: ").Append(guid).Append(", type: 3}\n")
                    .Append("    propertyPath: m_Local").Append(i % 2 == 0 ? "Scale.x" : "Position.y").Append("\n    value: 1\n");
                if (i % 7 == 0) text.Append("    targetCorrespondingSourceObject: {fileID: -").Append(i).Append(", guid: ").Append(guid).Append(", type: 3}\n");
                if (i % 14 == 0) text.Append("      insertIndex: -1\n      addedObject: {fileID: ").Append(i + 1).Append("}\n");
                if (i % 11 == 0) text.Append("m_Mesh: {fileID: ").Append(i * 5).Append(", guid: ").Append(guid).Append("abc, type: 3}\n");
            }
            text.Append("fileID: 9223372036854775808, guid: ").Append(Target).Append("\n");
            string input = text.ToString();
            foreach (var (naming, before, after) in new[]
            {
                (FileIdRebind.Naming.Reference, "", ""),
                (FileIdRebind.Naming.Placement, "- target: \\{", @", type: 3\}\n +propertyPath: m_LocalPosition"),
                (FileIdRebind.Naming.Placement, "- target: \\{", @", type: 3\}\n +propertyPath: m_LocalScale"),
                (FileIdRebind.Naming.Added, "targetCorrespondingSourceObject: \\{", ""),
                (FileIdRebind.Naming.AddedAtPoint, "targetCorrespondingSourceObject: \\{", @", type: 3\}\n +insertIndex: -1\n +addedObject: \{"),
            })
                foreach (string guid in new[] { Target, Other })
                {
                    var expected = Regex.Matches(input, before + "fileID: (-?\\d+), guid: " + guid + after).Cast<Match>()
                        .Where(m => long.TryParse(m.Groups[1].Value, out _)).Select(m => long.Parse(m.Groups[1].Value)).ToArray();
                    Assert.IsNotEmpty(expected);
                    var named = Named(naming, input, guid);
                    if (naming == FileIdRebind.Naming.Placement) CollectionAssert.IsSubsetOf(expected, named, after + " " + guid);
                    else CollectionAssert.AreEqual(expected, named, naming + " " + guid);
                }
        }

        [Test]
        public void WhatStandsByAPointOfItsOwnIsToldFromWhatFollowsTheMesh()
        {
            string Added(int to, string guid, int own, bool wrapped = false)
                => "    - targetCorrespondingSourceObject: {fileID: " + to + ", guid: " + guid + (wrapped ? ",\n        type: 3}\n" : ", type: 3}\n")
                    + "      insertIndex: -1\n      addedObject: {fileID: " + own + "}\n";
            string text = "%YAML 1.1\n--- !u!1001 &1\nPrefabInstance:\n    m_AddedGameObjects:\n"
                + Added(10, Target, 100) + Added(11, Other, 100)
                + "    m_AddedComponents:\n"
                + Added(20, Target, 200) + Added(21, Target, 201) + Added(22, Target, 202) + Added(23, Target, 203, wrapped: true) + Added(24, Target, 999)
                + "--- !u!4 &100 stripped\nTransform:\n--- !u!65 &200\nBoxCollider:\n--- !u!64 &201\nMeshCollider:\n"
                + "--- !u!114 &202\nMonoBehaviour:\n--- !u!205 &203\nLODGroup:\n";
            CollectionAssert.AreEqual(new long[] { 10, 20, 23, 24 }, Named(FileIdRebind.Naming.AddedAtPoint, text, Target),
                "a child, a box collider and a LODGroup; not a mesh collider or a script; one the file does not hold counts");
            CollectionAssert.AreEqual(new long[] { 11 }, Named(FileIdRebind.Naming.AddedAtPoint, text, Other));
        }

        [Test]
        public void AGuidCutShortOrInCapitalsIsNoReference()
        {
            Assert.IsEmpty(FileIdRebind.AllIdsIn(FileIdRebind.Naming.Reference, "fileID: 10, guid: " + Target.Substring(0, 31)));
            Assert.IsEmpty(FileIdRebind.AllIdsIn(FileIdRebind.Naming.Reference, "fileID: 10, guid: " + Target.ToUpperInvariant()));
        }
    }
}
