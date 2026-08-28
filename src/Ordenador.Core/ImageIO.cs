using BCnEncoder.Decoder;
using BCnEncoder.ImageSharp;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using Ordenador.Core.Formats;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Ordenador.Core;

/// <summary>Cheap, header-only description of a source texture.</summary>
public sealed class ProbeInfo
{
    public required TextureContainer Container { get; init; }
    /// <summary>Existing on-disk compression, or <see cref="CompressionFormat.Rgba"/> for loose images.</summary>
    public required CompressionFormat ExistingFormat { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int MipCount { get; init; } = 1;
    /// <summary>Parsed KTX2 (kept so its DFD/KVD/levels can be reused). Null for other containers.</summary>
    public Ktx2File? Ktx2 { get; init; }

    public bool IsCompressed => BcnFormats.IsBlockCompressed(ExistingFormat);
}

/// <summary>Loads any supported texture into an ImageSharp <see cref="Image{Rgba32}"/> and probes headers cheaply.</summary>
public static class ImageIO
{
    private static readonly BcDecoder Decoder = new();

    public static TextureContainer DetectContainer(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => TextureContainer.Png,
            ".tga" => TextureContainer.Tga,
            ".bmp" => TextureContainer.Bmp,
            ".jpg" or ".jpeg" => TextureContainer.Jpg,
            ".dds" => TextureContainer.Dds,
            ".ktx2" => TextureContainer.Ktx2,
            _ => TextureContainer.Unknown
        };

    public static bool TryProbe(string path, out ProbeInfo? info)
    {
        info = null;
        var container = DetectContainer(path);
        try
        {
            switch (container)
            {
                case TextureContainer.Dds:
                {
                    Span<byte> head = stackalloc byte[148];
                    int n = ReadHead(path, head);
                    if (!BcnFormats.SniffDds(head[..n], out var fmt, out int w, out int h, out int mips))
                        return false;
                    info = new ProbeInfo { Container = container, ExistingFormat = fmt, Width = w, Height = h, MipCount = mips };
                    return true;
                }
                case TextureContainer.Ktx2:
                {
                    var k = Ktx2File.Load(path);
                    info = new ProbeInfo
                    {
                        Container = container,
                        ExistingFormat = k.Format,
                        Width = k.Width,
                        Height = k.Height,
                        MipCount = k.MipCount,
                        Ktx2 = k
                    };
                    return true;
                }
                case TextureContainer.Unknown:
                    return false;
                default: // loose raster image
                {
                    var id = Image.Identify(path);
                    info = new ProbeInfo
                    {
                        Container = container,
                        ExistingFormat = CompressionFormat.Rgba,
                        Width = id.Width,
                        Height = id.Height,
                        MipCount = 1
                    };
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Decode the base (mip 0) image to RGBA8, whatever the container.</summary>
    public static Image<Rgba32> LoadRgba(string path, ProbeInfo probe)
    {
        switch (probe.Container)
        {
            case TextureContainer.Dds:
                using (var fs = File.OpenRead(path))
                    return Decoder.DecodeToImageRgba32(DdsFile.Load(fs));

            case TextureContainer.Ktx2:
            {
                var k = probe.Ktx2 ?? Ktx2File.Load(path);
                if (BcnFormats.IsBlockCompressed(k.Format))
                    return Decoder.DecodeRawToImageRgba32(k.Levels[0], k.Width, k.Height, k.Format);
                if (BcnFormats.TryGetUncompressedLayout(k.VkFormat, out int channels, out bool bgr))
                    return DecodeRawRgba(k.Levels[0], k.Width, k.Height, channels, bgr);
                throw new NotSupportedException($"KTX2 vkFormat {k.VkFormat} is not a supported format.");
            }

            default:
                return Image.Load<Rgba32>(path);
        }
    }

    /// <summary>Expand tightly-packed raw pixel bytes (1-4 channels, R8 or B8 leading order) to RGBA8.</summary>
    private static Image<Rgba32> DecodeRawRgba(byte[] raw, int width, int height, int channels, bool bgrOrder)
    {
        var img = new Image<Rgba32>(width, height);
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < height; y++)
            {
                var row = accessor.GetRowSpan(y);
                int rowStart = y * width * channels;
                for (int x = 0; x < width; x++)
                {
                    int i = rowStart + x * channels;
                    byte r, g, b, a = 255;
                    switch (channels)
                    {
                        case 1:
                            r = g = b = raw[i];
                            break;
                        case 2:
                            r = g = b = raw[i];
                            a = raw[i + 1];
                            break;
                        case 3:
                            if (bgrOrder) { b = raw[i]; g = raw[i + 1]; r = raw[i + 2]; }
                            else { r = raw[i]; g = raw[i + 1]; b = raw[i + 2]; }
                            break;
                        default: // 4
                            if (bgrOrder) { b = raw[i]; g = raw[i + 1]; r = raw[i + 2]; a = raw[i + 3]; }
                            else { r = raw[i]; g = raw[i + 1]; b = raw[i + 2]; a = raw[i + 3]; }
                            break;
                    }
                    row[x] = new Rgba32(r, g, b, a);
                }
            }
        });
        return img;
    }

    private static int ReadHead(string path, Span<byte> buffer)
    {
        using var fs = File.OpenRead(path);
        int total = 0;
        while (total < buffer.Length)
        {
            int r = fs.Read(buffer[total..]);
            if (r == 0) break;
            total += r;
        }
        return total;
    }
}
