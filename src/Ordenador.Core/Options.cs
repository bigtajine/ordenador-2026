using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace Ordenador.Core;

/// <summary>Physical file container of a texture.</summary>
public enum TextureContainer
{
    Unknown,
    Png,
    Tga,
    Bmp,
    Jpg,
    Dds,
    Ktx2
}

/// <summary>What container to write the optimized result into.</summary>
public enum OutputContainer
{
    /// <summary>Recompress DDS→DDS and KTX2→KTX2. Loose images (png/tga/bmp/jpg) keep their own container by default unless <see cref="OrdenadorOptions.ConvertLooseToDds"/>.</summary>
    KeepSource,
    /// <summary>Always emit .dds (classic Ordenador behaviour, best for Bethesda games).</summary>
    ForceDds,
    /// <summary>Always emit .ktx2 (best for MSFS 2020/2024).</summary>
    ForceKtx2
}

/// <summary>Mipmap handling, mirroring the classic tool's remove / make-if-not / reburn dropdown.</summary>
public enum MipmapMode
{
    /// <summary>Strip mipmaps – write a single level.</summary>
    Remove,
    /// <summary>Generate a mip chain only when the source has none (default).</summary>
    MakeIfMissing,
    /// <summary>Always regenerate the full mip chain, even if the source already has one.</summary>
    Rebuild
}

/// <summary>Alpha content classification of a source image.</summary>
public enum AlphaKind
{
    /// <summary>Fully opaque – alpha channel unused.</summary>
    None,
    /// <summary>Binary cutout alpha (only 0 or 255) – a 1-bit mask.</summary>
    OneBit,
    /// <summary>Smooth/translucent alpha.</summary>
    Full
}

/// <summary>All knobs for an optimization run. Build one with <see cref="Preset"/> then tweak.</summary>
public sealed class OrdenadorOptions
{
    // --- format decisions ---------------------------------------------------
    /// <summary>Target for opaque textures (no alpha).</summary>
    public CompressionFormat OpaqueFormat { get; set; } = CompressionFormat.Bc1;
    /// <summary>Target for 1-bit / cutout alpha.</summary>
    public CompressionFormat OneBitFormat { get; set; } = CompressionFormat.Bc7;
    /// <summary>Target for smooth translucent alpha.</summary>
    public CompressionFormat TranslucentFormat { get; set; } = CompressionFormat.Bc7;
    /// <summary>Target for detected normal maps (*_n, *_normal, *_nrm ...).</summary>
    public CompressionFormat NormalMapFormat { get; set; } = CompressionFormat.Bc7;
    /// <summary>Encode normal maps as BC5 (2-channel) instead of <see cref="NormalMapFormat"/>. Smaller, no blue/alpha.</summary>
    public bool NormalMapsAsBc5 { get; set; }

    public CompressionQuality Quality { get; set; } = CompressionQuality.Balanced;

    /// <summary>Use the GPU (Direct3D 11) for BC7 encoding when a GPU is available. Falls back to CPU otherwise.</summary>
    public bool UseGpu { get; set; } = true;

    // --- geometry -----------------------------------------------------------
    /// <summary>Mipmap policy (classic: remove / make-if-not / reburn).</summary>
    public MipmapMode Mips { get; set; } = MipmapMode.MakeIfMissing;
    /// <summary>Downscale so the longest edge is ≤ this. 0 = never resize.</summary>
    public int MaxSize { get; set; }
    /// <summary>Round non power-of-two / non-multiple-of-4 dimensions up to a valid block size.</summary>
    public bool FixBadSize { get; set; } = true;
    /// <summary>Shrink flat single-colour textures to this square size (classic "resize patterns"). 0 = off; else 16/8/4.</summary>
    public int FlatFillSize { get; set; }
    /// <summary>Delete junk: thumbs.db, pspbrwse.jbf, and loose BMP/TGA that have a same-name DDS.</summary>
    public bool DeleteJunk { get; set; }

    /// <summary>True unless mipmaps are being stripped.</summary>
    public bool WantMipmaps => Mips != MipmapMode.Remove;

    // --- containers / io ----------------------------------------------------
    public OutputContainer Output { get; set; } = OutputContainer.KeepSource;
    /// <summary>When <see cref="Output"/> is KeepSource, also convert loose png/tga/bmp/jpg into .dds.</summary>
    public bool ConvertLooseToDds { get; set; }
    /// <summary>Write a .bak next to each changed file before overwriting.</summary>
    public bool Backup { get; set; }
    /// <summary>Preserve original last-write timestamp on the output.</summary>
    public bool KeepTimestamps { get; set; } = true;
    /// <summary>Only overwrite the source if the new file is actually smaller.</summary>
    public bool OnlyIfSmaller { get; set; } = true;
    /// <summary>Skip files already stored in the chosen target format with a mip chain (no needless recompress).</summary>
    public bool SkipAlreadyOptimal { get; set; } = true;

    // --- parallelism --------------------------------------------------------
    /// <summary>Number of textures processed at once. Default = logical CPU count.</summary>
    public int Parallelism { get; set; } = Environment.ProcessorCount;

    /// <summary>Analyze and report only – never write, overwrite or delete anything.</summary>
    public bool DryRun { get; set; }

    // --- selection ----------------------------------------------------------
    /// <summary>Glob patterns (case-insensitive, '*' and '?') that are never touched.</summary>
    public List<string> Preserve { get; private set; } = new();

    public static readonly string[] DefaultExtensions =
        { ".png", ".tga", ".bmp", ".jpg", ".jpeg", ".dds", ".ktx2" };

    public OrdenadorOptions Clone()
    {
        var c = (OrdenadorOptions)MemberwiseClone();
        // MemberwiseClone shares the Preserve list reference; give the clone its own copy.
        c.Preserve = new List<string>(Preserve);
        return c;
    }
}

/// <summary>Named starting points, mirroring the classic min/med/max presets.</summary>
public static class Preset
{
    /// <summary>Highest quality, no resizing – BC7 everywhere alpha exists, BC1 for opaque.</summary>
    public static OrdenadorOptions Max() => new()
    {
        OpaqueFormat = CompressionFormat.Bc1,
        OneBitFormat = CompressionFormat.Bc7,
        TranslucentFormat = CompressionFormat.Bc7,
        NormalMapFormat = CompressionFormat.Bc7,
        Quality = CompressionQuality.BestQuality,
        MaxSize = 0
    };

    /// <summary>Balanced quality/speed, cap at 2K.</summary>
    public static OrdenadorOptions Medium() => new()
    {
        OpaqueFormat = CompressionFormat.Bc1,
        OneBitFormat = CompressionFormat.Bc3,
        TranslucentFormat = CompressionFormat.Bc7,
        NormalMapFormat = CompressionFormat.Bc7,
        Quality = CompressionQuality.Balanced,
        MaxSize = 2048
    };

    /// <summary>Smallest output, fast – legacy DXT everywhere, cap at 1K.</summary>
    public static OrdenadorOptions Min() => new()
    {
        OpaqueFormat = CompressionFormat.Bc1,
        OneBitFormat = CompressionFormat.Bc1WithAlpha,
        TranslucentFormat = CompressionFormat.Bc3,
        NormalMapFormat = CompressionFormat.Bc3,
        Quality = CompressionQuality.Fast,
        MaxSize = 1024
    };

    /// <summary>Recompress in place, keep container, never upscale/convert – safest default.</summary>
    public static OrdenadorOptions Safe() => new()
    {
        Quality = CompressionQuality.Balanced,
        MaxSize = 0,
        Output = OutputContainer.KeepSource
    };

    public static OrdenadorOptions ByName(string name) => name.Trim().ToLowerInvariant() switch
    {
        "max" or "maximum" => Max(),
        "med" or "medium" => Medium(),
        "min" or "minimum" => Min(),
        _ => Safe()
    };
}
