using System.Globalization;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The Visibility tab's lists as CSV and JSON: a header, a line per object, numbers with a dot, names kept as text.</summary>
    public sealed class VisibilityExportTests
    {
        static VisibilityExport.Row Row() => new VisibilityExport.Row
        {
            name = "Crate, big", path = "Level/Props/Crate, big", scene = "Level_A", state = "Never seen", seenPercent = 0f,
            triangles = 1200, size = 1.5f, centre = new Vector3(-1f, 2.25f, 3f), nearestSeen = -1f, renderers = "Off",
            turnedOff = "2026-12-08T10:00:00.0000000Z", id = "GlobalObjectId_V1-2-abc-1-0",
        };

        [Test]
        public void CsvHasAHeaderAndALinePerObjectWhateverTheCulture()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("ru-RU");
            try
            {
                var lines = VisibilityExport.Csv(new[] { Row(), new VisibilityExport.Row { name = "=cmd" } }).TrimEnd('\n').Split('\n');
                Assert.AreEqual(3, lines.Length);
                Assert.AreEqual(string.Join(",", VisibilityExport.Columns), lines[0]);
                StringAssert.StartsWith("\"Crate, big\",\"Level/Props/Crate, big\",Level_A,Never seen,0,1200,1.5,-1,2.25,3,,0,Off,", lines[1]);
                StringAssert.StartsWith("'=cmd,", lines[2], "A name a spreadsheet would run is kept as text.");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        [Test]
        public void JsonReadsBackTheRows()
        {
            string json = VisibilityExport.Json("Turned off", "Level_A", new[] { Row() });
            StringAssert.Contains("\"list\": \"Turned off\"", json);
            StringAssert.Contains("\"name\": \"Crate, big\"", json);
            StringAssert.Contains("\"triangles\": 1200", json);
            StringAssert.Contains("\"id\": \"GlobalObjectId_V1-2-abc-1-0\"", json);
        }
    }
}
