// VisibilityExport.cs — the Visibility tab's lists as a file: the result as listed (its states, name and filter) or what
// the tab turned off, as CSV (a spreadsheet) or JSON (a script). Pure formatting; the tab gathers the rows on the main
// thread and writes the file whole (WholeFile).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityExport
    {
        /// <summary>One object of a list. A number that does not apply is -1 (the seen share of a row turned off and not in the result).</summary>
        [Serializable]
        internal sealed class Row
        {
            public string name = "", path = "", scene = "";
            // What the run found: Never seen, Under the ground, Too far, Mostly hidden, Visible.
            public string state = "";
            public float seenPercent = -1f;
            public int triangles = -1;
            // The largest side of its bounds and their centre, in metres.
            public float size = -1f;
            public Vector3 centre;
            // The nearest place that saw it, -1 when none did.
            public float nearestSeen = -1f;
            public bool underGround;
            // Its renderers now: On, Off, Partly off; for a row turned off also On again, Gone.
            public string renderers = "";
            // When the tab turned it off (UTC, ISO 8601), empty when it did not.
            public string turnedOff = "";
            // The object's GlobalObjectId, empty for an object of a scene never saved.
            public string id = "";
        }

        [Serializable]
        sealed class Document
        {
            public string list, scene, exported;
            public List<Row> rows = new List<Row>();
        }

        internal static readonly string[] Columns =
        {
            "name", "path", "scene", "state", "seen_percent", "triangles", "size_m", "centre_x", "centre_y", "centre_z",
            "nearest_seen_m", "under_ground", "renderers", "turned_off_utc", "id",
        };

        /// <summary>A header line and a line per row, comma separated, numbers with a dot whatever the system's culture.</summary>
        internal static string Csv(IEnumerable<Row> rows)
        {
            var text = new StringBuilder();
            text.Append(string.Join(",", Columns)).Append('\n');
            foreach (var r in rows)
            {
                var cells = new[]
                {
                    CsvUtil.Escape(r.name), CsvUtil.Escape(r.path), CsvUtil.Escape(r.scene), CsvUtil.Escape(r.state),
                    Optional(r.seenPercent), r.triangles < 0 ? "" : r.triangles.ToString(CultureInfo.InvariantCulture), Optional(r.size),
                    Number(r.centre.x), Number(r.centre.y), Number(r.centre.z), Optional(r.nearestSeen),
                    r.underGround ? "1" : "0", CsvUtil.Escape(r.renderers), CsvUtil.Escape(r.turnedOff), CsvUtil.Escape(r.id),
                };
                text.Append(string.Join(",", cells)).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>The rows under the list's name, the scenes and the time of the export.</summary>
        internal static string Json(string list, string scenes, IEnumerable<Row> rows)
        {
            var document = new Document { list = list ?? "", scene = scenes ?? "", exported = DateTime.UtcNow.ToString("o") };
            document.rows.AddRange(rows);
            return JsonUtility.ToJson(document, true);
        }

        static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        // A share, size or distance that does not apply (below 0) is an empty cell.
        static string Optional(float value) => value < 0f ? "" : Number(value);
    }
}
