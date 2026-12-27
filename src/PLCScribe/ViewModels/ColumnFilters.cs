using CommunityToolkit.Mvvm.ComponentModel;
using PLCScribe.Models;

namespace PLCScribe.ViewModels;

/// <summary>A column of the list with the text in its filter box.</summary>
public sealed partial class LogColumn(string name, ColumnKind kind) : ObservableObject
{
    public string Name => name;
    public ColumnKind Kind => kind;

    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _isFilterVisible = true;

    /// <summary>Text in the header. Empty for the bookmarks, whose header is a star, because the column is narrow.</summary>
    public string Title => kind == ColumnKind.Bookmark ? "" : name;

    /// <summary>Place in the list, for the order of the Tab key. WPF would go through the headers backwards.</summary>
    [ObservableProperty] private int _position;

    /// <summary>True if the text in the filter box can't be used. Set when the filter is applied, not while typing.</summary>
    [ObservableProperty] private bool _hasError;

    /// <summary>Null if the filter box is empty or has an error.</summary>
    public ColumnFilter? Filter { get; private set; }
    public string Error { get; private set; } = "";

    partial void OnFilterTextChanged(string value)
    {
        Filter = ColumnFilter.Create(kind, name, value, out string error);
        Error  = error;
    }

    public string FilterName => $"Filter für {name}";
    public string FilterHint => kind switch
    {
        ColumnKind.Added or ColumnKind.Time => "Zeit oder Zeitraum, zum Beispiel 10:20 oder 10:20-10:25, auch mit Datum",
        ColumnKind.Field                    => "Text oder Zahl, zum Beispiel >100, <5, =0 oder 10-20",
        ColumnKind.Data                     => "Text in den Daten",
        _                                   => "Text in dieser Spalte"
    };

    /// <summary>Text in the row of an entry. Data is put into one line.</summary>
    public string CellText(LogEntry entry, string file = "") => kind switch
    {
        ColumnKind.Added => entry.AddedFormatted,
        ColumnKind.Time  => entry.DeviceTimeFormatted,
        ColumnKind.Text  => entry.Text,
        ColumnKind.Data  => entry.Data.Trim().ReplaceLineEndings("; "),
        ColumnKind.Type  => entry.EntryTypeLabel,
        ColumnKind.File  => file,
        ColumnKind.Bookmark => "",
        _                => DataFields.Find(entry.Data, name, out var value) ? value.ToString() : ""
    };

    /// <summary>Filter text that finds the entries with the same value; empty if there is no value.</summary>
    public string FilterTextFor(LogEntry entry, string file = "") => (kind, CellText(entry, file)) switch
    {
        (_, "")                                          => "",
        (ColumnKind.Added or ColumnKind.Time, var time)  => time[..time.LastIndexOf(':')], // the same second
        (ColumnKind.Data, _)                             => "", // many values, and each can have its own column
        (ColumnKind.Field, var value)                    => "=" + value,
        (_, var text)                                    => text
    };

    /// <summary>Header for screen readers.</summary>
    public override string ToString() => name;
}

/// <summary>Columns of a list and their filters. The live list and the saved logs both use it.</summary>
public sealed partial class ColumnFilters : ObservableObject
{
    private readonly List<LogColumn> _columns = [];

    public ColumnFilters()
    {
        Add("Lesezeichen", ColumnKind.Bookmark);
        Add("Hinzugefügt", ColumnKind.Added);
        Add("Zeit",        ColumnKind.Time);
        Add("Text",        ColumnKind.Text);
        Add("Daten",       ColumnKind.Data);
        Add("Typ",         ColumnKind.Type);
        Add("Datei",       ColumnKind.File);
    }

    /// <summary>The user has changed a filter.</summary>
    public event Action? Changed;

    /// <summary>Whether the headers have filter boxes. Without them no column filter is active.</summary>
    [ObservableProperty] private bool _areVisible = true;

    /// <summary>What is wrong with the text in a filter box; empty if nothing.</summary>
    [ObservableProperty] private string _errorText = "";

    public LogColumn this[string name] => _columns.First(c => c.Name == name && c.Kind != ColumnKind.Field);

    /// <summary>Filters that are used now.</summary>
    public IReadOnlyList<ColumnFilter> Active => _columns.Select(c => c.Filter).OfType<ColumnFilter>().ToList();

    /// <summary>Text that the filter of the "Text" column looks for.</summary>
    public string SearchedText => this["Text"].FilterText.Trim();

    /// <summary>Column and filter text of each active filter.</summary>
    public IEnumerable<string> Descriptions =>
        _columns.Where(c => c.Filter is not null).Select(c => $"{c.Name} „{c.FilterText.Trim()}“");

    public LogColumn AddField(string name) => Add(name, ColumnKind.Field);

    /// <summary>Removes the filter of a column that is hidden, so that no filter works unseen.</summary>
    public void Hide(LogColumn column)
    {
        column.FilterText = "";
        if (column.Kind != ColumnKind.Field) return;
        column.PropertyChanged -= OnColumnChanged;
        _columns.Remove(column);
    }

    public void Clear()
    {
        foreach (var column in _columns) column.FilterText = "";
    }

    public void ShowErrors()
    {
        foreach (var column in _columns) column.HasError = column.Error != "";
        ErrorText = _columns.Find(c => c.HasError)?.Error ?? ""; // the box shows which column it is
    }

    partial void OnAreVisibleChanged(bool value)
    {
        if (!value) Clear();
        foreach (var column in _columns) column.IsFilterVisible = value && column.Kind != ColumnKind.Bookmark;
    }

    private LogColumn Add(string name, ColumnKind kind)
    {
        var column = new LogColumn(name, kind) { IsFilterVisible = AreVisible && kind != ColumnKind.Bookmark };
        column.PropertyChanged += OnColumnChanged;
        _columns.Add(column);
        return column;
    }

    private void OnColumnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogColumn.FilterText)) Changed?.Invoke();
    }
}
