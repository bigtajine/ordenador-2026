using System.Diagnostics;
using Ordenador.Core;

if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
{
    PrintHelp();
    return 0;
}

string? root = null;
var opt = Preset.Safe();
bool quiet = false, verbose = false;

try
{
    for (int i = 0; i < args.Length; i++)
    {
        string a = args[i];
        switch (a)
        {
            case "--preset": opt = ApplyPreset(Next(), opt); break;
            case "--to": opt.Output = ParseContainer(Next()); break;
            case "--max": opt.MaxSize = int.Parse(Next()); break;
            case "--no-mips": opt.GenerateMipmaps = false; break;
            case "--quality": opt.Quality = ParseQuality(Next()); break;
            case "--backup": opt.Backup = true; break;
            case "--jobs": opt.Parallelism = Math.Max(1, int.Parse(Next())); break;
            case "--convert-loose": opt.ConvertLooseToDds = true; break;
            case "--normals-bc5": opt.NormalMapsAsBc5 = true; break;
            case "--no-skip": opt.SkipAlreadyOptimal = false; break;
            case "--dry-run": opt.DryRun = true; break;
            case "--preserve": opt.Preserve.Add(Next()); break;
            case "-q" or "--quiet": quiet = true; break;
            case "-v" or "--verbose": verbose = true; break;
            default:
                if (a.StartsWith('-')) throw new ArgumentException($"unknown option '{a}'");
                root = a;
                break;
        }

        string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"'{a}' needs a value");
    }
}
catch (Exception e)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 2;
}

if (root is null) { Console.Error.WriteLine("error: no path given"); return 2; }
if (!File.Exists(root) && !Directory.Exists(root)) { Console.Error.WriteLine($"error: not found: {root}"); return 2; }

var files = BatchOptimizer.Discover(root, opt);
if (files.Count == 0) { Console.WriteLine("No matching textures found."); return 0; }

Console.WriteLine($"Ordenador 2026 — {files.Count} texture(s), {opt.Parallelism} threads" +
                  (opt.DryRun ? "  [DRY RUN]" : ""));

var sw = Stopwatch.StartNew();
int lastPct = -1;
var progress = new Progress<BatchProgress>(p =>
{
    if (verbose)
    {
        var r = p.Last;
        string tag = r.Action switch
        {
            OptimizeAction.Optimized => "OPT ",
            OptimizeAction.Skipped => "skip",
            _ => "FAIL"
        };
        Console.WriteLine($"[{p.Done,5}/{p.Total}] {tag} {Trim(r.Path)}  {r.Message}");
    }
    else if (!quiet)
    {
        int pct = (int)(100.0 * p.Done / p.Total);
        if (pct != lastPct) { lastPct = pct; Console.Write($"\r  {pct,3}%  ({p.Done}/{p.Total})   "); }
    }
});

var report = BatchOptimizer.Run(files, opt, progress);
sw.Stop();
if (!verbose && !quiet) Console.WriteLine();

if (report.Failed > 0 && !verbose)
    foreach (var r in report.Results.Where(r => r.Action == OptimizeAction.Failed))
        Console.WriteLine($"  FAIL {Trim(r.Path)}: {r.Message}");

Console.WriteLine();
Console.WriteLine($"Optimized {report.Optimized}   Skipped {report.Skipped}   Failed {report.Failed}");
Console.WriteLine($"Size      {Mb(report.OldBytes)} → {Mb(report.NewBytes)}   " +
                  $"saved {Mb(report.Saved)} ({report.SavedPercent:0.0}%)" + (opt.DryRun ? "  [not written]" : ""));
Console.WriteLine($"Time      {report.Elapsed.TotalSeconds:0.0}s");
return report.Failed > 0 ? 1 : 0;

static void PrintHelp() => Console.WriteLine(
    """
    Ordenador 2026 — fast 64-bit texture optimizer (DDS / KTX2 / PNG / TGA / BMP)

    USAGE
      ordenador <folder-or-file> [options]

    OPTIONS
      --preset max|med|min|safe   Starting point (default: safe = recompress in place)
      --to dds|ktx2|keep          Output container (default: keep source)
      --max <pixels>              Downscale so the longest edge <= pixels
      --no-mips                   Do not generate mipmaps
      --quality fast|balanced|best
      --backup                    Write <file>.bak before overwriting
      --jobs <n>                  Parallel workers (default: CPU count)
      --convert-loose             Also convert loose png/tga/bmp into .dds
      --normals-bc5               Encode *_n normal maps as BC5
      --no-skip                   Re-encode even already-optimal textures
      --preserve <glob>           Never touch matching files (repeatable)
      --dry-run                   Analyze and report only; write nothing
      -v, --verbose  /  -q, --quiet

    EXAMPLES
      ordenador "D:\Community\my-airport" --preset med --max 4096 --backup
      ordenador textures --to ktx2 --dry-run -v
    """);

static OrdenadorOptions ApplyPreset(string name, OrdenadorOptions current)
{
    var p = Preset.ByName(name);
    p.Parallelism = current.Parallelism;
    return p;
}

static OutputContainer ParseContainer(string s) => s.ToLowerInvariant() switch
{
    "dds" => OutputContainer.ForceDds,
    "ktx2" => OutputContainer.ForceKtx2,
    "keep" => OutputContainer.KeepSource,
    _ => throw new ArgumentException($"--to expects dds|ktx2|keep, got '{s}'")
};

static BCnEncoder.Encoder.CompressionQuality ParseQuality(string s) => s.ToLowerInvariant() switch
{
    "fast" => BCnEncoder.Encoder.CompressionQuality.Fast,
    "balanced" or "bal" => BCnEncoder.Encoder.CompressionQuality.Balanced,
    "best" or "high" => BCnEncoder.Encoder.CompressionQuality.BestQuality,
    _ => throw new ArgumentException($"--quality expects fast|balanced|best, got '{s}'")
};

static string Mb(long b) => $"{b / 1024.0 / 1024.0:0.0} MB";
static string Trim(string p) => p.Length > 70 ? "…" + p[^69..] : p;
