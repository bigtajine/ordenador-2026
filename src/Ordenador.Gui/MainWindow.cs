using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using Ordenador.Core;

namespace Ordenador.Gui;

public sealed class MainWindow : Window
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ordenador2026", "settings.json");

    private readonly Border _drop;
    private readonly TextBlock _dropText;
    private readonly ComboBox _maxSize = new();
    private readonly ComboBox _output = new();
    private readonly ComboBox _mips = new();
    private readonly ComboBox _flat = new();
    private readonly CheckBox _backup = new() { Content = "Backup (.bak)", IsChecked = false };
    private readonly CheckBox _dryRun = new() { Content = "Dry run", IsChecked = false };
    private readonly CheckBox _deleteJunk = new() { Content = "Delete junk", IsChecked = false };
    private readonly CheckBox _gpu = new() { Content = "GPU BC7", IsChecked = true };

    // extra options (mirrors the classic tool's "extra options" tab)
    private readonly ComboBox _opaqueFmt = new();
    private readonly ComboBox _oneBitFmt = new();
    private readonly ComboBox _translucentFmt = new();
    private readonly ComboBox _normalFmt = new();
    private readonly ComboBox _quality = new();
    private readonly ComboBox _parallelism = new();
    private readonly CheckBox _fixBadSize = new() { Content = "Fix wrong size (round to valid block size)", IsChecked = true };
    private readonly CheckBox _convertLoose = new() { Content = "Convert loose PNG/TGA/BMP to DDS" };
    private readonly CheckBox _onlyIfSmaller = new() { Content = "Only overwrite if the result is smaller", IsChecked = true };
    private readonly CheckBox _skipOptimal = new() { Content = "Skip files already optimal", IsChecked = true };
    private readonly CheckBox _keepTimestamps = new() { Content = "Keep original timestamps", IsChecked = true };
    private readonly CheckBox _normalAsBc5 = new() { Content = "Normal maps as BC5 (2-channel, smaller)" };
    private readonly ListBox _preserveList = new() { Height = 90 };
    private readonly TextBox _preserveInput = new() { Width = 240, Margin = new Thickness(0, 0, 6, 0) };

    private readonly Button _start = new() { Content = "Start", IsEnabled = false, Padding = new Thickness(24, 6, 24, 6) };
    private readonly ProgressBar _bar = new() { Height = 22, Minimum = 0, Maximum = 1 };
    private readonly TextBlock _status = new() { Text = "Drop a folder to begin.", Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _stats = new()
    {
        Margin = new Thickness(0, 2, 0, 0), FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x7e, 0xd3, 0x21))
    };
    private readonly TextBox _failures = new()
    {
        IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Consolas"), FontSize = 12, Height = 130,
        Background = new SolidColorBrush(Color.FromRgb(0x1e, 0x1e, 0x1e)),
        Foreground = new SolidColorBrush(Color.FromRgb(0xdd, 0xdd, 0xdd))
    };

    private readonly TextBlock _tabOptText = new() { Text = "Optimize", FontSize = 14, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _tabExtText = new() { Text = "Extra options", FontSize = 14, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Border _tabOptLine = new() { Height = 2 };
    private readonly Border _tabExtLine = new() { Height = 2 };
    private UIElement _optimizePanel = null!, _extraPanel = null!;

    private string? _root;
    private CancellationTokenSource? _cts;

    public MainWindow()
    {
        Resources.MergedDictionaries.Add(Theme.Build());
        Title = "Ordenador2026";
        Width = 860; Height = 600; MinWidth = 680; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        Background = (SolidColorBrush)Resources["Bg0"];
        Foreground = (SolidColorBrush)Resources["TextPrimary"];
        SourceInitialized += (_, _) => DarkTitleBar();

        _dropText = new TextBlock
        {
            Text = "No folder selected — drop one here, or click to browse",
            TextAlignment = TextAlignment.Center, FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0x98, 0xa0)),
            VerticalAlignment = VerticalAlignment.Center
        };
        _drop = new Border
        {
            Height = 64, Margin = new Thickness(0, 0, 0, 12),
            Background = new SolidColorBrush(Color.FromRgb(0x2a, 0x2d, 0x33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x3d, 0x44)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2),
            AllowDrop = true, Child = _dropText, Cursor = System.Windows.Input.Cursors.Hand
        };
        _drop.Drop += OnDrop;
        _drop.DragEnter += (_, e) => { e.Effects = HasFolder(e) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _drop.DragOver += (_, e) => { e.Effects = HasFolder(e) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _drop.MouseLeftButtonUp += (_, _) => Browse();

        foreach (var m in new[] { "No resize", "≤ 1024", "≤ 2048", "≤ 4096" }) _maxSize.Items.Add(m);
        _maxSize.SelectedIndex = 0;
        foreach (var o in new[] { "Keep container", "Force DDS", "Force KTX2" }) _output.Items.Add(o);
        _output.SelectedIndex = 0;
        foreach (var m in new[] { "Make if missing", "Rebuild (force)", "Remove" }) _mips.Items.Add(m);
        _mips.SelectedIndex = 0;
        foreach (var f in new[] { "Flat fills: off", "Flat → 16×16", "Flat → 8×8", "Flat → 4×4" }) _flat.Items.Add(f);
        _flat.SelectedIndex = 0;

        foreach (var c in new[] { _opaqueFmt, _oneBitFmt, _translucentFmt, _normalFmt })
            foreach (var f in FormatChoices) c.Items.Add(FormatLabel(f));
        _opaqueFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc1);
        _oneBitFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);
        _translucentFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);
        _normalFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);

        foreach (var q in new[] { "Fast", "Balanced", "Best quality" }) _quality.Items.Add(q);
        _quality.SelectedIndex = 1;
        for (int i = 1; i <= Environment.ProcessorCount; i++) _parallelism.Items.Add(i == Environment.ProcessorCount ? $"{i} (all cores)" : i.ToString());
        _parallelism.SelectedIndex = Environment.ProcessorCount - 1;

        _preserveInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddPreservePattern(); };

        LoadSettings();

        _start.Click += OnStart;
        Closing += (_, _) => SaveSettings();

        Content = BuildLayout();
    }

    private UIElement BuildLayout()
    {
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = "Ordenador2026", FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 14) });

        _optimizePanel = BuildOptimizeTab();
        _extraPanel = BuildExtraTab();
        _extraPanel.Visibility = Visibility.Collapsed;

        var tabRow = new StackPanel { Orientation = Orientation.Horizontal };
        var optCol = new StackPanel { Margin = new Thickness(0, 0, 28, 0) };
        optCol.Children.Add(_tabOptText);
        optCol.Children.Add(_tabOptLine);
        var extCol = new StackPanel();
        extCol.Children.Add(_tabExtText);
        extCol.Children.Add(_tabExtLine);
        tabRow.Children.Add(optCol);
        tabRow.Children.Add(extCol);
        root.Children.Add(tabRow);
        root.Children.Add(new Border { BorderBrush = (Brush)Resources["Border"], BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 10, 0, 14) });
        root.Children.Add(_optimizePanel);
        root.Children.Add(_extraPanel);

        _tabOptText.MouseLeftButtonUp += (_, _) => SelectTab(true);
        _tabExtText.MouseLeftButtonUp += (_, _) => SelectTab(false);
        SelectTab(true);
        return root;
    }

    private void SelectTab(bool optimize)
    {
        _optimizePanel.Visibility = optimize ? Visibility.Visible : Visibility.Collapsed;
        _extraPanel.Visibility = optimize ? Visibility.Collapsed : Visibility.Visible;
        var accent = (Brush)Resources["Accent"];
        _tabOptLine.Background = optimize ? accent : Brushes.Transparent;
        _tabExtLine.Background = optimize ? Brushes.Transparent : accent;
        _tabOptText.Foreground = optimize ? (Brush)Resources["TextPrimary"] : (Brush)Resources["TextSecondary"];
        _tabExtText.Foreground = optimize ? (Brush)Resources["TextSecondary"] : (Brush)Resources["TextPrimary"];
    }

    private UIElement BuildOptimizeTab()
    {
        var panel = new StackPanel();
        panel.Children.Add(_drop);

        var opts = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        opts.Children.Add(Labeled("Max size", _maxSize, 96));
        opts.Children.Add(Labeled("Output", _output, 120));
        opts.Children.Add(Labeled("Mipmaps", _mips, 130));
        opts.Children.Add(Labeled("Resize patterns", _flat, 120));
        var checks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 4) };
        _backup.Margin = _dryRun.Margin = _deleteJunk.Margin = new Thickness(0, 0, 12, 0);
        // Reflect GPU availability; grey out + relabel if there is no usable GPU.
        if (Ordenador.Core.Gpu.GpuBc7Encoder.Shared is not { Available: true })
        {
            _gpu.IsChecked = false; _gpu.IsEnabled = false; _gpu.Content = "GPU BC7 (none)";
        }
        checks.Children.Add(_backup); checks.Children.Add(_dryRun); checks.Children.Add(_deleteJunk); checks.Children.Add(_gpu);
        opts.Children.Add(checks);
        panel.Children.Add(opts);

        _start.Style = (Style)Resources["Primary"];
        panel.Children.Add(_start);
        panel.Children.Add(_bar);
        panel.Children.Add(_status);
        panel.Children.Add(_stats);
        panel.Children.Add(new TextBlock { Text = "Activity  (recent files · failures)", Margin = new Thickness(0, 12, 0, 4), Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)) });
        panel.Children.Add(_failures);
        return panel;
    }

    private static UIElement Labeled(string label, UIElement control, double width)
    {
        var sp = new StackPanel { Width = width, Margin = new Thickness(0, 0, 12, 0) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)), Margin = new Thickness(2, 0, 0, 2) });
        sp.Children.Add(control);
        return sp;
    }

    private static readonly CompressionFormat[] FormatChoices =
        { CompressionFormat.Bc1, CompressionFormat.Bc1WithAlpha, CompressionFormat.Bc3, CompressionFormat.Bc5, CompressionFormat.Bc7 };

    private static int FormatIndex(CompressionFormat f) => Array.IndexOf(FormatChoices, f) is var i and >= 0 ? i : 0;

    private static string FormatLabel(CompressionFormat f) => f == CompressionFormat.Bc1WithAlpha ? "BC1 (alpha)" : f.ToString().ToUpperInvariant();

    private UIElement BuildExtraTab()
    {
        var panel = new StackPanel();

        panel.Children.Add(SectionHeader("Compression format by texture kind"));
        var fmts = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        fmts.Children.Add(Labeled("Opaque", _opaqueFmt, 110));
        fmts.Children.Add(Labeled("Cutout alpha", _oneBitFmt, 110));
        fmts.Children.Add(Labeled("Translucent", _translucentFmt, 110));
        fmts.Children.Add(Labeled("Normal maps", _normalFmt, 110));
        fmts.Children.Add(Labeled("Encoder quality", _quality, 120));
        fmts.Children.Add(Labeled("Parallel threads", _parallelism, 110));
        panel.Children.Add(fmts);

        panel.Children.Add(SectionHeader("Behaviour"));
        var behavior = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        foreach (var cb in new[] { _fixBadSize, _convertLoose, _onlyIfSmaller, _skipOptimal, _keepTimestamps, _normalAsBc5 })
        {
            cb.Margin = new Thickness(0, 0, 0, 8);
            behavior.Children.Add(cb);
        }
        panel.Children.Add(behavior);

        panel.Children.Add(SectionHeader("Never touch (glob patterns, e.g. *\\interface\\*, *_n.dds)"));
        var preserveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        var addBtn = new Button { Content = "Add", Padding = new Thickness(14, 3, 14, 3) };
        addBtn.Click += (_, _) => AddPreservePattern();
        preserveRow.Children.Add(_preserveInput);
        preserveRow.Children.Add(addBtn);
        panel.Children.Add(preserveRow);
        panel.Children.Add(new TextBlock { Text = "Double-click a pattern to remove it.", Foreground = new SolidColorBrush(Color.FromRgb(0x77, 0x7a, 0x80)), FontSize = 11, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(_preserveList);
        _preserveList.MouseDoubleClick += (_, _) => { if (_preserveList.SelectedItem is string s) _preserveList.Items.Remove(s); };

        return panel;
    }

    private static UIElement SectionHeader(string text) => new TextBlock
    {
        Text = text, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xbb, 0xbb, 0xbb)),
        Margin = new Thickness(0, 0, 0, 8)
    };

    private void AddPreservePattern()
    {
        var pattern = _preserveInput.Text.Trim();
        if (pattern.Length == 0 || _preserveList.Items.Contains(pattern)) return;
        _preserveList.Items.Add(pattern);
        _preserveInput.Clear();
    }

    // ------------------------------------------------------------------ settings persistence
    private sealed class SavedSettings
    {
        public string? LastFolder { get; set; }
        public int Preset { get; set; }
        public int MaxSize { get; set; }
        public int Output { get; set; }
        public int Mips { get; set; }
        public int Flat { get; set; }
        public bool Backup { get; set; }
        public bool DeleteJunk { get; set; }
        public bool Gpu { get; set; } = true;
        public int OpaqueFmt { get; set; }
        public int OneBitFmt { get; set; }
        public int TranslucentFmt { get; set; }
        public int NormalFmt { get; set; }
        public int Quality { get; set; } = 1;
        public int Parallelism { get; set; } = Environment.ProcessorCount - 1;
        public bool FixBadSize { get; set; } = true;
        public bool ConvertLoose { get; set; }
        public bool OnlyIfSmaller { get; set; } = true;
        public bool SkipOptimal { get; set; } = true;
        public bool KeepTimestamps { get; set; } = true;
        public bool NormalAsBc5 { get; set; }
        public List<string> Preserve { get; set; } = new();
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var s = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath));
            if (s is null) return;

            _maxSize.SelectedIndex = s.MaxSize; _output.SelectedIndex = s.Output;
            _mips.SelectedIndex = s.Mips; _flat.SelectedIndex = s.Flat;
            _backup.IsChecked = s.Backup; _deleteJunk.IsChecked = s.DeleteJunk;
            if (_gpu.IsEnabled) _gpu.IsChecked = s.Gpu;
            _opaqueFmt.SelectedIndex = s.OpaqueFmt; _oneBitFmt.SelectedIndex = s.OneBitFmt;
            _translucentFmt.SelectedIndex = s.TranslucentFmt; _normalFmt.SelectedIndex = s.NormalFmt;
            _quality.SelectedIndex = s.Quality;
            if (s.Parallelism >= 0 && s.Parallelism < _parallelism.Items.Count) _parallelism.SelectedIndex = s.Parallelism;
            _fixBadSize.IsChecked = s.FixBadSize; _convertLoose.IsChecked = s.ConvertLoose;
            _onlyIfSmaller.IsChecked = s.OnlyIfSmaller; _skipOptimal.IsChecked = s.SkipOptimal;
            _keepTimestamps.IsChecked = s.KeepTimestamps; _normalAsBc5.IsChecked = s.NormalAsBc5;
            foreach (var p in s.Preserve) _preserveList.Items.Add(p);
            if (s.LastFolder is { Length: > 0 } && Directory.Exists(s.LastFolder)) SetRoot(s.LastFolder);
        }
        catch { /* corrupt/missing settings — just start fresh */ }
    }

    private void SaveSettings()
    {
        try
        {
            var s = new SavedSettings
            {
                LastFolder = _root, MaxSize = _maxSize.SelectedIndex,
                Output = _output.SelectedIndex, Mips = _mips.SelectedIndex, Flat = _flat.SelectedIndex,
                Backup = _backup.IsChecked == true, DeleteJunk = _deleteJunk.IsChecked == true, Gpu = _gpu.IsChecked == true,
                OpaqueFmt = _opaqueFmt.SelectedIndex, OneBitFmt = _oneBitFmt.SelectedIndex,
                TranslucentFmt = _translucentFmt.SelectedIndex, NormalFmt = _normalFmt.SelectedIndex,
                Quality = _quality.SelectedIndex, Parallelism = _parallelism.SelectedIndex,
                FixBadSize = _fixBadSize.IsChecked == true, ConvertLoose = _convertLoose.IsChecked == true,
                OnlyIfSmaller = _onlyIfSmaller.IsChecked == true, SkipOptimal = _skipOptimal.IsChecked == true,
                KeepTimestamps = _keepTimestamps.IsChecked == true, NormalAsBc5 = _normalAsBc5.IsChecked == true,
                Preserve = _preserveList.Items.Cast<string>().ToList()
            };
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s));
        }
        catch { /* best-effort */ }
    }

    // ------------------------------------------------------------------ input
    private static bool HasFolder(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) &&
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } p && Directory.Exists(p[0]);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0 && Directory.Exists(paths[0]))
            SetRoot(paths[0]);
    }

    private void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to optimize" };
        if (dlg.ShowDialog() == true) SetRoot(dlg.FolderName);
    }

    private void SetRoot(string path)
    {
        _root = path;
        _dropText.Text = path + "   —   click to change";
        _start.IsEnabled = true;
        _status.Text = "Ready.";
    }

    // ------------------------------------------------------------------ run
    private OrdenadorOptions BuildOptions()
    {
        var opt = new OrdenadorOptions();
        opt.MaxSize = _maxSize.SelectedIndex switch { 1 => 1024, 2 => 2048, 3 => 4096, _ => 0 };
        opt.Output = _output.SelectedIndex switch { 1 => OutputContainer.ForceDds, 2 => OutputContainer.ForceKtx2, _ => OutputContainer.KeepSource };
        opt.Mips = _mips.SelectedIndex switch { 1 => MipmapMode.Rebuild, 2 => MipmapMode.Remove, _ => MipmapMode.MakeIfMissing };
        opt.FlatFillSize = _flat.SelectedIndex switch { 1 => 16, 2 => 8, 3 => 4, _ => 0 };
        opt.Backup = _backup.IsChecked == true;
        opt.DryRun = _dryRun.IsChecked == true;
        opt.DeleteJunk = _deleteJunk.IsChecked == true;
        opt.UseGpu = _gpu.IsChecked == true;
        opt.OpaqueFormat = FormatChoices[_opaqueFmt.SelectedIndex];
        opt.OneBitFormat = FormatChoices[_oneBitFmt.SelectedIndex];
        opt.TranslucentFormat = FormatChoices[_translucentFmt.SelectedIndex];
        opt.NormalMapFormat = FormatChoices[_normalFmt.SelectedIndex];
        opt.Quality = _quality.SelectedIndex switch { 0 => CompressionQuality.Fast, 2 => CompressionQuality.BestQuality, _ => CompressionQuality.Balanced };
        opt.Parallelism = _parallelism.SelectedIndex + 1;
        opt.FixBadSize = _fixBadSize.IsChecked == true;
        opt.ConvertLooseToDds = _convertLoose.IsChecked == true;
        opt.OnlyIfSmaller = _onlyIfSmaller.IsChecked == true;
        opt.SkipAlreadyOptimal = _skipOptimal.IsChecked == true;
        opt.KeepTimestamps = _keepTimestamps.IsChecked == true;
        opt.NormalMapsAsBc5 = _normalAsBc5.IsChecked == true;
        opt.Preserve.AddRange(_preserveList.Items.Cast<string>());
        return opt;
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }
        if (_root is null) return;

        var opt = BuildOptions();
        _failures.Clear();
        _stats.Text = "";
        SetRunning(true);

        var cts = _cts = new CancellationTokenSource();
        int nOpt = 0, nSkip = 0, nFail = 0;
        long saved = 0;
        var recent = new Queue<string>();          // rolling window of recent lines (bounded)
        var uiClock = System.Diagnostics.Stopwatch.StartNew();
        long lastUi = 0;

        var progress = new Progress<BatchProgress>(p =>
        {
            var r = p.Last;
            switch (r.Action)
            {
                case OptimizeAction.Optimized: nOpt++; saved += r.Saved; break;
                case OptimizeAction.Skipped: nSkip++; break;
                default: nFail++; break;
            }

            // Failures are always kept (they're rare and important).
            if (r.Action == OptimizeAction.Failed)
                Push(recent, $"FAIL  {Path.GetFileName(r.Path)}  —  {r.Message}");

            // Throttle the (relatively) expensive text updates to ~12 fps so a 190k-file
            // run stays responsive; always update on the final item.
            if (uiClock.ElapsedMilliseconds - lastUi < 80 && p.Done != p.Total) return;
            lastUi = uiClock.ElapsedMilliseconds;

            _bar.Maximum = p.Total;
            _bar.Value = p.Done;
            string tag = r.Action == OptimizeAction.Optimized ? "opt " : r.Action == OptimizeAction.Skipped ? "skip" : "FAIL";
            _status.Text = $"{p.Done:N0}/{p.Total:N0}  ·  {tag}  ·  {Path.GetFileName(r.Path)}";
            _stats.Text = $"✓ {nOpt:N0} optimized   ·   {nSkip:N0} skipped   ·   {nFail:N0} failed   ·   saved {Mb(saved)}";

            if (r.Action != OptimizeAction.Failed) Push(recent, $"{tag}  {Path.GetFileName(r.Path)}  —  {r.Message}");
            _failures.Text = string.Join("\n", recent);
        });

        try
        {
            var report = await Task.Run(() => BatchOptimizer.Run(_root, opt, progress, cts.Token), cts.Token);
            _bar.Value = _bar.Maximum;
            string junk = report.Deleted > 0 ? $"   ·   {report.Deleted:N0} junk deleted" : "";
            _stats.Text = $"✓ {report.Optimized:N0} optimized   ·   {report.Skipped:N0} skipped   ·   {report.Failed:N0} failed{junk}   ·   saved {Mb(report.Saved)} ({report.SavedPercent:0.0}%)";
            _status.Text = $"Done in {report.Elapsed.TotalSeconds:0.0}s" + (opt.DryRun ? "   [dry run — nothing written]" : "");

            if (report.Failed == 0 && report.Optimized == 0)
                _failures.Text =
                    "Nothing to change — every texture is already in an optimal format with mipmaps.\r\n\r\n" +
                    "That's expected for 'Safe' on modern MSFS content (it's already BCn/KTX2).\r\n" +
                    "To actually save VRAM, set a Max size (e.g. 4096 or 2048) to downscale oversized textures,\r\n" +
                    "or pick the Max/Medium preset. Use 'Dry run' first to preview.";
        }
        catch (OperationCanceledException) { _status.Text = $"Cancelled.  ({nOpt:N0} optimized, {nSkip:N0} skipped so far)"; }
        catch (Exception ex) { _status.Text = "Error: " + ex.Message; }
        finally { SetRunning(false); }

        static void Push(Queue<string> q, string line)
        {
            q.Enqueue(line);
            while (q.Count > 120) q.Dequeue();     // bounded — never the classic tool's runaway log
        }
    }

    private void SetRunning(bool running)
    {
        if (!running) { _cts?.Dispose(); _cts = null; }
        _start.Content = running ? "Cancel" : "Start";
        _drop.IsEnabled = _maxSize.IsEnabled = _output.IsEnabled =
            _mips.IsEnabled = _flat.IsEnabled = _backup.IsEnabled = _dryRun.IsEnabled =
            _deleteJunk.IsEnabled = _opaqueFmt.IsEnabled = _oneBitFmt.IsEnabled =
            _translucentFmt.IsEnabled = _normalFmt.IsEnabled = _preserveInput.IsEnabled =
            _preserveList.IsEnabled = _quality.IsEnabled = _parallelism.IsEnabled =
            _fixBadSize.IsEnabled = _convertLoose.IsEnabled = _onlyIfSmaller.IsEnabled =
            _skipOptimal.IsEnabled = _keepTimestamps.IsEnabled = _normalAsBc5.IsEnabled = !running;
        if (Ordenador.Core.Gpu.GpuBc7Encoder.Shared is { Available: true }) _gpu.IsEnabled = !running;
        if (!running) _bar.Value = 0;
    }

    private static string Mb(long b) => $"{b / 1024.0 / 1024.0:0.0} MB";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void DarkTitleBar()
    {
        int on = 1;
        var hwnd = new WindowInteropHelper(this).Handle;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
    }
}
