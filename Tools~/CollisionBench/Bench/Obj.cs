using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Bench {
public sealed class Group { public string name; public Vector3[] positions; public int[] indices; }
public static class Obj {
  public static List<Group> Load(string path) {
    var V = new List<Vector3>(); var faces = new Dictionary<string, List<int>>(); var order = new List<string>(); List<int> cur = null;
    foreach (var line in File.ReadLines(path)) {
      if (line.StartsWith("v ")) { var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries); V.Add(new Vector3(F(p[1]), F(p[2]), F(p[3]))); }
      else if (line.StartsWith("g ")) { var n = line.Substring(2).Trim(); if (!faces.TryGetValue(n, out cur)) { faces[n] = cur = new List<int>(); order.Add(n); } }
      else if (line.StartsWith("f ")) { var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries); var idx = new int[p.Length - 1];
        for (int i = 1; i < p.Length; i++) idx[i - 1] = int.Parse(p[i].Split('/')[0]) - 1;
        for (int i = 1; i + 1 < idx.Length; i++) { cur.Add(idx[0]); cur.Add(idx[i]); cur.Add(idx[i + 1]); } }
    }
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
  static readonly Regex Lod = new Regex(@"[_\-\s]LOD(\d)", RegexOptions.IgnoreCase);
  static readonly Regex Col = new Regex(@"(_COL|_Collider|_Collision)", RegexOptions.IgnoreCase);
  public static bool IsCollision(string n) => Col.IsMatch(n);
  public static List<Group> Sources(List<Group> all) {
    var lod0 = all.Where(g => !IsCollision(g.name) && Lod.Match(g.name) is { Success: true } m && m.Groups[1].Value == "0").ToList();
    if (lod0.Count > 0) return lod0;
    return all.Where(g => !IsCollision(g.name) && !Lod.IsMatch(g.name)).ToList();
  }
}}
