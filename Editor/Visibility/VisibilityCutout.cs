// VisibilityCutout.cs — the alpha-tested (cutout) materials of a run read as masks: which material clips, the texture and
// tiling its alpha comes from, its colour's alpha and its cutoff, the texture's alpha read back once into a small byte
// image. The scene's blocking triangles of such a material carry the mask (TriangleAlphaClip): a line of sight passes
// through its holes, on the rays as in the rendered views. Main thread only (textures are read on the GPU).

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal sealed class VisibilityCutout
    {
        /// <summary>A material that blocks all of its triangles.</summary>
        internal const int Solid = -1;
        /// <summary>A material that blocks none of them (every texel under the cutoff, or no texture and a colour below it).</summary>
        internal const int Clear = -2;
        // A mask's longest side: a leaf's outline holds at this size, a level's foliage stays a few megabytes.
        internal const int MaxSide = 512;

        // The properties a shader keeps them in, the first one the material has. The texture also as the shader's
        // [MainTexture] and the colour as its [MainColor].
        internal static readonly string[] TextureNames = { "_BaseMap", "_MainTex", "_BaseColorMap", "_AlbedoMap", "_Albedo", "_DiffuseMap" };
        internal static readonly string[] ColorNames = { "_BaseColor", "_Color", "_MainColor", "_TintColor", "_BaseLayerTint" };
        internal static readonly string[] CutoffNames = { "_AlphaClipThreshold", "_Cutoff", "_AlphaCutoff", "_ClipThreshold", "_AlphaTestRef" };
        // Switches a material turns alpha clipping on with: a float above .5 or the keyword.
        internal static readonly string[] ClipSwitches = { "_AlphaClip", "_AlphaTest", "_AlphaCutoffEnable", "_UseAlphaClip", "_ALPHATEST" };
        internal static readonly string[] ClipKeywords = { "_ALPHATEST_ON", "_ALPHACLIP_ON", "_ALPHA_CLIP", "_ALPHATEST", "_CUTOUT", "_CUTOUT_ON", "ALPHA_CUTOUT" };
        // A shader whose texture has no tiling of its own ([NoScaleOffset]) tiles its UV by vectors instead, each multiplying
        // the scale and adding to the offset: (scale x, y, offset z, w) vectors, scale-only (x, y) and offset-only (x, y) ones.
        internal static readonly string[] TilingOffsetVectors = { "_GlobalUVTilingOffset", "_BaseLayerUVTilingOffset" };
        internal static readonly string[] TilingVectors = { "_Tile", "_Tiling" };
        internal static readonly string[] OffsetVectors = { "_Offset" };
        // A float under .5 means the texture is not used, only the colour's alpha (a "use albedo map" toggle)…
        internal static readonly string[] TextureOnSwitches = { "_UseBaseLayerAlbedoMap" };
        // …at or over .5 that the texture's alpha is put to another use and the material clips nothing (alpha 1).
        internal static readonly string[] AlphaElsewhereSwitches = { "_UseAlbedoAlphaAsAOMobileOnly" };
        // An atlas whose cell each object picks in the shader (x, y: cells; 1 × 1: no atlas): its holes are not known here.
        internal static readonly string[] AtlasGrids = { "_VegetationAtlasGrid" };

        readonly Dictionary<Material, int> known = new Dictionary<Material, int>();
        // A texture's alpha times a colour's, read once: where its texels start, its size.
        readonly Dictionary<(int texture, int alpha), (int start, int width, int height)> images = new Dictionary<(int, int), (int, int, int)>();
        readonly List<TriangleAlphaClip.Mask> masks = new List<TriangleAlphaClip.Mask>();
        readonly List<byte> texels = new List<byte>();
        // Names for the notes: the materials taken as cutout, those whose holes could not be read (they let the view through).
        public readonly SortedSet<string> cutout = new SortedSet<string>(StringComparer.Ordinal);
        public readonly SortedSet<string> unread = new SortedSet<string>(StringComparer.Ordinal);

        public int MaskCount => masks.Count;

        /// <summary>
        /// Whether the material clips its alpha: a clip keyword on (a custom shader in the opaque queue whose inspector turns
        /// it on), drawn in the alpha-test queue (up to the transparent one), or tagged TransparentCutout. A clip switch
        /// counts only for a shader that declares no clip keyword: with one, a switch left at 1 without the keyword clips
        /// nothing.
        /// </summary>
        internal static bool IsCutout(Material material)
        {
            if (material == null) return false;
            if (material.shader != null)
            {
                var space = material.shader.keywordSpace;
                bool declared = false;
                foreach (var name in ClipKeywords)
                {
                    var keyword = space.FindKeyword(name);
                    if (!keyword.isValid) continue;
                    declared = true;
                    if (material.IsKeywordEnabled(keyword)) return true;
                }
                if (declared) return QueuedOrTagged(material);
            }
            if (QueuedOrTagged(material)) return true;
            foreach (var name in ClipSwitches)
                if (material.HasProperty(name) && material.GetFloat(name) > .5f) return true;
            return false;
        }

        static bool QueuedOrTagged(Material material)
        {
            int queue = material.renderQueue;
            if (queue >= (int)RenderQueue.AlphaTest && queue < (int)RenderQueue.Transparent) return true;
            return string.Equals(material.GetTag("RenderType", false, ""), "TransparentCutout", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The mask of a cutout material (its index); Solid when it clips nothing (no texture and a colour at or above the
        /// cutoff, or its alpha put to another use); Clear when nothing of it stays, or when its holes cannot be read (a
        /// texture that cannot be read, a per-object atlas cell): as with glass, a wrong "visible" costs less than a wrong
        /// "never seen".
        /// </summary>
        public int Mask(Material material)
        {
            if (material == null) return Solid;
            if (known.TryGetValue(material, out int mask)) return mask;
            mask = Read(material);
            known[material] = mask;
            cutout.Add(material.name);
            return mask;
        }

        int Read(Material material)
        {
            if (Switched(material, AlphaElsewhereSwitches, true)) return Solid;
            float cutoff = Cutoff(material);
            int threshold = TriangleAlphaClip.Threshold(cutoff);
            float colourAlpha = ColourAlpha(material);
            var (texture, property) = Switched(material, TextureOnSwitches, false) ? (null, null) : AlphaTexture(material);
            if (texture == null)
                return colourAlpha * 255f < threshold ? Clear : Solid;
            if (Atlas(material))
            {
                unread.Add(material.name);
                return Clear;
            }
            int alpha = Mathf.Clamp(Mathf.RoundToInt(colourAlpha * 255f), 0, 255);
            if (!images.TryGetValue((texture.GetInstanceID(), alpha), out var image))
            {
                image = ReadImage(texture, alpha);
                images[(texture.GetInstanceID(), alpha)] = image;
            }
            if (image.width == 0)
            {
                unread.Add(material.name);
                return Clear;
            }
            masks.Add(new TriangleAlphaClip.Mask
            {
                start = image.start, width = image.width, height = image.height, threshold = threshold,
                scaleOffset = Tiling(material, property),
                clampU = texture.wrapModeU == TextureWrapMode.Clamp ? 1 : 0,
                clampV = texture.wrapModeV == TextureWrapMode.Clamp ? 1 : 0,
            });
            return masks.Count - 1;
        }

        // The texture's alpha at most MaxSide a side, times the colour's alpha (0–255); width 0 when it cannot be read.
        (int start, int width, int height) ReadImage(Texture texture, int colourAlpha)
        {
            if (texture.dimension != TextureDimension.Tex2D || texture.width < 1 || texture.height < 1) return (0, 0, 0);
            float fit = Mathf.Min(1f, MaxSide / (float)Mathf.Max(texture.width, texture.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(texture.width * fit));
            int height = Mathf.Max(1, Mathf.RoundToInt(texture.height * fit));
            var copy = GpuReadback.Read(texture, width, height, false);
            if (copy == null) return (0, 0, 0);
            try
            {
                var pixels = copy.GetPixels32();
                int start = texels.Count;
                foreach (var p in pixels) texels.Add((byte)((p.a * colourAlpha + 127) / 255));
                return (start, width, height);
            }
            finally { UnityEngine.Object.DestroyImmediate(copy); }
        }

        // Whether one of the switches the material has is on (at or over .5, as the shaders test it) when on is true, or off
        // when false.
        static bool Switched(Material material, string[] switches, bool on)
        {
            foreach (var name in switches)
                if (material.HasProperty(name) && (material.GetFloat(name) >= .5f) == on) return true;
            return false;
        }

        static bool Atlas(Material material)
        {
            foreach (var name in AtlasGrids)
            {
                if (!material.HasProperty(name)) continue;
                var grid = material.GetVector(name);
                if (Mathf.Abs(grid.x - 1f) > 1e-3f || Mathf.Abs(grid.y - 1f) > 1e-3f) return true;
            }
            return false;
        }

        /// <summary>
        /// How the material tiles the texture's UV, (scale x, y, offset z, w): the texture's own tiling, or for a texture
        /// without it ([NoScaleOffset]) the shader's tiling vectors, the scales multiplied and the offsets added.
        /// </summary>
        internal static Vector4 Tiling(Material material, string property)
        {
            var shader = material.shader;
            int index = shader != null ? shader.FindPropertyIndex(property) : -1;
            if (index >= 0 && (shader.GetPropertyFlags(index) & ShaderPropertyFlags.NoScaleOffset) == 0)
            {
                var ownScale = material.GetTextureScale(property);
                var ownOffset = material.GetTextureOffset(property);
                return new Vector4(ownScale.x, ownScale.y, ownOffset.x, ownOffset.y);
            }
            var scale = Vector2.one;
            var offset = Vector2.zero;
            foreach (var name in TilingOffsetVectors)
            {
                if (!material.HasProperty(name)) continue;
                var v = material.GetVector(name);
                scale = Vector2.Scale(scale, new Vector2(v.x, v.y));
                offset += new Vector2(v.z, v.w);
            }
            foreach (var name in TilingVectors)
                if (material.HasProperty(name)) { var v = material.GetVector(name); scale = Vector2.Scale(scale, new Vector2(v.x, v.y)); }
            foreach (var name in OffsetVectors)
                if (material.HasProperty(name)) { var v = material.GetVector(name); offset += new Vector2(v.x, v.y); }
            return new Vector4(scale.x, scale.y, offset.x, offset.y);
        }

        /// <summary>The cutoff a material clips at: the first cutoff property it has, else .5 (Unity's default).</summary>
        internal static float Cutoff(Material material)
        {
            foreach (var name in CutoffNames)
                if (material.HasProperty(name)) return material.GetFloat(name);
            return .5f;
        }

        // The alpha of the material's main colour, 1 without one.
        static float ColourAlpha(Material material)
        {
            var shader = material.shader;
            if (shader != null)
                for (int i = 0; i < shader.GetPropertyCount(); i++)
                    if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainColor) != 0 && shader.GetPropertyType(i) == ShaderPropertyType.Color)
                        return material.GetColor(shader.GetPropertyNameId(i)).a;
            foreach (var name in ColorNames)
                if (material.HasProperty(name)) return material.GetColor(name).a;
            return 1f;
        }

        /// <summary>The texture the material's alpha comes from and its property (for the tiling): the shader's [MainTexture], else the first texture property of TextureNames it has set.</summary>
        internal static (Texture texture, string property) AlphaTexture(Material material)
        {
            var shader = material.shader;
            if (shader != null)
                for (int i = 0; i < shader.GetPropertyCount(); i++)
                    if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainTexture) != 0 && shader.GetPropertyType(i) == ShaderPropertyType.Texture)
                    {
                        var main = material.GetTexture(shader.GetPropertyNameId(i));
                        if (main != null) return (main, shader.GetPropertyName(i));
                    }
            foreach (var name in TextureNames)
                if (material.HasProperty(name) && material.GetTexture(name) is Texture texture && texture != null)
                    return (texture, name);
            return (null, null);
        }

        /// <summary>The masks for the scene's blocking triangles: maskOf per triangle, uvs per vertex. Null when no triangle has one.</summary>
        public TriangleAlphaClip Clip(int[] maskOf, Vector2[] uvs)
        {
            if (masks.Count == 0) return null;
            var clip = new TriangleAlphaClip { maskOf = maskOf, uvs = uvs, masks = masks.ToArray(), texels = texels.ToArray() };
            return clip.Any ? clip : null;
        }
    }
}
