using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BCnEncoder.Shared;
using Ordenador.Core;

namespace Ordenador.Gui;

public sealed class MainWindow : Window
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TexPress", "settings.json");

    private readonly Border _drop;
    private readonly TextBlock _dropText;
    private readonly ComboBox _preset = new();
    private readonly ComboBox _maxSize = new();
    private readonly ComboBox _output = new();
    private readonly ComboBox _mips = new();
    private readonly ComboBox _flat = new();
    private readonly CheckBox _backup = new() { Content = "Backup (.bak)", IsChecked = false };
    private readonly CheckBox _dryRun = new() { Content = "Dry run", IsChecked = false };
    private readonly CheckBox _deleteJunk = new() { Content = "Delete junk", IsChecked = false };
    private readonly CheckBox _gpu = new() { Content = "GPU BC7", IsChecked = true };

    // advanced / customization
    private readonly ComboBox _opaqueFmt = new();
    private readonly ComboBox _oneBitFmt = new();
    private readonly ComboBox _translucentFmt = new();
    private readonly ComboBox _normalFmt = new();
    private readonly ListBox _preserveList = new() { Height = 90 };
    private readonly TextBox _preserveInput = new() { Width = 220, Margin = new Thickness(0, 0, 6, 0) };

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

    private string? _root;
    private CancellationTokenSource? _cts;

    public MainWindow()
    {
        Title = "TexPress";
        Width = 780; Height = 620; MinWidth = 640; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x1b, 0x1d, 0x21));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Semibold, Segoe UI");

        _dropText = new TextBlock
        {
            Text = "⬇  Drop a game / scenery / textures folder here\n(or click to browse)",
            TextAlignment = TextAlignment.Center, FontSize = 15,
            Foreground = new SolidColorBrush(Color.FromRgb(0xbb, 0xbb, 0xbb)),
            VerticalAlignment = VerticalAlignment.Center
        };
        _drop = new Border
        {
            Height = 120, Margin = new Thickness(0, 0, 0, 12),
            Background = new SolidColorBrush(Color.FromRgb(0x2d, 0x30, 0x35)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x5a, 0x62)),
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
            AllowDrop = true, Child = _dropText, Cursor = System.Windows.Input.Cursors.Hand
        };
        _drop.Drop += OnDrop;
        _drop.DragEnter += (_, e) => { e.Effects = HasFolder(e) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _drop.DragOver += (_, e) => { e.Effects = HasFolder(e) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _drop.MouseLeftButtonUp += (_, _) => Browse();

        foreach (var p in new[] { "Safe (recompress in place)", "Medium (cap 2K)", "Max quality (BC7)", "Min (smallest)" })
            _preset.Items.Add(p);
        _preset.SelectedIndex = 0;
        foreach (var m in new[] { "No resize", "≤ 1024", "≤ 2048", "≤ 4096" }) _maxSize.Items.Add(m);
        _maxSize.SelectedIndex = 0;
        foreach (var o in new[] { "Keep container", "Force DDS", "Force KTX2" }) _output.Items.Add(o);
        _output.SelectedIndex = 0;
        foreach (var m in new[] { "Make if missing", "Rebuild (force)", "Remove" }) _mips.Items.Add(m);
        _mips.SelectedIndex = 0;
        foreach (var f in new[] { "Flat fills: off", "Flat → 16×16", "Flat → 8×8", "Flat → 4×4" }) _flat.Items.Add(f);
        _flat.SelectedIndex = 0;

        foreach (var c in new[] { _opaqueFmt, _oneBitFmt, _translucentFmt, _normalFmt })
            foreach (var f in FormatChoices) c.Items.Add(f);
        var safe = Preset.Safe();
        _opaqueFmt.SelectedIndex = FormatIndex(safe.OpaqueFormat);
        _oneBitFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);
        _translucentFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);
        _normalFmt.SelectedIndex = FormatIndex(CompressionFormat.Bc7);

        _preserveInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddPreservePattern(); };

        LoadSettings();

        _start.Click += OnStart;
        Closing += (_, _) => SaveSettings();

        Content = BuildLayout();
    }

    private UIElement BuildLayout()
    {
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(_drop);

        var opts = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        opts.Children.Add(Labeled("Preset", _preset, 180));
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
        root.Children.Add(opts);

        root.Children.Add(BuildAdvanced());

        root.Children.Add(_start);
        root.Children.Add(_bar);
        root.Children.Add(_status);
        root.Children.Add(_stats);
        root.Children.Add(new TextBlock { Text = "Activity  (recent files · failures)", Margin = new Thickness(0, 12, 0, 4), Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)) });
        root.Children.Add(_failures);
        return root;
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

    private UIElement BuildAdvanced()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var fmts = new WrapPanel();
        fmts.Children.Add(Labeled("Opaque", _opaqueFmt, 96));
        fmts.Children.Add(Labeled("Cutout alpha", _oneBitFmt, 96));
        fmts.Children.Add(Labeled("Translucent", _translucentFmt, 96));
        fmts.Children.Add(Labeled("Normal maps", _normalFmt, 96));
        panel.Children.Add(fmts);

        var preserveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
        var addBtn = new Button { Content = "Add", Padding = new Thickness(10, 2, 10, 2) };
        addBtn.Click += (_, _) => AddPreservePattern();
        preserveRow.Children.Add(new TextBlock { Text = "Never touch:  ", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)) });
        preserveRow.Children.Add(_preserveInput);
        preserveRow.Children.Add(addBtn);
        panel.Children.Add(preserveRow);
        panel.Children.Add(_preserveList);
        _preserveList.MouseDoubleClick += (_, _) => { if (_preserveList.SelectedItem is string s) _preserveList.Items.Remove(s); };

        return new Expander
        {
            Header = "Advanced (formats · never-touch patterns)",
            Foreground = new SolidColorBrush(Color.FromRgb(0xbb, 0xbb, 0xbb)),
            Margin = new Thickness(0, 0, 0, 10),
            Content = panel
        };
    }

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
        public List<string> Preserve { get; set; } = new();
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var s = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath));
            if (s is null) return;

            _preset.SelectedIndex = s.Preset; _maxSize.SelectedIndex = s.MaxSize; _output.SelectedIndex = s.Output;
            _mips.SelectedIndex = s.Mips; _flat.SelectedIndex = s.Flat;
            _backup.IsChecked = s.Backup; _deleteJunk.IsChecked = s.DeleteJunk;
            if (_gpu.IsEnabled) _gpu.IsChecked = s.Gpu;
            _opaqueFmt.SelectedIndex = s.OpaqueFmt; _oneBitFmt.SelectedIndex = s.OneBitFmt;
            _translucentFmt.SelectedIndex = s.TranslucentFmt; _normalFmt.SelectedIndex = s.NormalFmt;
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
                LastFolder = _root, Preset = _preset.SelectedIndex, MaxSize = _maxSize.SelectedIndex,
                Output = _output.SelectedIndex, Mips = _mips.SelectedIndex, Flat = _flat.SelectedIndex,
                Backup = _backup.IsChecked == true, DeleteJunk = _deleteJunk.IsChecked == true, Gpu = _gpu.IsChecked == true,
                OpaqueFmt = _opaqueFmt.SelectedIndex, OneBitFmt = _oneBitFmt.SelectedIndex,
                TranslucentFmt = _translucentFmt.SelectedIndex, NormalFmt = _normalFmt.SelectedIndex,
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
        _dropText.Text = "📁  " + path + "\n(click to change)";
        _start.IsEnabled = true;
        _status.Text = "Ready.";
    }

    // ------------------------------------------------------------------ run
    private OrdenadorOptions BuildOptions()
    {
        var opt = _preset.SelectedIndex switch
        {
            1 => Preset.Medium(),
            2 => Preset.Max(),
            3 => Preset.Min(),
            _ => Preset.Safe()
        };
        opt.MaxSize = _maxSize.SelectedIndex switch { 1 => 1024, 2 => 2048, 3 => 4096, _ => opt.MaxSize };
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
        _drop.IsEnabled = _preset.IsEnabled = _maxSize.IsEnabled = _output.IsEnabled =
            _mips.IsEnabled = _flat.IsEnabled = _backup.IsEnabled = _dryRun.IsEnabled =
            _deleteJunk.IsEnabled = _opaqueFmt.IsEnabled = _oneBitFmt.IsEnabled =
            _translucentFmt.IsEnabled = _normalFmt.IsEnabled = _preserveInput.IsEnabled =
            _preserveList.IsEnabled = !running;
        if (Ordenador.Core.Gpu.GpuBc7Encoder.Shared is { Available: true }) _gpu.IsEnabled = !running;
        if (!running) _bar.Value = 0;
    }

    private static string Mb(long b) => $"{b / 1024.0 / 1024.0:0.0} MB";
}
