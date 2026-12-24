// WideRayHook.cs — experiment (Tools~/RayCompare): the four-wide Burst kernel, set by the Burst assembly on load; null without
// com.unity.burst. Not used by any tool: only the measurement calls it.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal interface IWideRays : IDisposable
    {
        // Every kernel ran compiled by Burst so far.
        bool Compiled { get; }
        int Nodes { get; }
        // Queries [start, start + count): rays as origin, unit direction and length; triangle -1 for none.
        void Occluded(Vector3[] origins, Vector3[] directions, float[] reach, int start, int count, byte[] blocked);
        void Closest(Vector3[] origins, Vector3[] directions, float[] reach, int start, int count, int[] triangle, float[] distance);
        void Nearest(Vector3[] points, float[] reach, int start, int count, int[] triangle, float[] distSq);
    }

    internal static class WideRayHook
    {
        internal static Func<TriangleBvh, IWideRays> Build { get; set; }
    }
}
