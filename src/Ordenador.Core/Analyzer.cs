using BCnEncoder.Shared;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Ordenador.Core;

public readonly record struct ImageAnalysis(AlphaKind Alpha, bool SingleColor);

/// <summary>Inspects decoded pixels and picks the best block format, mirroring the classic tool's decision tree.</summary>
public static class Analyzer
{
    private static readonly string[] NormalSuffixes =
        { "_n", "_normal", "_nrm", "_norm", "_ddn", "_nm", "-normal" };

    public static bool LooksLikeNormalMap(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        // Strip a trailing MSFS-style ".PNG" that survives in "foo_n.PNG.KTX2".
        if (name.EndsWith(".png") || name.EndsWith(".tga") || name.EndsWith(".dds"))
            name = name[..^4];
        foreach (var s in NormalSuffixes)
            if (name.EndsWith(s)) return true;
        return false;
    }

    /// <summary>Classify alpha usage and flat-colour fills in one pass.</summary>
    public static ImageAnalysis Analyze(Image<Rgba32> img)
    {
        bool anyAlpha = false;     // any pixel with a<255
        bool partialAlpha = false; // any pixel with 0<a<255
        bool single = true;
        Rgba32 first = default;
        bool firstSet = false;

        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    var px = row[x];
                    if (!firstSet) { first = px; firstSet = true; }
                    else if (single && !px.Equals(first)) single = false;

                    if (px.A != 255)
                    {
                        anyAlpha = true;
                        if (px.A != 0) partialAlpha = true;
                    }
                }
            }
        });

        var kind = !anyAlpha ? AlphaKind.None : partialAlpha ? AlphaKind.Full : AlphaKind.OneBit;
        return new ImageAnalysis(kind, single);
    }

    /// <summary>Choose the target compression format from analysis + options + filename.</summary>
    public static CompressionFormat Decide(ImageAnalysis a, OrdenadorOptions opt, string path)
    {
        if (LooksLikeNormalMap(path))
            return opt.NormalMapsAsBc5 ? CompressionFormat.Bc5 : opt.NormalMapFormat;

        return a.Alpha switch
        {
            AlphaKind.None => opt.OpaqueFormat,
            AlphaKind.OneBit => opt.OneBitFormat,
            _ => opt.TranslucentFormat
        };
    }
}
