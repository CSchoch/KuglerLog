using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using KuglerLog.Helpers;
using KuglerLog.Models;
using KuglerLog.Services;

namespace KuglerLog.Views;

/// <summary>One signal in the selection list and, if selected, in the list of values.</summary>
public sealed partial class TraceChoice(TraceSignal signal) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LabelWithCount))]
    private TraceSignal _signal = signal;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private Pen? _pen;
    [ObservableProperty] private string _first = "";
    [ObservableProperty] private string _second = "";
    [ObservableProperty] private string _difference = "";
    [ObservableProperty] private bool _hasDifference;

    public string Label => Signal.Label;
    public string LabelWithCount => $"{Label}  ({Signal.Count.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))})";
}

/// <summary>Shows values from the data messages as curves, similar to the SIMOTION trace.</summary>
public partial class TraceWindow : Window
{
    private readonly Func<CancellationToken, Task<TraceData?>> _read;
    private readonly CancellationTokenSource _closed = new();
    private readonly List<TraceChoice> _choices = [];
    private readonly List<TraceChoice> _selected = []; // in the order of selection
    private List<TraceCurve> _curves = [];
    private TraceData _data = TraceData.Empty;
    private string? _wanted; // signal to show as soon as the values are there

    /// <summary>The user has clicked the mark of a message.</summary>
    public event EventHandler<int>? RowChosen;

    /// <summary>Done when the values have been read for the first time.</summary>
    internal Task FirstRead { get; }

    /// <param name="read">Reads the values in the background; null if nothing has changed.</param>
    /// <param name="isLive">True if entries are still being added, then the values are read again and again.</param>
    public TraceWindow(Func<CancellationToken, Task<TraceData?>> read, bool isLive)
    {
        InitializeComponent();
        _read = read;
        view.CursorsMoved   += (_, _) => ShowValues();
        view.MessageClicked += (_, row) => RowChosen?.Invoke(this, row);
        Closed += (_, _) => _closed.Cancel();
        FirstRead = ReadAsync();
        _ = FollowAsync(isLive);
    }

    private async Task FollowAsync(bool isLive)
    {
        await FirstRead;
        if (_choices.Count > 0 && _selected.Count == 0 && !_closed.IsCancellationRequested) btSignals.IsChecked = true;
        long duration = 0;
        while (isLive && !_closed.IsCancellationRequested)
        {
            // A long list on a slow PC is read less often
            try { await Task.Delay((int)Math.Clamp(duration * 5, 1000, 60_000), _closed.Token); }
            catch (OperationCanceledException) { return; }
            long start = Environment.TickCount64;
            await ReadAsync();
            duration = Environment.TickCount64 - start;
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            var data = await _read(_closed.Token);
            if (_closed.IsCancellationRequested) return;
            if (data is not null) SetData(data);
            ShowHint();
        }
        catch (Exception) when (_closed.IsCancellationRequested) { /* the window is closed */ }
        catch (AggregateException ex) // from several threads, for example if a USB stick was removed
        {
            tbHint.Text = $"Werte können nicht gelesen werden: {FileErrorText.Describe(ex.InnerException!)}";
        }
    }

    private void SetData(TraceData data)
    {
        _data = data;
        var known = _choices.ToDictionary(c => (c.Signal.Source, c.Signal.Name));
        var found = new HashSet<(string, string)>();
        foreach (var signal in data.Signals)
        {
            found.Add((signal.Source, signal.Name));
            if (known.TryGetValue((signal.Source, signal.Name), out var choice)) choice.Signal = signal;
            else _choices.Add(NewChoice(signal));
        }
        // A selected signal stays when its last value has left the list
        _choices.RemoveAll(c => !c.IsSelected && !found.Contains((c.Signal.Source, c.Signal.Name)));
        foreach (var gone in _choices.Where(c => !found.Contains((c.Signal.Source, c.Signal.Name))))
            gone.Signal = new TraceSignal(gone.Signal.Name, gone.Signal.Source, 0) { IsBit = gone.Signal.IsBit };

        view.SetData(data);
        ShowCurves();
        ShowChoices();
        if (_wanted is not null) ShowSignal(_wanted);
    }

    private TraceChoice NewChoice(TraceSignal signal)
    {
        var choice = new TraceChoice(signal);
        choice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(TraceChoice.IsSelected)) return;
            if (choice.IsSelected)
            {
                choice.Pen = FreePen();
                _selected.Add(choice);
            }
            else _selected.Remove(choice);
            lbValues.ItemsSource = _selected.ToList();
            btSave.IsEnabled = _selected.Count > 0;
            ShowCurves();
            ShowHint();
        };
        return choice;
    }

    // ── Signals ───────────────────────────────────────────────────────────────

    /// <summary>Selects the signals with this name.</summary>
    public void ShowSignal(string name)
    {
        _wanted = name;
        var matching = _choices.Where(c => c.Signal.Name == name).ToList();
        foreach (var choice in matching) choice.IsSelected = true;
        if (matching.Count > 0) _wanted = null;
    }

    private void SignalList_Opened(object sender, EventArgs e)
    {
        btSignals.IsHitTestVisible = false; // a click on the button closes the list and must not open it again
        tbSignal.Focus();
    }

    private void SignalList_Closed(object sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => btSignals.IsHitTestVisible = true);

    private void SignalList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        btSignals.IsChecked = false;
        e.Handled = true;
    }

    private void TbSignal_TextChanged(object sender, TextChangedEventArgs e) => ShowChoices();

    private void ShowChoices()
    {
        var shown = _choices.Where(c => c.Label.Contains(tbSignal.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        // A new list would lose the position in it
        if (lbSignals.ItemsSource is not List<TraceChoice> old || !old.SequenceEqual(shown)) lbSignals.ItemsSource = shown;
    }

    private void LbSignals_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || lbSignals.SelectedItem is not TraceChoice choice) return;
        choice.IsSelected = !choice.IsSelected;
        e.Handled = true;
    }

    // Colours that can also be told apart with a colour vision deficiency, for a light and a dark
    // background. From the ninth signal on they repeat with a dashed line.
    private static readonly string[] Light = ["#257DE0", "#F47230", "#00B894", "#F2A600", "#EE7FAC", "#008A17", "#6A4CE2", "#EC4647"];
    private static readonly string[] Dark  = ["#338CED", "#E76624", "#00A888", "#D28E05", "#E24D8B", "#0AAC23", "#9887EF", "#EB6263"];

    /// <summary>The first look that no other selected signal has, so that a signal keeps its colour.</summary>
    private Pen FreePen()
    {
        int number = 0;
        while (_selected.Any(s => (int)s.Pen!.GetValue(NumberProperty) == number)) number++;
        var background = SystemColors.WindowColor;
        var colors = background.R + background.G + background.B < 384 ? Dark : Light;
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[number % colors.Length])), 1.75)
        {
            LineJoin  = PenLineJoin.Round,
            DashStyle = number < colors.Length ? DashStyles.Solid : new DashStyle([4, 2], 0)
        };
        pen.SetValue(NumberProperty, number);
        pen.Freeze();
        return pen;
    }

    private static readonly DependencyProperty NumberProperty =
        DependencyProperty.RegisterAttached("Number", typeof(int), typeof(TraceWindow));

    // ── Curves and values ─────────────────────────────────────────────────────

    private void Layout_Checked(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) ShowCurves();
    }

    private void ShowCurves()
    {
        _curves = _selected.Select(c => _data.Curve(c.Signal)).ToList();
        view.SetCurves(_curves, _selected.Select(c => c.Pen!).ToList(), rbOverlay.IsChecked == true);
        ShowValues();
    }

    private void ShowValues()
    {
        for (int i = 0; i < _curves.Count; i++)
        {
            var choice = _selected[i];
            double? first = _curves[i].ValueAt(view.Cursor1), second = _curves[i].ValueAt(view.Cursor2);
            bool isBit = choice.Signal.IsBit;
            choice.First         = TraceScale.Value(first, isBit);
            choice.Second        = TraceScale.Value(second, isBit);
            choice.HasDifference = !isBit;
            choice.Difference    = isBit ? "" : TraceScale.Value(second - first, false);
        }
        tbCursors.Text = _data.End == 0 ? ""
            : $"T1  {LogEntry.FormatAdded(new DateTime(view.Cursor1), true)}     T2  {LogEntry.FormatAdded(new DateTime(view.Cursor2), true)}     "
              + $"Δt  {TraceScale.Duration(view.Cursor2 - view.Cursor1)}";
    }

    private void ShowHint()
    {
        tbHint.Visibility = _selected.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        tbHint.Text = _choices.Count > 0 ? "Unter „Signale…“ die Werte auswählen, die als Kurve erscheinen sollen."
            : "Keine Werte gefunden. Kurven gibt es für Zahlen und TRUE/FALSE, die der Decoder als „Name: Wert“ ausgibt.";
    }

    /// <summary>Puts the cursor T1 on the time of an entry.</summary>
    public void ShowRow(int row)
    {
        if (_data.TimeOf(row) is var time and > 0) view.ShowTime(time);
    }

    private void BtAll_Click(object sender, RoutedEventArgs e) => view.ShowAll();

    private void BtCursors_Click(object sender, RoutedEventArgs e) => view.PlaceCursors();

    // ── Save ──────────────────────────────────────────────────────────────────

    private void BtSave_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Filter     = "Bild (*.png)|*.png|Tabelle für Excel (*.csv)|*.csv",
            DefaultExt = ".png",
            Title      = "Sichtbaren Bereich speichern",
            FileName   = $"Kurven_{new DateTime(view.From):yyyy-MM-dd_HH-mm-ss}"
        };
        if (sfd.ShowDialog(this) == true) SaveTo(sfd.FileName);
    }

    internal void SaveTo(string path)
    {
        try
        {
            if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
                TraceExportService.WriteTable(path, _curves, view.From, view.To);
            else SavePicture(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"{FileErrorText.Describe(ex)}:\n{path}", "Speichern", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SavePicture(string path)
    {
        const double scale = 2; // sharp in a document too
        var bitmap = new RenderTargetBitmap((int)(picture.ActualWidth * scale), (int)(picture.ActualHeight * scale),
                                            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        // Through a brush, because the element itself would be moved by its place in the window
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(picture), null, new Rect(0, 0, picture.ActualWidth, picture.ActualHeight));
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
}
