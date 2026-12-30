// TexturePackingInput.cs: what the packer's PSD and TIFF decoders read alike, that is a range of a file as a stream of its
// own, a PackBits packet, and the header and checksum around a zlib payload, which DeflateStream takes without either.
// Both hold a checked file to its own rules, so the words of an error stay with the decoder that knows the format.
using System;
using System.IO;
using System.Threading;

namespace SashaRX.MeshLab
{
    internal static class TexturePackingInput
    {
        /// <summary>The two bytes open a zlib stream that DeflateStream reads the rest of: deflate, no preset dictionary.</summary>
        internal static bool ZlibHeader(int cmf, int flags) =>
            (cmf & 15) == 8 && (cmf >> 4) <= 7 && ((cmf << 8) + flags) % 31 == 0 && (flags & 32) == 0;

        /// <summary>How many bytes the packet a PackBits control byte opens unpacks to. 128 opens none.</summary>
        internal static int PackBitsCount(int control) => control < 128 ? control + 1 : 257 - control;

        /// <summary>
        /// Unpacks the packet <paramref name="control"/> opens into <paramref name="output"/>, which has room for its
        /// <see cref="PackBitsCount"/> from <paramref name="written"/> on. False where the input ends inside it.
        /// </summary>
        internal static bool CopyPackBits(Stream input, byte[] output, ref int written, int control)
        {
            int end = written + PackBitsCount(control);
            if (control < 128)
            {
                while (written < end)
                {
                    int read = input.Read(output, written, end - written);
                    if (read <= 0) return false;
                    written += read;
                }
                return true;
            }
            int value = input.ReadByte();
            if (value < 0) return false;
            while (written < end) output[written++] = (byte)value;
            return true;
        }

        /// <summary>The checksum at the end of a zlib stream, of the bytes added one array after another.</summary>
        internal sealed class Adler32
        {
            // The most bytes both sums take in without passing a uint.
            private const int Block = 5552;
            private const uint Modulus = 65521;
            private uint a = 1, b;

            internal uint Value => b << 16 | a;

            internal void Add(byte[] bytes, CancellationToken cancellation)
            {
                for (int start = 0; start < bytes.Length; start += Block)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int end = Math.Min(start + Block, bytes.Length);
                    for (int i = start; i < end; i++) { a += bytes[i]; b += a; }
                    a %= Modulus;
                    b %= Modulus;
                }
            }
        }

        /// <summary>The next <c>length</c> bytes of a stream, which stays its owner's to close.</summary>
        internal sealed class RangeStream : Stream
        {
            private readonly Stream source;
            private readonly long length;
            private readonly CancellationToken cancellation;
            private long position;
            internal RangeStream(Stream source, long length, CancellationToken cancellation)
            { this.source = source; this.length = length; this.cancellation = cancellation; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => length;
            public override long Position { get => position; set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count)
            {
                cancellation.ThrowIfCancellationRequested();
                int read = source.Read(buffer, offset, (int)Math.Min(Math.Min(count, 65536), length - position));
                position += read;
                return read;
            }
            public override int ReadByte()
            {
                cancellation.ThrowIfCancellationRequested();
                if (position >= length) return -1;
                int value = source.ReadByte();
                if (value >= 0) position++;
                return value;
            }
            /// <summary>Goes on to <paramref name="target"/>; false where that lies behind, or past the end.</summary>
            internal bool SkipTo(long target)
            {
                cancellation.ThrowIfCancellationRequested();
                if (target < position || target > length) return false;
                if (source.CanSeek) { source.Seek(target - position, SeekOrigin.Current); position = target; return true; }
                while (position < target)
                    if (ReadByte() < 0) return false;
                return true;
            }
            public override void Flush() { /* Read-only view has nothing to flush. */ }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
