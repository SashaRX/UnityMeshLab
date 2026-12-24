using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class SerializedReferencesTests
    {
        [Serializable]
        sealed class Place
        {
            [SerializeField] internal Vector3 at = Vector3.one;
            [SerializeField] internal string label = "here";
            [SerializeField] internal int[] steps = { 1, 2 };
        }

        [Serializable]
        sealed class Link
        {
            [SerializeField] internal int cost = 1;
            [SerializeField] internal UnityEngine.Object to;
        }

        [Serializable]
        sealed class Links
        {
            [SerializeField] internal List<Link> links = new List<Link>();
        }

        sealed class Graph : ScriptableObject
        {
            [SerializeField] internal byte[] bytes = new byte[8];
            [SerializeField] internal string text = "graph";
            [SerializeField] internal List<Place> places = new List<Place> { new Place(), new Place() };
            [SerializeField] internal List<Link> none = new List<Link>();
            [SerializeField] internal UnityEngine.Object[] objects = new UnityEngine.Object[2];
            [SerializeField] internal List<Link> links = new List<Link> { new Link() };
            // The first node has no links; the others may.
            [SerializeField] internal List<Links> nodes = new List<Links> { new Links(), new Links() };
            [SerializeField] internal Link link = new Link();
            [SerializeField] internal int number = 3;
        }

        [TestCase("bytes", true)]
        [TestCase("text", true)]
        [TestCase("places", true)]
        [TestCase("none", true)]
        [TestCase("objects", false)]
        [TestCase("links", false)]
        [TestCase("nodes", false)]
        [TestCase("link", false)]
        [TestCase("number", false)]
        public void AWalkStepsOverAnArrayOnlyWhereNoElementCanHoldAReference(string field, bool none)
        {
            var graph = ScriptableObject.CreateInstance<Graph>();
            try
            {
                graph.link.to = graph;
                using var serialized = new SerializedObject(graph);
                using var property = serialized.FindProperty(field);
                Assert.AreEqual(none, SerializedReferences.NoneIn(property));
            }
            finally { UnityEngine.Object.DestroyImmediate(graph); }
        }
    }
}
