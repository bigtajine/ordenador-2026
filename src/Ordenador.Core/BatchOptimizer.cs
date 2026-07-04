using System.Collections.Concurrent;
using System.Diagnostics;

namespace Ordenador.Core;

public sealed record BatchProgress(int Done, int Total, OptimizeResult Last);

public sealed class BatchReport
{
    public int Total { get; init; }
    public int Optimized { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public long OldBytes { get; set; }
    public long NewBytes { get; set; }
    public TimeSpan Elapsed { get; set; }
    public List<OptimizeResult> Results { get; } = new();

    public long Saved => OldBytes - NewBytes;
    public double SavedPercent => OldBytes == 0 ? 0 : 100.0 * Saved / OldBytes;
}

/// <summary>Discovers texture files under a root and optimizes them across all CPU cores in one process.</summary>
public static class BatchOptimizer
{
    /// <summary>Enumerate the texture files a run would touch (after preserve rules), largest first.</summary>
    public static List<string> Discover(string root, OrdenadorOptions opt)
    {
        var files = new List<string>();
        if (File.Exists(root))
        {
            files.Add(root);
        }
        else if (Directory.Exists(root))
        {
            var exts = new HashSet<string>(OrdenadorOptions.DefaultExtensions, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                if (exts.Contains(Path.GetExtension(f)))
                    files.Add(f);
        }

        if (opt.Preserve.Count > 0)
        {
            var globs = new Globs(opt.Preserve);
            string baseDir = Directory.Exists(root) ? root : Path.GetDirectoryName(root) ?? root;
            files.RemoveAll(f => globs.Matches(Rel(baseDir, f)));
        }
        return files;
    }

    public static BatchReport Run(string root, OrdenadorOptions opt,
        IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        var files = Discover(root, opt);
        return Run(files, opt, progress, ct);
    }

    public static BatchReport Run(IReadOnlyList<string> files, OrdenadorOptions opt,
        IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        var report = new BatchReport { Total = files.Count };
        var sw = Stopwatch.StartNew();
        var optimizer = new TextureOptimizer(opt);
        var results = new ConcurrentBag<OptimizeResult>();
        int done = 0;

        var po = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, opt.Parallelism),
            CancellationToken = ct
        };

        try
        {
            Parallel.ForEach(files, po, path =>
            {
                var r = optimizer.Optimize(path);
                results.Add(r);
                int d = Interlocked.Increment(ref done);
                progress?.Report(new BatchProgress(d, files.Count, r));
            });
        }
        catch (OperationCanceledException) { /* return partial report */ }

        foreach (var r in results)
        {
            report.Results.Add(r);
            switch (r.Action)
            {
                case OptimizeAction.Optimized:
                    report.Optimized++;
                    report.OldBytes += r.OldSize;
                    report.NewBytes += r.NewSize;
                    break;
                case OptimizeAction.Skipped: report.Skipped++; break;
                case OptimizeAction.Failed: report.Failed++; break;
            }
        }

        sw.Stop();
        report.Elapsed = sw.Elapsed;
        return report;
    }

    private static string Rel(string baseDir, string full)
    {
        try { return Path.GetRelativePath(baseDir, full); }
        catch { return full; }
    }
}
