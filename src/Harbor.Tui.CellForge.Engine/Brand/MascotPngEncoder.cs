using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// BCL-only AOT-safe RGBA PNG encoder. Pixels are packed as
/// <c>0xAARRGGBB</c>; PNG color type 6 (8-bit RGBA) preserves the alpha channel
/// so transparent mascot backgrounds stay transparent in Kitty placements.
/// </summary>
public static class MascotPngEncoder
{
    private static readonly byte[] SignatureBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>PNG file signature bytes.</summary>
    public static ReadOnlySpan<byte> Signature => SignatureBytes;

    private static readonly uint[] CrcTable = BuildCrcTable();
    private const int RetainMaxBytes = 2 * 1024 * 1024;

    [ThreadStatic]
    private static byte[]? t_raw;

    [ThreadStatic]
    private static byte[]? t_compressed;

    /// <summary>Encodes packed ARGB pixels (<c>0xAARRGGBB</c>) as an RGBA PNG.</summary>
    public static byte[] EncodeArgb(ReadOnlySpan<uint> argb, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "PNG dimensions must be positive");
        }

        if (argb.Length < width * height)
        {
            throw new ArgumentException("pixel buffer is smaller than width*height", nameof(argb));
        }

        int rawLength = height * (1 + (width * 4));
        byte[] raw = RentRaw(rawLength);
        FillRawArgb(raw, argb, width, height);
        return EncodeRaw(raw, rawLength, width, height);
    }

    /// <summary>Upper bound in bytes for <see cref="EncodeArgbInto" /> at this geometry.</summary>
    public static int MaxEncodedLength(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return 0;
        }

        int rawLength = height * (1 + (width * 4));
        return 57 + CompressedCapacity(rawLength);
    }

    /// <summary>
    /// Encodes packed ARGB pixels into a caller-owned scratch buffer and
    /// returns the PNG byte count. Reusing the scratch buffer removes one
    /// large-array allocation per animated tile; the bytes are identical to
    /// <see cref="EncodeArgb" />.
    /// </summary>
    public static int EncodeArgbInto(ReadOnlySpan<uint> argb, int width, int height, Span<byte> destination)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "PNG dimensions must be positive");
        }

        if (argb.Length < width * height)
        {
            throw new ArgumentException("pixel buffer is smaller than width*height", nameof(argb));
        }

        int rawLength = height * (1 + (width * 4));
        byte[] raw = RentRaw(rawLength);
        FillRawArgb(raw, argb, width, height);
        byte[] compressed = Compress(raw, rawLength, out int idatLength);
        int needed = 57 + idatLength;
        if (destination.Length < needed)
        {
            throw new ArgumentException("destination is smaller than the PNG output", nameof(destination));
        }

        return WritePng(destination, compressed, idatLength, width, height);
    }

    private static void FillRawArgb(byte[] raw, ReadOnlySpan<uint> argb, int width, int height)
    {
        int offset = 0;
        for (int y = 0; y < height; y++)
        {
            raw[offset++] = 0;
            int rowStart = y * width;
            for (int x = 0; x < width; x++)
            {
                uint pixel = argb[rowStart + x];
                raw[offset++] = (byte)((pixel >> 16) & 0xFFu);
                raw[offset++] = (byte)((pixel >> 8) & 0xFFu);
                raw[offset++] = (byte)(pixel & 0xFFu);
                raw[offset++] = (byte)(pixel >> 24);
            }
        }
    }

    /// <summary>Encodes tightly packed RGBA bytes as an RGBA PNG.</summary>
    public static byte[] EncodeRgba(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "PNG dimensions must be positive");
        }

        int stride = width * 4;
        if (rgba.Length < stride * height)
        {
            throw new ArgumentException("RGBA buffer is smaller than width*height*4", nameof(rgba));
        }

        int rawLength = height * (1 + stride);
        byte[] raw = RentRaw(rawLength);
        int dest = 0;
        int src = 0;
        for (int y = 0; y < height; y++)
        {
            raw[dest++] = 0;
            rgba.Slice(src, stride).CopyTo(raw.AsSpan(dest, stride));
            dest += stride;
            src += stride;
        }

        return EncodeRaw(raw, rawLength, width, height);
    }

    private static byte[] RentRaw(int length)
    {
        byte[]? cached = t_raw;
        if (cached is not null && cached.Length >= length)
        {
            return cached;
        }

        byte[] buffer = new byte[length];
        if (length <= RetainMaxBytes)
        {
            t_raw = buffer;
        }

        return buffer;
    }

    private static byte[] RentCompressed(int length)
    {
        byte[]? cached = t_compressed;
        if (cached is not null && cached.Length >= length)
        {
            return cached;
        }

        byte[] buffer = new byte[length];
        if (length <= RetainMaxBytes)
        {
            t_compressed = buffer;
        }

        return buffer;
    }

    private static int CompressedCapacity(int rawLength) =>
        rawLength + (rawLength >> 12) + (rawLength >> 14) + (rawLength >> 25) + 64;

    private static byte[] Compress(byte[] raw, int rawLength, out int idatLength)
    {
        // zlib compressBound: worst-case stream size for one Fastest-level pass.
        byte[] compressed = RentCompressed(CompressedCapacity(rawLength));
        // Streaming frames value encode latency over the last few percent of
        // compression; the PNG itself stays lossless and byte-deterministic.
        using var sink = new MemoryStream(compressed, 0, compressed.Length, writable: true, publiclyVisible: true);
        using (var zlib = new ZLibStream(sink, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw, 0, rawLength);
        }

        idatLength = (int)sink.Position;
        return compressed;
    }

    private static byte[] EncodeRaw(byte[] raw, int rawLength, int width, int height)
    {
        byte[] compressed = Compress(raw, rawLength, out int idatLength);
        byte[] png = GC.AllocateUninitializedArray<byte>(57 + idatLength);
        _ = WritePng(png, compressed, idatLength, width, height);
        return png;
    }

    private static int WritePng(Span<byte> output, byte[] compressed, int idatLength, int width, int height)
    {
        SignatureBytes.AsSpan().CopyTo(output);
        int pos = 8;

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, ref pos, "IHDR"u8, ihdr);
        WriteChunk(output, ref pos, "IDAT"u8, compressed.AsSpan(0, idatLength));
        WriteChunk(output, ref pos, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return pos;
    }

    private static void WriteChunk(Span<byte> png, ref int offset, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        BinaryPrimitives.WriteUInt32BigEndian(png.Slice(offset, 4), (uint)data.Length);
        offset += 4;
        type.CopyTo(png.Slice(offset, 4));
        offset += 4;
        if (!data.IsEmpty)
        {
            data.CopyTo(png.Slice(offset, data.Length));
            offset += data.Length;
        }

        BinaryPrimitives.WriteUInt32BigEndian(png.Slice(offset, 4), ComputeCrc(type, data));
        offset += 4;
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        for (int i = 0; i < type.Length; i++)
        {
            crc = CrcTable[(crc ^ type[i]) & 0xFFu] ^ (crc >> 8);
        }

        for (int i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
        }

        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1u) != 0 ? 0xEDB8_8320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
