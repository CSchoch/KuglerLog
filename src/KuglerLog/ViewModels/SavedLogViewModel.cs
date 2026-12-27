using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using KuglerLog.Helpers;
using KuglerLog.Models;
using KuglerLog.Services;

namespace KuglerLog.ViewModels;

/// <summary>One line in the list of a saved log. The same line can be read again as a new object.</summary>
public sealed class SavedLogRow(int row, string file, LogEntry entry) : IEquatable<SavedLogRow>
{
    public int Row => row;
    public string File => file;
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
public sealed partial class SavedLogViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [ObservableProperty] private string _title = "Kugler Log – Protokoll";
    [ObservableProperty] private string _statusText = "Wird geöffnet…";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private VirtualRows<SavedLogRow>? _rows;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private SearchScope _searchScope = SearchScope.All;
    [ObservableProperty] private bool _filterController = true;
    [ObservableProperty] private bool _filterBinary; // groups of samples would fill the list
    [ObservableProperty] private bool _hasBinary;
    [ObservableProperty] private bool _filterApp = true;
    [ObservableProperty] private bool _filterError = true;

    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource _filterRun = new();
    private int[]? _visible; // rows that match the filter, null = all

    public SavedLog? Log { get; private set; }

    /// <summary>Bookmarks in the opened files; null until they are open.</summary>
    public BookmarkList? Bookmarks { get; private set; }

    public SavedLogViewModel() => _searchDelay.Tick += (_, _) => _ = ApplyFilterAsync();

    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        Title = "Kugler Log – " + (paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} Protokolle");
        SavedLog log;
        try { log = await SavedLog.OpenAsync(paths, _closed.Token); }
        catch (Exception) when (_closed.IsCancellationRequested) { return; }
        if (_closed.IsCancellationRequested) // the window was closed in the last moment
        {
            log.Dispose();
            return;
        }
        Log       = log;
        Bookmarks = new BookmarkList(SaveBookmark, log.Bookmarks);
        ErrorText = log.Errors.Count == 0 ? "" : "Nicht geöffnet: " + string.Join("; ", log.Errors);
        IsOpen    = log.Files.Count > 0;
        HasBinary = log.HasBinary;
        await ApplyFilterAsync();
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    partial void OnSearchScopeChanged(SearchScope value) => _ = ApplyFilterAsync();
    partial void OnFilterControllerChanged(bool value)   => _ = ApplyFilterAsync();
    partial void OnFilterBinaryChanged(bool value)       => _ = ApplyFilterAsync();
    partial void OnFilterAppChanged(bool value)          => _ = ApplyFilterAsync();
    partial void OnFilterErrorChanged(bool value)        => _ = ApplyFilterAsync();

    private async Task ApplyFilterAsync()
    {
        _searchDelay.Stop();
        if (Log is not { } log || _closed.IsCancellationRequested) return;
        _filterRun.Cancel();
        _filterRun = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        var token  = _filterRun.Token;
        if (SearchText != "") StatusText = "Sucht…";

        var filter = new EntryFilter(FilterController, FilterBinary || !HasBinary, FilterApp, FilterError, SearchText, SearchScope);
        int[]? visible;
        try { visible = await log.FilterAsync(filter, token); }
        catch (Exception) when (token.IsCancellationRequested) { return; }
        catch (AggregateException ex) // from several threads, for example if a USB stick was removed
        {
            StatusText = $"Suche nicht möglich: {FileErrorText.Describe(ex.InnerException!)}";
            return;
        }
        if (token.IsCancellationRequested) return;

        _visible = visible;
        int count = visible?.Length ?? log.Count;
        Rows = new VirtualRows<SavedLogRow>(count, index => ReadRow(log, visible is null ? index : visible[index]),
                                            item => IndexOf(item.Row));
        StatusText = visible is null ? Entries(count) : $"{count.ToString("N0", German)} von {log.Count.ToString("N0", German)} Einträgen";
    }

    // The recording may have given the file another name since it was opened. The service finds it then.
    private static string SaveBookmark(Bookmark bookmark, bool isDeleted) =>
        new CsvExportService { LogFilePath = bookmark.File }.SaveBookmark(bookmark, isDeleted);

    private static string Entries(int count) => count.ToString("N0", German) + (count == 1 ? " Eintrag" : " Einträge");

    private static SavedLogRow ReadRow(SavedLog log, int row) => new(row, log.FileName(row), log.Read(row));

    /// <summary>Position of a row in the list, or -1 if the filter hides it.</summary>
    public int IndexOf(int row) => _visible is null ? row : Math.Max(-1, Array.BinarySearch(_visible, row));

    public Task<TraceData> ReadCurvesAsync(CancellationToken token) => Task.Run(() => TraceData.Build(Log!, token), token);

    public void Dispose()
    {
        _searchDelay.Stop();
        _closed.Cancel();
        Log?.Dispose();
    }
}
