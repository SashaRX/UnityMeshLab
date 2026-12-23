// WindowPictures.cs — pictures of the Mesh Lab window, taken from Unity itself: the window is opened on a small model
// made here, a tab at a time, and what its view drew is read back (GUIView.GrabPixels), never the screen. Run by
// .github/workflows/window-pictures.yml; the pictures go to a "pictures" folder beside the test results.
//
// The same file is compiled against an older version of the package for the pictures of before, so whatever the two
// may not both have is reached by its name.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class WindowPictures
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string Folder = "Assets/MeshLabPictures";
        static readonly string[] Tabs =
        {
            "start", "cleanup", "pivot", "lod_generation", "uv2_transfer", "collision_mesh", "prefab_builder", "prepare",
            "vertex_color_baking", "texture_channel_packer", "light_probes", "visibility",
        };

        readonly List<string> log = new List<string>();
        string output;
        EditorWindow hub;
        HostWindow host;
        object languageBefore;
        FieldInfo languageField;

        [UnityTest, Timeout(1500000)]
        public IEnumerator TakePictures()
        {
            LogAssert.ignoreFailingMessages = true;
            output = Path.Combine(ResultsFolder(), "pictures");
            Directory.CreateDirectory(output);
            Say($"Unity {Application.unityVersion}, {SystemInfo.graphicsDeviceType} on {SystemInfo.graphicsDeviceName.Length > 0}, points {EditorGUIUtility.pixelsPerPoint}, skin {(EditorGUIUtility.isProSkin ? "dark" : "light")}, colour space {PlayerSettings.colorSpace}");
            GameObject model = null;
            Try("the model", () => model = Model());
            Try("the language", Russian);
            Try("the window", () =>
            {
                hub = EditorWindow.GetWindow(typeof(UvToolHub));
                hub.position = new Rect(60, 60, 1360, 850);
            });
            if (hub == null) { Finish(); Assert.Fail("No window: " + string.Join("\n", log)); }
            yield return Wait(4);
            yield return Shot("00-opened");
            Selection.activeGameObject = model;
            Try("the selection", () => Call(hub, "OnSelectionChange"));
            yield return Wait(3);
            foreach (string id in Tabs)
            {
                Try(id, () => Call(hub, "SelectToolById", id));
                yield return Wait(id == "uv2_transfer" || id == "collision_mesh" ? 6 : 3);
                yield return Shot("10-" + id);
            }
            // The same tabs in a narrow window: what is cut off or needs a scroll bar shows here.
            Try("the narrow window", () => hub.position = new Rect(60, 60, 860, 850));
            yield return Wait(2);
            foreach (string id in Tabs)
            {
                Try(id, () => Call(hub, "SelectToolById", id));
                yield return Wait(2);
                yield return Shot("30-" + id);
            }
            Try("the wide window", () => hub.position = new Rect(60, 60, 1360, 850));
            yield return Wait(2);
            if (typeof(UvToolHub).GetMethod("OpenGuide", Any) != null)
            {
                Try("the guide", () => { Call(hub, "SelectToolById", "lod_generation"); Call(hub, "OpenGuide", new object[] { null }); });
                yield return Wait(4);
                yield return Shot("20-guide");
                Try("the guide of Cleanup", () => Call(hub, "SelectToolById", "cleanup"));
                yield return Wait(3);
                yield return Shot("21-guide-cleanup");
                Try("the lesson", () => { Call(hub, "SelectToolById", "lod_generation"); Call(hub, "OpenLesson", "lessons/lod-gen"); });
                yield return Wait(3);
                for (int step = 2; step <= 5; step++)
                {
                    int at = step;
                    Try("step " + step, () => { object run = LessonRun(); run.GetType().GetMethod("Go", Any).Invoke(run, new object[] { at }); });
                    yield return Wait(3);
                    yield return Shot("22-lesson-" + step);
                }
                // For the README in English: the same in the guide's other language.
                Try("English", () => languageField?.SetValue(null, Enum.Parse(Nullable.GetUnderlyingType(languageField.FieldType) ?? languageField.FieldType, "English")));
                Try("the lesson again", () => Call(hub, "OpenLesson", "lessons/lod-gen"));
                yield return Wait(3);
                Try("step 5", () => { object run = LessonRun(); run.GetType().GetMethod("Go", Any).Invoke(run, new object[] { 5 }); });
                yield return Wait(3);
                yield return Shot("40-lesson-en");
                Try("Start", () => { Call(hub, "SelectToolById", "start"); });
                yield return Wait(3);
                yield return Shot("41-start-en");
                Try("Check Model", () =>
                {
                    Call(hub, "SelectToolById", "cleanup");
                    object tool = Property(hub, "ActiveTool");
                    tool.GetType().GetMethod("StartCheckModel", Any).Invoke(tool, null);
                });
                yield return Wait(8);
                yield return Shot("42-check-model");
            }
            Finish();
            Assert.That(Directory.GetFiles(output, "*.png").Length, Is.GreaterThan(3), string.Join("\n", log));
        }

        [TearDown]
        public void Close()
        {
            if (host != null) host.Close();
            if (hub != null) hub.Close();
            if (languageField != null) languageField.SetValue(null, languageBefore);
            // What the window kept of itself under this project's own key: the project is thrown away after the run.
            EditorPrefs.DeleteKey(MeshLabWindowPreferences.Key("Hub"));
            foreach (string id in Tabs) EditorPrefs.DeleteKey(MeshLabWindowPreferences.Key("Fill." + id));
        }

        // ── The window's pixels ──

        IEnumerator Shot(string name)
        {
            for (int i = 0; i < 4; i++) { hub.Repaint(); yield return null; }
            Texture2D picture = null;
            Try(name + " (view)", () => picture = FromView());
            bool plain = picture == null || Plain(picture);
            Say($"{name}: {(picture == null ? "none" : picture.width + "x" + picture.height)}{(plain ? ", one colour" : "")}");
            if (picture != null) { Keep(picture, plain ? name + ".blank" : name); Object.DestroyImmediate(picture); }
            if (!plain) yield break;
            // The view has no pixels of its own to give (a hidden window): the same drawing into a texture of ours.
            yield return FromHost(name);
        }

        Texture2D FromView()
        {
            object view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(hub);
            if (view == null) throw new InvalidOperationException("the window has no view");
            Invoke(view, "RepaintImmediately");
            var place = (Rect)Property(view, "position");
            float scale = EditorGUIUtility.pixelsPerPoint;
            int width = Mathf.RoundToInt(place.width * scale), height = Mathf.RoundToInt(place.height * scale);
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            try
            {
                Invoke(view, "GrabPixels", target, new Rect(0, 0, width, height));
                return Read(target);
            }
            finally { target.Release(); Object.DestroyImmediate(target); }
        }

        IEnumerator FromHost(string name)
        {
            if (host == null)
                Try("the host window", () =>
                {
                    host = ScriptableObject.CreateInstance<HostWindow>();
                    host.Show();
                });
            if (host == null) yield break;
            host.position = hub.position;
            host.Draw = () => typeof(UvToolHub).GetMethod("OnGUI", Any).Invoke(hub, null);
            yield return null;
            Texture2D picture = null;
            Try(name + " (texture)", () =>
            {
                float scale = EditorGUIUtility.pixelsPerPoint;
                int width = Mathf.RoundToInt(hub.position.width * scale), height = Mathf.RoundToInt(hub.position.height * scale);
                var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                target.Create();
                try
                {
                    host.Target = target;
                    host.SendEvent(new Event { type = EventType.Layout });
                    host.SendEvent(new Event { type = EventType.Repaint });
                    picture = Read(target);
                }
                finally { host.Target = null; host.Draw = null; target.Release(); Object.DestroyImmediate(target); }
            });
            if (host.Failure != null) Say("host: " + host.Failure);
            host.Failure = null;
            if (picture == null) yield break;
            Say($"{name}: into a texture{(Plain(picture) ? ", one colour" : "")}");
            Keep(picture, name + ".host");
            Object.DestroyImmediate(picture);
        }

        public sealed class HostWindow : EditorWindow
        {
            internal Action Draw;
            internal RenderTexture Target;
            internal string Failure;

            void OnGUI()
            {
                if (Draw == null || Target == null) return;
                bool paints = Event.current.type == EventType.Repaint;
                var before = RenderTexture.active;
                try
                {
                    if (paints)
                    {
                        RenderTexture.active = Target;
                        GL.Clear(true, true, EditorGUIUtility.isProSkin ? new Color(.22f, .22f, .22f, 1f) : new Color(.78f, .78f, .78f, 1f));
                    }
                    Draw();
                }
                catch (Exception ex) when (!(ex.GetBaseException() is ExitGUIException)) { Failure = ex.GetBaseException().ToString(); }
                finally { if (paints) RenderTexture.active = before; }
            }
        }

        internal static Texture2D Read(RenderTexture from)
        {
            var before = RenderTexture.active;
            var picture = new Texture2D(from.width, from.height, TextureFormat.RGB24, false, true);
            try
            {
                RenderTexture.active = from;
                picture.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0);
                picture.Apply();
                return picture;
            }
            finally { RenderTexture.active = before; }
        }

        static bool Plain(Texture2D picture)
        {
            var pixels = picture.GetPixels32();
            var first = pixels[0];
            int other = 0;
            for (int i = 0; i < pixels.Length; i += 37)
                if (Mathf.Abs(pixels[i].r - first.r) + Mathf.Abs(pixels[i].g - first.g) + Mathf.Abs(pixels[i].b - first.b) > 12) other++;
            return other < pixels.Length / 37 / 200;
        }

        void Keep(Texture2D picture, string name) => File.WriteAllBytes(Path.Combine(output, name + ".png"), picture.EncodeToPNG());

        // ── The lesson and the language ──

        object LessonRun()
        {
            object pane = typeof(UvToolHub).GetField("guide", Any).GetValue(hub);
            return Property(pane, "Run") ?? throw new InvalidOperationException("the lesson has not started");
        }

        // Only for this session: the setting itself is the user's.
        void Russian()
        {
            var library = typeof(UvToolHub).Assembly.GetType("SashaRX.UnityMeshLab.GuideLibrary");
            languageField = library?.GetField("language", Any);
            if (languageField == null) return;
            languageBefore = languageField.GetValue(null);
            languageField.SetValue(null, Enum.Parse(typeof(UvToolHub).Assembly.GetType("SashaRX.UnityMeshLab.GuideLanguage"), "Russian"));
        }

        // ── The model: a barrel in three levels, saved as an FBX where the exporter is there ──

        internal static GameObject Model()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "MeshLabPictures");
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var wood = new Material(shader) { name = "M_Wood", color = new Color(.52f, .33f, .19f) };
            var metal = new Material(shader) { name = "M_Metal", color = new Color(.36f, .38f, .41f) };
            AssetDatabase.CreateAsset(wood, Folder + "/M_Wood.mat");
            AssetDatabase.CreateAsset(metal, Folder + "/M_Metal.mat");
            var root = new GameObject("SM_Barrel");
            var levels = new LOD[3];
            int[] sides = { 40, 20, 10 };
            int[] rows = { 16, 8, 4 };
            float[] heights = { .5f, .2f, .03f };
            for (int i = 0; i < 3; i++)
            {
                var level = new GameObject("SM_Barrel_LOD" + i);
                level.transform.SetParent(root.transform, false);
                level.AddComponent<MeshFilter>().sharedMesh = Barrel(level.name, sides[i], rows[i]);
                var renderer = level.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = new[] { wood, metal };
                levels[i] = new LOD(heights[i], new Renderer[] { renderer });
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(levels);
            group.RecalculateBounds();
            string path = Folder + "/SM_Barrel.fbx";
            var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityEditor.Formats.Fbx.Exporter.ModelExporter")).FirstOrDefault(t => t != null);
            var export = exporter?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "ExportObject" && m.GetParameters().Length == 2);
            if (export == null) return root;
            export.Invoke(null, new object[] { path, root });
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) return root;
            Object.DestroyImmediate(root);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            foreach (var renderer in instance.GetComponentsInChildren<MeshRenderer>())
                renderer.sharedMaterials = new[] { wood, metal };
            return instance;
        }

        internal static Mesh Barrel(string name, int sides, int rows)
        {
            var points = new List<Vector3>();
            var uv = new List<Vector2>();
            var body = new List<int>();
            var hoops = new List<int>();
            float Radius(float y) => .34f + .08f * Mathf.Sin(Mathf.PI * y);
            void Around(List<int> into, float y0, float r0, float y1, float r1, float v0, float v1)
            {
                for (int s = 0; s < sides; s++)
                {
                    float a = Mathf.PI * 2 * s / sides, b = Mathf.PI * 2 * (s + 1) / sides;
                    int at = points.Count;
                    points.Add(new Vector3(Mathf.Cos(a) * r0, y0, Mathf.Sin(a) * r0));
                    points.Add(new Vector3(Mathf.Cos(b) * r0, y0, Mathf.Sin(b) * r0));
                    points.Add(new Vector3(Mathf.Cos(a) * r1, y1, Mathf.Sin(a) * r1));
                    points.Add(new Vector3(Mathf.Cos(b) * r1, y1, Mathf.Sin(b) * r1));
                    float u0 = .02f + .96f * s / sides, u1 = .02f + .96f * (s + 1) / sides;
                    uv.Add(new Vector2(u0, v0)); uv.Add(new Vector2(u1, v0)); uv.Add(new Vector2(u0, v1)); uv.Add(new Vector2(u1, v1));
                    into.AddRange(new[] { at, at + 2, at + 1, at + 1, at + 2, at + 3 });
                }
            }
            void Disc(float y, float r, bool up, Vector2 centre)
            {
                int middle = points.Count;
                points.Add(new Vector3(0, y, 0)); uv.Add(centre);
                for (int s = 0; s <= sides; s++)
                {
                    float a = Mathf.PI * 2 * s / sides;
                    points.Add(new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r));
                    uv.Add(centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * .13f);
                }
                for (int s = 0; s < sides; s++)
                    body.AddRange(up ? new[] { middle, middle + 2 + s, middle + 1 + s } : new[] { middle, middle + 1 + s, middle + 2 + s });
            }
            for (int i = 0; i < rows; i++)
            {
                float y0 = i / (float)rows, y1 = (i + 1) / (float)rows;
                Around(body, y0, Radius(y0), y1, Radius(y1), .02f + .5f * y0, .02f + .5f * y1);
            }
            Around(body, 1f, Radius(1f), 1f, .30f, .53f, .55f);
            Around(body, 1f, .30f, .96f, .30f, .55f, .57f);
            Disc(.96f, .30f, true, new Vector2(.16f, .85f));
            Disc(0f, Radius(0f), false, new Vector2(.46f, .85f));
            int hoop = 0;
            foreach (float y in new[] { .08f, .32f, .68f, .92f })
            {
                float low = y - .025f, high = y + .025f, v = .58f + .03f * hoop++;
                Around(hoops, low, Radius(low), low, Radius(low) + .014f, v, v + .004f);
                Around(hoops, low, Radius(low) + .014f, high, Radius(high) + .014f, v + .004f, v + .02f);
                Around(hoops, high, Radius(high) + .014f, high, Radius(high), v + .02f, v + .024f);
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(points);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(body, 0);
            mesh.SetTriangles(hoops, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ── Small things ──

        static IEnumerator Wait(double seconds)
        {
            double until = EditorApplication.timeSinceStartup + seconds;
            while (EditorApplication.timeSinceStartup < until)
            {
                foreach (var window in Resources.FindObjectsOfTypeAll<UvToolHub>()) window.Repaint();
                yield return null;
            }
        }

        static string ResultsFolder()
        {
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, "-testResults");
            return at >= 0 && at + 1 < arguments.Length ? Path.GetDirectoryName(Path.GetFullPath(arguments[at + 1])) : Path.GetFullPath("Temp");
        }

        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { Say("FAILED " + what + ": " + ex.GetBaseException()); }
        }

        void Say(string line)
        {
            log.Add(line);
            Debug.Log("[Pictures] " + line);
        }

        void Finish() => File.WriteAllLines(Path.Combine(output, "log.txt"), log);

        static object Call(object on, string method, params object[] with) => Invoke(on, method, with);

        static object Invoke(object on, string method, params object[] with)
        {
            for (var type = on.GetType(); type != null; type = type.BaseType)
            {
                var found = type.GetMethods(Any | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == method && m.GetParameters().Length == with.Length);
                if (found != null) return found.Invoke(on, with);
            }
            throw new MissingMethodException(on.GetType().Name, method);
        }

        static object Property(object on, string name)
        {
            for (var type = on.GetType(); type != null; type = type.BaseType)
            {
                var found = type.GetProperty(name, Any | BindingFlags.DeclaredOnly);
                if (found != null) return found.GetValue(on);
            }
            throw new MissingMemberException(on.GetType().Name, name);
        }
    }
}
