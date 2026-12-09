using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SashaRX.UnityMeshLab;
using UnityEngine;

namespace Bench {
public sealed class Group { public string name; public Vector3[] positions; public int[] indices; }
public static class Obj {
  static readonly char[] Blank = { ' ', '\t' };
  public static List<Group> Load(string path) {
    var V = new List<Vector3>(); var faces = new Dictionary<string, List<int>>(); var order = new List<string>(); List<int> cur = null;
    foreach (var line in File.ReadLines(path)) {
      if (line.StartsWith("v ")) { var p = line.Split(Blank, StringSplitOptions.RemoveEmptyEntries); V.Add(new Vector3(F(p[1]), F(p[2]), F(p[3]))); }
      // A group or an object starts a mesh; faces before either belong to a mesh named after the file.
      else if (line.StartsWith("g ") || line.StartsWith("o ")) cur = Faces(line.Substring(2).Trim());
      else if (line.StartsWith("f ")) { var p = line.Split(Blank, StringSplitOptions.RemoveEmptyEntries); var idx = new int[p.Length - 1];
        cur ??= Faces(Path.GetFileNameWithoutExtension(path));
        for (int i = 1; i < p.Length; i++) {
          // From 1, or from the end of the points read so far when negative.
          int at = int.Parse(p[i].Split('/')[0], CultureInfo.InvariantCulture);
          idx[i - 1] = at < 0 ? V.Count + at : at - 1;
          if (idx[i - 1] < 0 || idx[i - 1] >= V.Count) throw new FormatException($"face names point {at} of {V.Count}");
        }
        for (int i = 1; i + 1 < idx.Length; i++) { cur.Add(idx[0]); cur.Add(idx[i]); cur.Add(idx[i + 1]); } }
    }
    List<int> Faces(string n) { if (!faces.TryGetValue(n, out var list)) { faces[n] = list = new List<int>(); order.Add(n); } return list; }
    var result = new List<Group>();
    foreach (var n in order) { var f = faces[n]; if (f.Count == 0) continue;
      var map = new Dictionary<int, int>(); var pos = new List<Vector3>(); var ind = new int[f.Count];
      for (int i = 0; i < f.Count; i++) { if (!map.TryGetValue(f[i], out int k)) { k = pos.Count; map[f[i]] = k; pos.Add(V[f[i]]); } ind[i] = k; }
      result.Add(new Group { name = n, positions = pos.ToArray(), indices = ind }); }
    return result;
  }
  static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
  public static void Save(string path, List<Group> groups) {
    var sb = new StringBuilder(); int offset = 1;
    foreach (var g in groups) { sb.Append("g ").Append(g.name).Append('\n');
      foreach (var v in g.positions) sb.Append(string.Format(CultureInfo.InvariantCulture, "v {0:R} {1:R} {2:R}\n", v.x, v.y, v.z));
      for (int i = 0; i < g.indices.Length; i += 3) sb.Append($"f {g.indices[i] + offset} {g.indices[i + 1] + offset} {g.indices[i + 2] + offset}\n");
      offset += g.positions.Length; }
    File.WriteAllText(path, sb.ToString());
  }
  // The names are read by the package's own rules.
  public static bool IsCollision(string n) => MeshNaming.IsCollision(n);
  // What a collider is made for: every mesh but the collision meshes and the LOD levels above 0.
  public static List<Group> Sources(List<Group> all) =>
    all.Where(g => !IsCollision(g.name) && (!MeshNaming.HasLodSuffix(g.name) || MeshNaming.LodIndex(g.name) == 0)).ToList();
}}
