using BCnEncoder.Shared;

namespace Ordenador.Core.Formats;

/// <summary>
/// Maps between <see cref="CompressionFormat"/>, Vulkan <c>vkFormat</c> numbers (for KTX2)
/// and DDS FourCC/DXGI codes. Only the block-compressed families Ordenador emits/reads are covered.
/// </summary>
public static class BcnFormats
{
    // --- block geometry -----------------------------------------------------
    /// <summary>Bytes for one 4x4 texel block. 8 for BC1/BC4, 16 for the rest.</summary>
    public static int BlockBytes(CompressionFormat f) => f switch
    {
        CompressionFormat.Bc1 or CompressionFormat.Bc1WithAlpha or CompressionFormat.Bc4 => 8,
        CompressionFormat.Bc2 or CompressionFormat.Bc3 or CompressionFormat.Bc5
            or CompressionFormat.Bc6U or CompressionFormat.Bc6S or CompressionFormat.Bc7 => 16,
        _ => 0 // uncompressed / unknown
    };

    public static bool IsBlockCompressed(CompressionFormat f) => BlockBytes(f) > 0;

    /// <summary>Size in bytes of one full compressed mip level of dimensions w×h.</summary>
    public static int LevelBytes(CompressionFormat f, int w, int h)
    {
        int bb = BlockBytes(f);
        if (bb == 0) return w * h * 4; // treat unknown as rgba8
        int bx = Math.Max(1, (w + 3) / 4);
        int by = Math.Max(1, (h + 3) / 4);
        return bx * by * bb;
    }

    // --- Vulkan vkFormat (KTX2) ---------------------------------------------
    // Values from the Vulkan VkFormat enum.
    public const uint VK_UNDEFINED = 0;
    public const uint VK_R8G8B8A8_UNORM = 37;
    public const uint VK_R8G8B8A8_SRGB = 43;

    public static uint ToVkFormat(CompressionFormat f, bool srgb) => f switch
    {
        CompressionFormat.Bc1 => srgb ? 132u : 131u,          // BC1_RGB
        CompressionFormat.Bc1WithAlpha => srgb ? 134u : 133u, // BC1_RGBA
        CompressionFormat.Bc2 => srgb ? 136u : 135u,
        CompressionFormat.Bc3 => srgb ? 138u : 137u,
        CompressionFormat.Bc4 => 139u,
        CompressionFormat.Bc5 => 141u,
        CompressionFormat.Bc6U => 143u,
        CompressionFormat.Bc6S => 144u,
        CompressionFormat.Bc7 => srgb ? 146u : 145u,
        CompressionFormat.Rgba => srgb ? VK_R8G8B8A8_SRGB : VK_R8G8B8A8_UNORM,
        _ => VK_UNDEFINED
    };

    /// <summary>Khronos Data Format colour model for the DFD (KHR_DF_MODEL_BCn = 128 + n-1).</summary>
    public static byte KhrDfModel(CompressionFormat f) => f switch
    {
        CompressionFormat.Bc1 or CompressionFormat.Bc1WithAlpha => 128, // BC1
        CompressionFormat.Bc2 => 129,
        CompressionFormat.Bc3 => 130,
        CompressionFormat.Bc4 => 131,
        CompressionFormat.Bc5 => 132,
        CompressionFormat.Bc6U or CompressionFormat.Bc6S => 133,
        CompressionFormat.Bc7 => 134,
        _ => 0 // RGBSDA
    };

    public static CompressionFormat FromVkFormat(uint vk, out bool srgb)
    {
        srgb = false;
        switch (vk)
        {
            case 132: srgb = true; goto case 131;
            case 131: return CompressionFormat.Bc1;
            case 134: srgb = true; goto case 133;
            case 133: return CompressionFormat.Bc1WithAlpha;
            case 136: srgb = true; goto case 135;
            case 135: return CompressionFormat.Bc2;
            case 138: srgb = true; goto case 137;
            case 137: return CompressionFormat.Bc3;
            case 139: case 140: return CompressionFormat.Bc4;
            case 141: case 142: return CompressionFormat.Bc5;
            case 143: return CompressionFormat.Bc6U;
            case 144: return CompressionFormat.Bc6S;
            case 146: srgb = true; goto case 145;
            case 145: return CompressionFormat.Bc7;
            // Uncompressed raster formats. All decode via TryGetUncompressedLayout in ImageIO;
            // here they just need to not be reported as Unknown / block-compressed.
            case 43: srgb = true; goto case 37;
            case 37:  // R8G8B8A8
            case 44:  // B8G8R8A8_UNORM
            case 50:  // B8G8R8A8_SRGB
            case 23:  // R8G8B8_UNORM
            case 29:  // B8G8R8_UNORM
            case 16:  // R8G8_UNORM
            case 9:   // R8_UNORM
                return CompressionFormat.Rgba;
            default: return CompressionFormat.Unknown;
        }
    }

    /// <summary>
    /// Describes the byte layout of a common uncompressed Vulkan raster format so its raw KTX2
    /// level bytes can be expanded to RGBA8 without a full Vulkan-format table. Returns false for
    /// anything not covered (block-compressed formats, 16/32-bit float, etc.).
    /// </summary>
    public static bool TryGetUncompressedLayout(uint vk, out int channels, out bool bgrOrder)
    {
        channels = 0; bgrOrder = false;
        switch (vk)
        {
            case 9: channels = 1; return true;                  // R8_UNORM
            case 16: channels = 2; return true;                 // R8G8_UNORM
            case 23: channels = 3; return true;                 // R8G8B8_UNORM
            case 29: channels = 3; bgrOrder = true; return true; // B8G8R8_UNORM
            case 37: case 43: channels = 4; return true;                  // R8G8B8A8_UNORM/SRGB
            case 44: case 50: channels = 4; bgrOrder = true; return true; // B8G8R8A8_UNORM/SRGB
            default: return false;
        }
    }

    // --- DDS sniffing -------------------------------------------------------
    private static uint FourCC(string s) =>
        (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));

    /// <summary>
    /// Read only the DDS header to learn its compressed format + geometry, without decoding pixels.
    /// Returns Unknown if not a recognised block format.
    /// </summary>
    public static bool SniffDds(ReadOnlySpan<byte> header, out CompressionFormat format,
        out int width, out int height, out int mipCount)
    {
        format = CompressionFormat.Unknown; width = height = 0; mipCount = 1;
        if (header.Length < 128 || BitConverter.ToUInt32(header[..4]) != FourCC("DDS ")) return false;

        height = BitConverter.ToInt32(header.Slice(12, 4));
        width = BitConverter.ToInt32(header.Slice(16, 4));
        mipCount = Math.Max(1, BitConverter.ToInt32(header.Slice(28, 4)));

        uint pfFlags = BitConverter.ToUInt32(header.Slice(80, 4));
        uint fourcc = BitConverter.ToUInt32(header.Slice(84, 4));

        const uint DDPF_FOURCC = 0x4;
        if ((pfFlags & DDPF_FOURCC) == 0)
        {
            format = CompressionFormat.Rgba; // uncompressed
            return true;
        }

        const uint DDPF_ALPHAPIXELS = 0x1;

        // Legacy (pre-DX10) FourCCs. DXT1 doubles as Bc1/Bc1WithAlpha depending on whether the
        // pixel format declares an alpha channel (both share the same block layout).
        if (fourcc == FourCC("DXT1"))
            format = (pfFlags & DDPF_ALPHAPIXELS) != 0 ? CompressionFormat.Bc1WithAlpha : CompressionFormat.Bc1;
        else if (fourcc == FourCC("DXT2") || fourcc == FourCC("DXT3")) format = CompressionFormat.Bc2;
        else if (fourcc == FourCC("DXT4") || fourcc == FourCC("DXT5")) format = CompressionFormat.Bc3;
        else if (fourcc == FourCC("ATI1") || fourcc == FourCC("BC4U") || fourcc == FourCC("BC4S") || fourcc == FourCC("3DC1"))
            format = CompressionFormat.Bc4;
        else if (fourcc == FourCC("ATI2") || fourcc == FourCC("BC5U") || fourcc == FourCC("BC5S") || fourcc == FourCC("3DC2"))
            format = CompressionFormat.Bc5;
        else if (fourcc == FourCC("DX10") && header.Length >= 148)
        {
            uint dxgi = BitConverter.ToUInt32(header.Slice(128, 4));
            format = dxgi switch
            {
                // BC1_TYPELESS/UNORM/UNORM_SRGB
                70 or 71 or 72 => CompressionFormat.Bc1,
                // BC2_TYPELESS/UNORM/UNORM_SRGB
                73 or 74 or 75 => CompressionFormat.Bc2,
                // BC3_TYPELESS/UNORM/UNORM_SRGB
                76 or 77 or 78 => CompressionFormat.Bc3,
                // BC4_TYPELESS/UNORM/SNORM
                79 or 80 or 81 => CompressionFormat.Bc4,
                // BC5_TYPELESS/UNORM/SNORM
                82 or 83 or 84 => CompressionFormat.Bc5,
                // BC6H_TYPELESS/UF16, BC6H_SF16
                95 or 96 => CompressionFormat.Bc6U,
                97 => CompressionFormat.Bc6S,
                // BC7_TYPELESS/UNORM/UNORM_SRGB
                98 or 99 or 100 => CompressionFormat.Bc7,
                _ => CompressionFormat.Rgba
            };
        }
        else format = CompressionFormat.Unknown;

        return format != CompressionFormat.Unknown;
    }
}
