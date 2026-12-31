// TextureAssets.cs — pixels in and out of textures and texture files: a Texture2D from
// a pixel buffer (previews), PNG/EXR/RLE TGA encoding straight from the buffer, a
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

namespace SashaRX.MeshLab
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
        /// preview, never an asset. <paramref name="linear"/> marks the data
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

        /// <summary>
        /// The pixels (bottom row first) as a PNG, straight from the buffer with no texture:
        /// <see cref="ImageConversion.EncodeArrayToPNG"/> is safe on a worker. Null for a missing or mis-sized buffer.
        /// </summary>
        internal static byte[] EncodePng(Color32[] pixels, int width, int height)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            return ImageConversion.EncodeArrayToPNG(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height);
        }

        /// <summary>The HDR pixels as a compressed EXR of half floats, which is what Unity imports one as, straight from the buffer as
        /// <see cref="EncodePng"/> takes them; safe on a worker.</summary>
        internal static byte[] EncodeExr(Color[] pixels, int width, int height)
        {
            if (pixels == null || pixels.Length != width * height) return null;
            return ImageConversion.EncodeArrayToEXR(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R32G32B32A32_SFloat,
                (uint)width, (uint)height, 0, Texture2D.EXRFlags.CompressZIP);
        }

        /// <summary>
        /// The pixels as a run-length encoded true-colour TGA without alpha, as <see cref="WriteTgaRle"/> writes it. Pure
        /// data, safe on a worker; <paramref name="token"/> is looked at once per scanline.
        /// </summary>
        internal static byte[] EncodeTgaRle(Color32[] pixels, int width, int height, CancellationToken token = default)
        {
            if (pixels == null || width < 1 || width > ushort.MaxValue || height < 1 || height > ushort.MaxValue ||
                pixels.Length != checked(width * height)) throw new ArgumentException("Invalid TGA dimensions or pixels.");
            using (var stream = new MemoryStream())
            {
                WriteTgaRle(stream, pixels, width, height, alpha: false, token);
                return stream.ToArray();
            }
        }

        // What one packet of a run-length encoded TGA holds at most.
        const int TgaPacket = 128;

        /// <summary>
        /// Writes the pixels (bottom row first) as a run-length encoded true-colour TGA: image type 10, bottom-left origin,
        /// 32-bit BGRA or, with <paramref name="alpha"/> off, 24-bit BGR. Packets stay within scanlines, for strict readers;
        /// no gamma conversion. The stream stays open. Pure data, safe on a worker; <paramref name="token"/> is looked at
        /// once per scanline.
        /// </summary>
        internal static void WriteTgaRle(Stream stream, Color32[] pixels, int width, int height, bool alpha, CancellationToken token)
        {
            int depth = alpha ? 4 : 3;
            var header = new byte[18];
            header[2] = 10;
            header[12] = (byte)width;
            header[13] = (byte)(width >> 8);
            header[14] = (byte)height;
            header[15] = (byte)(height >> 8);
            header[16] = (byte)(depth * 8);
            header[17] = (byte)(alpha ? 8 : 0);
            stream.Write(header, 0, header.Length);
            // A scanline at its longest: no two pixels alike, and a byte in front of every packet.
            var line = new byte[width * depth + (width + TgaPacket - 1) / TgaPacket];
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                stream.Write(line, 0, PackTgaLine(pixels, y * width, (y + 1) * width, alpha, line));
            }
        }

        // The packets of the pixels from start to end, in line; returns their length.
        static int PackTgaLine(Color32[] pixels, int start, int end, bool alpha, byte[] line)
        {
            int length = 0;
            while (start < end)
            {
                int run = TgaRun(pixels, start, end, alpha);
                if (run > 1)
                {
                    line[length++] = (byte)(0x80 | (run - 1));
                    length = PutTgaPixel(line, length, pixels[start], alpha);
                    start += run;
                    continue;
                }
                int raw = start++;
                while (start < end && start - raw < TgaPacket && TgaRun(pixels, start, end, alpha) == 1) start++;
                line[length++] = (byte)(start - raw - 1);
                for (int i = raw; i < start; i++) length = PutTgaPixel(line, length, pixels[i], alpha);
            }
            return length;
        }

        // How many pixels from start on are the same, as many as a packet holds.
        static int TgaRun(Color32[] pixels, int start, int end, bool alpha)
        {
            var first = pixels[start];
            int count = 1;
            while (count < TgaPacket && start + count < end && SameTgaPixel(first, pixels[start + count], alpha)) count++;
            return count;
        }

        static bool SameTgaPixel(Color32 a, Color32 b, bool alpha) => a.r == b.r && a.g == b.g && a.b == b.b && (!alpha || a.a == b.a);

        static int PutTgaPixel(byte[] line, int at, Color32 pixel, bool alpha)
        {
            line[at++] = pixel.b;
            line[at++] = pixel.g;
            line[at++] = pixel.r;
            if (alpha) line[at++] = pixel.a;
            return at;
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
