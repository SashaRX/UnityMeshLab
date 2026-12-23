// LessonWalk.cs — every lesson of the guide taken in a real window, step by step, with the mouse: the control each
// step points at is looked for as the guide looks for it, pressed where the step asks for a press (a mouse down and up
// sent to the window at the middle of its frame), and the step is waited for. What did not go as the lesson says is
// written into the log, with a picture of every step. Run by .github/workflows/window-pictures.yml.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class LessonWalk
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string Folder = "Assets/MeshLabPictures";

        // Steps that go on with Next, but whose text has the reader press the control.
        static readonly string[] PressedAnyway =
        {
            "Edit the tree > Create Empty", "Side by Side", "Frame", "3D", "Places > Show places", "4 After a Bake", "Remesh > Show left-out parts",
        };

        readonly List<string> log = new List<string>();
        readonly List<string> faults = new List<string>();
        readonly HashSet<string> errorsSeen = new HashSet<string>();
        string output, where = "";
        UvToolHub hub;
        FieldInfo languageField;
        object languageBefore;
        GameObject barrelAsset, crateAsset, bushAsset;
        double budgetUntil;

        [UnityTest, Timeout(2700000)]
        public IEnumerator EveryLessonCanBeWalked()
        {
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += Hear;
            output = Path.Combine(ResultsFolder(), "pictures");
            Directory.CreateDirectory(output);
            Try("the models", Models);
            Try("the language", English);
            budgetUntil = EditorApplication.timeSinceStartup + 2400;
            // The book is read on a worker once a window with the guide is open.
            Open();
            Try("the guide", () => hub.OpenGuide());
            yield return Until(() => GuideLibrary.Book != null, 30);
            if (GuideLibrary.Book == null) { Finish(); Assert.Fail("no guide"); }
            var lessons = GuideLibrary.Book.Lessons.Select(l => l.Id).ToList();
            Say("lessons: " + string.Join(", ", lessons));
            // The lessons of this run; none named: all of them.
            string[] only = { "cleanup", "collision", "lod-gen", "light-probes", "prepare", "remesh-bake" };
            foreach (string id in lessons)
            {
                if (only.Length > 0 && !only.Any(id.Contains)) continue;
                if (EditorApplication.timeSinceStartup > budgetUntil) { Say("OUT OF TIME before " + id); break; }
                yield return Walk(id);
            }
            yield return Narrow();
            Finish();
        }

        // The tabs with a model in a window as narrow as a docked one, the guide closed: what does not fit.
        IEnumerator Narrow()
        {
            where = "narrow";
            CloseWindow();
            yield return Wait(.5);
            Open();
            yield return Wait(1);
            Try("the size", () => hub.position = new Rect(60, 60, 760, 850));
            Try("the barrel", () =>
            {
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                Selection.activeGameObject = (GameObject)PrefabUtility.InstantiatePrefab(barrelAsset);
                Call(hub, "OnSelectionChange");
            });
            foreach (string tab in new[] { "cleanup", "pivot", "lod_generation", "uv2_transfer", "collision_mesh", "prefab_builder", "prepare", "vertex_color_baking", "remesh_bake", "foliage_normals", "texture_channel_packer", "light_probes", "visibility" })
            {
                Try(tab, () => Call(hub, "SelectToolById", tab));
                yield return Wait(1.5);
                yield return Shot("narrow-" + tab);
            }
        }

        IEnumerator Walk(string id)
        {
            string name = Path.GetFileName(id);
            where = name;
            Say("");
            Say($"LESSON {id}");
            CloseWindow();
            GameObject model = null;
            Object asset = null;
            Try("the scene of " + name, () => Scene(name, out model, out asset));
            yield return null;
            Open();
            yield return Wait(1.5);
            Try("the lesson", () => hub.OpenLesson(id));
            yield return Until(() => Run() != null, 15);
            var run = Run();
            if (run == null) { Fault("the lesson did not start"); yield break; }
            int count = run.Lesson.Steps.Count;
            bool given = false;
            for (int i = 0; i < count; i++)
            {
                run = Run();
                if (run == null) { Fault("the lesson ended by itself at step " + (i + 1)); yield break; }
                if (run.Index != i) { Fault($"at step {run.Index + 1}, expected {i + 1}"); Try("go", () => Move(i)); }
                var step = run.Step;
                string target = string.Join(" > ", step.Target);
                where = $"{name} {i + 1}/{count}";
                double came = EditorApplication.timeSinceStartup;
                yield return Wait(1.2);
                // What the step asks of the reader outside the tab: a model in the scene, a file in the project.
                if ((step.Done == GuideStepDone.Model || i <= 2) && !given && (step.Done != GuideStepDone.Tab) && (model != null || asset != null)
                    && (step.Done != GuideStepDone.Press))
                {
                    given = true;
                    Try("the selection", () =>
                    {
                        if (asset != null) Selection.activeObject = asset; else Selection.activeGameObject = model;
                        Call(hub, "OnSelectionChange");
                    });
                    yield return Wait(1.5);
                }
                // As the pointer leads while another tab is shown: the group, then the tab.
                for (int press = 0; press < 3 && Same(i) && step.Tab != null; press++)
                {
                    bool seenWay = Mark(step, out var way, out _, out bool elsewhere);
                    if (!elsewhere) break;
                    if (!seenWay) { Fault("no way to the tab is shown"); break; }
                    Say($"  way: '{way.Label}'");
                    yield return Click(way);
                    yield return Wait(.8);
                }
                if (Same(i) && step.Tab != null && ((IUvTool)Property(hub, "ActiveTool"))?.ToolId != step.Tab) Fault("the tab did not open");
                bool found = false, reached = false;
                UiLandmark mark = default;
                if (name == "texture-packer" && step.Title.StartsWith("Drop", StringComparison.Ordinal))
                {
                    yield return Shot($"{name}-{i + 1:00}a");
                    yield return DropMasks();
                }
                if (target.Length > 0 && Same(i))
                {
                    // A closed fold on the way is opened, as the callout says.
                    double looking = EditorApplication.timeSinceStartup + (step.Done == GuideStepDone.Visible ? 420 : 4);
                    int opened = 0;
                    while (Same(i) && EditorApplication.timeSinceStartup < looking)
                    {
                        found = Mark(step, out mark, out reached, out _);
                        if (reached && mark.OnScreen) break;
                        if (found && !reached && !Working() && opened < 3 && mark.OnScreen)
                        {
                            opened++;
                            Say($"  opened '{mark.Label}' on the way");
                            yield return Click(mark);
                            yield return Wait(.8);
                            continue;
                        }
                        yield return Wait(.3);
                    }
                }
                yield return Shot($"{name}-{i + 1:00}");
                string seen = target.Length == 0 ? "no target" : !found ? "NOT FOUND" : !reached ? $"only '{mark.Label}'" : $"'{mark.Label}'{(mark.OnScreen ? "" : " NOT IN VIEW")} at {mark.Rect.x:F0},{mark.Rect.y:F0} {mark.Rect.width:F0}x{mark.Rect.height:F0}";
                Say($"  {i + 1}. {step.Title} [{step.Done}] {target}: {seen}");
                if (target.Length > 0 && Same(i) && (!found || !reached || !mark.OnScreen)) Fault($"'{step.Title}': target '{target}' {seen}");
                bool press1 = step.Done == GuideStepDone.Press || step.Done == GuideStepDone.Finish;
                if (Same(i) && reached && (press1 || PressedAnyway.Contains(target)))
                {
                    yield return Click(mark);
                    double limit = step.Done == GuideStepDone.Finish ? 420 : press1 ? 6 : 1.5, from = EditorApplication.timeSinceStartup;
                    yield return Until(() => !Same(i) || Run().StepDone || Run().WorkCutShort, limit);
                    bool done = !Same(i) || Run().StepDone;
                    if (press1 && !done)
                        Fault($"'{step.Title}': pressing '{mark.Label}' did not make the step done in {EditorApplication.timeSinceStartup - from:F0} s{(Run() is { } r && r.WorkCutShort ? " (work cut short)" : "")}; strip: {Strip()}");
                    Say($"     pressed, {(done ? "done" : press1 ? "NOT DONE" : "goes on with Next")} after {EditorApplication.timeSinceStartup - from:F1} s");
                    yield return Wait(.6);
                    yield return Shot($"{name}-{i + 1:00}b");
                }
                else if (Same(i) && step.Done != GuideStepDone.Next && !Run().StepDone)
                {
                    yield return Until(() => !Same(i) || Run().StepDone, 10);
                    if (Same(i) && !Run().StepDone) Fault($"'{step.Title}' [{step.Done}] is not done");
                }
                // A step done by what the reader did brings the next one by itself; else Next.
                if (i < count - 1)
                {
                    if (Same(i) && Run().StepDone) yield return Until(() => !Same(i), 2);
                    if (Same(i)) Try("next", () => Move(i + 1));
                }
                Say($"     {EditorApplication.timeSinceStartup - came:F1} s");
            }
            // The first bake of a session compiles its shader: is the second one as heavy for the editor?
            if (name == "baking" && UiLandmarks.Find(UiLandmarks.Shown, new[] { "Bake Vertex AO" }, out var again, out bool there) && there)
            {
                errorsSeen.Clear();
                where = "baking, a second time";
                double pressed = EditorApplication.timeSinceStartup;
                yield return Click(again);
                yield return Wait(1);
                yield return Until(() => !Working(), 120);
                Say($"  a second bake, over after {EditorApplication.timeSinceStartup - pressed:F1} s");
            }
            // Nothing of a lesson may run on into the next one.
            yield return Until(() => !Working(), 120);
        }

        bool Same(int index) => Run() is { } run && run.Index == index;

        bool Working() => UvProgress.IsActive || UiJob.Current != null;

        static string Strip() => UvProgress.IsActive ? "work in flight" : "idle";

        bool Mark(GuideStep step, out UiLandmark mark, out bool reached, out bool elsewhere)
        {
            object[] with = { step, false };
            var path = (IReadOnlyList<string>)typeof(UvToolHub).GetMethod("PathOf", Any).Invoke(hub, with);
            elsewhere = (bool)with[1];
            return UiLandmarks.Find(UiLandmarks.Shown, path, out mark, out reached);
        }

        GuideLessonRun Run() => hub == null ? null : ((GuidePane)typeof(UvToolHub).GetField("guide", Any).GetValue(hub))?.Run;

        void Move(int step) => Call(typeof(UvToolHub).GetField("guide", Any).GetValue(hub), "MoveTo", step);

        // ── The mouse ──

        IEnumerator Click(UiLandmark mark)
        {
            // The words of a fold and a field stand at the left of the row.
            Vector2 at = mark.Rect.width > 220 ? new Vector2(mark.Rect.x + 40, mark.Rect.center.y) : mark.Rect.center;
            Vector2 offset = Offset();
            Send(EventType.MouseMove, at + offset);
            yield return null;
            Send(EventType.MouseDown, at + offset);
            yield return null;
            Send(EventType.MouseUp, at + offset);
            yield return null;
            // Away from the control, so that the callout is drawn again.
            Send(EventType.MouseMove, new Vector2(4, 4) + offset);
            yield return null;
        }

        void Send(EventType type, Vector2 at) => Try("the mouse", () =>
            hub.SendEvent(new Event { type = type, mousePosition = at, button = 0, clickCount = type == EventType.MouseMove ? 0 : 1 }));

        // Three grey pictures onto R, G and B of the mask, as they come from the desktop or the Project window.
        IEnumerator DropMasks()
        {
            foreach (string channel in new[] { "R", "G", "A" })
            {
                string file = Path.GetFullPath($"{Folder}/Grey_{channel}.png");
                Try("a grey picture", () =>
                {
                    var grey = new Texture2D(64, 64, TextureFormat.RGB24, false);
                    grey.SetPixels32(Enumerable.Range(0, 64 * 64).Select(p => { byte v = (byte)(p % 64 * 4); return new Color32(v, v, v, 255); }).ToArray());
                    File.WriteAllBytes(file, grey.EncodeToPNG());
                    Object.DestroyImmediate(grey);
                });
                if (!UiLandmarks.Find(UiLandmarks.Shown, new[] { "Mask (MRCA)", channel }, out var row, out bool there) || !there) { Fault("no row " + channel); continue; }
                Vector2 at = new Vector2(row.Rect.x + 64, row.Rect.center.y + 12) + Offset();
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.paths = new[] { file };
                Send(EventType.DragUpdated, at);
                yield return null;
                Send(EventType.DragPerform, at);
                yield return Wait(1);
            }
        }

        // The window's own zero inside its view, which has the window's title bar over it.
        Vector2 Offset()
        {
            var origin = (Vector2)typeof(UiLandmarks).GetField("origin", Any).GetValue(null);
            object view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(hub);
            var place = (Rect)Property(view, "screenPosition");
            Vector2 offset = origin - place.position;
            if (!offsetSaid) { offsetSaid = true; Say($"the window's zero in its view: {offset}"); }
            return offset;
        }

        bool offsetSaid;

        // ── Scenes and models ──

        void Scene(string lesson, out GameObject model, out Object asset)
        {
            model = null;
            asset = null;
            Selection.activeObject = null;
            EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (lesson == "light-probes" || lesson == "visibility") Level();
            else if (lesson == "prepare") asset = barrelAsset;
            else model = (GameObject)PrefabUtility.InstantiatePrefab(lesson == "lod-gen" ? crateAsset : lesson == "foliage-normals" ? bushAsset : barrelAsset);
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), $"{Folder}/{lesson}.unity");
        }

        void Models()
        {
            WindowPictures.Model();
            barrelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/SM_Barrel.fbx");
            var wood = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M_Wood.mat");
            var metal = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M_Metal.mat");
            crateAsset = Export("SM_Crate", root => Part(root, "SM_Crate", WindowPictures.Barrel("SM_Crate", 48, 24), wood, metal));
            var leaves = new Material(wood.shader) { name = "M_Leaves", color = new Color(.3f, .5f, .2f) };
            var bark = new Material(wood.shader) { name = "M_Bark", color = new Color(.4f, .3f, .2f) };
            AssetDatabase.CreateAsset(leaves, Folder + "/M_Leaves.mat");
            AssetDatabase.CreateAsset(bark, Folder + "/M_Bark.mat");
            bushAsset = Export("SM_Bush", root => Part(root, "SM_Bush", Bush(), leaves, bark));
            Say($"models: {(barrelAsset != null ? "barrel " : "")}{(crateAsset != null ? "crate " : "")}{(bushAsset != null ? "bush" : "")}");
        }

        static void Part(GameObject root, string name, Mesh mesh, params Material[] materials)
        {
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            root.AddComponent<MeshRenderer>().sharedMaterials = materials;
        }

        static GameObject Export(string name, Action<GameObject> fill)
        {
            string path = $"{Folder}/{name}.fbx";
            var root = new GameObject(name);
            fill(root);
            var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityEditor.Formats.Fbx.Exporter.ModelExporter")).First(t => t != null);
            exporter.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == "ExportObject" && m.GetParameters().Length == 2)
                .Invoke(null, new object[] { path, root });
            Object.DestroyImmediate(root);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        static Mesh Bush()
        {
            var points = new List<Vector3>();
            var uv = new List<Vector2>();
            var cards = new List<int>();
            var trunk = new List<int>();
            var random = new System.Random(5);
            float Next() => (float)random.NextDouble();
            void Quad(List<int> into, Vector3 middle, Vector3 right, Vector3 up)
            {
                int at = points.Count;
                points.AddRange(new[] { middle - right - up, middle + right - up, middle - right + up, middle + right + up });
                uv.AddRange(new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) });
                into.AddRange(new[] { at, at + 2, at + 1, at + 1, at + 2, at + 3 });
            }
            for (int i = 0; i < 260; i++)
            {
                Vector3 way = new Vector3(Next() - .5f, Next() - .5f, Next() - .5f).normalized;
                Vector3 middle = new Vector3(0, 1.3f, 0) + way * (.35f + .35f * Next());
                var turn = Quaternion.Euler(Next() * 360, Next() * 360, Next() * 360);
                Quad(cards, middle, turn * Vector3.right * .09f, turn * Vector3.up * .09f);
            }
            for (int s = 0; s < 8; s++)
            {
                float a = Mathf.PI * 2 * (s + .5f) / 8;
                var outwards = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                Quad(trunk, outwards * .07f + Vector3.up * .5f, Vector3.Cross(outwards, Vector3.up) * .03f, Vector3.up * .5f);
            }
            var mesh = new Mesh { name = "SM_Bush" };
            mesh.SetVertices(points);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(cards, 0);
            mesh.SetTriangles(trunk, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        // A yard with a house of two rooms, a door between them and one to the yard, and a few crates.
        static void Level()
        {
            var wall = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M_Metal.mat");
            void Box(string name, Vector3 middle, Vector3 size)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = name;
                box.transform.position = middle;
                box.transform.localScale = size;
                box.GetComponent<MeshRenderer>().sharedMaterial = wall;
                GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI | StaticEditorFlags.OccluderStatic | StaticEditorFlags.BatchingStatic);
            }
            Box("Ground", new Vector3(0, -.1f, 0), new Vector3(26, .2f, 20));
            Box("Wall_Back", new Vector3(0, 1.5f, 5), new Vector3(10.2f, 3, .2f));
            Box("Wall_Left", new Vector3(-5, 1.5f, 2), new Vector3(.2f, 3, 6));
            Box("Wall_Right", new Vector3(5, 1.5f, 2), new Vector3(.2f, 3, 6));
            Box("Wall_Front_A", new Vector3(-3.4f, 1.5f, -1), new Vector3(3.4f, 3, .2f));
            Box("Wall_Front_B", new Vector3(1.9f, 1.5f, -1), new Vector3(6.4f, 3, .2f));
            Box("Wall_Front_Over", new Vector3(-1.5f, 2.6f, -1), new Vector3(.8f, .8f, .2f));
            Box("Wall_Between_A", new Vector3(0, 1.5f, .5f), new Vector3(.2f, 3, 3));
            Box("Wall_Between_B", new Vector3(0, 1.5f, 4), new Vector3(.2f, 3, 2));
            Box("Wall_Between_Over", new Vector3(0, 2.6f, 2.5f), new Vector3(.2f, .8f, 1));
            Box("Ceiling", new Vector3(0, 3.1f, 2), new Vector3(10.2f, .2f, 6.2f));
            Box("Crate_A", new Vector3(-4, .5f, 4), new Vector3(1, 1, 1));
            Box("Crate_B", new Vector3(3.5f, .5f, 1), new Vector3(1, 1, 1));
            Box("Crate_C", new Vector3(8, .5f, -4), new Vector3(1.4f, 1, 1.4f));
            // Nobody can see it: closed in on every side.
            Box("Sealed_Shell_Bottom", new Vector3(8, .3f, 5), new Vector3(2, .2f, 2));
            Box("Sealed_Shell_Top", new Vector3(8, 2f, 5), new Vector3(2, .2f, 2));
            Box("Sealed_Shell_L", new Vector3(7.1f, 1.15f, 5), new Vector3(.2f, 1.9f, 2));
            Box("Sealed_Shell_R", new Vector3(8.9f, 1.15f, 5), new Vector3(.2f, 1.9f, 2));
            Box("Sealed_Shell_F", new Vector3(8, 1.15f, 4.1f), new Vector3(2, 1.9f, .2f));
            Box("Sealed_Shell_B", new Vector3(8, 1.15f, 5.9f), new Vector3(2, 1.9f, .2f));
            Box("Hidden_Inside", new Vector3(8, 1.1f, 5), new Vector3(.6f, .6f, .6f));
            foreach (var light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) light.lightmapBakeType = LightmapBakeType.Mixed;
        }

        // ── The window ──

        void Open() => Try("the window", () =>
        {
            hub = EditorWindow.GetWindow<UvToolHub>();
            hub.position = new Rect(60, 60, 1360, 850);
            Call(hub, "SelectToolById", "start");
        });

        void CloseWindow() => Try("closing", () =>
        {
            if (hub == null) return;
            hub.Close();
            hub = null;
        });

        [TearDown]
        public void Close()
        {
            Application.logMessageReceived -= Hear;
            if (hub != null) hub.Close();
            if (languageField != null) languageField.SetValue(null, languageBefore);
            EditorPrefs.DeleteKey(MeshLabWindowPreferences.Key("Hub"));
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        void English()
        {
            languageField = typeof(GuideLibrary).GetField("language", Any);
            languageBefore = languageField.GetValue(null);
            languageField.SetValue(null, GuideLanguage.English);
        }

        IEnumerator Shot(string name)
        {
            for (int i = 0; i < 3; i++) { hub.Repaint(); yield return null; }
            Try(name + " (view)", () =>
            {
                object view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(hub);
                Call(view, "RepaintImmediately");
                var place = (Rect)Property(view, "position");
                float scale = EditorGUIUtility.pixelsPerPoint;
                int width = Mathf.RoundToInt(place.width * scale), height = Mathf.RoundToInt(place.height * scale);
                var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                target.Create();
                Texture2D picture = null;
                try
                {
                    Call(view, "GrabPixels", target, new Rect(0, 0, width, height));
                    picture = WindowPictures.Read(target);
                    File.WriteAllBytes(Path.Combine(output, name + ".jpg"), picture.EncodeToJPG(62));
                }
                finally { target.Release(); Object.DestroyImmediate(target); if (picture != null) Object.DestroyImmediate(picture); }
            });
        }

        // ── Small things ──

        // The Console while a lesson is walked: an error of the interface is a fault of the step.
        void Hear(string message, string stack, LogType type)
        {
            if (type == LogType.Log || message.StartsWith("[Lesson]", StringComparison.Ordinal)) return;
            string first = message.Split('\n')[0];
            if (!errorsSeen.Add(type + first)) return;
            string line = $"CONSOLE {type} at {where}: {first}";
            if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
                line += " | " + string.Join(" < ", (stack ?? "").Split('\n').Take(4));
            log.Add(line);
        }

        IEnumerator Until(Func<bool> holds, double seconds)
        {
            double until = EditorApplication.timeSinceStartup + seconds;
            while (!holds() && EditorApplication.timeSinceStartup < until)
            {
                if (hub != null) hub.Repaint();
                yield return null;
            }
        }

        IEnumerator Wait(double seconds) => Until(() => false, seconds);

        static string ResultsFolder()
        {
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, "-testResults");
            return at >= 0 && at + 1 < arguments.Length ? Path.GetDirectoryName(Path.GetFullPath(arguments[at + 1])) : Path.GetFullPath("Temp");
        }

        void Fault(string what)
        {
            faults.Add($"{where}: {what}");
            Say("     FAULT " + what);
        }

        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { Fault("FAILED " + what + ": " + ex.GetBaseException()); }
        }

        void Say(string line)
        {
            log.Add(line);
            Debug.Log("[Lesson] " + line);
        }

        void Finish()
        {
            log.Add("");
            log.Add($"FAULTS: {faults.Count}");
            log.AddRange(faults);
            File.WriteAllLines(Path.Combine(output, "log.txt"), log);
        }

        static object Call(object on, string method, params object[] with)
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
