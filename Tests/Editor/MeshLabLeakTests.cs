using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The Mesh Lab window leaves nothing behind: opened on a model, every tab shown in turn with every scene preview,
    /// the model switched, and the window closed, the editor holds the same meshes, materials, textures and game objects
    /// as before. A first round runs before the count, so what a helper keeps on purpose for the session (a shared
    /// material, the checker texture) is made before it; the second round must then make nothing that stays.
    /// </summary>
    public class MeshLabLeakTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        readonly List<Object> owned = new List<Object>();
        GameObject previousSelection;
        string previousHubPreferences;
        bool hadHubPreferences;

        [SetUp]
        public void Remember()
        {
            previousSelection = Selection.activeGameObject;
            string key = MeshLabWindowPreferences.Key("Hub");
            hadHubPreferences = EditorPrefs.HasKey(key);
            previousHubPreferences = EditorPrefs.GetString(key, "");
        }

        [TearDown]
        public void Restore()
        {
            Selection.activeGameObject = previousSelection;
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
            string key = MeshLabWindowPreferences.Key("Hub");
            if (hadHubPreferences) EditorPrefs.SetString(key, previousHubPreferences);
            else EditorPrefs.DeleteKey(key);
        }

        [Test]
        public void ClosingTheWindowAfterEveryTabAndPreviewLeavesNoObjects()
        {
            var first = Group("LeakA");
            var second = Group("LeakB");

            Round(first, second);
            var before = Snapshot();
            Round(first, second);
            var after = Snapshot();

            var left = after.Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
            Assert.IsEmpty(left, "Objects left behind by the window: " + string.Join(", ", left.Take(40)));
        }

        [Test]
        public void SwitchingTheModelManyTimesDoesNotGrowTheObjectCount()
        {
            var first = Group("SwitchA");
            var second = Group("SwitchB");
            var hub = ScriptableObject.CreateInstance<UvToolHub>();
            try
            {
                var ctx = Get<UvToolContext>(hub, "ctx");
                var tools = Get<List<IUvTool>>(hub, "tools");
                // Every tab once, so each has what it keeps while it is open.
                for (int i = 0; i < tools.Count; i++)
                {
                    Call(hub, "SwitchTool", i);
                    ctx.Refresh(i % 2 == 0 ? first : second);
                    Call(hub, "CollectCanvasEntries");
                }
                Call(hub, "SwitchTool", 0);
                ctx.Refresh(first);
                Call(hub, "CollectCanvasEntries");
                var before = Snapshot();
                for (int round = 0; round < 6; round++)
                {
                    ctx.Refresh(round % 2 == 0 ? second : first);
                    Call(hub, "CollectCanvasEntries");
                }
                var after = Snapshot();
                var grown = after.Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
                // The open model holds its working copies: a model of two LODs, two meshes at most of its own.
                Assert.LessOrEqual(grown.Count, 8,
                    "Switching between two models six times keeps making objects: " + string.Join(", ", grown.Take(40)));
            }
            finally { Object.DestroyImmediate(hub); }
        }

        // The window opened on one model, every tab shown with every scene preview and the other model picked in
        // between, then closed.
        void Round(LODGroup first, LODGroup second)
        {
            var hub = ScriptableObject.CreateInstance<UvToolHub>();
            try
            {
                var ctx = Get<UvToolContext>(hub, "ctx");
                var tools = Get<List<IUvTool>>(hub, "tools");
                Assert.IsNotEmpty(tools);
                ctx.Refresh(first);
                for (int i = 0; i < tools.Count; i++)
                {
                    Call(hub, "SwitchTool", i);
                    ctx.Refresh(i % 2 == 0 ? first : second);
                    Call(hub, "OnPreviewChannelChanged", 1);
                    Call(hub, "CollectCanvasEntries");
                    foreach (UvCanvasView.PreviewMode mode in Enum.GetValues(typeof(UvCanvasView.PreviewMode)))
                    {
                        Call(hub, "ApplyPreviewMode", mode);
                        Call(hub, "CollectCanvasEntries");
                    }
                    Call(hub, "ApplyPreviewMode", UvCanvasView.PreviewMode.Off);
                }
            }
            finally { Object.DestroyImmediate(hub); }
        }

        // Every mesh, material, texture and game object the editor holds now, by instance id, named for the message.
        static Dictionary<int, string> Snapshot()
        {
            var all = new Dictionary<int, string>();
            void Add<T>() where T : Object
            {
                foreach (var item in Resources.FindObjectsOfTypeAll<T>())
                {
                    // Assets on disk come and go with the editor's own loading: only objects made in memory count.
                    if (!item || EditorUtility.IsPersistent(item)) continue;
                    all[item.GetInstanceID()] = $"{typeof(T).Name} '{item.name}' ({item.hideFlags})";
                }
            }
            Add<Mesh>();
            Add<Material>();
            Add<Texture>();
            Add<GameObject>();
            return all;
        }

        LODGroup Group(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            var lods = new LOD[2];
            for (int lod = 0; lod < lods.Length; lod++)
            {
                var go = new GameObject($"{name}_LOD{lod}");
                go.transform.SetParent(root.transform, false);
                var mesh = Quad($"{name}_LOD{lod}");
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                var material = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = go.name + "_Mat" };
                owned.Add(material);
                renderer.sharedMaterial = material;
                lods[lod] = new LOD(lod == 0 ? .5f : .1f, new Renderer[] { renderer });
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(lods);
            return group;
        }

        Mesh Quad(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            mesh.uv2 = new[] { Vector2.zero, Vector2.right * .5f, Vector2.one * .5f, Vector2.up * .5f };
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Private).GetValue(target);

        static void Call(object target, string method, params object[] args)
            => target.GetType().GetMethod(method, Private).Invoke(target, args);
    }
}
