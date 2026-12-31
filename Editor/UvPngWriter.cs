// UvPngWriter.cs — shared helper that renders a UV channel into a PNG via
// RenderTexture + Hidden/Internal-Colored. Used by FbxMetricsExporter for
// source-FBX baselines and by BenchmarkRecorder for per-cell result dumps.

using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UvPngWriter
    {
        public const int DefaultSize = 1024;
        // Rendering is diagnostic output, so reject inputs large enough to stall the
        // editor rather than trying to visualise arbitrary asset-sized topology.
        public const int MaxUvCount = 200000;
        public const int MaxTriangleIndexCount = 600000;
        public const int MaxSize = 2048;
        const float UvLo = -0.1f, UvHi = 1.1f; // show OOB verts around the 0-1 box

        static readonly Color[] Palette =
        {
            new Color(0.9f, 0.3f, 0.3f), new Color(0.3f, 0.8f, 0.4f),
            new Color(0.3f, 0.6f, 0.95f), new Color(0.95f, 0.75f, 0.2f),
            new Color(0.8f, 0.4f, 0.9f), new Color(0.3f, 0.9f, 0.85f),
            new Color(0.95f, 0.55f, 0.2f), new Color(0.6f, 0.8f, 0.2f),
        };

        static Material s_mat;
        internal static void ReleaseResources()
        {
            if (s_mat != null) Object.DestroyImmediate(s_mat);
            s_mat = null;
        }

        static Material GetMat()
        {
            if (s_mat != null) return s_mat;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return null;
            s_mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            s_mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            s_mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            s_mat.SetInt("_Cull",     (int)UnityEngine.Rendering.CullMode.Off);
            s_mat.SetInt("_ZWrite",   0);
            return s_mat;
        }

        /// <summary>
        /// Write a PNG snapshot of <paramref name="uv"/> + <paramref name="tris"/>.
        /// Triangles are filled per-shell (palette), edges drawn on top, 0-1 box in yellow.
        /// The view covers [-0.1, 1.1] so out-of-bounds verts are visible.
        /// </summary>
        public static bool Render(string path, Vector2[] uv, int[] tris, int size = DefaultSize)
        {
            if (!CanRender(path, uv, tris, size)) return false;
            var pixels = Draw(uv, tris, ShellOfFaces(uv, tris), size);
            if (pixels == null) return false;
            TextureAssets.WriteFile(path, TextureAssets.EncodePng(pixels, size, size));
            return true;
        }

        /// <summary>
        /// <see cref="Render(string, Vector2[], int[], int)"/> with only the drawing on the main thread, for a caller that
        /// draws many: the editor has a frame between two pictures.
        /// </summary>
        internal static async Task<bool> RenderAsync(string path, Vector2[] uv, int[] tris, int size = DefaultSize)
        {
            if (!CanRender(path, uv, tris, size)) return false;
            var faceToShell = await Task.Run(() => ShellOfFaces(uv, tris));
            var pixels = Draw(uv, tris, faceToShell, size);
            if (pixels == null) return false;
            await Task.Run(() => TextureAssets.WriteFile(path, TextureAssets.EncodePng(pixels, size, size)));
            return true;
        }

        // tris.Length % 3: an index list that is not a whole number of
        // triangles is malformed input. Every consumer here (shell
        // extraction, the fill pass, the wire pass) silently truncates it
        // with tris.Length / 3, so the PNG would misrepresent the mesh it
        // claims to diagnose. Reject it like the other sanity limits.
        static bool CanRender(string path, Vector2[] uv, int[] tris, int size)
            => !string.IsNullOrEmpty(path) && uv != null && tris != null &&
               uv.Length <= MaxUvCount && tris.Length >= 3 && tris.Length % 3 == 0 &&
               tris.Length <= MaxTriangleIndexCount && size > 0 && size <= MaxSize;

        // Shell coloring is stable across multiple dumps of the same mesh. Null (one color) where the shells cannot be told.
        static int[] ShellOfFaces(Vector2[] uv, int[] tris)
        {
            try
            {
                var faceToShell = new int[tris.Length / 3];
                foreach (var sh in UvShellExtractor.Extract(uv, tris))
                    foreach (var fi in sh.faceIndices)
                        if (fi >= 0 && fi < faceToShell.Length) faceToShell[fi] = sh.shellId;
                return faceToShell;
            }
            catch (System.Exception ex)
            {
                UvtLog.Verbose(UvtLog.Category.Benchmark, "UV picture without island colors: " + ex.Message);
                return null;
            }
        }

        // The picture's pixels, bottom row first; null without the shader.
        static Color32[] Draw(Vector2[] uv, int[] tris, int[] faceToShell, int size)
        {
            var mat = GetMat();
            if (mat == null) return null;

            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            try
            {
                GL.Clear(true, true, new Color(0.08f, 0.08f, 0.09f, 1f));
                mat.SetPass(0);

                GL.PushMatrix();
                GL.LoadPixelMatrix(0, size, 0, size);

                // Fill triangles
                GL.Begin(GL.TRIANGLES);
                int fN = tris.Length / 3;
                for (int f = 0; f < fN; f++)
                {
                    int a = tris[f * 3], b = tris[f * 3 + 1], c = tris[f * 3 + 2];
                    if (a < 0 || b < 0 || c < 0 || a >= uv.Length || b >= uv.Length || c >= uv.Length) continue;
                    int sid = faceToShell != null ? faceToShell[f] : 0;
                    var col = Palette[Mathf.Abs(sid) % Palette.Length];
                    col.a = 0.5f;
                    GL.Color(col);
                    Vert(uv[a], size); Vert(uv[b], size); Vert(uv[c], size);
                }
                GL.End();

                // Wire
                GL.Begin(GL.LINES);
                GL.Color(new Color(1, 1, 1, 0.25f));
                for (int f = 0; f < fN; f++)
                {
                    int a = tris[f * 3], b = tris[f * 3 + 1], c = tris[f * 3 + 2];
                    if (a < 0 || b < 0 || c < 0 || a >= uv.Length || b >= uv.Length || c >= uv.Length) continue;
                    Vert(uv[a], size); Vert(uv[b], size);
                    Vert(uv[b], size); Vert(uv[c], size);
                    Vert(uv[c], size); Vert(uv[a], size);
                }
                GL.End();

                // 0-1 box
                GL.Begin(GL.LINES);
                GL.Color(new Color(1, 1, 0, 1));
                Vert(new Vector2(0, 0), size); Vert(new Vector2(1, 0), size);
                Vert(new Vector2(1, 0), size); Vert(new Vector2(1, 1), size);
                Vert(new Vector2(1, 1), size); Vert(new Vector2(0, 1), size);
                Vert(new Vector2(0, 1), size); Vert(new Vector2(0, 0), size);
                GL.End();

                GL.PopMatrix();

                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                try
                {
                    tex.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    return tex.GetPixels32();
                }
                finally { Object.DestroyImmediate(tex); }
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        /// <summary>Convenience: pull UV channel from mesh and call Render.</summary>
        public static bool Render(string path, Mesh mesh, int uvChannel, int size = DefaultSize)
        {
            if (mesh == null) return false;
            var list = new List<Vector2>();
            mesh.GetUVs(uvChannel, list);
            if (list.Count == 0) return false;
            return Render(path, list.ToArray(), mesh.triangles, size);
        }

        static void Vert(Vector2 uv, int size)
        {
            float u = (uv.x - UvLo) / (UvHi - UvLo);
            float v = (uv.y - UvLo) / (UvHi - UvLo);
            GL.Vertex3(u * size, v * size, 0);
        }
    }
}
