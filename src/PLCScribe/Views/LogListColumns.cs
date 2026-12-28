using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

/// <summary>
/// Columns of a list with log entries: filter boxes in the headers, hiding and showing columns, and
/// columns for decoded fields. The main window and the window for saved logs both use it.
/// </summary>
internal sealed class LogListColumns
{
    private readonly ListView _list;
    private readonly GridViewColumn _text; // takes the width that the others leave
    private readonly ColumnFilters _filters;
    private readonly Func<Task<IReadOnlyCollection<string>>> _findFields;
    private readonly List<GridViewColumn> _all; // also the hidden ones, in their order

    private GridViewColumnCollection Visible => ((GridView)_list.View).Columns;

    /// <summary>The user wants to go from a filter box to the entries.</summary>
    public event Action? LeftFilter;

    /// <summary>The filter has to be applied without waiting for more input.</summary>
    public event Action? FilterCompleted;

    /// <summary>The user has clicked the star of a row, which is selected now.</summary>
    public event Action? StarClicked;

    /// <param name="findFields">Names of the decoded fields that can be shown as columns.</param>
    public LogListColumns(ListView list, GridViewColumn text, ColumnFilters filters, Func<Task<IReadOnlyCollection<string>>> findFields)
    {
        (_list, _text, _filters, _findFields) = (list, text, filters, findFields);
        _all = Visible.ToList();
        foreach (var column in _all)
        {
            column.Header = filters[(string)column.Header];
            FollowWidth(column);
        }
        NumberColumns();
        Visible.CollectionChanged += (_, _) => NumberColumns(); // also when the user drags a header
        list.SizeChanged    += (_, _) => FitText();
        list.PreviewKeyDown += OnPreviewKeyDown;
        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnClick));
    }

    private static LogColumn Of(GridViewColumn column) => (LogColumn)column.Header;

    /// <summary>Visible columns with text, so without the one for the stars.</summary>
    public IEnumerable<LogColumn> VisibleColumns => Visible.Select(Of).Where(c => c.Kind != ColumnKind.Bookmark);

    private void NumberColumns()
    {
        for (int i = 0; i < Visible.Count; i++) Of(Visible[i]).Position = i;
    }

    // ── Width ─────────────────────────────────────────────────────────────────

    // Also when the user drags another column
    private void FollowWidth(GridViewColumn column)
    {
        if (column == _text) return;
        ((System.ComponentModel.INotifyPropertyChanged)column).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GridViewColumn.ActualWidth)) FitText();
        };
    }

    /// <summary>Gives the "Text" column the width that the other columns leave.</summary>
    private void FitText()
    {
        const double border = 16, minimum = 100; // frame of the list and left edge of the rows
        double others = Visible.Where(c => c != _text).Sum(c => c.ActualWidth);
        double free = _list.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - border;
        _text.Width = Math.Max(minimum, free);
    }

    // ── Menu to choose the columns ────────────────────────────────────────────

    /// <summary>Fills a menu with the columns, the decoded fields and the switch for the filter boxes.</summary>
    public void FillMenu(ItemsControl menu)
    {
        menu.Items.Clear();
        foreach (var column in _all.Where(c => Of(c).Kind != ColumnKind.Field))
            menu.Items.Add(Item(Of(column).Name, Visible.Contains(column), () => Toggle(column)));

        menu.Items.Add(new Separator());
        var fields = new MenuItem { Header = "Werte aus den Daten", Style = (Style)menu.FindResource("SubmenuHeader") };
        AddHint(fields, "Wird gesucht…");
        menu.Items.Add(fields);
        _ = FillFieldsAsync(fields);

        menu.Items.Add(new Separator());
        var boxes = new MenuItem { Header = "Filterfelder anzeigen", IsCheckable = true, IsChecked = _filters.AreVisible };
        boxes.Click += (_, _) => _filters.AreVisible = !_filters.AreVisible;
        menu.Items.Add(boxes);
    }

    private async Task FillFieldsAsync(MenuItem menu)
    {
        var names = await _findFields();
        // Shown columns are offered even if their entries have left the list
        var shown = _all.Where(c => Of(c).Kind == ColumnKind.Field).ToDictionary(c => Of(c).Name);
        menu.Items.Clear();
        foreach (string name in names.Union(shown.Keys).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            bool isShown = shown.TryGetValue(name, out var column);
            menu.Items.Add(Item(name, isShown, () =>
            {
                if (isShown) Toggle(column!);
                else AddField(name);
            }));
        }
        if (menu.Items.Count == 0) AddHint(menu, "Noch keine Werte im Format „Name: Wert“");
    }

    private static void AddHint(MenuItem menu, string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false });

    private MenuItem Item(string name, bool isVisible, Action click)
    {
        var item = new MenuItem
        {
            Header      = name.Replace("_", "__"), // a single one would mark a shortcut
            IsCheckable = true,
            IsChecked   = isVisible,
            IsEnabled   = !isVisible || Visible.Count > 1 // one column has to stay
        };
        item.Click += (_, _) => click();
        return item;
    }

    private void Toggle(GridViewColumn column)
    {
        if (Visible.Remove(column))
        {
            _filters.Hide(Of(column));
            if (Of(column).Kind == ColumnKind.Field) _all.Remove(column);
        }
        else Show(column);
        FitText();
    }

    /// <summary>Shows a column at its place: behind the nearest visible column that comes before it.</summary>
    private void Show(GridViewColumn column)
    {
        int position = 0;
        foreach (var before in _all.TakeWhile(c => c != column))
            position = Math.Max(position, Visible.IndexOf(before) + 1);
        Visible.Insert(position, column);
    }

    /// <summary>Adds a column for a decoded field behind "Daten" and the fields that are there already.</summary>
    private GridViewColumn AddField(string name)
    {
        var field  = _filters.AddField(name);
        var column = new GridViewColumn
        {
            Header = field,
            Width  = 110,
            DisplayMemberBinding = new Binding { Converter = new FieldConverter(), ConverterParameter = field }
        };
        _all.Insert(_all.FindLastIndex(c => Of(c).Kind is ColumnKind.Data or ColumnKind.Field) + 1, column);
        FollowWidth(column);
        Show(column);
        FitText();
        return column;
    }

    // ── Last session ──────────────────────────────────────────────────────────

    /// <summary>The visible columns for the next session. Filters for a time are not kept, they would hide all new entries.</summary>
    public List<ColumnSettings> Save() => Visible.Select(column =>
    {
        var log = Of(column);
        return new ColumnSettings(log.Name, column.ActualWidth, log.Kind is ColumnKind.Added or ColumnKind.Time ? "" : log.FilterText,
                                  log.Kind == ColumnKind.Field);
    }).ToList();

    public void Restore(IReadOnlyList<ColumnSettings> columns)
    {
        var known = columns.Select(c => (Settings: c, Column: c.IsField ? AddField(c.Name) : _all.Find(a => Of(a).Name == c.Name)))
                           .Where(c => c.Column is not null).ToList();
        if (known.Count == 0) return;
        Visible.Clear();
        foreach (var (settings, column) in known)
        {
            column!.Width = settings.Width;
            Of(column).FilterText = settings.Filter;
            Visible.Add(column);
        }
        FitText();
    }

    private sealed class FieldConverter : IValueConverter
    {
        public object Convert(object value, Type t, object column, CultureInfo c) =>
            EntryOf(value) is { } entry ? ((LogColumn)column).CellText(entry) : "";
        public object ConvertBack(object value, Type t, object column, CultureInfo c) => throw new NotSupportedException();
    }

    private static LogEntry? EntryOf(object? row) => row as LogEntry ?? (row as SavedLogRow)?.Entry;

    // ── Filter boxes ──────────────────────────────────────────────────────────

    /// <summary>True for events from a header, which belong to the filter boxes and not to the entries.</summary>
    public static bool IsInHeader(object source)
    {
        for (var o = source as DependencyObject; o is Visual; o = VisualTreeHelper.GetParent(o))
            if (o is GridViewColumnHeader) return true;
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox { DataContext: LogColumn column }) return;
        switch (e.Key)
        {
            case Key.Escape when column.FilterText != "":
                column.FilterText = "";
                FilterCompleted?.Invoke();
                break;
            case Key.Enter:
                FilterCompleted?.Invoke();
                break;
            case Key.Down:
                LeftFilter?.Invoke();
                break;
            case Key.Up or Key.PageUp or Key.PageDown: // the list would select another entry
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not BookmarkStar star) return;
        _list.SelectedItem = star.DataContext; // the button takes the click that would select the row
        StarClicked?.Invoke();
    }

    /// <summary>Opens the editor below the selected row.</summary>
    public void EditBookmark(BookmarkEditor editor, BookmarkList bookmarks, Bookmark bookmark, string error = "")
    {
        _list.ScrollIntoView(_list.SelectedItem);
        _list.UpdateLayout();
        editor.PlacementTarget = _list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex) as UIElement ?? _list;
        editor.Edit(bookmarks, bookmarks.All.FirstOrDefault(bookmark.IsSamePlace) ?? bookmark, bookmark.Added, error);
    }

    // ── "Nach diesem Wert filtern" ────────────────────────────────────────────

    private (LogColumn Column, string FilterText)? _clicked;

    /// <summary>Finds the cell for which the menu opens. Returns false if it has no value to filter.</summary>
    /// <param name="x">Position in the row. Negative if the menu was opened with the keyboard, then "Text" counts.</param>
    public bool PrepareFilter(object? row, double x)
    {
        _clicked = null;
        if (EntryOf(row) is not { } entry) return false;
        var column = x < 0 ? _filters["Text"] : ColumnAt(x);
        string text = column?.FilterTextFor(entry, (row as SavedLogRow)?.File ?? "") ?? "";
        if (text == "") return false;
        _clicked = (column!, text);
        return true;
    }

    /// <summary>Finds the cell under the mouse.</summary>
    public bool PrepareFilter(ContextMenuEventArgs e)
    {
        if (e.CursorLeft < 0) return PrepareFilter(_list.SelectedItem, -1);
        if (e.OriginalSource is not DependencyObject source) return PrepareFilter(null, 0);
        while (source is FrameworkContentElement part) source = part.Parent; // a marked search text
        if (ItemsControl.ContainerFromElement(_list, source) is not ListViewItem item) return PrepareFilter(null, 0);
        var cells = FindCells(item);
        return PrepareFilter(item.DataContext, cells is null ? 0 : Math.Max(0, Mouse.GetPosition(cells).X));
    }

    private static GridViewRowPresenter? FindCells(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as GridViewRowPresenter ?? FindCells(child)) is { } found) return found;
        }
        return null;
    }

    private LogColumn? ColumnAt(double x)
    {
        foreach (var column in Visible)
        {
            x -= column.ActualWidth;
            if (x < 0) return Of(column);
        }
        return null;
    }

    /// <summary>Puts the value of the cell into the filter box of its column.</summary>
    public void FilterByValue()
    {
        if (_clicked is not { } clicked) return;
        _filters.AreVisible = true;
        clicked.Column.FilterText = clicked.FilterText;
        FilterCompleted?.Invoke();
    }
}
