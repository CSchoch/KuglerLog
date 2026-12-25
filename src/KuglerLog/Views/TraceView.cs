using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using KuglerLog.Models;

namespace KuglerLog.Views;

/// <summary>
/// Draws curves above a common time axis, with TRUE/FALSE values and the log messages as narrow
/// tracks below them, and two cursors for measuring.
/// </summary>
public sealed class TraceView : FrameworkElement
{
    private const double Left = 72, Right = 12, Top = 4, AxisHeight = 38, Gap = 8,
                         TitleHeight = 18, MinCurveHeight = 90, BitHeight = 40, MessageHeight = 36, Pad = 5;
    private const double GrabDistance = 5;
    private const long MinRange = 10 * TimeSpan.TicksPerMillisecond;

    private sealed record Lane(string Title, List<int> Curves, bool IsBit, Rect Area);

    private TraceData _data = TraceData.Empty;
    private IReadOnlyList<TraceCurve> _curves = [];
    private IReadOnlyList<Pen> _pens = [];
    private List<Lane> _lanes = [];
    private Rect _messages;
    private bool _overlay;
    private readonly DrawingVisual _cursorLayer = new(); // moves without drawing the curves again

    public TraceView()
    {
        Focusable = true;
        ClipToBounds = true;
        AddVisualChild(_cursorLayer);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _cursorLayer;

    // ── What is shown ─────────────────────────────────────────────────────────

    /// <summary>Visible range of time.</summary>
    public long From { get; private set; }
    public long To { get; private set; } = 1;

    public long Cursor1 { get; private set; }
    public long Cursor2 { get; private set; }

    public event EventHandler? CursorsMoved;

    /// <summary>A mark in the track of the messages was clicked; the argument is the row.</summary>
    public event EventHandler<int>? MessageClicked;

    /// <summary>The whole log with some space on both sides.</summary>
    private bool ShowsAll => From <= FullFrom && To >= FullTo;
    private long Space => Math.Max(MinRange / 2, (_data.End - _data.Start) / 50);
    private long FullFrom => Math.Max(0, _data.Start - Space);
    private long FullTo => _data.End + Space;

    /// <summary>Shows other data. A view of everything or of the end follows new entries.</summary>
    public void SetData(TraceData data)
    {
        bool isFirst = _data.End == 0, all = ShowsAll, atEnd = To >= _data.End;
        _data = data;
        if (isFirst || all) ShowAll();
        else if (atEnd) SetRange(From + FullTo - To, FullTo);
        if (isFirst) PlaceCursors();
        InvalidateVisual();
    }

    public void SetCurves(IReadOnlyList<TraceCurve> curves, IReadOnlyList<Pen> pens, bool overlay)
    {
        (_curves, _pens, _overlay) = (curves, pens, overlay);
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void ShowAll() => SetRange(FullFrom, FullTo);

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
        InvalidateVisual();
    }

    internal void SetCursors(long first, long second)
    {
        (Cursor1, Cursor2) = (first, second);
        DrawCursors();
        CursorsMoved?.Invoke(this, EventArgs.Empty);
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    protected override Size MeasureOverride(Size available)
    {
        int bits = _curves.Count(c => c.Signal.IsBit), values = _curves.Count - bits;
        int plots = _overlay ? Math.Min(values, 1) : values;
        double height = Top + plots * (MinCurveHeight + Gap) + bits * (BitHeight + Gap) + MessageHeight + AxisHeight;
        return new Size(double.IsInfinity(available.Width) ? 400 : available.Width, height);
    }

    protected override Size ArrangeOverride(Size size) => size;

    private void PlaceLanes()
    {
        double width = Math.Max(10, ActualWidth - Left - Right);
        var values = Enumerable.Range(0, _curves.Count).Where(i => !_curves[i].Signal.IsBit).ToList();
        var bits   = Enumerable.Range(0, _curves.Count).Where(i => _curves[i].Signal.IsBit).ToList();
        var plots  = _overlay && values.Count > 0 ? [values] : values.Select(i => new List<int> { i }).ToList();

        double free = ActualHeight - Top - AxisHeight - MessageHeight - bits.Count * (BitHeight + Gap);
        double height = plots.Count == 0 ? 0 : Math.Max(MinCurveHeight, free / plots.Count - Gap);
        double y = Top;
        _lanes = [];
        foreach (var plot in plots)
        {
            string title = plot.Count == 1 ? _curves[plot[0]].Signal.Label : "";
            _lanes.Add(new Lane(title, plot, false, new Rect(Left, y + TitleHeight, width, height - TitleHeight)));
            y += height + Gap;
        }
        foreach (int bit in bits)
        {
            _lanes.Add(new Lane(_curves[bit].Signal.Label, [bit], true, new Rect(Left, y + TitleHeight, width, BitHeight - TitleHeight)));
            y += BitHeight + Gap;
        }
        _messages = new Rect(Left, y + TitleHeight, width, MessageHeight - TitleHeight);
    }

    private double X(long time) => Left + (double)(time - From) / (To - From) * PlotWidth;
    internal double PositionOf(long time) => X(time);
    internal Rect MessageTrack => _messages;
    private double PlotWidth => Math.Max(10, ActualWidth - Left - Right);
    private long TimeAt(double x) => From + (long)((x - Left) / PlotWidth * (To - From));

    // ── Drawing ───────────────────────────────────────────────────────────────

    protected override void OnRender(DrawingContext dc)
    {
        PlaceLanes();
        dc.DrawRectangle(SystemColors.WindowBrush, null, new Rect(RenderSize));
        DrawTimeAxis(dc);
        foreach (var lane in _lanes) DrawLane(dc, lane);
        DrawMessages(dc);
        DrawCursors();
    }

    private static Pen GridPen { get; } = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)), 1));
    private static Brush ErrorBrush { get; } = Freeze(new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)));

    private static T Freeze<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }

    private void DrawTimeAxis(DrawingContext dc)
    {
        double bottom = _messages.Bottom;
        long step = TraceScale.TimeStep(To - From, Math.Max(1, (int)(PlotWidth / 95)));
        string date = "";
        for (long time = (From + step - 1) / step * step; time <= To; time += step)
        {
            double x = Math.Round(X(time)) + 0.5;
            dc.DrawLine(GridPen, new Point(x, Top + TitleHeight), new Point(x, bottom + 4));
            var label = Text(TraceScale.TimeLabel(time, step));
            double left = Math.Min(x - label.Width / 2, ActualWidth - label.Width);
            dc.DrawText(label, new Point(left, bottom + 5));

            string day = new DateTime(time).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (day == date || step >= TimeSpan.TicksPerDay) continue;
            dc.DrawText(Text(date = day), new Point(left, bottom + 20));
        }
    }

    private void DrawLane(DrawingContext dc, Lane lane)
    {
        var area = lane.Area;
        double x = Left;
        foreach (int i in lane.Curves)
        {
            dc.DrawLine(_pens[i], new Point(x, area.Top - 9), new Point(x + 18, area.Top - 9));
            var title = Text(_curves[i].Signal.Label);
            dc.DrawText(title, new Point(x + 23, area.Top - TitleHeight + 1));
            x += title.Width + 40;
        }

        double low = 0, high = 1;
        if (!lane.IsBit)
        {
            (low, high) = VisibleValues(lane.Curves);
            double step = TraceScale.Step(high - low, Math.Max(2, (int)(area.Height / 28)));
            for (double value = Math.Ceiling(low / step) * step; value <= high; value += step)
            {
                double y = Math.Round(Y(value)) + 0.5;
                dc.DrawLine(GridPen, new Point(area.Left, y), new Point(area.Right, y));
                var label = Text(TraceScale.ValueLabel(value, step));
                dc.DrawText(label, new Point(Left - 6 - label.Width, y - label.Height / 2));
            }
        }
        dc.DrawRectangle(null, GridPen, area);

        dc.PushClip(new RectangleGeometry(area));
        foreach (int i in lane.Curves) DrawCurve(dc, _curves[i], _pens[i], Y);
        dc.Pop();

        double Y(double value) => area.Bottom - Pad - (value - low) / (high - low) * (area.Height - 2 * Pad);
    }

    /// <summary>Range of the values in the visible time, never empty.</summary>
    private (double Low, double High) VisibleValues(List<int> curves)
    {
        double low = double.MaxValue, high = double.MinValue;
        foreach (var curve in curves.Select(i => _curves[i]))
        {
            int last = curve.IndexAt(To);
            for (int i = Math.Max(0, curve.IndexAt(From)); i <= last; i++)
            {
                if (curve.Until[i] < From) continue;
                low  = Math.Min(low, curve.Values[i]);
                high = Math.Max(high, curve.Values[i]);
            }
        }
        if (low > high) return (0, 1);
        // Halves, because the difference of very large numbers would overflow
        double half = Math.Max(high / 2 - low / 2, Math.Max(Math.Abs(low), Math.Abs(high)) * 1e-6);
        if (half == 0) half = 0.5;
        return high / 2 - low / 2 >= half ? (low, high) : (low - half, high + half);
    }

    private void DrawCurve(DrawingContext dc, TraceCurve curve, Pen pen, Func<double, double> y)
    {
        int first = Math.Max(0, curve.IndexAt(From)), last = curve.IndexAt(To);
        if (last < first) return;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var line = new PixelLine(context);
            for (int i = first; i <= last; i++)
            {
                double value = y(curve.Values[i]);
                line.Add(Math.Max(-10, X(curve.Times[i])), value);
                line.Add(Math.Min(ActualWidth + 10, X(curve.Until[i])), value);
                if (!curve.IsJoined(i)) line.End();
            }
            line.End();
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);

        // Dots show where a value was received, as long as there is room for them
        if (curve.Signal.IsBit || last - first > PlotWidth / 6) return;
        for (int i = first; i <= last; i++) dc.DrawEllipse(pen.Brush, null, new Point(X(curve.Times[i]), y(curve.Values[i])), 2.6, 2.6);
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

    private void DrawMessages(DrawingContext dc)
    {
        dc.DrawText(Text("Meldungen"), new Point(Left, _messages.Top - TitleHeight + 1));
        dc.DrawRectangle(null, GridPen, _messages);
        var pen = new Pen(SystemColors.GrayTextBrush, 1);
        DrawMarks(onlyErrors: false, 1, x => dc.DrawLine(pen, new Point(x, _messages.Top + 5), new Point(x, _messages.Bottom - 5)));

        // Errors have another shape too, not only another colour
        double y = _messages.Top + _messages.Height / 2;
        var brush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ErrorBrush;
        DrawMarks(onlyErrors: true, 4, x =>
        {
            var diamond = new StreamGeometry();
            using (var context = diamond.Open())
            {
                context.BeginFigure(new Point(x, y - 6), true, true);
                context.PolyLineTo([new Point(x + 6, y), new Point(x, y + 6), new Point(x - 6, y)], false, false);
            }
            dc.DrawGeometry(brush, null, diamond);
        });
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
        var pen = new Pen(SystemColors.WindowTextBrush, 1.25) { DashStyle = new DashStyle([4, 3], 0) };
        DrawCursor("T1", Cursor1, labelOnLeft: Cursor1 <= Cursor2);
        DrawCursor("T2", Cursor2, labelOnLeft: Cursor1 > Cursor2);

        void DrawCursor(string name, long time, bool labelOnLeft)
        {
            if (time < From || time > To) return;
            double x = Math.Round(X(time)) + 0.5;
            dc.DrawLine(pen, new Point(x, Top + TitleHeight), new Point(x, _messages.Bottom));
            var label = Text(name, bold: true);
            var place = new Rect(labelOnLeft ? x - label.Width - 5 : x + 2, Top + TitleHeight + 1, label.Width + 3, label.Height);
            dc.DrawRectangle(SystemColors.WindowBrush, null, place);
            dc.DrawText(label, new Point(place.X + 1.5, place.Y));
        }
    }

    private FormattedText Text(string text, bool bold = false) => new(
        text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
        12, SystemColors.WindowTextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    // ── Mouse ─────────────────────────────────────────────────────────────────

    private enum Drag { None, View, First, Second }
    private Drag _drag;
    private Point _dragStart;
    private long _dragFrom;
    private bool _dragged;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 0.8 : 1.25, TimeAt(Math.Clamp(e.GetPosition(this).X, Left, Left + PlotWidth)));
        e.Handled = true; // the window would scroll
    }

    /// <summary>Changes the visible range; the given time stays where it is.</summary>
    internal void Zoom(double factor, long around)
    {
        double range = Math.Clamp((To - From) * factor, MinRange, Math.Max(MinRange, (FullTo - FullFrom) * 2.0));
        double share = (double)(around - From) / (To - From);
        long from = around - (long)(range * share);
        SetRange(from, from + (long)range);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_data.End == 0) return;
        BeginDrag(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    internal void BeginDrag(Point at)
    {
        _dragStart = at;
        _dragFrom  = From;
        _dragged   = false;
        _drag      = CursorNear(at.X);
        if (_drag == Drag.None) _drag = Drag.View;
    }

    private Drag CursorNear(double x)
    {
        double first = Math.Abs(X(Cursor1) - x), second = Math.Abs(X(Cursor2) - x);
        if (Math.Min(first, second) > GrabDistance) return Drag.None;
        return first < second || (first == second && x < X(Cursor1)) ? Drag.First : Drag.Second;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag == Drag.None) Cursor = _data.End > 0 && CursorNear(at.X) != Drag.None ? Cursors.SizeWE : null;
        else DragTo(at);
    }

    internal void DragTo(Point at)
    {
        if (Math.Abs(at.X - _dragStart.X) > 3) _dragged = true;
        if (!_dragged) return;
        long time = Snap(TimeAt(Math.Clamp(at.X, Left, Left + PlotWidth)));
        if (_drag == Drag.First) SetCursors(time, Cursor2);
        else if (_drag == Drag.Second) SetCursors(Cursor1, time);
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

    /// <summary>A click without moving puts a cursor there, or selects a message.</summary>
    internal void EndDrag(Point at, bool second)
    {
        bool isClick = _drag != Drag.None && !_dragged;
        _drag = Drag.None;
        if (!isClick || at.X < Left || at.X > Left + PlotWidth) return;

        long time = TimeAt(at.X), near = (long)(6 / PlotWidth * (To - From));
        if (at.Y >= _messages.Top && at.Y <= _messages.Bottom && _data.NearestMessage(time, near) is { } row)
        {
            SetCursors(_data.TimeOf(row), Cursor2);
            MessageClicked?.Invoke(this, row);
        }
        else if (second) SetCursors(Cursor1, Snap(time));
        else SetCursors(Snap(time), Cursor2);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _drag = Drag.None;

    /// <summary>The nearest point of a curve if it is only a few pixels away, otherwise the time itself.</summary>
    private long Snap(long time)
    {
        long distance = (long)(8 / PlotWidth * (To - From)), best = time;
        foreach (var curve in _curves)
        {
            int index = curve.IndexAt(time);
            foreach (int i in (ReadOnlySpan<int>)[index, index + 1])
            {
                if (i < 0 || i >= curve.Times.Length || Math.Abs(curve.Times[i] - time) > distance) continue;
                distance = Math.Abs(curve.Times[i] - time);
                best = curve.Times[i];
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
                SetRange(From + direction * range / 10, To + direction * range / 10);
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
            int index = direction > 0 ? curve.IndexAt(time) + 1 : TraceCurve.FirstAtOrAfter(curve.Times, time) - 1;
            if (index < 0 || index >= curve.Times.Length) continue;
            long next = curve.Times[index];
            if (best is null || (direction > 0 ? next < best : next > best)) best = next;
        }
        return best ?? time;
    }
}
