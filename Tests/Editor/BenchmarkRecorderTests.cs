using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public class BenchmarkRecorderTests
    {
        static string Csv(string value)
        {
            var method = typeof(BenchmarkRecorder).GetMethod(
                "Csv", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            return (string)method.Invoke(null, new object[] { value });
        }

        /// <summary>
        /// A run waited for writes what a run ended by its using block writes, and lets the next run record before the
        /// pictures are drawn. The pictures need a graphics device: without one the mesh has no lightmap UV to draw.
        /// </summary>
        [UnityTest]
        public IEnumerator ARunWaitedForWritesWhatADisposedOneWrites()
        {
            var settings = MeshLabProjectSettings.Instance;
            bool debugWas = settings.showDebugUI;
            string outputWas = BenchmarkRecorder.OutputDirectoryOverride;
            string root = Path.Combine(Path.GetTempPath(), "meshlab-recorder-" + Guid.NewGuid().ToString("N"));
            var node = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mesh = UnityEngine.Object.Instantiate(node.GetComponent<MeshFilter>().sharedMesh);
            bool draws = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
            mesh.uv2 = draws ? mesh.uv : null;
            try
            {
                settings.showDebugUI = true;
                var entry = new MeshEntry { renderer = node.GetComponent<MeshRenderer>(), originalMesh = mesh, fbxMesh = mesh, include = true };
                string disposed = Path.Combine(root, "disposed"), waited = Path.Combine(root, "waited");

                BenchmarkRecorder.OutputDirectoryOverride = disposed;
                using (Record(entry)) Assert.IsNotNull(BenchmarkRecorder.Current);

                BenchmarkRecorder.OutputDirectoryOverride = waited;
                var session = Record(entry);
                var end = BenchmarkRecorder.FinishAsync(session);
                Assert.IsNull(BenchmarkRecorder.Current, "the session is over with the call");
                Assert.AreEqual(1, Directory.GetFiles(waited, "*.csv").Length, "the table does not wait for the pictures");
                double limit = EditorApplication.timeSinceStartup + 30;
                while (!end.IsCompleted && EditorApplication.timeSinceStartup < limit) yield return null;
                Assert.IsTrue(end.IsCompleted, "the pictures were never finished");
                session.Dispose();

                foreach (string pattern in new[] { "*.csv", "*.json" })
                    Assert.AreEqual(1, Directory.GetFiles(disposed, pattern).Length * Directory.GetFiles(waited, pattern).Length, pattern);
                string[] atOnce = Directory.GetFiles(disposed, "*.png", SearchOption.AllDirectories), later = Directory.GetFiles(waited, "*.png", SearchOption.AllDirectories);
                Assert.AreEqual(draws ? 1 : 0, atOnce.Length);
                Assert.AreEqual(atOnce.Length, later.Length);
                for (int i = 0; i < atOnce.Length; i++) CollectionAssert.AreEqual(File.ReadAllBytes(atOnce[i]), File.ReadAllBytes(later[i]));
            }
            finally
            {
                BenchmarkRecorder.OutputDirectoryOverride = outputWas;
                settings.showDebugUI = debugWas;
                UnityEngine.Object.DestroyImmediate(node);
                UnityEngine.Object.DestroyImmediate(mesh);
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        static IDisposable Record(MeshEntry entry)
        {
            var session = BenchmarkRecorder.NewRun(new UvToolContext(), "Test", false, default);
            BenchmarkRecorder.Current.RecordMesh(entry);
            return session;
        }

        [TestCase("=1+1", "'=1+1")]
        [TestCase("+SUM(A1:A2)", "'+SUM(A1:A2)")]
        [TestCase("-1+2", "'-1+2")]
        [TestCase("@SUM(A1:A2)", "'@SUM(A1:A2)")]
        // A leading control character still gets the neutralising apostrophe
        // (the check runs on the original string), but the control character
        // itself is flattened to a space so the record stays on one line.
        [TestCase("\t=1+1", "' =1+1")]
        [TestCase("\r=1+1", "' =1+1")]
        [TestCase("\n=1+1", "' =1+1")]
        public void Csv_FormulaPrefix_NeutralizesCell(string value, string expected)
        {
            Assert.AreEqual(expected, Csv(value));
        }

        [TestCase("Mesh\nLOD0", "Mesh LOD0")]
        [TestCase("Mesh\r\nLOD0", "Mesh  LOD0")]
        [TestCase("Mesh\tLOD0", "Mesh LOD0")]
        public void Csv_EmbeddedLineBreaks_FlattenedToSpaces(string value, string expected)
        {
            string escaped = Csv(value);
            Assert.AreEqual(expected, escaped);
            Assert.IsFalse(escaped.Contains("\n") || escaped.Contains("\r"),
                "A CSV field must never carry a line break — the report reader " +
                "splits records with File.ReadAllLines.");
        }

        [Test]
        public void Csv_FormulaWithDelimiter_NeutralizesAndQuotesCell()
        {
            Assert.AreEqual("\"'=HYPERLINK(\"\"https://example.invalid\"\",\"\"open\"\")\"",
                Csv("=HYPERLINK(\"https://example.invalid\",\"open\")"));
        }

        [TestCase("Mesh_LOD0")]
        [TestCase("1-mesh")]
        [TestCase("")]
        public void Csv_SafeValue_RemainsUnchanged(string value)
        {
            Assert.AreEqual(value, Csv(value));
        }
    }
}
