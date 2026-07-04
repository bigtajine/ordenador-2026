using System.Buffers.Binary;
using System.Text;
using BCnEncoder.Shared;

namespace Ordenador.Core.Formats;

/// <summary>
/// Minimal KTX2 container reader/writer for the uncompressed-BCn textures used by
/// Microsoft Flight Simulator 2020/2024. Supercompression is supported for reading
/// (none + Zstandard); files are always written uncompressed (scheme 0), which every
/// KTX2 loader accepts. The original Data Format Descriptor and key/value metadata are
/// preserved on round-trips so ASOBO engine flags survive.
/// </summary>
public sealed class Ktx2File
{
    private static readonly byte[] Identifier =
        { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };

    public uint VkFormat { get; set; }
    public uint TypeSize { get; set; } = 1;
    public int Width { get; set; }
    public int Height { get; set; }
    public uint LayerCount { get; set; }
    public uint FaceCount { get; set; } = 1;
    /// <summary>Mip levels, index 0 = largest. Each entry is raw (uncompressed) BCn block data.</summary>
    public List<byte[]> Levels { get; } = new();
    /// <summary>Raw Data Format Descriptor bytes (including the leading total-size word). Empty = synthesize on write.</summary>
    public byte[] Dfd { get; set; } = Array.Empty<byte>();
    /// <summary>Ordered key/value metadata to reproduce verbatim (e.g. ASOBO engine flags).</summary>
    public List<(string Key, byte[] Value)> KeyValues { get; } = new();

    public CompressionFormat Format => BcnFormats.FromVkFormat(VkFormat, out _);
    public int MipCount => Levels.Count;

    // ------------------------------------------------------------------ read
    public static bool IsKtx2(ReadOnlySpan<byte> head) =>
        head.Length >= 12 && head[..12].SequenceEqual(Identifier);

    public static Ktx2File Load(string path) => Parse(File.ReadAllBytes(path));

    public static Ktx2File Parse(byte[] d)
    {
        if (!IsKtx2(d)) throw new InvalidDataException("Not a KTX2 file.");
        var k = new Ktx2File();
        int p = 12;
        k.VkFormat = Read32(d, ref p);
        k.TypeSize = Read32(d, ref p);
        k.Width = (int)Read32(d, ref p);
        k.Height = (int)Read32(d, ref p);
        Read32(d, ref p);                       // pixelDepth (0 for 2D)
        k.LayerCount = Read32(d, ref p);
        k.FaceCount = Read32(d, ref p);
        uint levelCount = Math.Max(1, Read32(d, ref p));
        uint scheme = Read32(d, ref p);

        uint dfdOff = Read32(d, ref p), dfdLen = Read32(d, ref p);
        uint kvdOff = Read32(d, ref p), kvdLen = Read32(d, ref p);
        ulong sgdOff = Read64(d, ref p), sgdLen = Read64(d, ref p);
        _ = (sgdOff, sgdLen);

        var index = new (ulong off, ulong len, ulong ulen)[levelCount];
        for (int i = 0; i < levelCount; i++)
            index[i] = (Read64(d, ref p), Read64(d, ref p), Read64(d, ref p));

        if (dfdLen > 0 && dfdOff + dfdLen <= (uint)d.Length)
            k.Dfd = d[(int)dfdOff..(int)(dfdOff + dfdLen)];

        if (kvdLen > 0 && kvdOff + kvdLen <= (uint)d.Length)
            ParseKeyValues(d.AsSpan((int)kvdOff, (int)kvdLen), k.KeyValues);

        foreach (var (off, len, ulen) in index)
        {
            var raw = d[(int)off..(int)(off + len)];
            k.Levels.Add(scheme switch
            {
                0 => raw,
                2 => Decompress.Zstd(raw, (int)ulen),
                _ => throw new NotSupportedException(
                    $"KTX2 supercompression scheme {scheme} (BasisLZ/other) is not supported.")
            });
        }
        return k;
    }

    private static void ParseKeyValues(ReadOnlySpan<byte> kvd, List<(string, byte[])> outList)
    {
        int off = 0;
        while (off + 4 <= kvd.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(kvd.Slice(off, 4));
            off += 4;
            if (len == 0 || off + (int)len > kvd.Length) break;
            var entry = kvd.Slice(off, (int)len);
            off += (int)len;
            off += (4 - (int)(len % 4)) % 4; // pad to 4
            int nul = entry.IndexOf((byte)0);
            if (nul < 0) continue;
            string key = Encoding.UTF8.GetString(entry[..nul]);
            outList.Add((key, entry[(nul + 1)..].ToArray()));
        }
    }

    // ----------------------------------------------------------------- write
    public void Save(string path)
    {
        using var fs = File.Create(path);
        Write(fs);
    }

    public void Write(Stream stream)
    {
        if (Levels.Count == 0) throw new InvalidOperationException("No mip levels to write.");
        var fmt = Format;
        int blockBytes = Math.Max(1, BcnFormats.BlockBytes(fmt));
        int align = Lcm(4, blockBytes);

        byte[] dfd = Dfd.Length > 0 ? Dfd : Dfd = SynthesizeDfd(fmt);
        byte[] kvd = BuildKeyValues();

        int levelCount = Levels.Count;
        int headerEnd = 12 + 36 + 16 + 16;          // identifier + header + dfd/kvd index + sgd index
        int levelIndexBytes = levelCount * 24;
        int dfdOff = headerEnd + levelIndexBytes;
        int kvdOff = dfdOff + dfd.Length;
        int afterKvd = kvdOff + kvd.Length;

        // Level data is stored smallest-mip-first; compute each level's aligned offset.
        var offsets = new long[levelCount];
        long cursor = Align(afterKvd, align);
        for (int i = levelCount - 1; i >= 0; i--)   // smallest (last) first
        {
            offsets[i] = cursor;
            cursor = Align(cursor + Levels[i].Length, align);
        }
        long totalSize = cursor;

        var buf = new byte[totalSize];
        var span = buf.AsSpan();
        Identifier.CopyTo(span);
        int p = 12;
        Write32(span, ref p, VkFormat);
        Write32(span, ref p, TypeSize);
        Write32(span, ref p, (uint)Width);
        Write32(span, ref p, (uint)Height);
        Write32(span, ref p, 0);                     // pixelDepth
        Write32(span, ref p, LayerCount);
        Write32(span, ref p, FaceCount);
        Write32(span, ref p, (uint)levelCount);
        Write32(span, ref p, 0);                     // supercompressionScheme = none
        Write32(span, ref p, (uint)dfdOff);
        Write32(span, ref p, (uint)dfd.Length);
        Write32(span, ref p, kvd.Length > 0 ? (uint)kvdOff : 0);
        Write32(span, ref p, (uint)kvd.Length);
        Write64(span, ref p, 0);                     // sgdByteOffset
        Write64(span, ref p, 0);                     // sgdByteLength
        for (int i = 0; i < levelCount; i++)         // index ordered largest(0)→smallest
        {
            Write64(span, ref p, (ulong)offsets[i]);
            Write64(span, ref p, (ulong)Levels[i].Length);
            Write64(span, ref p, (ulong)Levels[i].Length); // uncompressed == stored
        }
        dfd.CopyTo(span[dfdOff..]);
        kvd.CopyTo(span[kvdOff..]);
        for (int i = 0; i < levelCount; i++)
            Levels[i].CopyTo(span[(int)offsets[i]..]);

        stream.Write(buf, 0, buf.Length);
    }

    private byte[] BuildKeyValues()
    {
        if (KeyValues.Count == 0) return Array.Empty<byte>();
        using var ms = new MemoryStream();
        foreach (var (key, val) in KeyValues)
        {
            var keyBytes = Encoding.UTF8.GetBytes(key);
            int len = keyBytes.Length + 1 + val.Length;
            Span<byte> lenb = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lenb, (uint)len);
            ms.Write(lenb);
            ms.Write(keyBytes);
            ms.WriteByte(0);
            ms.Write(val);
            int pad = (4 - (len % 4)) % 4;
            for (int i = 0; i < pad; i++) ms.WriteByte(0);
        }
        return ms.ToArray();
    }

    // ---- DFD templates (canonical libktx blocks harvested from real KTX2 files) ----
    internal static byte[] SynthesizeDfd(CompressionFormat fmt)
    {
        byte model = BcnFormats.KhrDfModel(fmt);
        int blockBytes = BcnFormats.BlockBytes(fmt);
        if (blockBytes == 0) throw new NotSupportedException($"No DFD template for {fmt}.");

        // Two-sample formats: BC2/BC3 (colour+alpha), BC5 (red+green).
        bool twoSamples = fmt is CompressionFormat.Bc2 or CompressionFormat.Bc3 or CompressionFormat.Bc5;
        int samples = twoSamples ? 2 : 1;
        int blockSize = 24 + 16 * samples;          // descriptor block size
        int total = 4 + blockSize;

        var d = new byte[total];
        var s = d.AsSpan();
        int p = 0;
        Write32(s, ref p, (uint)total);             // dfdTotalSize
        Write32(s, ref p, 0);                        // vendorId=0, descriptorType=0
        Write32(s, ref p, (uint)(2 | (blockSize << 16))); // versionNumber=2 | blockSize
        // colorModel, colorPrimaries(BT709=1), transferFunction(LINEAR=1), flags(0)
        Write32(s, ref p, (uint)(model | (1 << 8) | (1 << 16)));
        Write32(s, ref p, 0x00000303);              // texelBlockDimension 4x4x1x1 (3,3,0,0)
        Write32(s, ref p, (uint)blockBytes);         // bytesPlane0 = block size
        Write32(s, ref p, 0);                        // bytesPlane4..7

        int bits = blockBytes * 8 - 1;
        if (!twoSamples)
        {
            byte chan = fmt switch
            {
                CompressionFormat.Bc7 => 0,
                CompressionFormat.Bc4 => 0,
                _ => (byte)(model == 128 ? 1 : 0)    // BC1 uses channel 1 in libktx
            };
            WriteSample(s, ref p, bitOffset: 0, bitLength: bits, channelType: chan);
        }
        else if (fmt == CompressionFormat.Bc5)
        {
            const byte signed = 0x40;
            WriteSample(s, ref p, 0, bits, (byte)(signed | 0), 0x80000000, 0x7FFFFFFF);   // red
            WriteSample(s, ref p, 64, bits, (byte)(signed | 1), 0x80000000, 0x7FFFFFFF);  // green
        }
        else // BC2 / BC3: colour(15) then alpha(0)
        {
            WriteSample(s, ref p, 0, bits, 15);
            WriteSample(s, ref p, 64, bits, 0);
        }
        return d;
    }

    private static void WriteSample(Span<byte> s, ref int p, int bitOffset, int bitLength,
        byte channelType, uint lower = 0, uint upper = 0xFFFFFFFF)
    {
        Write32(s, ref p, (uint)((bitOffset & 0xFFFF) | ((bitLength & 0xFF) << 16) | (channelType << 24)));
        Write32(s, ref p, 0);   // samplePosition 0..3
        Write32(s, ref p, lower);
        Write32(s, ref p, upper);
    }

    // ----------------------------------------------------------------- utils
    private static int Lcm(int a, int b) => a / Gcd(a, b) * b;
    private static int Gcd(int a, int b) { while (b != 0) { (a, b) = (b, a % b); } return a; }
    private static long Align(long v, int a) => (v + a - 1) / a * a;

    private static uint Read32(byte[] d, ref int p) { var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p, 4)); p += 4; return v; }
    private static ulong Read64(byte[] d, ref int p) { var v = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(p, 8)); p += 8; return v; }
    private static void Write32(Span<byte> s, ref int p, uint v) { BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(p, 4), v); p += 4; }
    private static void Write64(Span<byte> s, ref int p, ulong v) { BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(p, 8), v); p += 8; }
}

internal static class Decompress
{
    public static byte[] Zstd(byte[] input, int expected)
    {
        using var dec = new ZstdSharp.Decompressor();
        return dec.Unwrap(input, expected > 0 ? expected : input.Length * 8).ToArray();
    }
}
