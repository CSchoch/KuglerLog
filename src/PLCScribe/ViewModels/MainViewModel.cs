using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCScribe.Helpers;
using PLCScribe.Models;
using PLCScribe.Services;

namespace PLCScribe.ViewModels;

public partial class MainViewModel : ObservableObject, IBookmarkSource, IDisposable
{
    // ── Services ──────────────────────────────────────────────────────────────

    private readonly TcpDebugConnection _tcp     = new();
    private readonly CsvExportService   _csv     = new();
    private readonly DecoderScriptService _decoder = new();

    // ── Master data (newest entries, never filtered; the log file has all of them) ──

    // Accessed only from the UI thread (all mutations go through Dispatcher.InvokeAsync),
    // so no lock is needed. The lock is kept only for the background snapshot in ApplyFilterAsync.
    private readonly List<LogEntry> _allEntries     = new();
    private readonly object         _allEntriesLock = new();

    /// <summary>Number of rows that the list keeps, see SetListRows.</summary>
    public int ListRows { get; private set; }

    /// <summary>
    /// True while the user reads older entries. Removing entries would then drop the selection and
    /// move the list, so it waits until the list is several times too long.
    /// </summary>
    public Func<bool> IsListInUse { get; set; } = () => false;
    private const int InUseFactor = 5;

    // Entries not yet in the log file. Normally empty, because every entry is written as it
    // arrives; fills up only while the file cannot be written. UI thread only.
    private readonly Queue<LogEntry> _unsaved = new();
    private const int MaxUnsaved = 50_000;
    private bool _saveFailed;

    // ── Bound collections ─────────────────────────────────────────────────────

    public BulkObservableCollection<LogEntry> FilteredEntries { get; } = new();

    // ── Search / filter state ─────────────────────────────────────────────────

    [ObservableProperty] private string _searchText = "";

    /// <summary>True if the search hides all other entries, false if it only marks its matches.</summary>
    [ObservableProperty] private bool _onlyMatches = true;
    public ColumnFilters Columns { get; } = new();

    [ObservableProperty] private bool _filterController = true;
    [ObservableProperty] private bool _filterBinary; // raw telegram bytes, hidden as in Delphi
    [ObservableProperty] private bool _filterApp = true;
    [ObservableProperty] private bool _filterError = true;
    [ObservableProperty] private bool _onlyBookmarks;

    /// <summary>Text to mark in the "Text" column: the search, or the filter of that column.</summary>
    [ObservableProperty] private string _highlightText = "";

    /// <summary>How many entries are visible and what hides the others; empty if nothing is hidden.</summary>
    [ObservableProperty] private string _filterInfo = "";

    /// <summary>Shown in the empty list if the filter hides everything, otherwise empty.</summary>
    [ObservableProperty] private string _noMatchInfo = "";

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly DispatcherTimer _searchDebounceTimer;
    private CancellationTokenSource? _filterCts;

    // Entries that arrive while the filter runs in the background; null when it is not running.
    // UI thread only.
    private List<LogEntry>? _arrivedWhileFiltering;

    // ── Connection state ──────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddressError), nameof(InputError))]
    [NotifyCanExecuteChangedFor(nameof(ToggleConnectCommand))]
    private string _ipAddress = "192.168.0.1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortError), nameof(InputError))]
    [NotifyCanExecuteChangedFor(nameof(ToggleConnectCommand))]
    private string _port = "5000";

    public string AddressError => ConnectionInput.CheckAddress(IpAddress);
    public string PortError    => ConnectionInput.CheckPort(Port);

    /// <summary>What has to be corrected before connecting; empty if nothing.</summary>
    public string InputError => AddressError != "" ? AddressError : PortError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionState))]
    private bool _isConnected;

    /// <summary>True after a failed attempt or a dropped connection, until the next one works.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionState))]
    private bool _isRetrying;

    /// <summary>Last message about the connection in full, for the tooltip of the short state.</summary>
    [ObservableProperty] private string _connectionDetails = "Nicht verbunden";

    [ObservableProperty] private bool _isListEmpty = true;

    /// <summary>Result of the last export or other action, shown in the bottom line.</summary>
    [ObservableProperty] private string _statusText = "";

    /// <summary>
    /// True from "Verbinden" until "Trennen", also while a lost connection is being retried.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectLabel), nameof(ConnectionState))]
    [NotifyCanExecuteChangedFor(nameof(ToggleConnectCommand))]
    private bool _isConnectionRequested;

    /// <summary>Computed label for the connect/disconnect toggle button.</summary>
    public string ConnectLabel => IsConnectionRequested ? "Trennen" : "Verbinden";

    /// <summary>Short state beside the button. The full messages are entries in the list.</summary>
    public string ConnectionState =>
        !IsConnectionRequested ? "Nicht verbunden"
        : IsConnected          ? "Verbunden"
        : IsRetrying           ? "Neuer Versuch…"
                               : "Verbindet…";

    // ── UI options ────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showDate;
    [ObservableProperty] private string _logFilePath = CsvExportService.DefaultLogFilePath();
    [ObservableProperty] private string _usbDriveLabel = "Export";
    [ObservableProperty] private char? _usbDrive;

    // ── Decoder ───────────────────────────────────────────────────────────────

    [ObservableProperty] private string _decoderPath = "";

    /// <summary>Script of the decoder editor while it is closed; null until it was opened once.</summary>
    public DecoderDraft? DecoderDraft { get; set; }

    // ── Scheduled operations ──────────────────────────────────────────────────

    private readonly System.Timers.Timer _memoryCheckTimer;
    private readonly DispatcherTimer _minuteTimer;
    private Task _usbCopy = Task.CompletedTask;

    // ── Constructor ───────────────────────────────────────────────────────────

    public MainViewModel()
    {
        Bookmarks = new BookmarkList(_csv.SaveBookmark);
        Bookmarks.Changed += OnBookmarksChanged;
        BookmarkList.Saved += OnSavedElsewhere;
        var settings = AppSettings.Load();
        Look     = settings.Look;
        ListRows = Math.Clamp(settings.ListRows, AppSettings.MinListRows, AppSettings.MaxListRows);

        // Search debounce (500ms)
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _searchDebounceTimer.Tick += (_, _) => _ = ApplyFilterAsync();
        Columns.Changed += FilterSoon;

        // TCP events
        _tcp.EntryReceived           += OnEntryReceived;
        _tcp.ConnectionStatusChanged += OnConnectionStatusChanged;
        _tcp.StatusMessage           += OnStatusMessage;
        _tcp.DataDecoder              = _decoder.ExecuteAsync;

        // The initial value does not go through OnLogFilePathChanged
        _csv.LogFilePath = LogFilePath;

        // Memory monitor every 5 minutes
        _memoryCheckTimer = new System.Timers.Timer(TimeSpan.FromMinutes(5));
        _memoryCheckTimer.Elapsed += OnMemoryCheck;
        _memoryCheckTimer.AutoReset = true;
        _memoryCheckTimer.Start();

        _minuteTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _minuteTimer.Tick += OnMinuteCheck;
        _minuteTimer.Start();
    }

    // ── Property change hooks ─────────────────────────────────────────────────

    partial void OnSearchTextChanged(string value) => FilterSoon();

    /// <summary>Filters when the user pauses typing.</summary>
    private void FilterSoon()
    {
        _currentFilter = null;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    partial void OnOnlyMatchesChanged(bool value)          => _ = ApplyFilterAsync();
    partial void OnFilterControllerChanged(bool value)     => _ = ApplyFilterAsync();
    partial void OnFilterBinaryChanged(bool value)         => _ = ApplyFilterAsync();
    partial void OnFilterAppChanged(bool value)            => _ = ApplyFilterAsync();
    partial void OnFilterErrorChanged(bool value)          => _ = ApplyFilterAsync();
    partial void OnOnlyBookmarksChanged(bool value)        => _ = ApplyFilterAsync();

    partial void OnLogFilePathChanged(string value)
    {
        _csv.LogFilePath = value;
        RetrySave();
    }

    partial void OnShowDateChanged(bool value)
    {
        _tcp.SetShowDate(value);
        // Rebuild pre-formatted strings for all existing entries
        for (int i = 0; i < _allEntries.Count; i++)
        {
            _allEntries[i] = _allEntries[i].WithDate(value);
        }
        _ = ApplyFilterAsync();
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    // Disconnecting is always possible
    private bool CanToggleConnect() => IsConnectionRequested || InputError == "";

    [RelayCommand(CanExecute = nameof(CanToggleConnect))]
    private async Task ToggleConnectAsync()
    {
        if (IsConnectionRequested)
        {
            IsConnectionRequested = false;
            await _tcp.DisconnectAsync();
            ConnectionDetails = "Nicht verbunden";
            AddMessage("Verbindung beendet", isError: false);
        }
        else
        {
            if (!ConnectionInput.TryParsePort(Port, out int port)) return;
            string address = IpAddress.Trim();
            IsRetrying            = false;
            IsConnectionRequested = true;
            ConnectionDetails     = $"Verbinde mit {address}:{port}…";
            // Not those of a shortcut or a configuration, they are chosen there
            if (address != _args.Ip) UpdateSettings(s => s.AddAddress($"{address}:{port}"));
            await _tcp.ConnectAsync(address, port);
        }
    }

    /// <summary>Takes over one of the last addresses, for example "192.168.0.1:5000".</summary>
    public void UseAddress(string address)
    {
        int colon = address.LastIndexOf(':');
        IpAddress = address[..colon];
        Port      = address[(colon + 1)..];
    }

    /// <summary>Copies the log to the USB stick. The list is not changed.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        // Entries are already in the file; only those that failed earlier are written here
        if (RetrySave() > 0)
        {
            StatusText = "Protokolldatei konnte nicht geschrieben werden – nicht exportiert";
            return;
        }
        if (UsbDrive is null) await FindUsbDriveAsync();
        if (UsbDrive is { } drive) await CopyToUsbAsync(drive);
        else StatusText = "Kein USB-Stick gefunden. Stick einstecken und erneut exportieren.";
    }

    /// <summary>Empties the list. The entries stay in the log file, so it is refused while they are not saved.</summary>
    public void ClearList()
    {
        if (RetrySave() > 0)
        {
            StatusText = "Protokolldatei konnte nicht geschrieben werden – Liste nicht geleert";
            return;
        }

        // A filter that is still running would bring the old entries back
        _filterCts?.Cancel();
        _arrivedWhileFiltering = null;

        lock (_allEntriesLock)
            _allEntries.Clear();
        _binaryCount = 0;
        FilteredEntries.Clear();
        _samples.Clear();
        _sampleValues = 0;
        IsListEmpty = true;
        StatusText  = "";
        UpdateFilterInfo();
    }

    /// <summary>Entries in the list, without the raw telegrams as long as their type is switched off.</summary>
    public int ListCount => FilterBinary ? _allEntries.Count : _allEntries.Count - _binaryCount;
    private int _binaryCount;

    /// <summary>Copy of all entries in the list, also of those that the filter hides.</summary>
    public List<LogEntry> GetEntries() => [.. _allEntries];

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Bookmarks that were set since the start of the program. The older ones are in the log files,
    /// see LoadBookmarksAsync.
    /// </summary>
    public BookmarkList Bookmarks { get; }

    /// <summary>The bookmarks for the stars in the list and for the filter.</summary>
    [ObservableProperty] private BookmarkSet _marks = new([]);

    // Texts of entries that may have left the list
    private readonly Dictionary<Bookmark, string> _markedTexts = [];

    private void OnBookmarksChanged(object? sender, EventArgs e)
    {
        Marks = new BookmarkSet(Bookmarks.All);
        if (OnlyBookmarks) _ = ApplyFilterAsync();
    }

    /// <summary>Follows a change in a window that shows a file of this log.</summary>
    private void OnSavedElsewhere(BookmarkList list, Bookmark bookmark, bool isDeleted)
    {
        if (list != Bookmarks && _csv.GetFiles().Contains(bookmark.File, StringComparer.OrdinalIgnoreCase))
            Bookmarks.Apply(bookmark with { File = "" }, isDeleted);
    }

    public async Task<string> LoadBookmarksAsync()
    {
        while (true)
        {
            int version = Bookmarks.Version;
            var (found, texts, error) = await Task.Run(async () =>
            {
                using var log = await SavedLog.OpenAsync(_csv.GetFiles());
                var marked = log.Bookmarks.ToList();
                return (marked, log.FindRows(marked).Select(row => row < 0 ? null : log.Read(row).Text).ToList(), string.Join("; ", log.Errors));
            });
            if (version != Bookmarks.Version) continue; // one was changed meanwhile

            // The running list has no file names, because the current file gets another name every day
            var bookmarks = found.Select(b => b with { File = "" }).ToList();
            for (int i = 0; i < found.Count; i++)
                if (texts[i] is { } text) _markedTexts[bookmarks[i].Place()] = text;
            // What a file contains that can't be read now must not get lost
            if (error != "") bookmarks.AddRange(Bookmarks.All.Where(b => !bookmarks.Exists(b.IsSamePlace)).ToList());
            Bookmarks.Load(bookmarks);
            return error == "" ? "" : $"Nicht gelesen: {error}";
        }
    }

    public IReadOnlyList<string?> FindTexts(IReadOnlyList<Bookmark> bookmarks)
    {
        var marks = new BookmarkSet(bookmarks);
        foreach (var entry in _allEntries)
            if (marks.Find(entry) is { } bookmark) _markedTexts[bookmark.Place()] = entry.Text;
        return bookmarks.Select(b => _markedTexts.GetValueOrDefault(b.Place())).ToList();
    }

    /// <summary>
    /// Entry of a bookmark in the list, also if the filter hides it. For a bookmark between two entries
    /// it is the one before it. Null if the bookmark is older than the list.
    /// </summary>
    public LogEntry? FindEntry(Bookmark bookmark)
    {
        if (_allEntries.Find(bookmark.IsFor) is { } entry) return entry;
        // An entry that was found before has left the list, so it is not between two others
        return _markedTexts.ContainsKey(bookmark.Place()) || _allEntries.Count == 0 || _allEntries[0].Added > bookmark.Added
            ? null : _allEntries.FindLast(e => e.Added <= bookmark.Added);
    }

    /// <summary>Log file with the entry of a bookmark, or null if it was deleted.</summary>
    public string? FindLogFile(Bookmark bookmark) => _csv.FindFile(bookmark.Added);

    /// <summary>Copies the log files in the background, because they can be up to 500 MB each.</summary>
    private async Task CopyToUsbAsync(char drive)
    {
        if (!_usbCopy.IsCompleted) return; // still busy with the previous export
        StatusText = $"Kopiere Protokoll nach {drive}:…";
        var copy = Task.Run(() => _csv.CopyToUsb(drive));
        _usbCopy = copy;
        try
        {
            string target = await copy;
            StatusText = $"Protokoll nach {target} kopiert";
            AddMessage(StatusText, isError: false);
        }
        catch (Exception ex)
        {
            StatusText = $"USB-Export auf {drive}: fehlgeschlagen";
            AddMessage($"{StatusText}: {FileErrorText.Describe(ex)}", isError: true);
        }
    }

    /// <summary>Writes pending entries in order. Returns false if some are still pending.</summary>
    private bool SaveUnsaved()
    {
        while (_unsaved.Count > 0)
        {
            var part = _unsaved.Take(1000).ToList(); // limits the memory for the text
            if (!_csv.Write(part)) return false;
            for (int i = 0; i < part.Count; i++) _unsaved.Dequeue();
        }
        return true;
    }

    // ── Entry received ────────────────────────────────────────────────────────

    private void OnEntryReceived(object? sender, LogEntry entry)
    {
        // On the UI thread this runs at once, so the entry is saved before it is ACKed
        RunOnUi(() => AddEntry(entry));
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.InvokeAsync(action);
    }

    /// <summary>Adds an entry of the program itself, such as a connection message or an error.</summary>
    public void AddMessage(string text, bool isError, string details = "") =>
        AddEntry(LogEntry.Create(DateTime.Now, DateTime.MinValue, text.ReplaceLineEndings(" "), details, 0,
                                 isError ? EntryType.App | EntryType.Error : EntryType.App, ShowDate));

    internal void AddEntry(LogEntry entry) => AddEntries([entry]);

    /// <summary>Adds entries and saves them together, which is much faster for an import.</summary>
    private void AddEntries(IReadOnlyList<LogEntry> entries)
    {
        foreach (var entry in entries)
            if (entry.RawBytes is null) _unsaved.Enqueue(entry); // raw bytes are not saved, as in Delphi
        bool saved = SaveUnsaved();
        while (_unsaved.Count > MaxUnsaved) _unsaved.Dequeue();

        foreach (var entry in entries)
        {
            if (entry.Samples is null) ShowEntry(entry);
            else KeepSamples(entry.Text, entry.Samples);
        }
        ReportSaveState(saved);
    }

    // ── Samples of a trace ────────────────────────────────────────────────────

    // The newest samples for the curves; the log file has all of them. They are kept outside of the
    // list, where several groups per second would soon push out the messages. UI thread only.
    private readonly List<TraceSamples> _samples = [];
    private int _sampleValues;
    internal const int MaxSampleValues = 1_000_000; // 4 MB, about 20 minutes with 8 signals every 10 ms
    private readonly TraceMonitor _traceMonitor = new();

    /// <summary>Copy of the samples in memory, oldest first.</summary>
    public List<TraceSamples> GetSamples() => [.. _samples];

    private void KeepSamples(string name, TraceSamples samples)
    {
        _samples.Add(samples);
        _sampleValues += samples.Values.Length;
        if (_sampleValues > MaxSampleValues)
        {
            int count = 0;
            while (_sampleValues > MaxSampleValues / 10 * 9) _sampleValues -= _samples[count++].Values.Length;
            _samples.RemoveRange(0, count);
        }
        foreach (var (text, isError) in _traceMonitor.Check(name, samples).ToList()) AddMessage(text, isError);
    }

    private void ShowEntry(LogEntry entry)
    {
        bool trimmed = false;
        IsListEmpty  = false;
        // Details of the program itself, such as an error report, have no fields
        if (entry.HasData && entry.EntryType.HasFlag(EntryType.Controller)) DataFields.AddNames(entry.Data, _fieldNames);
        // Single lock covers both Add and the memory guard to avoid TOCTOU
        lock (_allEntriesLock)
        {
            _allEntries.Add(entry);
            if (entry.EntryType.HasFlag(EntryType.Binary)) _binaryCount++;
            if (_allEntries.Count > ListRows
                && (_allEntries.Count > ListRows * InUseFactor || !IsListInUse()))
            {
                // Some more than needed, because the whole visible list is rebuilt each time
                RemoveOldest(ListRows * 9 / 10);
                trimmed = true;
            }
        }

        _arrivedWhileFiltering?.Add(entry);
        if (CurrentFilter().Matches(entry))
            FilteredEntries.Add(entry);

        if (trimmed) _ = ApplyFilterAsync(); // removes the dropped entries from the visible list too
        else UpdateFilterInfoSoon();
    }

    private void RemoveOldest(int rowsToKeep)
    {
        _allEntries.RemoveRange(0, _allEntries.Count - rowsToKeep);
        _binaryCount = _allEntries.Count(e => e.EntryType.HasFlag(EntryType.Binary));
    }

    /// <summary>Changes the number of rows that the list keeps and remembers it for the next start.</summary>
    public void SetListRows(int rows)
    {
        ListRows = Math.Clamp(rows, AppSettings.MinListRows, AppSettings.MaxListRows);
        UpdateSettings(s => s.ListRows = ListRows);

        if (_allEntries.Count <= ListRows) return;
        lock (_allEntriesLock)
            RemoveOldest(ListRows);
        _ = ApplyFilterAsync();
    }

    /// <summary>Colours of the windows.</summary>
    public Look Look { get; private set; }

    /// <summary>Remembers the colours of the windows for the next start.</summary>
    public void SetLook(Look look)
    {
        Look = look;
        UpdateSettings(s => s.Look = look);
    }

    private void UpdateSettings(Action<AppSettings> change)
    {
        string error = AppSettings.Update(change);
        if (error != "") AddMessage($"Einstellung konnte nicht gespeichert werden: {error}", isError: true);
    }

    /// <summary>Adds an entry when saving starts to fail and when it works again.</summary>
    private void ReportSaveState(bool saved)
    {
        if (saved != _saveFailed) return;
        _saveFailed = !saved; // set first, because the message below is an entry to save as well
        if (saved) AddMessage($"Protokolldatei wird wieder geschrieben ({LogFilePath})", isError: false);
        else AddMessage($"Protokolldatei kann nicht geschrieben werden: {_csv.LastError} ({LogFilePath})", isError: true);
    }

    /// <summary>Tries again to write entries that could not be saved. Returns how many are left.</summary>
    public int RetrySave()
    {
        if (_unsaved.Count > 0) ReportSaveState(SaveUnsaved());
        return _unsaved.Count;
    }

    // ── Filtering ─────────────────────────────────────────────────────────────

    private EntryFilter? _currentFilter; // null after a change

    /// <summary>What the list shows.</summary>
    private EntryFilter CurrentFilter() => _currentFilter ??=
        new(FilterController, FilterBinary, FilterApp, FilterError, OnlyMatches ? SearchText : "", Columns.Active)
            { Marked = OnlyBookmarks ? Marks : null };

    /// <summary>
    /// Next or previous entry in the visible list that contains the search text, continuing at the
    /// other end. Returns -1 if there is none.
    /// </summary>
    public int FindMatch(int from, bool forward)
    {
        var search = new EntryFilter(true, true, true, true, SearchText, []);
        int count  = FilteredEntries.Count;
        if (from < 0) from = forward ? -1 : count;
        for (int n = 1; n <= count; n++)
        {
            int i = ((from + (forward ? n : -n)) % count + count) % count;
            if (search.Matches(FilteredEntries[i])) return i;
        }
        return -1;
    }

    /// <summary>Field names that the decoded data has contained since the start of the program.</summary>
    public IReadOnlyCollection<string> FieldNames => _fieldNames;
    private readonly HashSet<string> _fieldNames = [];

    /// <summary>Shows everything again. Raw telegrams stay as they are, because they are hidden by default.</summary>
    [RelayCommand]
    private void ResetFilter()
    {
        FilterController = FilterApp = FilterError = true;
        OnlyBookmarks = false;
        Columns.Clear();
        ClearSearch();
    }

    /// <summary>Empties the search box and doesn't wait for more input.</summary>
    public void ClearSearch()
    {
        SearchText = "";
        _ = ApplyFilterAsync();
    }

    private bool _filterInfoPending;

    /// <summary>Counts once after all pending entries, not for every single one.</summary>
    private void UpdateFilterInfoSoon()
    {
        if (_filterInfoPending) return;
        _filterInfoPending = true;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _filterInfoPending = false;
            UpdateFilterInfo();
        });
    }

    private void UpdateFilterInfo()
    {
        var hiddenTypes = new List<string>();
        if (!FilterController) hiddenTypes.Add("Steuerung");
        if (!FilterApp)        hiddenTypes.Add("Programm");
        if (!FilterError)      hiddenTypes.Add("Fehler");

        var reasons = new List<string>();
        if (hiddenTypes.Count > 0) reasons.Add("ohne " + string.Join(", ", hiddenTypes));
        if (OnlyBookmarks) reasons.Add("nur Lesezeichen");
        if (OnlyMatches && SearchText != "") reasons.Add($"Suche „{SearchText}“");
        reasons.AddRange(Columns.Descriptions);

        int visible = FilteredEntries.Count, all = ListCount;
        FilterInfo  = reasons.Count == 0 ? ""
            : $"{visible.ToString("N0", German)} von {all.ToString("N0", German)} Einträgen sichtbar: {string.Join("; ", reasons)}";
        NoMatchInfo = reasons.Count == 0 || visible > 0 || all == 0 ? ""
            : "Keine Einträge für diese Filter. "
              + (all == 1 ? "1 Eintrag ist ausgeblendet." : $"{all.ToString("N0", German)} Einträge sind ausgeblendet.");
    }

    public async Task ApplyFilterAsync()
    {
        _searchDebounceTimer.Stop();
        _filterCts?.Cancel();
        _filterCts = new CancellationTokenSource();
        var token   = _filterCts.Token;
        _currentFilter = null;
        Columns.ShowErrors();
        var filter  = CurrentFilter();
        string mark = SearchText != "" ? SearchText : Columns.SearchedText;
        var arrived = _arrivedWhileFiltering = new List<LogEntry>();

        List<LogEntry> snapshot;
        lock (_allEntriesLock)
            snapshot = new List<LogEntry>(_allEntries);

        List<LogEntry> filtered;
        try
        {
            filtered = await Task.Run(() =>
            {
                var result = new List<LogEntry>(snapshot.Count);
                foreach (var e in snapshot)
                {
                    token.ThrowIfCancellationRequested();
                    if (filter.Matches(e)) result.Add(e);
                }
                return result;
            }, token);
        }
        catch (OperationCanceledException) { return; }

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested) return; // replaced by a newer filter or cleared
            _arrivedWhileFiltering = null;
            HighlightText = mark;
            FilteredEntries.ReplaceAll(filtered.Concat(arrived.Where(filter.Matches)));
            UpdateFilterInfo();
        });
    }

    // ── Import ────────────────────────────────────────────────────────────────

    /// <summary>Imports export files. A file that cannot be read is reported as an error entry.</summary>
    public async Task ImportXmlAsync(params string[] filePaths)
    {
        foreach (string path in filePaths)
        {
            try
            {
                var entries = await XmlImportService.ImportAsync(path, ShowDate, _decoder.ExecuteAsync);
                if (entries.Count == 0) throw new InvalidDataException("Die Datei enthält keine Protokolleinträge");
                AddEntries(entries);
            }
            catch (Exception ex)
            {
                AddMessage($"Import: {FileErrorText.Describe(ex)} ({path})", isError: true);
            }
        }
    }

    // ── Decoder ───────────────────────────────────────────────────────────────

    /// <summary>Decoder script that is loaded if no other one is given, as in the Delphi version.</summary>
    public static string DefaultDecoderPath => Path.Combine(AppContext.BaseDirectory, "Decoder.kld");

    /// <summary>Loads a decoder script. Problems are reported as an error entry in the list.</summary>
    public async Task<bool> LoadAndCompileDecoderAsync(string path)
    {
        DecoderPath = path;
        string error;
        try
        {
            string script = await DecoderScriptService.LoadScriptAsync(path);
            if (await _decoder.CompileAsync(script)) return true;
            error = _decoder.LastCompileError;
        }
        catch (FileNotFoundException) { error = "Datei nicht gefunden"; }
        catch (DirectoryNotFoundException) { error = "Datei nicht gefunden"; }
        catch (Exception ex) { error = ex.Message; }

        string firstLine = error.Split('\n')[0].TrimEnd();
        AddMessage($"Decoder: {firstLine} ({path})", isError: true, error.Contains('\n') ? error : "");
        return false;
    }

    public string DecoderLastError => _decoder.LastCompileError;
    public DecoderScriptService Decoder => _decoder;

    // ── Connection events ─────────────────────────────────────────────────────

    private void OnConnectionStatusChanged(object? sender, bool connected)
    {
        RunOnUi(() =>
        {
            IsConnected = connected;
            if (connected) IsRetrying = false;
        });
    }

    private void OnStatusMessage(object? sender, StatusEventArgs e)
    {
        RunOnUi(() =>
        {
            ConnectionDetails = e.Text;
            if (e.IsError && !IsConnected) IsRetrying = true;
            // Retries that keep failing for the same reason would flood the log
            if (!e.IsRepeat) AddMessage(e.Text, e.IsError);
        });
    }

    // ── USB ───────────────────────────────────────────────────────────────────

    /// <summary>Finds a stick that was plugged in before the program started.</summary>
    public async Task FindUsbDriveAsync()
    {
        // In the background, because a drive may need some time to answer
        char? drive = await Task.Run(UsbDetectionService.FindDrive);
        if (UsbDrive is null && drive is { } found) OnUsbArrived(found);
    }

    public void OnUsbArrived(char drive)
    {
        UsbDrive      = drive;
        UsbDriveLabel = $"Export ({drive}:)";
    }

    public void OnUsbRemoved(char drive)
    {
        if (UsbDrive == drive)
        {
            UsbDrive      = null;
            UsbDriveLabel = "Export";
        }
    }

    // ── Scheduled operations ──────────────────────────────────────────────────

    private void OnMemoryCheck(object? sender, System.Timers.ElapsedEventArgs e)
    {
        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        long used      = GC.GetTotalMemory(false);
        if (available > 0 && used > available / 2)
            Application.Current?.Dispatcher.InvokeAsync(ClearList);
    }

    private void OnMinuteCheck(object? sender, EventArgs e)
    {
        RetrySave();
        // The finished file of the last day goes to a USB stick that stays plugged in
        if (_csv.StartNewDay() && UsbDrive is { } drive) _ = CopyToUsbAsync(drive);
    }

    // ── Last session ──────────────────────────────────────────────────────────

    /// <summary>
    /// Continues with the values of the last session. The search and "Nur Lesezeichen" are not among
    /// them, because they would hide the new entries.
    /// </summary>
    public void Restore(SessionSettings session)
    {
        IpAddress          = session.Ip ?? IpAddress;
        Port               = session.Port ?? Port;
        LogFilePath        = session.LogFile ?? LogFilePath;
        ShowDate           = session.ShowDate;
        FilterController   = session.Controller;
        FilterApp          = session.App;
        FilterBinary       = session.Binary;
        FilterError        = session.Error;
        OnlyMatches        = session.OnlyMatches;
        Columns.AreVisible = session.HasFilterBoxes;
    }

    /// <summary>Notes the values for the next session. Those of the start parameters are not saved.</summary>
    public void SaveTo(SessionSettings session)
    {
        if (string.IsNullOrEmpty(_args.Ip))   session.Ip      = IpAddress;
        if (_args.Port is null)               session.Port    = Port;
        if (string.IsNullOrEmpty(_args.Path)) session.LogFile = LogFilePath == CsvExportService.DefaultLogFilePath() ? null : LogFilePath;
        session.ShowDate       = ShowDate;
        session.Controller     = FilterController;
        session.App            = FilterApp;
        session.Binary         = FilterBinary;
        session.Error          = FilterError;
        session.OnlyMatches    = OnlyMatches;
        session.HasFilterBoxes = Columns.AreVisible;
    }

    // ── Apply command-line settings ───────────────────────────────────────────

    private AppArgs _args = new();

    public void ApplyArgs(AppArgs args)
    {
        _args = args;
        if (!string.IsNullOrEmpty(args.Ip))          IpAddress         = args.Ip;
        if (args.Port.HasValue)                      Port              = args.Port.Value.ToString();
        if (!string.IsNullOrEmpty(args.Path))        LogFilePath       = args.Path;
        if (args.FileCount.HasValue)                 _csv.MaxFileCount = args.FileCount.Value;
        if (args.RowCount.HasValue)                  ListRows          = Math.Clamp(args.RowCount.Value, AppSettings.MinListRows, AppSettings.MaxListRows);
        _ = StartAsync(args);
    }

    private async Task StartAsync(AppArgs args)
    {
        // The decoder comes first, so the first messages after connecting are decoded already
        if (!string.IsNullOrEmpty(args.DecoderPath))  await LoadAndCompileDecoderAsync(args.DecoderPath);
        else if (File.Exists(DefaultDecoderPath))     await LoadAndCompileDecoderAsync(DefaultDecoderPath);

        if (args.AutoConnect && !IsConnectionRequested && CanToggleConnect()) await ToggleConnectAsync();
    }

    // ── IDisposable ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        _searchDebounceTimer.Stop();
        _minuteTimer.Stop();
        BookmarkList.Saved -= OnSavedElsewhere;
        _tcp.Dispose();
        if (UsbDrive is { } drive)
        {
            // Closing exports to the USB drive as well, so wait until the files are complete
            try
            {
                SaveUnsaved();
                try { _usbCopy.Wait(); } catch (AggregateException) { /* already reported */ }
                _csv.CopyToUsb(drive);
            }
            catch (Exception ex) { AddMessage($"USB-Export auf {drive}: fehlgeschlagen: {FileErrorText.Describe(ex)}", isError: true); }
        }
        SaveUnsaved();
        _memoryCheckTimer.Dispose();
        _filterCts?.Dispose();
    }
}

/// <summary>Parsed command-line arguments</summary>
public sealed class AppArgs
{
    public const string HelpText = """
        Mögliche Parameter:
        -IP gefolgt von einem Leerzeichen und der IP-Adresse
        -Port gefolgt von einem Leerzeichen und dem Port
        -Path gefolgt von einem Leerzeichen und dem Pfad für das Logfile
        -AutoConnect Automatisches Verbinden nach dem Programmstart
        -Name gefolgt von einem Leerzeichen und dem zusätzlichen Programmtitel
        -Decoder gefolgt von einem Leerzeichen und dem Pfad für das Decoderscript
        -FileCount gefolgt von einem Leerzeichen und dem Speicherplatz für die Logdateien in Schritten von 500 MB (Standard 4)
        -RowCount gefolgt von einem Leerzeichen und der Anzahl der Zeilen in der Liste (nur für diesen Start)
        """;

    public bool    ShowHelp    { get; set; }
    public string? Ip          { get; set; }
    public int?    Port        { get; set; }
    public string? Path        { get; set; }
    public bool    AutoConnect { get; set; }
    public string? WindowTitle { get; set; }
    public string? DecoderPath { get; set; }
    public int?    FileCount   { get; set; }
    public int?    RowCount    { get; set; }

    /// <summary>True if the program goes straight to the list, without the start screen.</summary>
    public bool HasStartValues => AutoConnect || FileCount is not null || RowCount is not null || Port is not null
        || !string.IsNullOrEmpty(Ip) || !string.IsNullOrEmpty(Path) || !string.IsNullOrEmpty(WindowTitle) || !string.IsNullOrEmpty(DecoderPath);

    public static AppArgs Parse(string[] args)
    {
        var result = new AppArgs();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "-ip"        when i + 1 < args.Length: result.Ip          = args[++i]; break;
                case "-port"      when i + 1 < args.Length: result.Port        = int.TryParse(args[++i], out int p) ? p : null; break;
                case "-path"      when i + 1 < args.Length: result.Path        = args[++i]; break;
                case "-name"      when i + 1 < args.Length: result.WindowTitle = args[++i]; break;
                case "-decoder"   when i + 1 < args.Length: result.DecoderPath = args[++i]; break;
                case "-filecount" when i + 1 < args.Length: result.FileCount   = int.TryParse(args[++i], out int f) ? f : null; break;
                case "-rowcount"  when i + 1 < args.Length: result.RowCount    = int.TryParse(args[++i], out int r) ? r : null; break;
                case "?" or "-?" or "/?":                    result.ShowHelp    = true; break;
                case "-autoconnect":                         result.AutoConnect = true; break;
            }
        }
        return result;
    }
}
