using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class WindowPreferencesTests
    {
        readonly Dictionary<string, string> original = new Dictionary<string, string>();

        [SetUp]
        public void IsolatePreferences()
        {
            foreach (string section in new[] { "Hub", "RemeshBake", "RemeshPreview", "Fill.remesh_bake", "Fixture", "TexturePacker" })
                Remember(MeshLabWindowPreferences.Key(section));
            // Tool activation can read and persist its own fill choice during cleanup.
            foreach (var type in MeshLabModuleRegistry.ToolTypes()) {
                var attr = type.GetCustomAttribute<MeshLabToolAttribute>();
                if (attr != null) Remember(MeshLabWindowPreferences.Key("Fill." + attr.Id));
            }
            Remember("MeshLab.RemeshBake.Settings");
        }

        void Remember(string key)
        {
            if (original.ContainsKey(key)) return;
            original.Add(key, EditorPrefs.HasKey(key) ? EditorPrefs.GetString(key) : null);
            EditorPrefs.DeleteKey(key);
        }

        [TearDown]
        public void RestorePreferences()
        {
            foreach (var pair in original)
                if (pair.Value == null) EditorPrefs.DeleteKey(pair.Key);
                else EditorPrefs.SetString(pair.Key, pair.Value);
            original.Clear();
        }

        [Test]
        public void ClosingAndReopeningRestoresLayoutDisplayAndRemeshControls()
        {
            var window = ScriptableObject.CreateInstance<UvToolHub>();
            try {
                Call(window, "SelectToolById", "remesh_bake");
                Set(window, "sideW", 417f); Set(window, "rightSideW", 286f);
                Set(window, "canvas3D", true); Set(window, "sideScroll", new Vector2(0, 137));
                var canvas = Get<UvCanvasView>(window, "canvas");
                canvas.ShowWireframe = false; canvas.ShowBorder = false; canvas.FillAlpha = .61f;
                canvas.ActiveFillModeIndex = canvas.FillModes.FindIndex(mode => mode.name == "None");
                var viewport = Get<MeshViewport3D>(window, "viewport");
                viewport.Mode = MeshViewport3D.Shading.Normals; viewport.ShowGrid = false; viewport.Lit = false;
                viewport.Up = MeshViewport3D.UpAxis.Z;
                var tool = window.FindTool<RemeshBakeTool>();
                // The stage folds are UiFolds (kept per project); the tab's window preferences are these two.
                Set(tool, "highlightFilterPreview", true); Set(tool, "maximumClosureArea", 2.5f);
                Set(Get<RemeshPreview>(tool, "previews"), "bumpMap", false);
                // Invoke the real close lifecycle via destruction, not a save helper.
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }

            window = ScriptableObject.CreateInstance<UvToolHub>();
            try {
                Assert.That(Get<int>(window, "activeToolIndex"), Is.EqualTo(Get<List<IUvTool>>(window, "tools").FindIndex(t => t.ToolId == "remesh_bake")));
                Assert.That(Get<float>(window, "sideW"), Is.EqualTo(417));
                Assert.That(Get<float>(window, "rightSideW"), Is.EqualTo(286));
                Assert.That(Get<bool>(window, "canvas3D"), Is.True);
                Assert.That(Get<Vector2>(window, "sideScroll").y, Is.EqualTo(137));
                var canvas = Get<UvCanvasView>(window, "canvas");
                Assert.That(canvas.ShowWireframe, Is.False); Assert.That(canvas.ShowBorder, Is.False);
                Assert.That(canvas.FillAlpha, Is.EqualTo(.61f));
                Assert.That(canvas.FillModes[canvas.ActiveFillModeIndex].name, Is.EqualTo("None"));
                var viewport = Get<MeshViewport3D>(window, "viewport");
                Assert.That(viewport.Mode, Is.EqualTo(MeshViewport3D.Shading.Normals));
                Assert.That(viewport.ShowGrid, Is.False); Assert.That(viewport.Lit, Is.False);
                Assert.That(viewport.Up, Is.EqualTo(MeshViewport3D.UpAxis.Z));
                var tool = window.FindTool<RemeshBakeTool>();
                Assert.That(Get<bool>(tool, "highlightFilterPreview"), Is.True);
                Assert.That(Get<float>(tool, "maximumClosureArea"), Is.EqualTo(2.5f));
                Assert.That(Get<bool>(Get<RemeshPreview>(tool, "previews"), "bumpMap"), Is.False);
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [Serializable]
        public sealed class Defaults
        {
            public bool enabled = true;
            public float width = 360;
        }

        [Test]
        public void TexturePackerTabRestoresSettingsAndReleasesThumbnailsOnSwitch()
        {
            var window = ScriptableObject.CreateInstance<UvToolHub>();
            try
            {
                var tool = window.FindTool<TextureChannelPackerTool>();
                Assert.That(tool, Is.Not.Null, "Packer must be discovered as a Mesh Lab tab");
                Assert.That(tool, Is.InstanceOf<IUvToolFullWindow>());
                Call(window, "SelectToolById", tool.ToolId);
                var panel = Get<TextureChannelPackerPanel>(tool, "panel");
                Assert.That(typeof(EditorWindow).IsAssignableFrom(panel.GetType()), Is.False);
                Set(panel, "followFbx", false);
                Set(panel, "textureName", "SavedPackerName");
                Set(panel, "widthIndex", 2);
                Set(panel, "heightIndex", 1);
                Set(panel, "square", false);
                Call(panel, "AddSource", "fixture", new TexturePackingImage(1, 1, new[] { new Color32(1, 2, 3, 4) }));
                var sources = (System.Collections.IDictionary)panel.GetType().GetField("loaded", Private).GetValue(panel);
                var source = sources["fixture"];
                var thumbnail = (Texture2D)source.GetType().GetField("thumbnail").GetValue(source);
                var tools = Get<List<IUvTool>>(window, "tools");
                var other = tools.Find(t => t != tool);
                Assert.That(other, Is.Not.Null);
                Call(window, "SelectToolById", other.ToolId);
                Assert.That(panel == null, Is.True, "Inactive tab must destroy its owned panel");
                Assert.That(thumbnail == null, Is.True, "Inactive tab must release its GPU thumbnail");
                Assert.That(Get<TextureChannelPackerPanel>(tool, "panel"), Is.Null);
                Call(window, "SelectToolById", tool.ToolId);
                panel = Get<TextureChannelPackerPanel>(tool, "panel");
                Assert.That(Get<string>(panel, "textureName"), Is.EqualTo("SavedPackerName"));
                Assert.That(Get<int>(panel, "widthIndex"), Is.EqualTo(2));
                Assert.That(Get<int>(panel, "heightIndex"), Is.EqualTo(1));
                Assert.That(Get<bool>(panel, "square"), Is.False);
                tool.OnActivate(null, null);
                Assert.That(Get<TextureChannelPackerPanel>(tool, "panel"), Is.SameAs(panel), "Repeated activation must not duplicate subscriptions");
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [Test]
        public void TexturePackerAtWorkStaysBehindAnotherTabAndStopsFromTheStrip()
        {
            var window = ScriptableObject.CreateInstance<UvToolHub>();
            try
            {
                var tool = window.FindTool<TextureChannelPackerTool>();
                Call(window, "SelectToolById", tool.ToolId);
                var panel = Get<TextureChannelPackerPanel>(tool, "panel");
                var work = (IUvToolOwnWork)tool;
                Assert.That(work.OwnWorkInFlight, Is.False, "nothing loads in a fresh tab");
                // A source on its way in: no editor update runs inside a test, so it stays pending.
                Get<HashSet<string>>(panel, "pendingSources").Add("a-source-still-loading");
                Assert.That(work.OwnWorkInFlight, Is.True);
                StringAssert.Contains("1 left", work.OwnWorkPhase);

                var other = Get<List<IUvTool>>(window, "tools").Find(t => t != tool);
                Call(window, "SelectToolById", other.ToolId);

                Assert.That(Get<TextureChannelPackerPanel>(tool, "panel"), Is.SameAs(panel), "work in flight keeps the panel behind another tab");
                Assert.That(panel.Shown, Is.False, "behind another tab the panel follows no selection");
                Assert.That(tool.Working, Is.True, "the hub draws the work on the tab's button");

                work.StopOwnWork();

                Assert.That(work.OwnWorkInFlight, Is.False, "the strip's Cancel stops the loading");
                Call(window, "SelectToolById", tool.ToolId);
                Assert.That(panel.Shown, Is.True);
                Call(window, "SelectToolById", other.ToolId);
                Assert.That(panel == null, Is.True, "with no work the panel goes with the tab");
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [Test]
        public void TexturePackerPanelGoesOnceItsWorkEndsBehindAnotherTab()
        {
            var window = ScriptableObject.CreateInstance<UvToolHub>();
            try
            {
                var tool = window.FindTool<TextureChannelPackerTool>();
                Call(window, "SelectToolById", tool.ToolId);
                var panel = Get<TextureChannelPackerPanel>(tool, "panel");
                var pending = Get<HashSet<string>>(panel, "pendingSources");
                pending.Add("a-source-still-loading");
                var other = Get<List<IUvTool>>(window, "tools").Find(t => t != tool);
                Call(window, "SelectToolById", other.ToolId);

                Call(tool, "ReleaseIfIdle");
                Assert.That(Get<TextureChannelPackerPanel>(tool, "panel"), Is.SameAs(panel), "work in flight keeps the panel");

                pending.Clear(); // the load ends behind the other tab
                Call(tool, "ReleaseIfIdle"); // what the panel's last repaint schedules
                Assert.That(Get<TextureChannelPackerPanel>(tool, "panel") == null, Is.True, "with its work over the hidden panel goes");
                Assert.That(panel == null, Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [Test]
        public void TexturePackerHasOnlyAnEmbeddedTabEntryPoint()
        {
            var assembly = typeof(TextureChannelPackerTool).Assembly;
            Assert.That(assembly.GetType("SashaRX.UnityMeshLab.TextureChannelPackerWindow"), Is.Not.Null, "Saved layouts require the migration adapter; the packer UI lives only in the hub tab.");
            foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                    foreach (MenuItem menu in method.GetCustomAttributes(typeof(MenuItem), false))
                        Assert.That(menu.menuItem, Does.Not.Contain("Texture Packer").And.Not.Contain("Texture Channel Packer"));
            Assert.That(typeof(EditorWindow).IsAssignableFrom(typeof(TextureChannelPackerPanel)), Is.False);
        }

        [UnityTest]
        public IEnumerator LegacyTexturePackerWindowMigratesIntoHubTab()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Opening native editor windows requires a graphics device; run this test without -nographics.");
            var hub = EditorWindow.GetWindow<UvToolHub>();
            Call(hub, "SelectToolById", "texture_channel_packer");
            var legacy = EditorWindow.GetWindow<TextureChannelPackerWindow>();
            string sourcePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LegacyPacker-" + Guid.NewGuid().ToString("N") + ".tga");
            try
            {
                using (var stream = System.IO.File.Create(sourcePath))
                    new TexturePackingImage(1, 1, new[] { new Color32(1, 2, 3, 4) }).WriteTgaRle(stream);
                string state = "{\"textureName\":\"LegacyChair\",\"followFbx\":false,\"prefix\":false,\"square\":false," +
                    "\"widthIndex\":2,\"heightIndex\":1,\"albedo\":{\"enabled\":true,\"slots\":[" +
                    "{\"path\":\"\",\"channel\":2,\"constant\":87},{},{},{}]}}";
                JsonUtility.FromJsonOverwrite(state, legacy);
                var legacyAlbedo = Get<object>(legacy, "albedo");
                var rgb = legacyAlbedo.GetType().GetField("rgb").GetValue(legacyAlbedo);
                rgb.GetType().GetField("path").SetValue(rgb, sourcePath);
                // Runs right after the migration, in the same flush of delayed calls: what it left.
                string afterMigration = "not run";
                EditorApplication.CallbackFunction probe = () => afterMigration = PackerState(hub);
                EditorApplication.delayCall += probe;
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (legacy && EditorApplication.timeSinceStartup < deadline) yield return null;
                EditorApplication.delayCall -= probe;
                Assert.That(legacy == null, Is.True, "Restoring a legacy layout must close the old window");
                var tool = hub.FindTool<TextureChannelPackerTool>();
                Assert.That(tool, Is.Not.Null);
                var panel = Get<TextureChannelPackerPanel>(tool, "panel");
                Assert.That(panel, Is.Not.Null, "Migration must activate the hub tab");
                Assert.That(Get<string>(panel, "textureName"), Is.EqualTo("LegacyChair"),
                    "After the migration: " + afterMigration + ". Now: " + PackerState(hub));
                Assert.That(Get<int>(panel, "widthIndex"), Is.EqualTo(2));
                Assert.That(Get<int>(panel, "heightIndex"), Is.EqualTo(1));
                Assert.That(Get<bool>(panel, "prefix"), Is.False);
                Assert.That(Get<bool>(panel, "square"), Is.False);
                var albedo = Get<object>(panel, "albedo");
                var migratedRgb = albedo.GetType().GetField("rgb").GetValue(albedo);
                Assert.That(migratedRgb.GetType().GetField("path").GetValue(migratedRgb), Is.EqualTo(sourcePath));
                var slots = (Array)albedo.GetType().GetField("slots").GetValue(albedo);
                Assert.That(slots.GetValue(0).GetType().GetField("channel").GetValue(slots.GetValue(0)), Is.EqualTo(2));
                Assert.That(slots.GetValue(0).GetType().GetField("constant").GetValue(slots.GetValue(0)), Is.EqualTo(87));
            }
            finally
            {
                if (legacy) UnityEngine.Object.DestroyImmediate(legacy);
                if (hub) UnityEngine.Object.DestroyImmediate(hub);
                System.IO.File.Delete(sourcePath);
            }
        }

        [Test]
        public void TexturePackerTabRetainsStoredLegacySettings()
        {
            string sourcePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LegacyPacker-" + Guid.NewGuid().ToString("N") + ".tga");
            UvToolHub hub = null;
            try
            {
                using (var stream = System.IO.File.Create(sourcePath))
                    new TexturePackingImage(1, 1, new[] { new Color32(1, 2, 3, 4) }).WriteTgaRle(stream);
                string state = "{\"textureName\":\"LegacyChair\",\"followFbx\":false,\"prefix\":false,\"square\":false," +
                    "\"widthIndex\":2,\"heightIndex\":1,\"albedo\":{\"enabled\":true,\"rgb\":{\"path\":\"" +
                    sourcePath.Replace("\\", "\\\\") + "\"},\"slots\":[{\"path\":\"\",\"channel\":2,\"constant\":87},{},{},{}]}}";
                EditorPrefs.SetString(MeshLabWindowPreferences.Key("TexturePacker"), state);
                hub = ScriptableObject.CreateInstance<UvToolHub>();
                Call(hub, "SelectToolById", "texture_channel_packer");
                var panel = Get<TextureChannelPackerPanel>(hub.FindTool<TextureChannelPackerTool>(), "panel");
                Assert.That(panel, Is.Not.Null);
                Assert.That(Get<string>(panel, "textureName"), Is.EqualTo("LegacyChair"));
                Assert.That(Get<int>(panel, "widthIndex"), Is.EqualTo(2));
                Assert.That(Get<int>(panel, "heightIndex"), Is.EqualTo(1));
                Assert.That(Get<bool>(panel, "prefix"), Is.False);
                Assert.That(Get<bool>(panel, "square"), Is.False);
                var albedo = Get<object>(panel, "albedo");
                var rgb = albedo.GetType().GetField("rgb").GetValue(albedo);
                Assert.That(rgb.GetType().GetField("path").GetValue(rgb), Is.EqualTo(sourcePath));
                var slots = (Array)albedo.GetType().GetField("slots").GetValue(albedo);
                Assert.That(slots.GetValue(0).GetType().GetField("channel").GetValue(slots.GetValue(0)), Is.EqualTo(2));
                Assert.That(slots.GetValue(0).GetType().GetField("constant").GetValue(slots.GetValue(0)), Is.EqualTo(87));
            }
            finally
            {
                if (hub) UnityEngine.Object.DestroyImmediate(hub);
                System.IO.File.Delete(sourcePath);
            }
        }

        [Test]
        public void OlderPreferencesRetainDefaultsForNewFields()
        {
            EditorPrefs.SetString(MeshLabWindowPreferences.Key("Fixture"), "{\"width\":420}");
            var settings = MeshLabWindowPreferences.Load<Defaults>("Fixture");
            Assert.That(settings.width, Is.EqualTo(420));
            Assert.That(settings.enabled, Is.True);
        }

        [Test]
        public void ObsoleteToolAndInvalidValuesDoNotBreakWindowLayout()
        {
            EditorPrefs.SetString(MeshLabWindowPreferences.Key("Hub"),
                "{\"toolId\":\"removed_tool\",\"leftWidth\":-1,\"rightWidth\":9999,\"zoom\":-5,\"shading\":999,\"upAxis\":999}");
            var window = ScriptableObject.CreateInstance<UvToolHub>();
            try {
                Assert.That(Get<float>(window, "sideW"), Is.EqualTo(220));
                Assert.That(Get<float>(window, "rightSideW"), Is.EqualTo(700));
                Assert.That(Get<UvCanvasView>(window, "canvas").Zoom, Is.EqualTo(.01f));
                Assert.That(Get<MeshViewport3D>(window, "viewport").Mode, Is.EqualTo(MeshViewport3D.Shading.Shaded));
                Assert.That(Get<MeshViewport3D>(window, "viewport").Up, Is.EqualTo(MeshViewport3D.UpAxis.Y));
                Assert.That(Get<int>(window, "activeToolIndex"), Is.GreaterThanOrEqualTo(0));
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [TestCase(300f, UiTheme.SidebarWidth, TestName = "A sidebar never dragged takes the new default")]
        [TestCase(301f, 301f, TestName = "A sidebar the user set stays")]
        [TestCase(420f, 420f, TestName = "A sidebar dragged wider stays")]
        [TestCase(float.NaN, UiTheme.SidebarWidth, TestName = "A broken width is the default")]
        public void TheSidebarsWidthComesBack(float saved, float shown) => Assert.AreEqual(shown, UvToolHub.SidebarWidthOf(saved), .001f);

        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        // The hubs, their shown tabs, the packer panels and the stored packer settings, for a failure's message.
        static string PackerState(UvToolHub tested)
        {
            var parts = new List<string>();
            foreach (var hub in Resources.FindObjectsOfTypeAll<UvToolHub>())
            {
                var active = typeof(UvToolHub).GetProperty("ActiveTool", Private)?.GetValue(hub) as IUvTool;
                parts.Add($"hub {hub.GetInstanceID()}{(hub == tested ? " (tested)" : "")} shows {active?.ToolId ?? "nothing"}");
            }
            foreach (var panel in Resources.FindObjectsOfTypeAll<TextureChannelPackerPanel>())
                parts.Add($"panel {panel.GetInstanceID()} named {Get<string>(panel, "textureName")}");
            parts.Add($"{Resources.FindObjectsOfTypeAll<TextureChannelPackerWindow>().Length} legacy window(s)");
            string stored = EditorPrefs.GetString(MeshLabWindowPreferences.Key("TexturePacker"), "");
            int at = stored.IndexOf("\"textureName\"", StringComparison.Ordinal);
            parts.Add("stored " + (at < 0 ? "no name" : stored.Substring(at, Math.Min(40, stored.Length - at))));
            return string.Join("; ", parts);
        }

        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Private).GetValue(target);
        static void Set(object target, string name, object value) => target.GetType().GetField(name, Private).SetValue(target, value);
        static void Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Private).Invoke(target, args);
    }
}
