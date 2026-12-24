// Scenes.cs — the triangles: RayBench's level and model (../RayBench/Program.cs), or a tinybvh .bin mesh (a triangle count, then three float4 each).
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

static class Scenes {
    static readonly List<Vector3> V = new List<Vector3>();
    static readonly List<int> T = new List<int>();

    static void Box(Vector3 mn, Vector3 mx) {
        int b = V.Count;
        for (int i = 0; i < 8; i++) V.Add(new Vector3((i & 1) != 0 ? mx.x : mn.x, (i & 2) != 0 ? mx.y : mn.y, (i & 4) != 0 ? mx.z : mn.z));
        foreach (var k in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 }) T.Add(b + k);
    }

    static void Sphere(Vector3 c, float r, int seg, int rings, System.Random rnd) {
        int b = V.Count;
        for (int i = 0; i <= rings; i++)
            for (int j = 0; j < seg; j++) {
                double th = Math.PI * i / rings, ph = 2 * Math.PI * j / seg;
                float rr = r * (1 + 0.15f * (float)rnd.NextDouble());
                V.Add(c + new Vector3((float)(Math.Sin(th) * Math.Cos(ph)), (float)Math.Cos(th), (float)(Math.Sin(th) * Math.Sin(ph))) * rr);
            }
        for (int i = 0; i < rings; i++)
            for (int j = 0; j < seg; j++) {
                int a = b + i * seg + j, bb = b + i * seg + (j + 1) % seg, cc = a + seg, d = bb + seg;
                T.Add(a); T.Add(cc); T.Add(bb); T.Add(bb); T.Add(cc); T.Add(d);
            }
    }

    static void Ground(float size, float step) {
        int n = (int)(size / step), b = V.Count;
        for (int i = 0; i <= n; i++) for (int j = 0; j <= n; j++) V.Add(new Vector3(i * step, 0, j * step));
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) {
                int a = b + i * (n + 1) + j;
                T.Add(a); T.Add(a + 1); T.Add(a + n + 1); T.Add(a + 1); T.Add(a + n + 2); T.Add(a + n + 1);
            }
    }

    static void Level(int props, System.Random rnd) {
        Ground(200, 1f);
        for (int rx = 0; rx < 14; rx++)
            for (int rz = 0; rz < 14; rz++) {
                float x0 = 5 + rx * 13.5f, z0 = 5 + rz * 13.5f;
                Box(new Vector3(x0, 0, z0), new Vector3(x0 + 5, 3, z0 + .2f)); Box(new Vector3(x0 + 6.2f, 0, z0), new Vector3(x0 + 12, 3, z0 + .2f));
                Box(new Vector3(x0, 0, z0 + 11.8f), new Vector3(x0 + 12, 3, z0 + 12));
                Box(new Vector3(x0, 0, z0), new Vector3(x0 + .2f, 3, z0 + 5)); Box(new Vector3(x0, 0, z0 + 6.2f), new Vector3(x0 + .2f, 3, z0 + 12));
                Box(new Vector3(x0 + 11.8f, 0, z0), new Vector3(x0 + 12, 3, z0 + 12));
                Box(new Vector3(x0, 3, z0), new Vector3(x0 + 12, 3.2f, z0 + 12));
            }
        for (int p = 0; p < props; p++) {
            var c = new Vector3((float)rnd.NextDouble() * 195 + 2, (float)rnd.NextDouble() * 2.5f, (float)rnd.NextDouble() * 195 + 2);
            if (p % 3 == 0) Box(c, c + new Vector3(.3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble()));
            else Sphere(c, .2f + .5f * (float)rnd.NextDouble(), 20, 12, rnd);
        }
    }

    internal static (Vector3[] v, int[] t) Make(string name) {
        V.Clear(); T.Clear();
        var rnd = new System.Random(7);
        if (name == "level04") Level(900, rnd);
        else if (name == "level12") Level(3300, rnd);
        else if (name == "model") Sphere(Vector3.zero, 1, 400, 250, rnd);
        else {
            using var r = new BinaryReader(File.OpenRead(name));
            int n = r.ReadInt32();
            for (int i = 0; i < n * 3; i++) { V.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())); r.ReadSingle(); T.Add(i); }
        }
        return (V.ToArray(), T.ToArray());
    }
}
