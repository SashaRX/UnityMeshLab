using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Inventory for a human-reviewed manual-LOD cohort; this test assigns no truth labels.</summary>
    public class FurnitureMetricExperimentCorpusTests
    {
        [UnityTest, Timeout(14400000)]
        public IEnumerator InventoryPrivateFurnitureCorpus()
        {
            string root = Environment.GetEnvironmentVariable("MESHLAB_FURNITURE_CORPUS");
            if (string.IsNullOrEmpty(root)) Assert.Ignore("Optional furniture corpus is not configured.");
            if (!FurnitureMetricExperiment.InventoryRequested)
                Assert.Ignore("The furniture inventory was not asked for: " + FurnitureMetricExperiment.InventoryOutput + " is not set.");
            FurnitureMetricExperiment.RequireRuntime();
            string output = FurnitureMetricExperiment.OutputPath(FurnitureMetricExperiment.InventoryOutput);
            Assert.IsFalse(File.Exists(output), "Inventory output must be a fresh file.");
            var models = new List<FurnitureMetricExperiment.Model>();
            string folder = "Assets/FurnitureMetricInventory_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            try {
                foreach (string file in FurnitureMetricExperiment.Files(root)) {
                    string path = folder + "/source.fbx";
                    byte[] bytes = File.ReadAllBytes(file);
                    string hash = TransferMeshSnapshot.Hash(bytes);
                    try {
                        var meshes = FurnitureMetricExperiment.ImportCopy(path, bytes);
                        models.Add(FurnitureMetricExperiment.Inventory(Path.GetRelativePath(root, file).Replace('\\', '/'), hash, meshes));
                    }
                    finally {
                        Assert.AreEqual(hash, TransferMeshSnapshot.Hash(File.ReadAllBytes(file)), "Original FBX changed during inventory.");
                        AssetDatabase.DeleteAsset(path);
                    }
                    yield return null;
                }
                var manifest = new FurnitureMetricExperiment.Manifest {
                    packageHead = FurnitureMetricExperiment.Head, models = models.ToArray()
                };
                using var writer = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                writer.WriteLine(JsonUtility.ToJson(manifest, prettyPrint: true));
                TestContext.WriteLine("Furniture inventory: " + models.Count + " FBX files. Every manual pair remains unreviewed.");
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }
    }
}
