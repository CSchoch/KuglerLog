using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PLCScribe.Models;

namespace PLCScribe.Views;

/// <summary>
/// Draws curves above a common time axis in the style of the SIMOTION trace: all in one diagram,
/// each with its own scale, and the axis belongs to the selected curve. TRUE/FALSE values and the
/// log messages are narrow tracks below, and so are the bookmarks if there are any. Two cursors measure.
/// </summary>
public sealed class TraceView : FrameworkElement
{
    private const double Left = 84, Right = 10, Top = 8, AxisHeight = 40, Gap = 6,
                         MinPlotHeight = 110, BitHeight = 24, MessageHeight = 20, BookmarkHeight = 20, RowHeight = 16;
    private const double GrabDistance = 5;
    private const long MinRange = 10 * TimeSpan.TicksPerMillisecond;

    private sealed record Lane(List<int> Curves, bool IsBit, Rect Area);

    private TraceData _data = TraceData.Empty;
    private IReadOnlyList<TraceCurve> _curves = [];
    private IReadOnlyList<Pen> _pens = [];
    private List<Lane> _lanes = [];
    private List<(Rect Area, int Curve)> _legend = [];
    private Rect _messages, _marked; // tracks of the messages and the bookmarks
    private readonly DrawingVisual _cursorLayer = new(); // moves without drawing the curves again

    public TraceView()
    {
        Focusable = true;
        ClipToBounds = true;
        AddVisualChild(_cursorLayer);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _cursorLayer;

    // ── Look ──────────────────────────────────────────────────────────────────

    private sealed record Look(Brush Frame, Brush Plot, Brush Text, Brush Grid, Brush Weak, Brush Error, Brush Star);

    private static readonly Look Black = new(Solid("#3C3C3C"), Brushes.Black, Solid("#E6E6E6"), Solid("#4C4C4C"), Solid("#8C8C8C"), Solid("#FF5A5A"), Solid("#FFD35C"));
    private static readonly Look White = new(Solid("#F0F0F0"), Brushes.White, Brushes.Black, Solid("#CFCFCF"), Solid("#767676"), Solid("#D13438"), Solid("#9A6700"));

    private Look Colors => SystemParameters.HighContrast
        ? new(SystemColors.WindowBrush, SystemColors.WindowBrush, SystemColors.WindowTextBrush, SystemColors.GrayTextBrush,
              SystemColors.GrayTextBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush)
        : IsLight ? White : Black;

    private static Brush Solid(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private bool _isLight, _inTracks, _hasCommonScale, _showsPoints = true;

    /// <summary>White instead of black background.</summary>
    public bool IsLight { get => _isLight; set { _isLight = value; Refresh(); } }

    /// <summary>One diagram for each curve instead of one for all.</summary>
    public bool InTracks { get => _inTracks; set { _inTracks = value; InvalidateMeasure(); Refresh(); } }

    /// <summary>The same scale for all curves instead of one for each.</summary>
    public bool HasCommonScale { get => _hasCommonScale; set { _hasCommonScale = value; Refresh(); } }

    /// <summary>Dots where a value was received, as long as there is room for them.</summary>
    public bool ShowsPoints { get => _showsPoints; set { _showsPoints = value; Refresh(); } }

    // ── What is shown ─────────────────────────────────────────────────────────

    /// <summary>Visible range of time.</summary>
    public long From { get; private set; }
    public long To { get; private set; } = 1;

    public long Cursor1 { get; private set; }
    public long Cursor2 { get; private set; }

    /// <summary>The axis and the values at the cursors belong to this curve; -1 if there is none.</summary>
    public int Selected { get; private set; } = -1;

    public event EventHandler? CursorsMoved;

    /// <summary>Another range of time or values is visible.</summary>
    public event EventHandler? RangeChanged;

    /// <summary>A curve was clicked; the argument is its number.</summary>
    public event EventHandler<int>? CurveClicked;

    /// <summary>A mark in the track of the messages, or the bookmark of a message, was clicked; the argument is the row.</summary>
    public event EventHandler<int>? MessageClicked;

    /// <summary>The whole log with some space on both sides.</summary>
    private bool ShowsAll => From <= FullFrom && To >= FullTo;
    private long Space => Math.Max(MinRange / 2, (_data.End - _data.Start) / 50);
    internal long FullFrom => Math.Max(0, _data.Start - Space);
    internal long FullTo => _data.End + Space;

    /// <summary>Shows other data. A view of everything or of the end follows new entries.</summary>
    public void SetData(TraceData data)
    {
        bool isFirst = _data.End == 0, all = ShowsAll, atEnd = From <= _data.Newest && To >= _data.Newest;
        _data = data;
        if (isFirst || all) ShowWholeTime();
        else if (atEnd) ShowEnd(To - From);
        if (isFirst)
        {
            _earlier.Clear();
            PlaceCursors();
        }
        SetBookmarks(_bookmarks.Select(b => b.Bookmark).ToList()); // their places depend on the messages
    }

    public void SetCurves(IReadOnlyList<TraceCurve> curves, IReadOnlyList<Pen> pens, int selected)
    {
        (_curves, _pens, Selected) = (curves, pens, selected);
        InvalidateMeasure();
        Refresh();
    }

    private List<(long Time, Bookmark Bookmark)> _bookmarks = []; // in the order of time

    public void SetBookmarks(IReadOnlyList<Bookmark> bookmarks)
    {
        _bookmarks = bookmarks.Select(b => (_data.TimeOf(b), b)).OrderBy(b => b.Item1).ToList();
        InvalidateMeasure();
        Refresh();
    }

    public void Select(int curve)
    {
        Selected = curve;
        Refresh();
    }

    private void ShowWholeTime() => SetRange(FullFrom, FullTo);

    /// <summary>Shows everything that was recorded, with automatic scales.</summary>
    public void ShowAll()
    {
        Remember();
        _chosenScales.Clear();
        ShowWholeTime();
    }

    /// <summary>Shows the newest values; from then on the view runs along with them.</summary>
    public void ShowEnd(long range) => SetRange(_data.Newest + range / 20 - range, _data.Newest + range / 20);

    /// <summary>Puts both cursors into the visible range.</summary>
    public void PlaceCursors()
    {
        long third = (To - From) / 3;
        SetCursors(Snap(From + third), Snap(To - third));
    }

    /// <summary>Puts the first cursor on a time and moves the view if it lies outside.</summary>
    public void ShowTime(long time)
    {
        long range = To - From;
        if (time < From || time > To) SetRange(time - range / 2, time - range / 2 + range);
        SetCursors(time, Cursor2);
    }

    internal void SetRange(long from, long to)
    {
        long range = Math.Clamp(to - from, MinRange, Math.Max(MinRange, (FullTo - FullFrom) * 2));
        long latest = Math.Max(FullFrom, FullTo - range / 2); // some of the data always stays visible
        From = Math.Max(0, Math.Clamp(from, Math.Min(FullFrom - range / 2, latest), latest));
        To   = From + range;
        Refresh();
    }

    internal void SetCursors(long first, long second)
    {
        (Cursor1, Cursor2) = (first, second);
        DrawCursors();
        CursorsMoved?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        _scales = Enumerable.Range(0, _curves.Count).Select(FindScale).ToArray();
        InvalidateVisual();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Scales ────────────────────────────────────────────────────────────────

    private (double Low, double High)[] _scales = [];

    // Scales that the user has chosen; all others fit the visible values
    private Dictionary<(string, string, bool), (double Low, double High)> _chosenScales = [];

    private (string, string, bool) ScaleKey(int curve) => HasCommonScale ? ("", "", false) : _curves[curve].Signal.Key;

    private (double Low, double High) FindScale(int curve) =>
        _curves[curve].Signal.IsBit ? (-0.2, 1.2)
        : _chosenScales.TryGetValue(ScaleKey(curve), out var chosen) ? chosen
        : VisibleValues(HasCommonScale ? _curves.Where(c => !c.Signal.IsBit) : [_curves[curve]]);

    /// <summary>Values at the lower and upper edge of the diagram for a curve.</summary>
    public (double Low, double High) ScaleOf(int curve) => _scales[curve];

    /// <summary>Curve that the axis belongs to; -1 if there are only TRUE/FALSE values.</summary>
    internal int AxisCurve => Selected >= 0 && Selected < _curves.Count && !_curves[Selected].Signal.IsBit ? Selected
        : _curves.ToList().FindIndex(c => !c.Signal.IsBit);

    /// <summary>All values of a curve and the part that is visible, for the bar beside the diagram.</summary>
    internal (double Low, double High) WholeScale(int curve)
    {
        var (low, high) = WithMargin(_curves[curve].Low, _curves[curve].High);
        return (Math.Min(low, _scales[curve].Low), Math.Max(high, _scales[curve].High));
    }

    internal void SetScale(int curve, double low, double high)
    {
        double least = Math.Max(Math.Max(Math.Abs(low), Math.Abs(high)) * 1e-6, 1e-12);
        if (!(high - low >= least) || !double.IsFinite(high - low)) return;
        _chosenScales[ScaleKey(curve)] = (low, high);
        Refresh();
    }

    /// <summary>Fits all scales to the visible values again.</summary>
    public void ScaleAutomatically()
    {
        Remember();
        _chosenScales.Clear();
        Refresh();
    }

    /// <summary>Range of the values in the visible time, never empty.</summary>
    private (double Low, double High) VisibleValues(IEnumerable<TraceCurve> curves)
    {
        double low = double.MaxValue, high = double.MinValue;
        foreach (var curve in curves)
        {
            var found = curve.Extremes(curve.FirstVisible(From), curve.IndexAt(To));
            (low, high) = (Math.Min(low, found.Low), Math.Max(high, found.High));
        }
        return low > high ? (0, 1) : WithMargin(low, high);
    }

    private static (double Low, double High) WithMargin(double low, double high)
    {
        // Halves, because the difference of very large numbers would overflow
        double half = high / 2 - low / 2, least = Math.Max(Math.Abs(low), Math.Abs(high)) * 1e-6;
        if (half < least || half == 0) half = Math.Max(least, half == 0 && least == 0 ? 0.5 : 0) * 10;
        return (low - half * 0.15, high + half * 0.15);
    }

    // ── Back to an earlier view ───────────────────────────────────────────────

    private readonly Stack<(long From, long To, Dictionary<(string, string, bool), (double, double)> Scales)> _earlier = [];

    /// <summary>Keeps the view before a zoom.</summary>
    internal void Remember() => _earlier.Push((From, To, new(_chosenScales)));

    public void ZoomBack()
    {
        if (!_earlier.TryPop(out var view)) return;
        _chosenScales = view.Scales;
        SetRange(view.From, view.To);
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    protected override Size MeasureOverride(Size available)
    {
        int bits = _curves.Count(c => c.Signal.IsBit), values = _curves.Count - bits;
        int plots = InTracks ? Math.Max(values, 1) : 1;
        double height = Top + plots * (MinPlotHeight + Gap) + bits * (BitHeight + Gap) + MessageHeight + MarkedHeight + AxisHeight;
        return new Size(double.IsInfinity(available.Width) ? 400 : available.Width, height);
    }

    // Not for bookmarks from older log files, which are outside of these curves
    private double MarkedHeight => _bookmarks.Exists(b => b.Time >= FullFrom && b.Time <= FullTo) ? BookmarkHeight : 0;

    protected override Size ArrangeOverride(Size size) => size;

    private void PlaceLanes()
    {
        var values = Enumerable.Range(0, _curves.Count).Where(i => !_curves[i].Signal.IsBit).ToList();
        var bits   = Enumerable.Range(0, _curves.Count).Where(i => _curves[i].Signal.IsBit).ToList();
        var plots  = InTracks && values.Count > 0 ? values.Select(i => new List<int> { i }).ToList() : [values];

        double free = ActualHeight - Top - AxisHeight - MessageHeight - MarkedHeight - bits.Count * (BitHeight + Gap);
        double height = Math.Max(MinPlotHeight, free / plots.Count - Gap);
        double y = Top;
        _lanes = [];
        foreach (var plot in plots)
        {
            _lanes.Add(new Lane(plot, false, new Rect(Left, y, PlotWidth, height)));
            y += height + Gap;
        }
        foreach (int bit in bits)
        {
            _lanes.Add(new Lane([bit], true, new Rect(Left, y, PlotWidth, BitHeight)));
            y += BitHeight + Gap;
        }
        _messages = new Rect(Left, y, PlotWidth, MessageHeight);
        _marked   = new Rect(Left, _messages.Bottom, PlotWidth, MarkedHeight);
    }

    private double PlotWidth => Math.Max(10, ActualWidth - Left - Right);
    private double X(long time) => Left + (double)(time - From) / (To - From) * PlotWidth;
    private long TimeAt(double x) => From + (long)((x - Left) / PlotWidth * (To - From));
    private double Y(int curve, double value, Rect area)
    {
        var (low, high) = _scales[curve];
        return area.Bottom - (value - low) / (high - low) * area.Height;
    }

    internal double PositionOf(long time) => X(time);
    internal Rect MessageTrack => _messages;
    internal Rect BookmarkTrack => _marked;
    internal Rect Diagram => _lanes[0].Area;
    internal IReadOnlyList<(Rect Area, int Curve)> Legend => _legend;

    // ── Drawing ───────────────────────────────────────────────────────────────

    protected override void OnRender(DrawingContext dc)
    {
        PlaceLanes();
        var look = Colors;
        _legend = [];
        dc.DrawRectangle(look.Frame, null, new Rect(RenderSize));
        foreach (var lane in _lanes) dc.DrawRectangle(look.Plot, null, lane.Area);
        dc.DrawRectangle(look.Plot, null, Rect.Union(_messages, _marked));
        DrawTimeAxis(dc, look);
        foreach (var lane in _lanes) DrawLane(dc, look, lane);
        DrawMessages(dc, look);
        DrawBookmarks(dc, look);
        DrawCursors();
    }

    private static Pen GridPen(Look look) => new(look.Grid, 1) { DashStyle = new DashStyle([3, 3], 0) };

    private void DrawTimeAxis(DrawingContext dc, Look look)
    {
        double bottom = _marked.Bottom;
        var grid = GridPen(look);
        var tick = new Pen(look.Text, 1);
        long step = TraceScale.TimeStep(To - From, Math.Max(1, (int)(PlotWidth / 95)));
        string date = "";
        for (long time = (From + step - 1) / step * step; time <= To; time += step)
        {
            double x = Math.Round(X(time)) + 0.5;
            foreach (var lane in _lanes) dc.DrawLine(grid, new Point(x, lane.Area.Top), new Point(x, lane.Area.Bottom));
            dc.DrawLine(tick, new Point(x, bottom), new Point(x, bottom + 5));
            var label = Text(TraceScale.TimeLabel(time, step), look.Text);
            double left = Math.Min(x - label.Width / 2, ActualWidth - label.Width);
            dc.DrawText(label, new Point(left, bottom + 6));

            string day = new DateTime(time).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (day == date || step >= TimeSpan.TicksPerDay) continue;
            dc.DrawText(Text(date = day, look.Text), new Point(left, bottom + 21));
        }
    }

    private void DrawLane(DrawingContext dc, Look look, Lane lane)
    {
        var area = lane.Area;
        int axis = lane.IsBit ? -1 : lane.Curves.Contains(AxisCurve) ? AxisCurve : lane.Curves.FirstOrDefault(-1);
        if (axis >= 0) DrawAxis(dc, look, axis, area);

        dc.PushClip(new RectangleGeometry(area));
        // The selected curve lies on top
        foreach (int i in lane.Curves.OrderBy(i => i == Selected)) DrawCurve(dc, _curves[i], i, area);
        DrawLegend(dc, look, lane);
        dc.Pop();
    }

    /// <summary>Scale at the left, in the colour of its curve.</summary>
    private void DrawAxis(DrawingContext dc, Look look, int curve, Rect area)
    {
        var grid  = GridPen(look);
        var color = HasCommonScale || look == White ? look.Text : _pens[curve].Brush; // colours are too pale for text on white
        var line  = new Pen(HasCommonScale ? look.Text : _pens[curve].Brush, 1.5);
        var (low, high) = _scales[curve];
        double step = TraceScale.Step(high - low, Math.Max(2, (int)(area.Height / 34)));
        dc.DrawLine(line, new Point(Left - 1, area.Top), new Point(Left - 1, area.Bottom));
        for (double value = Math.Ceiling(low / step) * step; value <= high; value += step)
        {
            double y = Math.Round(Y(curve, value, area)) + 0.5;
            dc.DrawLine(grid, new Point(area.Left, y), new Point(area.Right, y));
            dc.DrawLine(line, new Point(Left - 6, y), new Point(Left - 1, y));
            var label = Text(TraceScale.ValueLabel(value, step), color);
            dc.DrawText(label, new Point(Left - 9 - label.Width, y - label.Height / 2));
        }
        if (HasCommonScale) return;

        var name = Text(_curves[curve].Signal.Label, color);
        name.MaxTextWidth = area.Height;
        name.MaxLineCount = 1;
        name.Trimming = TextTrimming.CharacterEllipsis;
        dc.PushTransform(new MatrixTransform(0, -1, 1, 0, 2, area.Top + (area.Height + name.Width) / 2));
        dc.DrawText(name, new Point(0, 0));
        dc.Pop();
    }

    /// <summary>Names at the upper right; the selected one is filled with its colour.</summary>
    private void DrawLegend(DrawingContext dc, Look look, Lane lane)
    {
        var area = lane.Area;
        var names = lane.Curves.Select(i => Text(_curves[i].Signal.Label, look == White ? look.Text : _pens[i].Brush)).ToList();
        if (names.Count == 0) return;
        double width = Math.Min(names.Max(n => n.Width) + 34, area.Width);
        double y = area.Top + (lane.IsBit ? (area.Height - RowHeight) / 2 : 1);
        for (int n = 0; n < names.Count && y < area.Bottom; n++, y += RowHeight)
        {
            int i = lane.Curves[n];
            var row = new Rect(area.Right - width - 1, y, width, RowHeight);
            bool isSelected = i == Selected;
            dc.PushOpacity(isSelected ? 1 : 0.75);
            dc.DrawRectangle(isSelected ? _pens[i].Brush : look.Plot, null, row);
            dc.Pop();
            var text = isSelected ? Text(_curves[i].Signal.Label, Brushes.Black) : names[n];
            var line = isSelected ? new Pen(Brushes.Black, _pens[i].Thickness) { DashStyle = _pens[i].DashStyle } : _pens[i];
            dc.DrawLine(line, new Point(row.Left + 4, y + RowHeight / 2), new Point(row.Left + 24, y + RowHeight / 2));
            dc.DrawText(text, new Point(row.Left + 29, y));
            _legend.Add((row, i));
        }
    }

    private void DrawCurve(DrawingContext dc, TraceCurve curve, int number, Rect area)
    {
        int first = curve.FirstVisible(From), last = curve.IndexAt(To);
        if (last < first) return;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var line = new PixelLine(context);
            if (last - first > 4 * PlotWidth) AddColumns(line);
            else AddPoints(line);
            line.End();
        }
        geometry.Freeze();
        dc.DrawGeometry(null, _pens[number], geometry);

        if (!ShowsPoints || curve.Signal.IsBit || last - first > PlotWidth / 6) return;
        for (int i = first; i <= last; i++)
            if (!double.IsNaN(curve.ValueOf(i)))
                dc.DrawEllipse(_pens[number].Brush, null, new Point(X(curve.TimeOf(i)), Height(curve.ValueOf(i))), 2.4, 2.4);

        void AddPoints(PixelLine line)
        {
            for (int i = first; i <= last; i++)
            {
                double value = curve.ValueOf(i);
                if (double.IsNaN(value))
                {
                    line.End();
                    continue;
                }
                line.Add(Math.Max(-10, X(curve.TimeOf(i))), Height(value));
                line.Add(Math.Min(ActualWidth + 10, X(curve.UntilOf(i))), Height(value));
                if (!curve.IsJoined(i)) line.End();
            }
        }

        // Many points in each column of pixels: only its extremes are looked up
        void AddColumns(PixelLine line)
        {
            for (int column = 0; column < PlotWidth; column++)
            {
                double x = Left + column;
                int from = curve.FirstVisible(TimeAt(x)), to = curve.IndexAt(TimeAt(x + 1) - 1);
                var (low, high) = curve.Extremes(from, to);
                if (low > high)
                {
                    line.End();
                    continue;
                }
                double start = curve.ValueOf(from), end = curve.ValueOf(to);
                if (!double.IsNaN(start)) line.Add(x, Height(start));
                line.Add(x, Height(low));
                line.Add(x, Height(high));
                if (!double.IsNaN(end)) line.Add(x, Height(end));
            }
        }

        // In the middle of a pixel, so that level lines are sharp. Far outside, the drawing would become inexact.
        double Height(double value) => Math.Floor(Math.Clamp(Y(number, value, area), area.Top - 5000, area.Bottom + 5000)) + 0.5;
    }

    /// <summary>
    /// Draws at most four points for each column of pixels, which looks the same as all of them
    /// but stays fast with a million points.
    /// </summary>
    private sealed class PixelLine(StreamGeometryContext context)
    {
        private bool _isOpen;
        private double _column = double.NaN, _firstX, _first, _low, _high, _lastX, _last;

        public void Add(double x, double y)
        {
            double column = Math.Floor(x);
            if (column == _column)
            {
                _low   = Math.Min(_low, y);
                _high  = Math.Max(_high, y);
                _lastX = x;
                _last  = y;
                return;
            }
            Flush();
            _column = column;
            _firstX = _lastX = x;
            _first  = _low = _high = _last = y;
        }

        private void Flush()
        {
            if (double.IsNaN(_column)) return;
            if (_isOpen) context.LineTo(new Point(_firstX, _first), true, false);
            else context.BeginFigure(new Point(_firstX, _first), false, false);
            _isOpen = true;
            if (_low < Math.Min(_first, _last))  context.LineTo(new Point(_firstX, _low), true, false);
            if (_high > Math.Max(_first, _last)) context.LineTo(new Point(_firstX, _high), true, false);
            context.LineTo(new Point(_lastX, _last), true, false);
        }

        /// <summary>Ends the line; the next point starts a new one.</summary>
        public void End()
        {
            Flush();
            _column = double.NaN;
            _isOpen = false;
        }
    }

    private void DrawMessages(DrawingContext dc, Look look)
    {
        var title = Text("Meldungen", look.Text);
        dc.DrawText(title, new Point(Left - 9 - title.Width, _messages.Top + 2));
        dc.PushClip(new RectangleGeometry(_messages));
        var pen = new Pen(look.Weak, 1);
        DrawMarks(onlyErrors: false, 1, x => dc.DrawLine(pen, new Point(x, _messages.Top + 5), new Point(x, _messages.Bottom - 5)));

        // Errors have another shape too, not only another colour
        double y = _messages.Top + _messages.Height / 2;
        DrawMarks(onlyErrors: true, 4, x =>
        {
            var diamond = new StreamGeometry();
            using (var context = diamond.Open())
            {
                context.BeginFigure(new Point(x, y - 6), true, true);
                context.PolyLineTo([new Point(x + 6, y), new Point(x, y + 6), new Point(x - 6, y)], false, false);
            }
            dc.DrawGeometry(look.Error, null, diamond);
        });
        dc.Pop();
    }

    /// <summary>A star with the comment beside it, and a line through everything above.</summary>
    private void DrawBookmarks(DrawingContext dc, Look look)
    {
        if (_marked.Height == 0) return;
        var title = Text("Lesezeichen", look.Text);
        dc.DrawText(title, new Point(Left - 9 - title.Width, _marked.Top + 2));
        dc.PushClip(new RectangleGeometry(new Rect(new Point(Left, Top), _marked.BottomRight)));
        var pen = new Pen(look.Star, 1);
        var visible = _bookmarks.Where(b => b.Time >= From && b.Time <= To).ToList();
        for (int i = 0; i < visible.Count; i++)
        {
            double x = Math.Floor(X(visible[i].Time)) + 0.5, y = _marked.Top + _marked.Height / 2;
            dc.DrawLine(pen, new Point(x, Top), new Point(x, y));
            dc.DrawGeometry(look.Star, null, Star(x, y));

            double end = i + 1 < visible.Count ? X(visible[i + 1].Time) - StarSize : _marked.Right;
            if (visible[i].Bookmark.Comment == "" || end - x < 40) continue;
            var comment = Text(visible[i].Bookmark.Comment, look.Text);
            comment.MaxTextWidth = end - x - StarSize - 4;
            comment.MaxLineCount = 1;
            comment.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(comment, new Point(x + StarSize + 2, _marked.Top + 2));
        }
        dc.Pop();
    }

    private const double StarSize = 7;

    private static StreamGeometry Star(double x, double y)
    {
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            var (sin, cos) = Math.SinCos(i * Math.PI / 5);
            double size = i % 2 == 0 ? StarSize : StarSize * 0.45;
            return new Point(x + size * sin, y - size * cos);
        }).ToList();
        var star = new StreamGeometry();
        using var context = star.Open();
        context.BeginFigure(points[0], true, true);
        context.PolyLineTo(points[1..], false, false);
        return star;
    }

    /// <summary>One mark for all messages that are closer together than the distance in pixels.</summary>
    private void DrawMarks(bool onlyErrors, double distance, Action<double> draw)
    {
        long time = From;
        while (_data.NextMessage(time, To, onlyErrors) is { } message)
        {
            double x = Math.Floor(X(message.Time)) + 0.5;
            draw(x);
            time = Math.Max(message.Time + 1, TimeAt(x + distance - 0.5) + 1);
        }
    }

    private void DrawCursors()
    {
        using var dc = _cursorLayer.RenderOpen();
        if (_data.End == 0) return;
        var look = Colors;
        var pen = new Pen(look.Text, 1.25) { DashStyle = new DashStyle([4, 3], 0) };
        DrawCursor("t1", Cursor1, onLeft: Cursor1 <= Cursor2);
        DrawCursor("t2", Cursor2, onLeft: Cursor1 > Cursor2);
        if (_drag == Drag.Frame && _dragged) dc.DrawRectangle(null, pen, Frame(_dragAt));

        void DrawCursor(string name, long time, bool onLeft)
        {
            if (time < From || time > To) return;
            double x = Math.Round(X(time)) + 0.5;
            dc.DrawLine(pen, new Point(x, Top), new Point(x, _marked.Bottom));
            DrawLabel(Text(name, look.Plot, bold: true), look.Text, x, _messages.Bottom - 17, onLeft);

            // Value of the selected curve, beside the curve
            if (_lanes.Find(l => !l.IsBit && l.Curves.Contains(Selected)) is not { } lane) return;
            if (_curves[Selected].ValueAt(time) is not { } value) return;
            double y = Y(Selected, value, lane.Area);
            if (y < lane.Area.Top || y > lane.Area.Bottom) return;
            dc.DrawEllipse(_pens[Selected].Brush, new Pen(look.Text, 1), new Point(x, y), 3.5, 3.5);
            DrawLabel(Text(TraceScale.Value(value, false), Brushes.Black), _pens[Selected].Brush, x,
                      y - lane.Area.Top > 24 ? y - 22 : y + 6, onLeft);
        }

        void DrawLabel(FormattedText label, Brush back, double x, double y, bool onLeft)
        {
            var place = new Rect(onLeft ? x - label.Width - 11 : x + 5, y, label.Width + 6, label.Height);
            dc.DrawRectangle(back, null, place);
            dc.DrawText(label, new Point(place.X + 3, place.Y));
        }
    }

    private FormattedText Text(string text, Brush color, bool bold = false) => new(
        text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
        12, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    // ── Mouse ─────────────────────────────────────────────────────────────────

    private enum Drag { None, View, First, Second, Frame }
    private Drag _drag;
    private Point _dragStart, _dragAt;
    private long _dragFrom;
    private bool _dragged;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        TurnWheel(e.GetPosition(this), e.Delta > 0, Keyboard.Modifiers);
        e.Handled = true; // the window would scroll
    }

    /// <summary>Zooms the time, or the values if the mouse is on their axis; with Shift the view moves.</summary>
    internal void TurnWheel(Point at, bool up, ModifierKeys modifiers)
    {
        double factor = up ? 0.8 : 1.25;
        if (at.X < Left && _lanes.Find(l => !l.IsBit && l.Curves.Count > 0 && l.Area.Top <= at.Y && at.Y <= l.Area.Bottom) is { } lane)
        {
            int curve = lane.Curves.Contains(AxisCurve) ? AxisCurve : lane.Curves[0];
            var (low, high) = _scales[curve];
            double fixedValue = low + (lane.Area.Bottom - at.Y) / lane.Area.Height * (high - low);
            Remember();
            SetScale(curve, fixedValue - (fixedValue - low) * factor, fixedValue + (high - fixedValue) * factor);
        }
        else if (modifiers.HasFlag(ModifierKeys.Shift)) Move(up ? -1 : 1);
        else Zoom(factor, TimeAt(Math.Clamp(at.X, Left, Left + PlotWidth)));
    }

    private void Move(int direction)
    {
        long range = To - From;
        SetRange(From + direction * range / 10, To + direction * range / 10);
    }

    /// <summary>Changes the visible range; the given time stays where it is.</summary>
    internal void Zoom(double factor, long around)
    {
        Remember();
        double range = Math.Clamp((To - From) * factor, MinRange, Math.Max(MinRange, (FullTo - FullFrom) * 2.0));
        double share = (double)(around - From) / (To - From);
        long from = around - (long)(range * share);
        SetRange(from, from + (long)range);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_data.End == 0) return;
        BeginDrag(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        CaptureMouse();
        e.Handled = true;
    }

    /// <param name="frame">Draws a frame to zoom into instead of moving something.</param>
    internal void BeginDrag(Point at, bool frame = false)
    {
        _dragStart = _dragAt = at;
        _dragFrom  = From;
        _dragged   = false;
        _drag      = frame ? Drag.Frame : CursorNear(at.X);
        if (_drag == Drag.None) _drag = Drag.View;
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private const double NearDistance = 7;
    private long Near => (long)(NearDistance / PlotWidth * (To - From));

    /// <summary>The bookmark whose star lies at a place, or null.</summary>
    internal Bookmark? BookmarkAt(Point at) =>
        at.X >= Left && _marked.Height > 0 && at.Y >= _marked.Top && at.Y <= _marked.Bottom ? BookmarkNear(TimeAt(at.X)) : null;

    private Bookmark? BookmarkNear(long time) =>
        _bookmarks.Where(b => Math.Abs(b.Time - time) <= Near).OrderBy(b => Math.Abs(b.Time - time)).FirstOrDefault().Bookmark;

    /// <summary>The bookmark at a time, or a new one for it that is not in the list yet.</summary>
    public Bookmark FindBookmark(long time) => BookmarkNear(time) ?? _data.BookmarkAt(time, Near);

    /// <summary>Time below the mouse; without a place, or outside the diagram, that of the cursor t1.</summary>
    internal long TimeFor(Point at) => at.X < Left || at.X > Left + PlotWidth ? Cursor1
        : BookmarkAt(at) is { } bookmark ? _data.TimeOf(bookmark) : Snap(TimeAt(at.X));

    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    internal string Tip => _tip.IsOpen ? (string)_tip.Content : "";

    /// <summary>Shows the time and the whole comment of the bookmark at a place.</summary>
    internal void ShowTip(Point at)
    {
        var bookmark = BookmarkAt(at);
        if (bookmark is not null)
            _tip.Content = $"{LogEntry.FormatAdded(new DateTime(_data.TimeOf(bookmark)), true)}\n{bookmark.Comment}".TrimEnd();
        _tip.IsOpen = bookmark is not null;
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _tip.IsOpen = false;

    private Drag CursorNear(double x)
    {
        double first = Math.Abs(X(Cursor1) - x), second = Math.Abs(X(Cursor2) - x);
        if (Math.Min(first, second) > GrabDistance) return Drag.None;
        return first < second || (first == second && x < X(Cursor1)) ? Drag.First : Drag.Second;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag != Drag.None)
        {
            DragTo(at);
            return;
        }
        Cursor = CursorAt(at);
        ShowTip(at);
    }

    internal Cursor? CursorAt(Point at) => _data.End == 0 ? null
        : _legend.Exists(l => l.Area.Contains(at)) || BookmarkAt(at) is not null ? Cursors.Hand
        : CursorNear(at.X) != Drag.None ? Cursors.SizeWE : null;

    internal void DragTo(Point at)
    {
        _dragAt = at;
        if ((at - _dragStart).Length > 3) _dragged = true;
        if (!_dragged) return;
        long time = Snap(TimeAt(Math.Clamp(at.X, Left, Left + PlotWidth)));
        if (_drag == Drag.First) SetCursors(time, Cursor2);
        else if (_drag == Drag.Second) SetCursors(Cursor1, time);
        else if (_drag == Drag.Frame) DrawCursors();
        else
        {
            long from = _dragFrom - (long)((at.X - _dragStart.X) / PlotWidth * (To - From));
            SetRange(from, from + To - From);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag == Drag.None) return;
        EndDrag(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>A click without moving selects a curve or a message, or puts a cursor there.</summary>
    internal void EndDrag(Point at, bool second)
    {
        var drag = _drag;
        _drag = Drag.None;
        if (_dragged && drag == Drag.Frame) ZoomTo(Frame(at));
        if (_dragged || drag == Drag.None || at.X < Left || at.X > Left + PlotWidth) return;

        int named = _legend.FindIndex(l => l.Area.Contains(at));
        if (named >= 0)
        {
            CurveClicked?.Invoke(this, _legend[named].Curve);
            return;
        }
        long time = TimeAt(at.X), near = (long)(6 / PlotWidth * (To - From));
        if (BookmarkAt(at) is { } bookmark)
        {
            long place = _data.TimeOf(bookmark);
            SetCursors(place, Cursor2);
            if (_data.NearestMessage(place, TimeSpan.TicksPerMillisecond) is { } marked) MessageClicked?.Invoke(this, marked);
            return;
        }
        if (at.Y >= _messages.Top && at.Y <= _messages.Bottom && _data.NearestMessage(time, near) is { } row)
        {
            SetCursors(_data.TimeOf(row), Cursor2);
            MessageClicked?.Invoke(this, row);
            return;
        }
        if (CurveNear(at) is >= 0 and var curve) CurveClicked?.Invoke(this, curve);
        if (second) SetCursors(Cursor1, Snap(time));
        else SetCursors(Snap(time), Cursor2);
    }

    /// <summary>Curve that runs through a place in the diagram; -1 if there is none.</summary>
    private int CurveNear(Point at)
    {
        if (_lanes.Find(l => l.Area.Contains(at)) is not { } lane) return -1;
        long time = TimeAt(at.X);
        return lane.Curves.Where(i => _curves[i].ValueAt(time) is { } value && Math.Abs(Y(i, value, lane.Area) - at.Y) <= 6)
                          .FirstOrDefault(-1);
    }

    /// <summary>Drawn frame. If it is flat, it goes over the whole height, so only the time is zoomed.</summary>
    private Rect Frame(Point to)
    {
        var area = _lanes.Find(l => l.Area.Top <= _dragStart.Y && _dragStart.Y <= l.Area.Bottom)?.Area ?? _lanes[0].Area;
        var frame = Rect.Intersect(new Rect(_dragStart, to), area);
        if (frame.IsEmpty) return frame;
        return frame.Height >= 12 ? frame : new Rect(frame.X, area.Y, frame.Width, area.Height);
    }

    private void ZoomTo(Rect frame)
    {
        if (!frame.IsEmpty && frame.Width >= 3)
        {
            Remember();
            var lane = _lanes.Find(l => l.Area.Contains(frame));
            if (lane is { IsBit: false } && frame.Height < lane.Area.Height)
            {
                var zoomed = lane.Curves.Select(i =>
                {
                    var (low, high) = _scales[i];
                    double each = (high - low) / lane.Area.Height;
                    return (Curve: i, Low: low + (lane.Area.Bottom - frame.Bottom) * each, High: low + (lane.Area.Bottom - frame.Top) * each);
                }).ToList();
                foreach (var scale in zoomed) SetScale(scale.Curve, scale.Low, scale.High);
            }
            SetRange(TimeAt(frame.Left), TimeAt(frame.Right));
        }
        DrawCursors(); // without the frame
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _drag = Drag.None;
        DrawCursors();
    }

    /// <summary>The nearest point of a curve if it is only a few pixels away, otherwise the time itself.</summary>
    private long Snap(long time)
    {
        long distance = (long)(8 / PlotWidth * (To - From)), best = time;
        foreach (var curve in _curves)
        {
            int index = curve.IndexAt(time);
            foreach (int i in (ReadOnlySpan<int>)[index, index + 1])
            {
                if (i < 0 || i >= curve.Count || Math.Abs(curve.TimeOf(i) - time) > distance) continue;
                distance = Math.Abs(curve.TimeOf(i) - time);
                best = curve.TimeOf(i);
            }
        }
        return best;
    }

    // ── Keyboard ──────────────────────────────────────────────────────────────

    protected override void OnKeyDown(KeyEventArgs e) => e.Handled = HandleKey(e.Key, Keyboard.Modifiers);

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        long range = To - From;
        int direction = key == Key.Left ? -1 : 1;
        bool control = modifiers.HasFlag(ModifierKeys.Control);
        switch (key)
        {
            case Key.Left or Key.Right when control:
                bool second = modifiers.HasFlag(ModifierKeys.Shift);
                long time = NextPoint(second ? Cursor2 : Cursor1, direction);
                if (second) SetCursors(Cursor1, time);
                else SetCursors(time, Cursor2);
                if (time < From || time > To) SetRange(time - range / 2, time - range / 2 + range);
                return true;
            case Key.Left or Key.Right:
                Move(direction);
                return true;
            case Key.Z when control:
                ZoomBack();
                return true;
            case Key.Add or Key.OemPlus:
                Zoom(0.8, From + range / 2);
                return true;
            case Key.Subtract or Key.OemMinus:
                Zoom(1.25, From + range / 2);
                return true;
            case Key.Home:
                ShowAll();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The next point of any curve before or after a time; the time itself if there is none.</summary>
    private long NextPoint(long time, int direction)
    {
        long? best = null;
        foreach (var curve in _curves)
        {
            int index = direction > 0 ? curve.IndexAt(time) + 1 : curve.IndexAt(time - 1);
            if (index < 0 || index >= curve.Count) continue;
            long next = curve.TimeOf(index);
            if (best is null || (direction > 0 ? next < best : next > best)) best = next;
        }
        return best ?? time;
    }
}
