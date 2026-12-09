using System;
using UnityEngine;
// Managed stand-ins for the engine calls the collision code makes; the patcher wires
// UnityEngine.<Type>.<Method> to <Type>__<Method> here by name and parameter types.
public static class UnityShim {
  static Quaternion FromMatrix(Vector3 r, Vector3 u, Vector3 f) {
    float m00 = r.x, m01 = u.x, m02 = f.x, m10 = r.y, m11 = u.y, m12 = f.y, m20 = r.z, m21 = u.z, m22 = f.z;
    float tr = m00 + m11 + m22; float x, y, z, w;
    if (tr > 0) { float s = (float)Math.Sqrt(tr + 1.0) * 2; w = .25f * s; x = (m21 - m12) / s; y = (m02 - m20) / s; z = (m10 - m01) / s; }
    else if (m00 > m11 && m00 > m22) { float s = (float)Math.Sqrt(1.0 + m00 - m11 - m22) * 2; w = (m21 - m12) / s; x = .25f * s; y = (m01 + m10) / s; z = (m02 + m20) / s; }
    else if (m11 > m22) { float s = (float)Math.Sqrt(1.0 + m11 - m00 - m22) * 2; w = (m02 - m20) / s; x = (m01 + m10) / s; y = .25f * s; z = (m12 + m21) / s; }
    else { float s = (float)Math.Sqrt(1.0 + m22 - m00 - m11) * 2; w = (m10 - m01) / s; x = (m02 + m20) / s; y = (m12 + m21) / s; z = .25f * s; }
    return new Quaternion(x, y, z, w);
  }
  public static Quaternion Quaternion__LookRotation(Vector3 forward, Vector3 upwards) {
    var f = forward.normalized; if (f.sqrMagnitude < 1e-12f) return new Quaternion(0, 0, 0, 1);
    var r = Vector3.Cross(upwards, f); if (r.sqrMagnitude < 1e-12f) { r = Vector3.Cross(Math.Abs(f.y) < .99f ? new Vector3(0,1,0) : new Vector3(1,0,0), f); }
    r = r.normalized; var u = Vector3.Cross(f, r);
    return FromMatrix(r, u, f);
  }
  public static Quaternion Quaternion__Inverse(Quaternion q) { float n = q.x*q.x+q.y*q.y+q.z*q.z+q.w*q.w; return new Quaternion(-q.x/n, -q.y/n, -q.z/n, q.w/n); }
  public static Quaternion Quaternion__AngleAxis(float angle, Vector3 axis) { axis = axis.normalized; double h = angle * Math.PI / 360.0; float s = (float)Math.Sin(h); return new Quaternion(axis.x*s, axis.y*s, axis.z*s, (float)Math.Cos(h)); }
  public static Quaternion Quaternion__FromToRotation(Vector3 a, Vector3 b) {
    a = a.normalized; b = b.normalized; float d = Vector3.Dot(a, b);
    if (d > .999999f) return new Quaternion(0,0,0,1);
    if (d < -.999999f) { var ax = Vector3.Cross(new Vector3(1,0,0), a); if (ax.sqrMagnitude < 1e-6f) ax = Vector3.Cross(new Vector3(0,1,0), a); return Quaternion__AngleAxis(180, ax); }
    var c = Vector3.Cross(a, b); var q = new Quaternion(c.x, c.y, c.z, 1 + d); float n = (float)Math.Sqrt(q.x*q.x+q.y*q.y+q.z*q.z+q.w*q.w); return new Quaternion(q.x/n,q.y/n,q.z/n,q.w/n);
  }
  public static void DebugLogHandler__LogFormat(object self, LogType type, UnityEngine.Object context, string format, object[] args) {
    if (Environment.GetEnvironmentVariable("BENCH_LOG") == "1") Console.Error.WriteLine("[" + type + "] " + (args == null || args.Length == 0 ? format : string.Format(format, args)));
  }
  public static void DebugLogHandler__LogException(object self, Exception e, UnityEngine.Object context) { Console.Error.WriteLine("[Exception] " + e); }

  public static int EditorPrefs__GetInt(string key, int def) => def;
  public static bool EditorPrefs__GetBool(string key, bool def) => def;
  public static float EditorPrefs__GetFloat(string key, float def) => def;
  public static string EditorPrefs__GetString(string key, string def) => def;
  public static bool EditorPrefs__HasKey(string key) => false;
}
