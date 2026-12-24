using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class UvtLogTests
    {
        const string LevelKey = "UnityMeshLab_LogLevel", MaskKey = "UnityMeshLab_LogCategoryMask";

        // Test runs side by side on one computer share its EditorPrefs: one that muted the log for a test muted the others.
        [Test]
        public void ABatchRunLeavesTheLogSettingsOfTheUserAlone()
        {
            if (!Application.isBatchMode) Assert.Ignore("an editor with a window keeps the log settings");
            int keptLevel = EditorPrefs.GetInt(LevelKey, -1), keptMask = EditorPrefs.GetInt(MaskKey, -1);
            var level = UvtLog.Current;
            var categories = UvtLog.EnabledCategories;
            try
            {
                UvtLog.Current = UvtLog.Level.Off;
                UvtLog.EnabledCategories = 0;
                Assert.AreEqual(UvtLog.Level.Off, UvtLog.Current);
                Assert.IsFalse(UvtLog.IsCategoryEnabled(UvtLog.Category.General));
                Assert.AreEqual(keptLevel, EditorPrefs.GetInt(LevelKey, -1));
                Assert.AreEqual(keptMask, EditorPrefs.GetInt(MaskKey, -1));
            }
            finally
            {
                UvtLog.Current = level;
                UvtLog.EnabledCategories = categories;
            }
        }
    }
}
