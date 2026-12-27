using System.Collections.ObjectModel;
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
    [ObservableProperty] private string _low = "";
    [ObservableProperty] private string _high = "";

    public string Label => Signal.Label;
    public string LabelWithCount => $"{Label}  ({Signal.Count.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))})";
}

/// <summary>Shows values from the data messages as curves, similar to the SIMOTION trace.</summary>
public partial class TraceWindow : Window
{
    private readonly Func<CancellationToken, Task<TraceData?>> _read;
    private readonly CancellationTokenSource _closed = new();
    private readonly List<TraceChoice> _choices = [];
    private readonly ObservableCollection<TraceChoice> _selected = []; // in the order of selection
    private List<TraceCurve> _curves = [];
    private TraceData _data = TraceData.Empty;
    private readonly bool _isLive;
    private bool _isRunning = true;
    private readonly BookmarkList _bookmarks;
    private string? _wanted; // signal to show as soon as the values are there

    /// <summary>The user has clicked the mark of a message.</summary>
    public event EventHandler<int>? RowChosen;

    /// <summary>Done when the values have been read for the first time.</summary>
    internal Task FirstRead { get; }

    /// <param name="read">Reads the values in the background; null if nothing has changed.</param>
    /// <param name="isLive">True if entries are still being added, then the values are read again and again.</param>
    /// <param name="bookmarks">Bookmarks to show and to change.</param>
    public TraceWindow(Func<CancellationToken, Task<TraceData?>> read, bool isLive, BookmarkList bookmarks)
    {
        InitializeComponent();
        (_read, _isLive, _bookmarks) = (read, isLive, bookmarks);
        lbValues.ItemsSource = _selected;
        endless.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;
        cbWindow.ItemsSource = TimeWindows;
        cbWindow.SelectedIndex = 0;
        (btTracks.IsChecked, miCommon.IsChecked, miPoints.IsChecked, miLight.IsChecked) = _look;
        ApplyLook();
        ShowState();
        view.CursorsMoved   += (_, _) => ShowValues();
        view.RangeChanged   += (_, _) => ShowRange();
        view.CurveClicked   += (_, curve) => lbValues.SelectedIndex = curve;
        timeBar.Changed     += (_, part) => ChooseTime(part.From, part.To);
        valueBar.Changed    += (_, part) => ChooseValues(part.From, part.To);
        view.MessageClicked += (_, row) => RowChosen?.Invoke(this, row);
        _bookmarks.Changed  += ShowBookmarks;
        ShowBookmarks(this, EventArgs.Empty);
        Closed += (_, _) =>
        {
            _closed.Cancel();
            _bookmarks.Changed -= ShowBookmarks;
        };
        FirstRead = ReadAsync();
        _ = FollowAsync();
    }

    private async Task FollowAsync()
    {
        await FirstRead;
        if (_choices.Count > 0 && _selected.Count == 0 && !_closed.IsCancellationRequested) btSignals.IsChecked = true;
        long duration = 0;
        while (_isLive && !_closed.IsCancellationRequested)
        {
            // A long list on a slow PC is read less often
            try { await Task.Delay((int)Math.Clamp(duration * 5, 1000, 60_000), _closed.Token); }
            catch (OperationCanceledException) { return; }
            if (!_isRunning) continue;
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
            if (data is not null && (_isRunning || _data.End == 0))
            {
                var loaded = new Dictionary<(string, string, bool), TraceCurve>();
                var wanted = _selected.Select(c => c.Signal.Key).ToHashSet();
                foreach (var signal in data.Signals.Where(s => s.IsSampled && wanted.Contains(s.Key)))
                    loaded[signal.Key] = await data.CurveAsync(signal, _closed.Token);
                if (_closed.IsCancellationRequested) return;
                _loaded = loaded;
                SetData(data);
            }
            ShowHint();
        }
        catch (Exception) when (_closed.IsCancellationRequested) { /* the window is closed */ }
        catch (AggregateException ex) // from several threads, for example if a USB stick was removed
        {
            ShowError(ex);
        }
    }

    private void ShowError(AggregateException ex)
    {
        tbHint.Text = $"Werte können nicht gelesen werden: {FileErrorText.Describe(ex.InnerException!)}";
        tbHint.Visibility = Visibility.Visible;
    }

    // Curves of sampled signals. They are read when they are needed, because there can be very many values.
    private Dictionary<(string, string, bool), TraceCurve> _loaded = [];
    private bool _isLoading;

    private async Task LoadSamplesAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        try
        {
            while (_selected.FirstOrDefault(c => c.Signal.IsSampled && !_loaded.ContainsKey(c.Signal.Key)) is { } choice)
            {
                var (data, signal) = (_data, choice.Signal);
                var curve = await data.CurveAsync(signal, _closed.Token);
                if (data != _data) continue; // newer values have arrived in the meantime
                _loaded[signal.Key] = curve;
                ShowCurves();
            }
        }
        catch (Exception) when (_closed.IsCancellationRequested) { /* the window is closed */ }
        catch (AggregateException ex) { ShowError(ex); }
        finally { _isLoading = false; }
    }

    /// <summary>Done when the curves of all selected signals are there.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private void SetData(TraceData data)
    {
        _data = data;
        var known = _choices.ToDictionary(c => c.Signal.Key);
        var found = new HashSet<(string, string, bool)>();
        foreach (var signal in data.Signals)
        {
            found.Add(signal.Key);
            if (known.TryGetValue(signal.Key, out var choice)) choice.Signal = signal;
            else _choices.Add(NewChoice(signal));
        }
        // A selected signal stays when its last value has left the list
        _choices.RemoveAll(c => !c.IsSelected && !found.Contains(c.Signal.Key));
        foreach (var gone in _choices.Where(c => !found.Contains(c.Signal.Key)))
            gone.Signal = new TraceSignal(gone.Signal.Name, gone.Signal.Source, 0, gone.Signal.IsSampled) { IsBit = gone.Signal.IsBit, Unit = gone.Signal.Unit };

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
            if (lbValues.SelectedIndex < 0) lbValues.SelectedIndex = 0; // the axis belongs to it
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

    private void LbValues_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) MiRemove_Click(sender, e);
    }

    private void MiRemove_Click(object sender, RoutedEventArgs e)
    {
        if (lbValues.SelectedItem is TraceChoice choice) choice.IsSelected = false;
    }

    // Colours that can also be told apart with a colour vision deficiency, for a light and a black
    // background. The black one starts like the SIMOTION trace. From the ninth signal on they repeat with a dashed line.
    private static readonly string[] Light = ["#257DE0", "#F47230", "#00B894", "#F2A600", "#EE7FAC", "#008A17", "#6A4CE2", "#EC4647"];
    private static readonly string[] Dark  = ["#FF7F3F", "#F2F200", "#1FB141", "#FF5CC8", "#F04848", "#3AA0FF", "#20D0D0", "#B48CFF"];

    /// <summary>The first look that no other selected signal has, so that a signal keeps its colour.</summary>
    private Pen FreePen()
    {
        int number = 0;
        while (_selected.Any(s => NumberOf(s) == number)) number++;
        return MakePen(number);
    }

    private static int NumberOf(TraceChoice choice) => (int)choice.Pen!.GetValue(NumberProperty);

    private Pen MakePen(int number)
    {
        var window = SystemColors.WindowColor;
        bool isLight = SystemParameters.HighContrast ? window.R + window.G + window.B >= 384 : miLight.IsChecked;
        var colors = isLight ? Light : Dark;
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[number % colors.Length])), 1.5)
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

    // Kept until the program ends
    private static (bool Tracks, bool Common, bool Points, bool Light) _look = (false, false, true, false);

    internal static void ResetLook() => _look = (false, false, true, false);

    private void Look_Click(object sender, RoutedEventArgs e) => ApplyLook();

    private void ApplyLook()
    {
        _look = (btTracks.IsChecked == true, miCommon.IsChecked, miPoints.IsChecked, miLight.IsChecked);
        (view.InTracks, view.HasCommonScale, view.ShowsPoints, view.IsLight) = _look;
        foreach (var choice in _selected) choice.Pen = MakePen(NumberOf(choice));
        ShowCurves();
    }

    private void ShowCurves()
    {
        _curves = _selected.Select(c => !c.Signal.IsSampled ? _data.Curve(c.Signal)
                                        : _loaded.GetValueOrDefault(c.Signal.Key) ?? new SampleCurve(new TraceSignal(c.Signal.Name, c.Signal.Source, 0, true)
                                                                                                    { IsBit = c.Signal.IsBit, Unit = c.Signal.Unit }, []))
                           .ToList();
        view.SetCurves(_curves, _selected.Select(c => c.Pen!).ToList(), lbValues.SelectedIndex);
        ShowValues();
        if (!_isLoading) Loading = LoadSamplesAsync();
    }

    private void LbValues_SelectionChanged(object sender, SelectionChangedEventArgs e) => view.Select(lbValues.SelectedIndex);

    private void ShowValues()
    {
        for (int i = 0; i < _curves.Count; i++)
        {
            var choice = _selected[i];
            double? first = _curves[i].ValueAt(view.Cursor1), second = _curves[i].ValueAt(view.Cursor2);
            bool isBit = choice.Signal.IsBit;
            choice.First      = TraceScale.Value(first, isBit);
            choice.Second     = TraceScale.Value(second, isBit);
            choice.Difference = isBit ? "" : TraceScale.Value(second - first, false);
        }
        tbCursors.Text = _data.End == 0 ? ""
            : $"t1  {LogEntry.FormatAdded(new DateTime(view.Cursor1), true)}     t2  {LogEntry.FormatAdded(new DateTime(view.Cursor2), true)}     "
              + $"Δt  {TraceScale.Duration(view.Cursor2 - view.Cursor1)}";
    }

    // ── Visible range ─────────────────────────────────────────────────────────

    private void ShowRange()
    {
        double whole = view.FullTo - view.FullFrom;
        timeBar.Show((view.From - view.FullFrom) / whole, (view.To - view.FullFrom) / whole);

        int axis = view.AxisCurve;
        valueBar.IsEnabled = axis >= 0;
        if (axis < 0) valueBar.Show(0, 1);
        else
        {
            var (low, high) = view.ScaleOf(axis);
            var all = view.WholeScale(axis);
            valueBar.Show((low - all.Low) / (all.High - all.Low), (high - all.Low) / (all.High - all.Low));
        }
        // While signals are added or removed, the list is ahead of the curves
        for (int i = 0; i < _curves.Count && _curves.Count == _selected.Count; i++)
        {
            var (low, high) = view.ScaleOf(i);
            bool isBit = _selected[i].Signal.IsBit;
            _selected[i].Low  = isBit ? "" : TraceScale.ValueLabel(low, (high - low) / 100);
            _selected[i].High = isBit ? "" : TraceScale.ValueLabel(high, (high - low) / 100);
        }
    }

    private void ChooseTime(double from, double to)
    {
        double whole = view.FullTo - view.FullFrom;
        view.SetRange(view.FullFrom + (long)(from * whole), view.FullFrom + (long)(to * whole));
    }

    private void ChooseValues(double from, double to)
    {
        if (view.AxisCurve is < 0) return;
        var (low, high) = view.WholeScale(view.AxisCurve);
        view.SetScale(view.AxisCurve, low + from * (high - low), low + to * (high - low));
    }

    // ── Endless trace ─────────────────────────────────────────────────────────

    /// <summary>Time that is visible while the curves run along; null for everything.</summary>
    public sealed record TimeWindow(string Text, TimeSpan? Length);

    private static readonly TimeWindow[] TimeWindows =
    [
        new("Alles", null), new("10 s", TimeSpan.FromSeconds(10)), new("1 min", TimeSpan.FromMinutes(1)),
        new("5 min", TimeSpan.FromMinutes(5)), new("15 min", TimeSpan.FromMinutes(15)), new("1 h", TimeSpan.FromHours(1)),
        new("8 h", TimeSpan.FromHours(8))
    ];

    private void BtStart_Click(object sender, RoutedEventArgs e)
    {
        _isRunning = true;
        ShowState();
        ShowNewest();
        _ = ReadAsync(); // what has arrived in the meantime
    }

    private void BtStop_Click(object sender, RoutedEventArgs e)
    {
        _isRunning = false;
        ShowState();
    }

    private void ShowState()
    {
        tbState.Text = _isRunning ? "Endlostrace läuft" : "Endlostrace angehalten";
        btStop.IsEnabled = _isRunning;
    }

    private void CbWindow_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowNewest();

    private void ShowNewest()
    {
        if (_data.End == 0) return;
        if (((TimeWindow)cbWindow.SelectedItem).Length is { } length) view.ShowEnd(length.Ticks);
        else view.ShowAll();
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

    private void BtScale_Click(object sender, RoutedEventArgs e) => view.ScaleAutomatically();

    private void BtBack_Click(object sender, RoutedEventArgs e) => view.ZoomBack();

    private void BtCursors_Click(object sender, RoutedEventArgs e) => view.PlaceCursors();

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private Bookmark? _atMenu, _edited;

    private void ShowBookmarks(object? sender, EventArgs e) => view.SetBookmarks(_bookmarks.All);

    private bool IsSet(Bookmark? bookmark) => bookmark is not null && _bookmarks.All.Any(bookmark.IsSamePlace);

    private void View_ContextMenuOpening(object sender, ContextMenuEventArgs e) => PrepareMenu(new Point(e.CursorLeft, e.CursorTop));

    /// <summary>The menu offers what is possible at the place of the click.</summary>
    internal void PrepareMenu(Point at)
    {
        _atMenu = _data.End == 0 ? null : view.FindBookmark(view.TimeFor(at));
        miBookmark.IsEnabled        = _atMenu is not null;
        miBookmark.Header           = IsSet(_atMenu) ? "Lesezeichen bearbeiten…" : "Lesezeichen setzen…";
        miDeleteBookmark.Visibility = IsSet(_atMenu) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MiBookmark_Click(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => EditBookmark(_atMenu!)); // the closing menu would close it again

    private void MiDeleteBookmark_Click(object sender, RoutedEventArgs e) => DeleteBookmark(_atMenu!);

    private void BtBookmark_Click(object sender, RoutedEventArgs e) => EditAtCursor();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.B || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        EditAtCursor();
        e.Handled = true;
    }

    private void EditAtCursor()
    {
        if (_data.End == 0 || bookmarkEditor.IsOpen) return;
        view.ShowTime(view.Cursor1); // may be outside the visible range
        EditBookmark(view.FindBookmark(view.Cursor1));
    }

    private void EditBookmark(Bookmark bookmark, string error = "")
    {
        _edited = bookmark;
        long time = _data.TimeOf(bookmark);
        tbBookmarkTime.Text = LogEntry.FormatAdded(new DateTime(time), true);
        tbComment.Text = bookmark.Comment;
        btDeleteBookmark.Visibility = IsSet(bookmark) ? Visibility.Visible : Visibility.Collapsed;
        ShowBookmarkError(error);
        bookmarkEditor.HorizontalOffset = view.PositionOf(time) + 8;
        bookmarkEditor.VerticalOffset   = view.Diagram.Top + 24;
        bookmarkEditor.IsOpen = true;
        tbComment.Focus();
        tbComment.SelectAll();
    }

    private void BookmarkEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        bookmarkEditor.IsOpen = false;
        e.Handled = true;
    }

    private void BtSaveBookmark_Click(object sender, RoutedEventArgs e)
    {
        string error = _bookmarks.Set(_edited! with { Comment = tbComment.Text });
        ShowBookmarkError(error);
        bookmarkEditor.IsOpen = error != "";
    }

    private void BtDeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        bookmarkEditor.IsOpen = false;
        DeleteBookmark(_edited!);
    }

    private void DeleteBookmark(Bookmark bookmark)
    {
        if (_bookmarks.Remove(bookmark) is not "" and var error) EditBookmark(bookmark, error);
    }

    private void ShowBookmarkError(string error)
    {
        tbBookmarkError.Text = $"Nicht gespeichert: {error}";
        tbBookmarkError.Visibility = error == "" ? Visibility.Collapsed : Visibility.Visible;
    }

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
