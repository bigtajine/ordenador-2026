using BCnEncoder.Encoder;
using BCnEncoder.ImageSharp;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using Ordenador.Core.Formats;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Ordenador.Core;

public enum OptimizeAction { Optimized, Skipped, Failed }

public sealed record OptimizeResult(
    string Path,
    OptimizeAction Action,
    long OldSize,
    long NewSize,
    string? FromFormat,
    string? ToFormat,
    string Message)
{
    public long Saved => OldSize - NewSize;
}

/// <summary>Optimizes a single texture file. Stateless and thread-safe; instantiate once, call many times.</summary>
public sealed class TextureOptimizer
{
    private readonly OrdenadorOptions _opt;

    public TextureOptimizer(OrdenadorOptions options) => _opt = options;

    public OptimizeResult Optimize(string path)
    {
        long oldSize;
        try { oldSize = new FileInfo(path).Length; }
        catch (Exception e) { return Fail(path, 0, e.Message); }

        try
        {
            if (!ImageIO.TryProbe(path, out var probe) || probe is null)
                return Skip(path, oldSize, "unrecognised file");

            // --- fast skips that need no pixel decode -------------------------
            var targetContainer = ResolveTargetContainer(probe.Container);
            if (targetContainer == TextureContainer.Unknown)
                return Skip(path, oldSize, "loose image kept (enable convert-to-dds to compress)");

            // BC5 / SNORM normal maps are already optimal and need SNORM-aware
            // re-encoding, which v1 does not do — never re-encode the pixels.
            // Still allow a plain container repack (e.g. loose/DDS -> KTX2) since that
            // doesn't touch the block data.
            if (probe.ExistingFormat == CompressionFormat.Bc5 && probe.Container == targetContainer)
                return Skip(path, oldSize, "BC5 normal map (already optimal)");

            bool resizeNeeded = _opt.MaxSize > 0 && Math.Max(probe.Width, probe.Height) > _opt.MaxSize;
            bool flatFillPossible = _opt.FlatFillSize > 0 && Math.Max(probe.Width, probe.Height) > _opt.FlatFillSize;
            bool mipChangeNeeded = _opt.Mips switch
            {
                MipmapMode.Remove => probe.MipCount > 1,
                MipmapMode.Rebuild => probe.IsCompressed,   // force re-encode of already-compressed sources
                _ => probe.MipCount <= 1                     // MakeIfMissing
            };
            bool geometryMayChange = resizeNeeded || flatFillPossible;

            if (_opt.SkipAlreadyOptimal && probe.IsCompressed &&
                probe.Container == targetContainer && !geometryMayChange && !mipChangeNeeded)
                return Skip(path, oldSize, $"already {probe.ExistingFormat} with mips");

            // --- decode + analyze --------------------------------------------
            using var image = ImageIO.LoadRgba(path, probe);
            var analysis = Analyzer.Analyze(image);
            var targetFormat = Analyzer.Decide(analysis, _opt, path);
            if (targetFormat == CompressionFormat.Bc5) // decided normal->BC5 but we don't emit BC5 yet
                targetFormat = CompressionFormat.Bc7;

            GeometryFix(image, analysis, out string geoNote);

            // If the source is already this exact format+container with the wanted mip state and no
            // geometry change happened, there is nothing to gain.
            if (_opt.SkipAlreadyOptimal && probe.IsCompressed && probe.Container == targetContainer &&
                probe.ExistingFormat == targetFormat && !mipChangeNeeded && geoNote.Length == 0)
                return Skip(path, oldSize, $"already {targetFormat}");

            // --- encode -------------------------------------------------------
            // BC7 is the expensive format; offload it to the GPU when possible, everything else on CPU.
            var gpu = (targetFormat == CompressionFormat.Bc7 && _opt.UseGpu) ? Gpu.GpuBc7Encoder.Shared : null;
            bool useGpu = gpu is { Available: true };

            byte[] outBytes;
            if (targetContainer == TextureContainer.Ktx2)
            {
                byte[][] mips = useGpu
                    ? gpu!.EncodeMips(image, srgb: false, _opt.WantMipmaps)
                    : BuildEncoder(targetFormat, targetContainer).EncodeToRawBytes(image);
                outBytes = BuildKtx2(mips, image, targetFormat, probe);
            }
            else // DDS
            {
                outBytes = useGpu
                    ? gpu!.EncodeDds(image, srgb: false, _opt.WantMipmaps)
                    : EncodeDds(BuildEncoder(targetFormat, targetContainer), image);
            }

            // --- decide output path + whether to keep -------------------------
            string outPath = OutputPath(path, probe.Container, targetContainer);
            bool sameFile = string.Equals(outPath, path, StringComparison.OrdinalIgnoreCase);

            if (_opt.OnlyIfSmaller && sameFile && outBytes.LongLength >= oldSize)
                return Skip(path, oldSize, $"already smaller ({Fmt(probe.ExistingFormat)})");

            string dryNote = string.IsNullOrEmpty(geoNote) ? "" : " " + geoNote;
            if (_opt.DryRun)
                return new OptimizeResult(path, OptimizeAction.Optimized, oldSize, outBytes.LongLength,
                    Fmt(probe.ExistingFormat), Fmt(targetFormat),
                    $"[dry-run] {Fmt(probe.ExistingFormat)} -> {Fmt(targetFormat)} {targetContainer}{dryNote}");

            var origTime = File.GetLastWriteTimeUtc(path);
            if (_opt.Backup) Backup(path);

            File.WriteAllBytes(outPath, outBytes);
            if (!sameFile) SafeDelete(path, keptBackup: _opt.Backup);
            if (_opt.KeepTimestamps) File.SetLastWriteTimeUtc(outPath, origTime);

            string note = string.IsNullOrEmpty(geoNote) ? "" : " " + geoNote;
            return new OptimizeResult(path, OptimizeAction.Optimized, oldSize, outBytes.LongLength,
                Fmt(probe.ExistingFormat), Fmt(targetFormat),
                $"{Fmt(probe.ExistingFormat)} -> {Fmt(targetFormat)} {targetContainer}{note}");
        }
        catch (Exception e)
        {
            return Fail(path, oldSize, e.Message);
        }
    }

    // ------------------------------------------------------------------ steps
    private TextureContainer ResolveTargetContainer(TextureContainer source) => _opt.Output switch
    {
        OutputContainer.ForceDds => TextureContainer.Dds,
        OutputContainer.ForceKtx2 => TextureContainer.Ktx2,
        _ => source switch // KeepSource
        {
            TextureContainer.Dds => TextureContainer.Dds,
            TextureContainer.Ktx2 => TextureContainer.Ktx2,
            _ => _opt.ConvertLooseToDds ? TextureContainer.Dds : TextureContainer.Unknown
        }
    };

    private void GeometryFix(Image<Rgba32> image, ImageAnalysis analysis, out string note)
    {
        note = "";
        int w = image.Width, h = image.Height;
        int nw, nh;

        // A flat single-colour texture carries no detail: collapse it to a tiny square (lossless).
        if (_opt.FlatFillSize > 0 && analysis.SingleColor && Math.Max(w, h) > _opt.FlatFillSize)
        {
            nw = nh = _opt.FlatFillSize;
        }
        else
        {
            nw = w; nh = h;
            // Downscale so the longest edge ≤ MaxSize, preserving aspect.
            if (_opt.MaxSize > 0 && Math.Max(w, h) > _opt.MaxSize)
            {
                double scale = (double)_opt.MaxSize / Math.Max(w, h);
                nw = Math.Max(4, (int)Math.Round(w * scale));
                nh = Math.Max(4, (int)Math.Round(h * scale));
            }
            if (_opt.FixBadSize)
            {
                nw = RoundToMultiple(nw, 4);
                nh = RoundToMultiple(nh, 4);
            }
        }

        if (nw != w || nh != h)
        {
            image.Mutate(x => x.Resize(nw, nh, KnownResamplers.Lanczos3));
            note = $"({w}x{h}->{nw}x{nh})";
        }
    }

    private BcEncoder BuildEncoder(CompressionFormat format, TextureContainer container)
    {
        var enc = new BcEncoder(format);
        enc.OutputOptions.Quality = _opt.Quality;
        enc.OutputOptions.GenerateMipMaps = _opt.WantMipmaps;
        enc.OutputOptions.FileFormat = container == TextureContainer.Ktx2 ? OutputFileFormat.Ktx : OutputFileFormat.Dds;
        enc.OutputOptions.DdsPreferDxt10Header = format is CompressionFormat.Bc7;
        // Files are already processed in parallel across the batch; keep each encode single-threaded
        // to avoid CPU oversubscription (threads × threads).
        enc.Options.IsParallel = false;
        return enc;
    }

    private static byte[] EncodeDds(BcEncoder encoder, Image<Rgba32> image)
    {
        DdsFile dds = encoder.EncodeToDds(image);
        using var ms = new MemoryStream();
        dds.Write(ms);
        return ms.ToArray();
    }

    private static byte[] BuildKtx2(byte[][] mips, Image<Rgba32> image,
        CompressionFormat format, ProbeInfo probe)
    {
        // mips: [mip][blockData], index 0 = largest
        var ktx = new Ktx2File
        {
            VkFormat = BcnFormats.ToVkFormat(format, srgb: false),
            Width = image.Width,
            Height = image.Height,
        };
        ktx.Levels.AddRange(mips);

        // Preserve ASOBO engine metadata when recompressing an existing MSFS KTX2. When the BCn
        // family is unchanged, also keep the source's exact vkFormat + DFD so the two stay
        // consistent with what the engine originally shipped (e.g. BC1_RGBA 133, not BC1_RGB 131).
        if (probe.Ktx2 is { } src)
        {
            ktx.KeyValues.AddRange(src.KeyValues);
            bool sameFamily = src.Dfd.Length > 0 &&
                BcnFormats.KhrDfModel(src.Format) == BcnFormats.KhrDfModel(format);
            if (sameFamily)
            {
                ktx.VkFormat = src.VkFormat;
                ktx.Dfd = src.Dfd;
            }
        }
        if (ktx.KeyValues.Count == 0)
            ktx.KeyValues.Add(("KTXwriter", System.Text.Encoding.UTF8.GetBytes("Ordenador2026\0")));

        using var ms = new MemoryStream();
        ktx.Write(ms);
        return ms.ToArray();
    }

    private string OutputPath(string path, TextureContainer source, TextureContainer target)
    {
        if (source == target) return path;
        // Only container change we perform is loose-image -> .dds.
        string dir = Path.GetDirectoryName(path)!;
        string baseName = Path.GetFileNameWithoutExtension(path);
        string ext = target == TextureContainer.Ktx2 ? ".ktx2" : ".dds";
        return Path.Combine(dir, baseName + ext);
    }

    // ------------------------------------------------------------------ io/util
    private void Backup(string path)
    {
        string bak = path + ".bak";
        if (!File.Exists(bak)) File.Copy(path, bak, overwrite: false);
    }

    private static void SafeDelete(string path, bool keptBackup)
    {
        try { File.Delete(path); } catch { /* leave the source if it is locked */ }
    }

    private static int RoundToMultiple(int v, int m) => Math.Max(m, (v + m - 1) / m * m);

    private static string Fmt(CompressionFormat f) => f switch
    {
        CompressionFormat.Bc1 => "BC1/DXT1",
        CompressionFormat.Bc1WithAlpha => "BC1a",
        CompressionFormat.Bc2 => "BC2/DXT3",
        CompressionFormat.Bc3 => "BC3/DXT5",
        CompressionFormat.Bc4 => "BC4",
        CompressionFormat.Bc5 => "BC5",
        CompressionFormat.Bc7 => "BC7",
        CompressionFormat.Rgba => "RGBA",
        _ => f.ToString()
    };

    private static OptimizeResult Skip(string path, long size, string msg) =>
        new(path, OptimizeAction.Skipped, size, size, null, null, msg);

    private static OptimizeResult Fail(string path, long size, string msg) =>
        new(path, OptimizeAction.Failed, size, size, null, null, msg);
}
