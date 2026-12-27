using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCScribe.Helpers;
using PLCScribe.Models;
using PLCScribe.Services;

namespace PLCScribe.ViewModels;

/// <summary>One line in the list of a saved log. The same line can be read again as a new object.</summary>
public sealed class SavedLogRow(int row, string path, LogEntry entry) : IEquatable<SavedLogRow>
{
    public int Row => row;
    public string Path => path;
    public string File => System.IO.Path.GetFileName(path);
    public LogEntry Entry => entry;

    public string AddedFormatted => entry.AddedFormatted;
    public string DeviceTimeFormatted => entry.DeviceTimeFormatted;
    public string Text => entry.Text;
    public string EntryTypeLabel => entry.EntryTypeLabel;
    public bool HasData => entry.HasData;
    public bool IsError => entry.IsError;

    public bool Equals(SavedLogRow? other) => other?.Row == row;
    public override bool Equals(object? other) => Equals(other as SavedLogRow);
    public override int GetHashCode() => row;
}

/// <summary>One or several opened log files with search and filter.</summary>
public sealed partial class SavedLogViewModel : ObservableObject, IBookmarkSource, IDisposable
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [ObservableProperty] private string _title = "PLCScribe – Protokoll";
    [ObservableProperty] private string _statusText = "Wird geöffnet…";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private VirtualRows<SavedLogRow>? _rows;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _onlyMatches = true;
    [ObservableProperty] private bool _filterController = true;
    [ObservableProperty] private bool _filterBinary; // groups of samples would fill the list
    [ObservableProperty] private bool _hasBinary;
    [ObservableProperty] private bool _filterApp = true;
    [ObservableProperty] private bool _filterError = true;
    [ObservableProperty] private bool _onlyBookmarks;

    public ColumnFilters Columns { get; } = new();

    /// <summary>Text to mark in the "Text" column.</summary>
    [ObservableProperty] private string _highlightText = "";

    /// <summary>True if a search or a filter is set, except for the samples that are hidden at first.</summary>
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ResetFilterCommand))] private bool _isFiltered;

    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource _filterRun = new();
    private int[]? _visible; // rows that match the filter, null = all
    private int[]? _matches; // rows that contain the search text while the others are shown too
    private Task<HashSet<string>>? _fieldNames;

    public SavedLog? Log { get; private set; }

    /// <summary>Bookmarks in the opened files; empty until they are open.</summary>
    public BookmarkList Bookmarks { get; } = new(SaveBookmark);

    /// <summary>The bookmarks for the stars in the list and for the filter.</summary>
    [ObservableProperty] private BookmarkSet _marks = new([]);

    public SavedLogViewModel()
    {
        _searchDelay.Tick += (_, _) => _ = ApplyFilterAsync();
        Columns.Changed   += FilterSoon;
        Bookmarks.Changed += (_, _) =>
        {
            Marks = new BookmarkSet(Bookmarks.All);
            if (OnlyBookmarks) _ = ApplyFilterAsync();
        };
        BookmarkList.Saved += OnSavedElsewhere;
    }

    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        Title = "PLCScribe – " + (paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} Protokolle");
        SavedLog log;
        try { log = await SavedLog.OpenAsync(paths, _closed.Token); }
        catch (Exception) when (_closed.IsCancellationRequested) { return; }
        if (_closed.IsCancellationRequested) // the window was closed in the last moment
        {
            log.Dispose();
            return;
        }
        Log       = log;
        Bookmarks.Load(log.Bookmarks);
        ErrorText = log.Errors.Count == 0 ? "" : "Nicht geöffnet: " + string.Join("; ", log.Errors);
        IsOpen    = log.Files.Count > 0;
        HasBinary = log.HasBinary;
        await ApplyFilterAsync();
    }

    partial void OnSearchTextChanged(string value) => FilterSoon();

    private void FilterSoon()
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    partial void OnOnlyMatchesChanged(bool value)        => _ = ApplyFilterAsync();
    partial void OnFilterControllerChanged(bool value)   => _ = ApplyFilterAsync();
    partial void OnFilterBinaryChanged(bool value)       => _ = ApplyFilterAsync();
    partial void OnFilterAppChanged(bool value)          => _ = ApplyFilterAsync();
    partial void OnFilterErrorChanged(bool value)        => _ = ApplyFilterAsync();
    partial void OnOnlyBookmarksChanged(bool value)      => _ = ApplyFilterAsync();

    [RelayCommand(CanExecute = nameof(IsFiltered))]
    private Task ResetFilterAsync()
    {
        FilterController = FilterApp = FilterError = true;
        OnlyBookmarks = false;
        SearchText = "";
        Columns.Clear();
        return ApplyFilterAsync();
    }

    /// <summary>Names of all decoded fields. The first call reads the files completely.</summary>
    public async Task<IReadOnlyCollection<string>> FindFieldsAsync()
    {
        if (Log is null) return [];
        _fieldNames ??= Log.FindFieldsAsync(_closed.Token);
        try { return await _fieldNames; }
        catch (Exception) // closed, or a USB stick was removed
        {
            _fieldNames = null;
            return [];
        }
    }

    /// <summary>Next or previous row in the list that contains the search text, or -1.</summary>
    public int FindMatch(int from, bool forward)
    {
        int count = _matches?.Length ?? Rows?.Count ?? 0;
        if (count == 0) return -1;
        if (_matches is null) return from < 0 ? (forward ? 0 : count - 1) : (from + (forward ? 1 : count - 1)) % count;

        // Place among the matches; a row that is no match lies between two of them
        int row   = from < 0 ? -1 : _visible is null ? from : _visible[from];
        int place = Array.BinarySearch(_matches, row);
        int next  = place >= 0 ? place + (forward ? 1 : -1) : forward ? ~place : ~place - 1;
        return IndexOf(_matches[(next + count) % count]);
    }

    /// <summary>Applies the filter if the last input is still waiting for more.</summary>
    public Task CompleteFilterAsync() => _searchDelay.IsEnabled ? ApplyFilterAsync() : Task.CompletedTask;

    public async Task ApplyFilterAsync()
    {
        _searchDelay.Stop();
        if (Log is not { } log || _closed.IsCancellationRequested) return;
        _filterRun.Cancel();
        _filterRun = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        var token  = _filterRun.Token;
        Columns.ShowErrors();
        var columns = Columns.Active;
        IsFiltered  = SearchText != "" || columns.Count > 0 || Columns.ErrorText != "" || OnlyBookmarks || !(FilterController && FilterApp && FilterError);

        var matching = new EntryFilter(FilterController, FilterBinary || !HasBinary, FilterApp, FilterError, SearchText, columns)
            { Marked = OnlyBookmarks ? Marks : null };
        bool marks   = !OnlyMatches && SearchText != "";
        string mark  = SearchText != "" ? SearchText : Columns.SearchedText;
        if (matching.NeedsText) StatusText = "Sucht…";
        int[]? visible, matches = null;
        try
        {
            visible = await log.FilterAsync(marks ? matching with { Search = "" } : matching, token);
            if (marks) matches = await log.FilterAsync(matching, token);
        }
        catch (Exception) when (token.IsCancellationRequested) { return; }
        catch (AggregateException ex) // from several threads, for example if a USB stick was removed
        {
            StatusText = $"Suche nicht möglich: {FileErrorText.Describe(ex.InnerException!)}";
            return;
        }
        if (token.IsCancellationRequested) return;

        _visible      = visible;
        _matches      = matches;
        HighlightText = mark;
        int count = visible?.Length ?? log.Count;
        Rows = new VirtualRows<SavedLogRow>(count, index => ReadRow(log, visible is null ? index : visible[index]),
                                            item => IndexOf(item.Row));
        StatusText = visible is null ? Entries(count) : $"{count.ToString("N0", German)} von {log.Count.ToString("N0", German)} Einträgen";
        if (matches is not null) StatusText += $", {matches.Length.ToString("N0", German)} Treffer";
    }

    public IReadOnlyList<string?> FindTexts(IReadOnlyList<Bookmark> bookmarks) =>
        Log is { } log ? log.FindRows(bookmarks).Select(row => row < 0 ? null : log.Read(row).Text).ToList() : new string?[bookmarks.Count];

    /// <summary>Follows a change in the main window or in another window with the same file.</summary>
    private void OnSavedElsewhere(BookmarkList list, Bookmark bookmark, bool isDeleted)
    {
        if (list == Bookmarks || Log is not { } log) return;
        if (bookmark.File == "" && log.FindRows([bookmark])[0] is var row and >= 0) bookmark = bookmark with { File = log.FileOf(row) };
        if (log.Files.Contains(bookmark.File, StringComparer.OrdinalIgnoreCase)) Bookmarks.Apply(bookmark, isDeleted);
    }

    public Task<string> LoadBookmarksAsync() => Task.FromResult(""); // they were read with the files

    /// <summary>
    /// Place of a bookmark in the list. Without an entry of its own it is the visible one before it.
    /// Returns -1 if the filter hides the entry.
    /// </summary>
    public int IndexOf(Bookmark bookmark)
    {
        int row = Log!.FindRowAt(bookmark);
        if (row < 0) return -1;
        if (_visible is null || bookmark.IsFor(Log.Read(row))) return IndexOf(row);
        int index = Array.BinarySearch(_visible, row);
        return index >= 0 ? index : ~index - 1;
    }

    /// <summary>True if the files already reached to this bookmark when they were opened.</summary>
    public bool Contains(Bookmark bookmark) => Log is { Count: > 0 } log && log.AddedOf(log.Count - 1) >= bookmark.Added;

    // The recording may have given the file another name since it was opened. The service finds it then.
    private static string SaveBookmark(Bookmark bookmark, bool isDeleted) =>
        new CsvExportService { LogFilePath = bookmark.File }.SaveBookmark(bookmark, isDeleted);

    private static string Entries(int count) => count.ToString("N0", German) + (count == 1 ? " Eintrag" : " Einträge");

    private static SavedLogRow ReadRow(SavedLog log, int row) => new(row, log.FileOf(row), log.Read(row));

    /// <summary>Position of a row in the list, or -1 if the filter hides it.</summary>
    public int IndexOf(int row) => _visible is null ? row : Math.Max(-1, Array.BinarySearch(_visible, row));

    public Task<TraceData> ReadCurvesAsync(CancellationToken token) => Task.Run(() => TraceData.Build(Log!, token), token);

    public void Dispose()
    {
        _searchDelay.Stop();
        _closed.Cancel();
        BookmarkList.Saved -= OnSavedElsewhere;
        Log?.Dispose();
    }
}
