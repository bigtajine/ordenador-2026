using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ordenador.Core;

namespace Ordenador.Gui;

public sealed class MainWindow : Window
{
    private readonly Border _drop;
    private readonly TextBlock _dropText;
    private readonly ComboBox _preset = new();
    private readonly ComboBox _maxSize = new();
    private readonly ComboBox _output = new();
    private readonly CheckBox _backup = new() { Content = "Backup (.bak)", IsChecked = false };
    private readonly CheckBox _dryRun = new() { Content = "Dry run", IsChecked = false };
    private readonly Button _start = new() { Content = "Start", IsEnabled = false, Padding = new Thickness(24, 6, 24, 6) };
    private readonly ProgressBar _bar = new() { Height = 22, Minimum = 0, Maximum = 1 };
    private readonly TextBlock _status = new() { Text = "Drop a folder to begin.", Margin = new Thickness(0, 6, 0, 0) };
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
        Title = "Ordenador 2026";
        Width = 640; Height = 520; MinWidth = 520; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x25, 0x27, 0x2b));
        Foreground = Brushes.White;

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

        _start.Click += OnStart;

        Content = BuildLayout();
    }

    private UIElement BuildLayout()
    {
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(_drop);

        var opts = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        opts.Children.Add(Labeled("Preset", _preset, 190));
        opts.Children.Add(Labeled("Max size", _maxSize, 110));
        opts.Children.Add(Labeled("Output", _output, 130));
        var checks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 4) };
        _backup.Margin = new Thickness(0, 0, 12, 0);
        checks.Children.Add(_backup); checks.Children.Add(_dryRun);
        opts.Children.Add(checks);
        root.Children.Add(opts);

        root.Children.Add(_start);
        root.Children.Add(_bar);
        root.Children.Add(_status);
        root.Children.Add(new TextBlock { Text = "Notes / failures", Margin = new Thickness(0, 12, 0, 4), Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)) });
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
        opt.Backup = _backup.IsChecked == true;
        opt.DryRun = _dryRun.IsChecked == true;
        return opt;
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }
        if (_root is null) return;

        var opt = BuildOptions();
        _failures.Clear();
        SetRunning(true);

        var cts = _cts = new CancellationTokenSource();
        var failLines = new List<string>();
        var progress = new Progress<BatchProgress>(p =>
        {
            _bar.Maximum = p.Total;
            _bar.Value = p.Done;
            _status.Text = $"{p.Done}/{p.Total}  ·  {Path.GetFileName(p.Last.Path)}";
            if (p.Last.Action == OptimizeAction.Failed && failLines.Count < 400)
            {
                failLines.Add($"FAIL  {p.Last.Path}\n      {p.Last.Message}");
                _failures.Text = string.Join("\n", failLines);
            }
        });

        try
        {
            var report = await Task.Run(() => BatchOptimizer.Run(_root, opt, progress, cts.Token), cts.Token);
            _status.Text =
                $"Done in {report.Elapsed.TotalSeconds:0.0}s  ·  optimized {report.Optimized}, skipped {report.Skipped}, failed {report.Failed}  ·  " +
                $"{Mb(report.OldBytes)} → {Mb(report.NewBytes)} (saved {report.SavedPercent:0.0}%)" + (opt.DryRun ? "  [dry run]" : "");
            if (report.Failed == 0 && failLines.Count == 0)
                _failures.Text = "No problems. 🎉";
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled."; }
        catch (Exception ex) { _status.Text = "Error: " + ex.Message; }
        finally { SetRunning(false); }
    }

    private void SetRunning(bool running)
    {
        if (!running) { _cts?.Dispose(); _cts = null; }
        _start.Content = running ? "Cancel" : "Start";
        _drop.IsEnabled = _preset.IsEnabled = _maxSize.IsEnabled = _output.IsEnabled =
            _backup.IsEnabled = _dryRun.IsEnabled = !running;
        if (!running) _bar.Value = 0;
    }

    private static string Mb(long b) => $"{b / 1024.0 / 1024.0:0.0} MB";
}
