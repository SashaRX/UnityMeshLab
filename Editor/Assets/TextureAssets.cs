// TextureAssets.cs — pixels in and out of textures and texture files: a Texture2D from
// a pixel buffer (previews, encodes), PNG/EXR/RLE TGA encoding through a transient texture, a
// file written with its directory, a PNG read back to pixels, and the importer
// configuration of a written map (colour, linear data or normal map). The remesh
// exporter, the remesh previews, the hierarchical repack diagnostics and the UV PNG
// writer each created their transient textures and wrote their files by hand.
using System;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class TextureAssets
    {
        /// <summary>What a written map holds, for its importer.</summary>
        internal enum Kind
        {
            /// <summary>sRGB colour (albedo).</summary>
            Color,
            /// <summary>Linear data (metallic/smoothness, occlusion, emission).</summary>
            Linear,
            /// <summary>A tangent-space normal map.</summary>
            NormalMap,
        }

        // ── textures from pixels ──

        /// <summary>
        /// An RGBA32 texture holding <paramref name="pixels"/> (row-major, bottom row
        /// first, as Unity stores them), applied and flagged HideAndDontSave: for a
        /// preview or an encode, never an asset. <paramref name="linear"/> marks the data
        /// as not sRGB. The caller destroys it.
        /// </summary>
        internal static Texture2D FromPixels(Color32[] pixels, int width, int height, bool linear, bool mipmaps = false)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipmaps, linear) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        // ── encoding ──

        /// <summary>The pixels as a PNG, through a transient texture that is destroyed again.</summary>
        internal static byte[] EncodePng(Color32[] pixels, int width, int height)
        {
            var texture = FromPixels(pixels, width, height, linear: true);
            if (texture == null) return null;
            try { return texture.EncodeToPNG(); }
            finally { Object.DestroyImmediate(texture); }
        }

        /// <summary>The HDR pixels as a float EXR, through a transient texture that is destroyed again.</summary>
        internal static byte[] EncodeExr(Color[] pixels, int width, int height)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                texture.SetPixels(pixels);
                texture.Apply();
                return texture.EncodeToEXR(Texture2D.EXRFlags.OutputAsFloat);
            }
            finally { Object.DestroyImmediate(texture); }
        }

        /// <summary>
        /// The pixels as a PNG straight from the buffer (bottom row first, as <see cref="EncodePng"/> takes them), with
        /// no texture: <see cref="ImageConversion.EncodeArrayToPNG"/> is safe on a worker. Null for a missing or
        /// mis-sized buffer.
        /// </summary>
        internal static byte[] EncodePngPixels(Color32[] pixels, int width, int height)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            return ImageConversion.EncodeArrayToPNG(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height);
        }

        /// <summary>The HDR pixels as a float EXR straight from the buffer, as <see cref="EncodeExr"/> writes them; safe on a worker.</summary>
        internal static byte[] EncodeExrPixels(Color[] pixels, int width, int height)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            return ImageConversion.EncodeArrayToEXR(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R32G32B32A32_SFloat,
                (uint)width, (uint)height, 0, Texture2D.EXRFlags.OutputAsFloat);
        }

        /// <summary>
        /// The pixels as a run-length encoded true-colour TGA: image type 10, 24-bit BGR, bottom-left origin.
        /// Packets stay within scanlines and hold at most 128 pixels; no gamma conversion and no alpha. Pure
        /// data, safe on a worker; <paramref name="token"/> is looked at once per scanline.
        /// </summary>
        internal static byte[] EncodeTgaRle(Color32[] pixels, int width, int height, CancellationToken token = default)
        {
            if (pixels == null || width < 1 || width > ushort.MaxValue || height < 1 || height > ushort.MaxValue ||
                pixels.Length != checked(width * height)) throw new ArgumentException("Invalid TGA dimensions or pixels.");
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream)) {
                var header = new byte[18]; header[2] = 10; header[16] = 24;
                header[12] = (byte)width; header[13] = (byte)(width >> 8);
                header[14] = (byte)height; header[15] = (byte)(height >> 8);
                writer.Write(header);
                bool Same(int a, int b) => pixels[a].r == pixels[b].r && pixels[a].g == pixels[b].g && pixels[a].b == pixels[b].b;
                void Pixel(int i) { var p = pixels[i]; writer.Write(p.b); writer.Write(p.g); writer.Write(p.r); }
                for (int y = 0; y < height; ++y) {
                    token.ThrowIfCancellationRequested();
                    int i = y * width, end = i + width;
                    while (i < end) {
                        int count = 1;
                        while (count < 128 && i + count < end && Same(i, i + count)) ++count;
                        if (count > 1) { writer.Write((byte)(0x80 | (count - 1))); Pixel(i); }
                        else {
                            while (count < 128 && i + count < end) {
                                if (i + count + 1 < end && Same(i + count, i + count + 1)) break;
                                ++count;
                            }
                            writer.Write((byte)(count - 1));
                            for (int j = 0; j < count; ++j) Pixel(i + j);
                        }
                        i += count;
                    }
                }
                return stream.ToArray();
            }
        }

        // ── files ──

        /// <summary>
        /// Writes <paramref name="bytes"/> to <paramref name="path"/>, creating the directory. Whole or not at all
        /// (<see cref="WholeFile"/>): a write that fails leaves the file that was there.
        /// </summary>
        internal static void WriteFile(string path, byte[] bytes)
        {
            if (string.IsNullOrEmpty(path) || bytes == null) return;
            WholeFile.WriteAllBytes(path, bytes);
        }

        /// <summary>Encodes the pixels to PNG and writes the file (<see cref="EncodePng"/> + <see cref="WriteFile"/>).</summary>
        internal static void WritePng(string path, Color32[] pixels, int width, int height)
            => WriteFile(path, EncodePng(pixels, width, height));

        /// <summary>
        /// The pixels of a PNG or JPG file (bottom row first), with its size; null when
        /// the file is missing or does not decode.
        /// </summary>
        internal static Color32[] ReadImage(string path, out int width, out int height)
        {
            width = height = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!texture.LoadImage(File.ReadAllBytes(path))) return null;
                width = texture.width;
                height = texture.height;
                return texture.GetPixels32();
            }
            finally { Object.DestroyImmediate(texture); }
        }

        // ── importers ──

        /// <summary>
        /// Sets up the importer of a map the tool wrote: texture type and sRGB from
        /// <paramref name="kind"/>, clamp wrapping, the given maximum size, no
        /// compression, mipmaps, alpha from the file; then reimports. Throws when the
        /// path has no texture importer (the write or import failed).
        /// </summary>
        internal static void Configure(string assetPath, Kind kind, int maxSize, bool mipmaps = true)
        {
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) throw new IOException("Texture import failed: " + assetPath);
            importer.textureType = kind == Kind.NormalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = kind == Kind.Color;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.maxTextureSize = maxSize;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.mipmapEnabled = mipmaps;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.SaveAndReimport();
        }
    }
}
