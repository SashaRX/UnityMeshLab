using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public static class ShellColorModelPreview
    {
        struct RendererBackup
        {
            public Renderer renderer;
            public Material[] origMaterials;
            public MeshFilter meshFilter;
            public Mesh origMeshFilterMesh;
            public SkinnedMeshRenderer skinnedRenderer;
            public Mesh origSkinnedMesh;
            public Mesh tempMesh;
        }

        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public sealed class PreviewShellCache
        {
            readonly Dictionary<int, int[]> triangleShellIdsByMesh = new Dictionary<int, int[]>();
            readonly int uvChannel;

            public PreviewShellCache() { uvChannel = -1; }
            public PreviewShellCache(int channel)
            {
                if (channel < 0 || channel > 7) throw new System.ArgumentOutOfRangeException(nameof(channel));
                uvChannel = channel;
            }

            public int[] GetOrBuild(Mesh mesh)
            {
                if (mesh == null) return null;

                int id = mesh.SessionId();
                if (triangleShellIdsByMesh.TryGetValue(id, out var cached))
                    return cached;

                int[] mapping = BuildTriangleShellIds(mesh, uvChannel);
                triangleShellIdsByMesh[id] = mapping;
                return mapping;
            }

            public void Clear() => triangleShellIdsByMesh.Clear();

            static int[] BuildTriangleShellIds(Mesh mesh, int channel)
            {
                if (mesh == null) return null;

                int[] tris = mesh.triangles;
                int faceCount = tris != null ? tris.Length / 3 : 0;
                if (faceCount == 0) return new int[0];

                // Use UV2 (lightmap UV) for shell coloring when available.
                // UV2 is transferred from LOD0, so UV2-based shells have consistent
                // structure across LODs. UV0 topology changes between LODs due to
                // face removal during simplification, causing shells to split/merge.
                var uv2List = new List<Vector2>();
                mesh.GetUVs(channel < 0 ? 1 : channel, uv2List);
                Vector2[] uv = null;
                if (uv2List.Count == mesh.vertexCount) uv = uv2List.ToArray();
                else if (channel < 0) uv = mesh.uv;
                if (uv == null || uv.Length != mesh.vertexCount)
                    return new int[faceCount];

                List<UvShell> shells;
                try { shells = UvShellExtractor.Extract(uv, tris, computeDescriptors: true); }
                catch { return new int[faceCount]; }

                var triangleToShell = new int[faceCount];
                for (int i = 0; i < triangleToShell.Length; i++) triangleToShell[i] = -1;

                // A standalone mesh uses local connected-island IDs. The hub passes
                // canonical source-LOD keys through the precomputed-key overload.
                foreach (var shell in shells)
                {
                    int stableKey = shell.shellId;

                    foreach (int faceIndex in shell.faceIndices)
                        if (faceIndex >= 0 && faceIndex < triangleToShell.Length)
                            triangleToShell[faceIndex] = stableKey;
                }

                return triangleToShell;
            }
        }

        static readonly List<RendererBackup> backups = new List<RendererBackup>();
        // Where a renderer's backup stands in the list: the 3D view asks for each shown renderer on every repaint.
        static readonly Dictionary<Renderer, int> backupAt = new Dictionary<Renderer, int>();

        /// <summary>Appends the shell color preview layer captured for the renderer, if one exists.</summary>
        /// <param name="renderer">The renderer whose preview backup is requested.</param>
        /// <param name="layers">The destination list; existing entries are retained.</param>
        internal static void CollectMaterialLayers(
            Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            if (backupAt.TryGetValue(renderer, out int at))
                layers.Add(new PreviewSafetyGuard.MaterialLayer(vertexColorMaterial, backups[at].origMaterials));
        }
        static Material vertexColorMaterial;
        static bool isActive;

        public static bool IsActive => isActive;

        /// <summary>
        /// Apply with pre-computed face color keys (same logic as 2D preview).
        /// </summary>
        public static void Apply(List<(Renderer renderer, Mesh sourceMesh, int[] faceColorKeys)> entries, Color32[] palette)
        {
            Restore();
            var colored = new List<(Renderer renderer, Mesh mesh)>();
            if (entries != null)
                foreach (var (renderer, sourceMesh, faceColorKeys) in entries)
                    if (renderer != null && sourceMesh != null) colored.Add((renderer, Colored(sourceMesh, palette, faceColorKeys)));
            ApplyColored(colored);
        }

        /// <summary>A copy of the mesh in its faces' colours, for <see cref="ApplyColored"/>; null for a mesh with no faces.</summary>
        internal static Mesh Colored(Mesh sourceMesh, Color32[] palette, int[] faceColorKeys) => BuildColorizedClone(sourceMesh, palette, faceColorKeys);

        /// <summary>Shows copies made by <see cref="Colored"/> on their renderers. The preview owns them from here on.</summary>
        internal static void ApplyColored(List<(Renderer renderer, Mesh mesh)> entries)
        {
            Restore();
            EnsureMaterial();
            foreach (var (renderer, mesh) in entries)
            {
                if (mesh == null) continue;
                if (renderer == null || vertexColorMaterial == null) Object.DestroyImmediate(mesh);
                else ApplyToRenderer(renderer, mesh);
            }

            isActive = backups.Count > 0;
            SceneView.RepaintAll();
        }

        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static void Apply(List<(Renderer renderer, Mesh sourceMesh)> entries, Color32[] palette, PreviewShellCache cache)
        {
            Restore();
            EnsureMaterial();
            if (vertexColorMaterial == null || entries == null || entries.Count == 0) return;

            for (int i = 0; i < entries.Count; i++)
            {
                var renderer = entries[i].renderer;
                var sourceMesh = entries[i].sourceMesh;
                if (renderer == null || sourceMesh == null) continue;

                Mesh tempMesh = BuildColorizedClone(sourceMesh, palette, cache);
                if (tempMesh == null) continue;

                ApplyToRenderer(renderer, tempMesh);
            }

            isActive = backups.Count > 0;
            SceneView.RepaintAll();
        }

        public static void Restore()
        {
            using (CheckerTexturePreview.BatchReleases())
            {
                for (int i = 0; i < backups.Count; i++)
                {
                    var b = backups[i];
                    if (b.renderer != null)
                    {
                        b.renderer.sharedMaterials = b.origMaterials;
                        CheckerTexturePreview.ReleasePreviewOverrides(b.renderer);
                    }
                    if (b.meshFilter != null && b.meshFilter.sharedMesh == b.tempMesh) b.meshFilter.sharedMesh = b.origMeshFilterMesh;
                    if (b.skinnedRenderer != null && b.skinnedRenderer.sharedMesh == b.tempMesh) b.skinnedRenderer.sharedMesh = b.origSkinnedMesh;
                    CheckerTexturePreview.ReleasePreviewMeshOverride(b.meshFilter, b.tempMesh);
                    CheckerTexturePreview.ReleasePreviewMeshOverride(b.skinnedRenderer, b.tempMesh);
                    CheckerTexturePreview.DestroyAfterRelease(b.tempMesh);
                }
            }

            backups.Clear(); backupAt.Clear();
            isActive = false;
            SceneView.RepaintAll();
        }

        internal static void ReleaseResources()
        {
            Restore();
            if (vertexColorMaterial != null) Object.DestroyImmediate(vertexColorMaterial);
            vertexColorMaterial = null;
        }

        static void ApplyToRenderer(Renderer renderer, Mesh tempMesh)
        {
            bool alreadyCaptured = backupAt.TryGetValue(renderer, out int at);
            var backup = alreadyCaptured ? backups[at] : new RendererBackup
            {
                renderer = renderer,
                origMaterials = renderer.sharedMaterials
            };
            var previousPreview = backup.tempMesh;
            backup.tempMesh = tempMesh;

            var mf = renderer.GetComponent<MeshFilter>();
            if (mf != null)
            {
                backup.meshFilter = mf;
                if (!alreadyCaptured) backup.origMeshFilterMesh = mf.sharedMesh;
                mf.sharedMesh = tempMesh;
            }

            var skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null)
            {
                backup.skinnedRenderer = skinned;
                if (!alreadyCaptured) backup.origSkinnedMesh = skinned.sharedMesh;
                skinned.sharedMesh = tempMesh;
            }

            var mats = new Material[renderer.sharedMaterials.Length];
            for (int m = 0; m < mats.Length; m++) mats[m] = vertexColorMaterial;
            renderer.sharedMaterials = mats;
            if (alreadyCaptured) backups[at] = backup;
            else { backupAt.Add(renderer, backups.Count); backups.Add(backup); }
            // Only this preview's superseded clone is owned here. Never record
            // it as the renderer's original mesh or leave it alive after replacement.
            if (previousPreview != null) Object.DestroyImmediate(previousPreview);
        }

        static Mesh BuildColorizedClone(Mesh sourceMesh, Color32[] palette, int[] faceColorKeys)
        {
            int[] tris = sourceMesh.triangles;
            int faceCount = tris != null ? tris.Length / 3 : 0;
            if (faceCount == 0) return null;

            Mesh clone = Object.Instantiate(sourceMesh);
            clone.name = sourceMesh.name + "_ShellColorPreview";
            clone.hideFlags = HideFlags.HideAndDontSave;

            var colors = new Color32[clone.vertexCount];
            Color32 fallback = new Color32(100, 100, 100, 255);
            for (int i = 0; i < colors.Length; i++) colors[i] = fallback;

            for (int face = 0; face < faceCount; face++)
            {
                int colorKey = (faceColorKeys != null && face < faceColorKeys.Length)
                    ? faceColorKeys[face] : face;
                Color32 color = palette != null && palette.Length > 0
                    ? palette[UvHashUtil.NonNegativeColorKey(colorKey) % palette.Length]
                    : new Color32(255, 255, 255, 255);

                int triBase = face * 3;
                int a = tris[triBase];
                int b = tris[triBase + 1];
                int c = tris[triBase + 2];
                if (a >= 0 && a < colors.Length) colors[a] = color;
                if (b >= 0 && b < colors.Length) colors[b] = color;
                if (c >= 0 && c < colors.Length) colors[c] = color;
            }

            clone.colors32 = colors;
            return clone;
        }

        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        static Mesh BuildColorizedClone(Mesh sourceMesh, Color32[] palette, PreviewShellCache cache)
        {
            int[] tris = sourceMesh.triangles;
            int faceCount = tris != null ? tris.Length / 3 : 0;
            if (faceCount == 0) return null;

            Mesh clone = Object.Instantiate(sourceMesh);
            clone.name = sourceMesh.name + "_ShellColorPreview";
            clone.hideFlags = HideFlags.HideAndDontSave;

            var colors = new Color32[clone.vertexCount];
            Color32 fallback = new Color32(100, 100, 100, 255);
            for (int i = 0; i < colors.Length; i++) colors[i] = fallback;

            int[] shellIds = cache != null ? cache.GetOrBuild(sourceMesh) : null;
            if (shellIds == null || shellIds.Length != faceCount)
            {
                shellIds = new int[faceCount];
                for (int i = 0; i < shellIds.Length; i++) shellIds[i] = i;
            }

            for (int face = 0; face < faceCount; face++)
            {
                int shellId = shellIds[face];
                Color32 color = palette != null && palette.Length > 0
                    ? palette[UvHashUtil.NonNegativeColorKey(shellId) % palette.Length]
                    : new Color32(255, 255, 255, 255);

                int triBase = face * 3;
                int a = tris[triBase];
                int b = tris[triBase + 1];
                int c = tris[triBase + 2];
                if (a >= 0 && a < colors.Length) colors[a] = color;
                if (b >= 0 && b < colors.Length) colors[b] = color;
                if (c >= 0 && c < colors.Length) colors[c] = color;
            }

            clone.colors32 = colors;
            return clone;
        }

        static void EnsureMaterial()
        {
            if (vertexColorMaterial != null) return;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                UvtLog.Error("[ShellColorPreview] Shader 'Hidden/Internal-Colored' not found");
                return;
            }

            vertexColorMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            vertexColorMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            vertexColorMaterial.SetInt("_ZWrite", 1);
        }
    }
}
