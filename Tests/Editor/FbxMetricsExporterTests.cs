using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class FbxMetricsExporterTests
    {
        static string Csv(string value)
        {
            var method = typeof(FbxMetricsExporter).GetMethod(
                "Csv", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            return (string)method.Invoke(null, new object[] { value });
        }

        [TestCase("=1+1", "'=1+1")]
        [TestCase("+1+1", "'+1+1")]
        [TestCase("-1+1", "'-1+1")]
        [TestCase("@SUM(A1:A2)", "'@SUM(A1:A2)")]
        [TestCase("safe", "safe")]
        [TestCase("safe,value", "\"safe,value\"")]
        [TestCase("=SUM(1,2)", "\"'=SUM(1,2)\"")]
        public void Csv_NeutralizesFormulaPrefixesAndPreservesEscaping(
            string value, string expected)
        {
            Assert.AreEqual(expected, Csv(value));
        }

        /// <summary>The column is in world units: a mesh under a scaled node is measured at the size it has in the scene.</summary>
        [Test]
        public void TheEdgeLengthIsTakenUnderTheNodesScale()
        {
            var vertices = new[] { Vector3.zero, new Vector3(3, 0, 0), new Vector3(0, 4, 0) };
            var triangles = new[] { 0, 1, 2 };
            Assert.AreEqual(4f, FbxMetricsExporter.AvgEdgeLength(vertices, triangles, Matrix4x4.identity), 1e-5f);
            var node = Matrix4x4.TRS(new Vector3(5, 6, 7), Quaternion.Euler(10, 20, 30), Vector3.one * 100f);
            Assert.AreEqual(400f, FbxMetricsExporter.AvgEdgeLength(vertices, triangles, node), 1e-2f);
            Assert.AreEqual(4f, FbxMetricsExporter.AvgEdgeLength(vertices, triangles, Matrix4x4.Translate(Vector3.one * 134217728f)), 1e-5f, "far from the origin");
        }
    }
}
