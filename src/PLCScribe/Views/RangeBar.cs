using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace PLCScribe.Views;

/// <summary>
/// Shows which part of the time or of the values is visible, like the bars of the SIMOTION trace.
/// Dragging a bracket zooms, dragging the line between them moves the part.
/// </summary>
public sealed class RangeBar : FrameworkElement
{
    private const double Thickness = 18, Arrow = 18, Grab = 7, MinLength = 10;

    private enum Part { None, From, To, Both }
    private Part _part;
    private double _grabbed; // share where the line was taken

    /// <summary>Vertical bars start at the bottom.</summary>
    public Orientation Orientation { get; init; }

    /// <summary>Visible part, as shares of the whole.</summary>
    public double From { get; private set; }
    public double To { get; private set; } = 1;

    /// <summary>The user has chosen another part.</summary>
    public event EventHandler<(double From, double To)>? Changed;

    private bool IsVertical => Orientation == Orientation.Vertical;
    private double Length => Math.Max(1, (IsVertical ? ActualHeight : ActualWidth) - 2 * Arrow);

    public void Show(double from, double to)
    {
        (From, To) = (Math.Clamp(from, 0, 1), Math.Clamp(to, 0, 1));
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) =>
        IsVertical ? new Size(Thickness, 60) : new Size(60, Thickness);

    // ── Drawing ───────────────────────────────────────────────────────────────

    /// <summary>Brackets in pixels; at least a few apart, so that they can always be taken.</summary>
    private (double From, double To) Brackets()
    {
        double from = Arrow + From * Length, to = Arrow + To * Length;
        double missing = MinLength - (to - from);
        if (missing <= 0) return (from, to);
        from = Math.Clamp(from - missing / 2, Arrow, Math.Max(Arrow, Arrow + Length - MinLength));
        return (from, from + MinLength);
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool contrast = SystemParameters.HighContrast;
        var back = contrast ? SystemColors.WindowBrush : Brushes.Black;
        var pen  = new Pen(contrast ? SystemColors.WindowTextBrush : Brushes.Khaki, 1.5);
        double length = Length + 2 * Arrow;
        if (IsVertical) // drawn lying, then turned so that it starts at the bottom
            dc.PushTransform(new MatrixTransform(0, -1, 1, 0, 0, length));
        dc.DrawRectangle(back, null, new Rect(Arrow, 0, Length, Thickness));
        DrawArrow(0, -1);
        DrawArrow(length - Arrow, 1);

        var (from, to) = Brackets();
        const double middle = Thickness / 2;
        dc.DrawLine(pen, new Point(from, middle), new Point(to, middle));
        DrawBracket(from + 1, 4);
        DrawBracket(to - 1, -4);
        if (IsVertical) dc.Pop();

        void DrawBracket(double x, double foot)
        {
            dc.DrawLine(pen, new Point(x, 3), new Point(x, Thickness - 3));
            dc.DrawLine(pen, new Point(x, 3), new Point(x + foot, 3));
            dc.DrawLine(pen, new Point(x, Thickness - 3), new Point(x + foot, Thickness - 3));
        }

        void DrawArrow(double x, int direction)
        {
            dc.DrawRectangle(Look("ControlFillColorDefaultBrush"), new Pen(Look("ControlStrokeColorDefaultBrush"), 1),
                             new Rect(x + 0.5, 0.5, Arrow - 1, Thickness - 1));
            var triangle = new StreamGeometry();
            using (var context = triangle.Open())
            {
                context.BeginFigure(new Point(x + Arrow / 2 + 3 * direction, middle), true, true);
                context.PolyLineTo([new Point(x + Arrow / 2 - 2 * direction, middle - 4), new Point(x + Arrow / 2 - 2 * direction, middle + 4)], false, false);
            }
            dc.DrawGeometry(TextElement.GetForeground(this), null, triangle); // it draws again if this colour changes
        }

        Brush Look(string name) => (Brush)FindResource(name);
    }

    // ── Mouse ─────────────────────────────────────────────────────────────────

    /// <summary>Distance from the start of the bar in pixels.</summary>
    private double Place(Point at) => IsVertical ? ActualHeight - at.Y : at.X;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        BeginDrag(Place(e.GetPosition(this)));
        e.Handled = true;
    }

    internal void BeginDrag(double place)
    {
        double width = To - From;
        if (place < Arrow) Move(From - width / 10);
        else if (place > Arrow + Length) Move(From + width / 10);
        else
        {
            var (from, to) = Brackets();
            double share = (place - Arrow) / Length;
            _part = Math.Abs(place - from) <= Grab && place < (from + to) / 2 ? Part.From
                  : Math.Abs(place - to) <= Grab ? Part.To : Part.Both;
            if (_part == Part.Both && (place < from || place > to)) Move(share - width / 2); // beside the line
            _grabbed = share - From;
        }
    }

    internal void DragTo(double place)
    {
        double share = Math.Clamp((place - Arrow) / Length, 0, 1);
        if (_part == Part.From) Set(Math.Min(share, To), To);
        else if (_part == Part.To) Set(From, Math.Max(share, From));
        else if (_part == Part.Both) Move(share - _grabbed);
    }

    internal void EndDrag() => _part = Part.None;

    private void Move(double from)
    {
        double width = To - From;
        from = Math.Clamp(from, 0, 1 - width);
        Set(from, from + width);
    }

    private void Set(double from, double to)
    {
        Show(from, to);
        Changed?.Invoke(this, (From, To));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double place = Place(e.GetPosition(this));
        DragTo(place);
        var (from, to) = Brackets();
        bool onBracket = Math.Min(Math.Abs(place - from), Math.Abs(place - to)) <= Grab;
        Cursor = _part is Part.From or Part.To || onBracket ? (IsVertical ? Cursors.SizeNS : Cursors.SizeWE) : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        EndDrag();
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => EndDrag();
}
