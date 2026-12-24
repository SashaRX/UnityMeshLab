// CleanupFindings: what the findings of the Cleanup tab's checks have in common, whatever they
// are about: what was found, what Fix does about it, and whether the user left it out of the fix.
// A finding without a repair says so in its own words, and Fix is never offered for it alone.
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A finding as its line in the tab shows it.</summary>
    internal interface ICleanupFinding
    {
        /// <summary>What was found, without a full stop.</summary>
        string Description { get; }

        /// <summary>What it is about, the same in a later check of the same object also when a fix renamed it.</summary>
        string Key { get; }

        /// <summary>What Fix does about it, the words after "Fix" ("deletes it"); null when it has no repair for it.</summary>
        string Repair { get; }

        /// <summary>It has no tick: Fix leaves it as it is. The user took it away, or the check set none on what a fix might lose.</summary>
        bool LeftOut { get; set; }
    }

    internal static class CleanupFindings
    {
        /// <summary>The finding's line: what was found, then what Fix does about it.</summary>
        internal static string Line<T>(T finding) where T : ICleanupFinding
            => finding.Repair == null ? finding.Description + "." : $"{finding.Description}. Fix {finding.Repair}.";

        /// <summary>The findings Fix takes: those it has a repair for, with their tick.</summary>
        internal static List<T> Taken<T>(List<T> findings) where T : ICleanupFinding
            => findings == null ? new List<T>() : findings.Where(f => f.Repair != null && !f.LeftOut).ToList();

        internal static bool AnyTaken<T>(List<T> findings) where T : ICleanupFinding
        {
            for (int i = 0; i < (findings?.Count ?? 0); i++)
                if (findings[i].Repair != null && !findings[i].LeftOut) return true;
            return false;
        }

        /// <summary>
        /// Takes the ticks the user removed over to the findings of a new check, so that a check after a fix does not
        /// put back what was left out of it; and a tick the user set on a line that starts without one (a deletion).
        /// </summary>
        internal static void KeepLeftOut<T>(List<T> before, List<T> after) where T : ICleanupFinding
        {
            if (before == null || after == null) return;
            // A line without a repair had no tick to give: it says nothing about one that has.
            var ticks = new Dictionary<string, bool>();
            foreach (var finding in before)
                if (finding.LeftOut || finding.Repair != null)
                    ticks[finding.Key] = finding.LeftOut || (ticks.TryGetValue(finding.Key, out bool other) && other);
            for (int i = 0; i < after.Count; i++)
            {
                if (!ticks.TryGetValue(after[i].Key, out bool leftOut) || after[i].LeftOut == leftOut) continue;
                var finding = after[i];
                finding.LeftOut = leftOut;
                after[i] = finding;
            }
        }

        /// <summary>An object's part of a <see cref="ICleanupFinding.Key"/>; one deleted since has none.</summary>
        internal static string KeyOf(UnityEngine.Object o) => o != null ? o.GetInstanceID().ToString() : "";

        /// <summary>How many of the findings a fix took the check after it found again.</summary>
        internal static int Stayed<T>(List<T> taken, List<T> after) where T : ICleanupFinding
        {
            if (taken == null || after == null) return 0;
            var again = new HashSet<string>(after.Select(f => f.Key));
            return taken.Count(f => again.Contains(f.Key));
        }
    }
}
