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

        int stride = width * 4;
        byte[] raw = new byte[height * (1 + stride)];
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

        return EncodeRaw(raw, width, height);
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

        byte[] raw = new byte[height * (1 + stride)];
        int dest = 0;
        int src = 0;
        for (int y = 0; y < height; y++)
        {
            raw[dest++] = 0;
            rgba.Slice(src, stride).CopyTo(raw.AsSpan(dest, stride));
            dest += stride;
            src += stride;
        }

        return EncodeRaw(raw, width, height);
    }

    private static byte[] EncodeRaw(byte[] raw, int width, int height)
    {
        using var compressed = new MemoryStream(Math.Max(64, raw.Length / 2));
        // Streaming frames value encode latency over the last few percent of
        // compression; the PNG itself stays lossless and byte-deterministic.
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        byte[] idat = compressed.ToArray();
        using var png = new MemoryStream(idat.Length + 64);
        png.Write(SignatureBytes);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(png, "IHDR"u8, ihdr);
        WriteChunk(png, "IDAT"u8, idat);
        WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(type);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        uint crc = ComputeCrc(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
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
