using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The menu of the package as a user meets it: what is for the developer works only with Show Debug UI on, and no
    /// two items share a path.
    /// </summary>
    public class DiagnosticsMenuTests
    {
        bool debugWas;

        [SetUp] public void Remember() => debugWas = MeshLabProjectSettings.Instance.showDebugUI;
        [TearDown] public void PutBack() => MeshLabProjectSettings.Instance.showDebugUI = debugWas;

        static readonly string[] Roots = { "Tools/Mesh Lab/", "Assets/Mesh Lab/", "Assets/Create/Mesh Lab/" };

        // Every item of the package: its path, whether the method answers for it or runs it, and the method.
        static List<(MenuItem item, MethodInfo method)> Items() =>
            TypeCache.GetMethodsWithAttribute<MenuItem>()
                .Where(m => m.DeclaringType?.Namespace == "SashaRX.UnityMeshLab")
                .SelectMany(m => m.GetCustomAttributes<MenuItem>().Select(a => (a, m)))
                .ToList();

        [Test]
        public void EveryDiagnosticsItemIsOffWithoutShowDebugUi()
        {
            var items = Items().Where(i => i.item.menuItem.StartsWith(DiagnosticsMenu.Root, StringComparison.Ordinal)).ToList();
            var run = items.Where(i => !i.item.validate).Select(i => i.item.menuItem).ToList();
            Assert.Greater(run.Count, 10, "The items were found");
            MeshLabProjectSettings.Instance.showDebugUI = false;
            foreach (string path in run)
            {
                var asks = items.Where(i => i.item.validate && i.item.menuItem == path).ToList();
                Assert.AreEqual(1, asks.Count, path + " has one answer to whether it works now (DiagnosticsMenu.Shown, or its own)");
                Assert.IsFalse((bool)asks[0].method.Invoke(null, null), path + " is off with Show Debug UI off");
            }
        }

        [Test]
        public void AnItemWithNoOtherConditionWorksWithShowDebugUi()
        {
            MeshLabProjectSettings.Instance.showDebugUI = true;
            Assert.IsTrue(DiagnosticsMenu.Shown());
            MeshLabProjectSettings.Instance.showDebugUI = false;
            Assert.IsFalse(DiagnosticsMenu.Shown());
        }

        [Test]
        public void ItemsStandUnderMeshLabAndHaveAPathEach()
        {
            var run = Items().Where(i => !i.item.validate).Select(i => i.item.menuItem).ToList();
            foreach (string path in run)
                Assert.IsTrue(Roots.Any(root => path.StartsWith(root, StringComparison.Ordinal)), path + " stands under Mesh Lab");
            CollectionAssert.AllItemsAreUnique(run);
            foreach (string path in Items().Where(i => i.item.validate).Select(i => i.item.menuItem))
                CollectionAssert.Contains(run, path, "an answer to whether an item works belongs to an item");
        }

        [Test]
        public void TheDeveloperMenuStandsLast()
        {
            int first = Items().Where(i => !i.item.validate && i.item.menuItem.StartsWith(DiagnosticsMenu.Root, StringComparison.Ordinal))
                .Min(i => i.item.priority);
            int last = Items().Where(i => !i.item.validate && i.item.menuItem.StartsWith("Tools/Mesh Lab/", StringComparison.Ordinal)
                    && !i.item.menuItem.StartsWith(DiagnosticsMenu.Root, StringComparison.Ordinal))
                .Max(i => i.item.priority);
            Assert.Greater(first, last);
        }

        [Test]
        public void EveryLogCategoryWithMessagesHasASwitch()
        {
            string root = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly).resolvedPath;
            var used = new HashSet<string> { nameof(UvtLog.Category.General) };
            foreach (string file in Directory.GetFiles(Path.Combine(root, "Editor"), "*.cs", SearchOption.AllDirectories))
                foreach (Match match in Regex.Matches(File.ReadAllText(file), @"UvtLog\.(?:Verbose|Info|Warn|Error)\(\s*UvtLog\.Category\.(\w+)"))
                    used.Add(match.Groups[1].Value);
            CollectionAssert.IsSubsetOf(used, DebugUi.LogCategories.Select(c => c.category.ToString()));
            CollectionAssert.AllItemsAreUnique(DebugUi.LogCategories.Select(c => c.category));
        }

        [TestCase(3, 0, 0, "Checked 3 meshes: no merged UV seams, no lost normals, no broken lightmap UVs.")]
        [TestCase(1, 1, 0, "Checked 1 mesh: 1 may have been damaged by another program's export (merged UV seams, lost normals, broken lightmap UVs). The Console names each with its problem.")]
        [TestCase(0, 0, 2, "2 meshes could not be checked: turn on Read/Write in the model's import settings.")]
        public void TheCheckOfMeshesNeverCallsAMeshItCouldNotReadGood(int looked, int withIssues, int unreadable, string words)
            => Assert.AreEqual(words, MeshLabArtifactValidator.CheckedWords(looked, withIssues, unreadable));

        // The menu asks this each time it opens: an asset it cannot tell from its type alone is not loaded to find out.
        [Test]
        public void TheCheckOfMeshesIsOfferedForWhatShowsAMeshAndNotForOtherAssets()
        {
            var root = new GameObject("Root");
            var texture = new Texture2D(1, 1);
            try
            {
                Assert.IsFalse(MeshLabArtifactValidator.HasMeshes(null));
                Assert.IsFalse(MeshLabArtifactValidator.HasMeshes(new Object[] { null, texture, root }));
                var part = new GameObject("Part");
                part.transform.SetParent(root.transform);
                part.AddComponent<MeshFilter>();
                part.SetActive(false);
                Assert.IsTrue(MeshLabArtifactValidator.HasMeshes(new Object[] { texture, root }), "A mesh below a selected object, though it is off.");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(texture); }
        }
    }
}
