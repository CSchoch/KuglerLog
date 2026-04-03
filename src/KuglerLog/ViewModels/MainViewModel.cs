using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KuglerLog.Models;
using KuglerLog.Services;

namespace KuglerLog.ViewModels;

public enum SearchScope
{
    All = 0,
    Added = 1,
    Time = 2,
    Text = 3,
    Type = 4
}

public partial class MainViewModel : ObservableObject, IDisposable
{
    // ── Services ──────────────────────────────────────────────────────────────

    private readonly TcpDebugConnection _tcp    = new();
    private readonly CsvExportService   _csv    = new();
    private readonly DecoderScriptService _decoder = new();

    // ── Master data (all entries, never filtered) ─────────────────────────────

    private readonly List<LogEntry> _allEntries = new();
    private readonly object _allEntriesLock = new();

    // ── Bound collections ─────────────────────────────────────────────────────

    public ObservableCollection<LogEntry> FilteredEntries { get; } = new();

    // ── Search / filter state ─────────────────────────────────────────────────

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private SearchScope _searchScope = SearchScope.All;
    [ObservableProperty] private bool _filterController = true;
    [ObservableProperty] private bool _filterBinary = true;
    [ObservableProperty] private bool _filterApp = true;
    [ObservableProperty] private bool _filterError = true;

    private readonly DispatcherTimer _searchDebounceTimer;
    private CancellationTokenSource? _filterCts;

    // ── Connection state ──────────────────────────────────────────────────────

    [ObservableProperty] private string _ipAddress = "192.168.0.1";
    [ObservableProperty] private int _port = 5000;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = "Nicht verbunden";

    // ── UI options ────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showDate;
    [ObservableProperty] private string _logFilePath = CsvExportService.DefaultLogFilePath();
    [ObservableProperty] private string _usbDriveLabel = "Export";
    [ObservableProperty] private char? _usbDrive;

    // ── Decoder ───────────────────────────────────────────────────────────────

    [ObservableProperty] private string _decoderPath = "";

    // ── Scheduled operations ──────────────────────────────────────────────────

    private readonly System.Timers.Timer _memoryCheckTimer;
    private readonly DispatcherTimer _autoSaveTimer;
    private DateTime _lastAutoSave = DateTime.Today;

    // ── Constructor ───────────────────────────────────────────────────────────

    public MainViewModel()
    {
        // Search debounce (500ms)
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _searchDebounceTimer.Tick += (_, _) => { _searchDebounceTimer.Stop(); _ = ApplyFilterAsync(); };

        // TCP events
        _tcp.EntryReceived           += OnEntryReceived;
        _tcp.ConnectionStatusChanged += OnConnectionStatusChanged;
        _tcp.StatusMessage           += OnStatusMessage;
        _tcp.BinaryDataReceived      += OnBinaryDataReceived;

        // Memory monitor every 5 minutes
        _memoryCheckTimer = new System.Timers.Timer(TimeSpan.FromMinutes(5));
        _memoryCheckTimer.Elapsed += OnMemoryCheck;
        _memoryCheckTimer.AutoReset = true;
        _memoryCheckTimer.Start();

        // Auto-save check every minute, triggers at 02:00
        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _autoSaveTimer.Tick += OnAutoSaveCheck;
        _autoSaveTimer.Start();
    }

    // ── Property change hooks ─────────────────────────────────────────────────

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    partial void OnSearchScopeChanged(SearchScope value)
    {
        _ = ApplyFilterAsync();
    }

    partial void OnFilterControllerChanged(bool value) => _ = ApplyFilterAsync();
    partial void OnFilterBinaryChanged(bool value)     => _ = ApplyFilterAsync();
    partial void OnFilterAppChanged(bool value)        => _ = ApplyFilterAsync();
    partial void OnFilterErrorChanged(bool value)      => _ = ApplyFilterAsync();

    partial void OnLogFilePathChanged(string value)
    {
        _csv.LogFilePath = value;
    }

    partial void OnShowDateChanged(bool value)
    {
        _tcp.SetShowDate(value);
        // Rebuild formatted strings for existing entries
        lock (_allEntriesLock)
        {
            for (int i = 0; i < _allEntries.Count; i++)
            {
                var e = _allEntries[i];
                _allEntries[i] = LogEntry.Create(
                    e.Added, e.DeviceTime, e.Text, e.Data,
                    e.TelegramType, e.EntryType, value);
            }
        }
        _ = ApplyFilterAsync();
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task ToggleConnectAsync()
    {
        if (IsConnected)
            await _tcp.DisconnectAsync();
        else
            await _tcp.ConnectAsync(IpAddress, Port);
    }

    [RelayCommand]
    private void ExportAndClear()
    {
        lock (_allEntriesLock)
        {
            _csv.LogFilePath = LogFilePath;
            _csv.WriteAll(_allEntries);
            _allEntries.Clear();
        }
        FilteredEntries.Clear();
    }

    [RelayCommand]
    private void CopyToUsb()
    {
        if (UsbDrive.HasValue)
            _csv.CopyToUsb(UsbDrive.Value);
    }

    // ── Entry received ────────────────────────────────────────────────────────

    private void OnEntryReceived(object? sender, LogEntry entry)
    {
        // This may be called from background task — marshal to UI thread
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            lock (_allEntriesLock)
                _allEntries.Add(entry);

            // Memory guard: 500k entries max
            if (_allEntries.Count > 500_000)
            {
                lock (_allEntriesLock)
                    _allEntries.RemoveRange(0, 50_000);
            }

            // Write to CSV
            _csv.Write(entry);

            // If no active search/filter, append directly for O(1) add
            if (IsEntryVisible(entry))
            {
                FilteredEntries.Add(entry);
            }
        });
    }

    private void OnBinaryDataReceived(object? sender, BinaryDataEventArgs e)
    {
        _ = ProcessBinaryEntryAsync(e);
    }

    private async Task ProcessBinaryEntryAsync(BinaryDataEventArgs e)
    {
        if (!_decoder.IsCompiled) return;
        string decoded = await _decoder.ExecuteAsync(e.DataType, e.Data);
        if (string.IsNullOrEmpty(decoded)) return;

        // Update entry in-place in _allEntries is not possible (immutable record),
        // so we find and replace. Entry count is bounded to 500k.
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            lock (_allEntriesLock)
            {
                int idx = _allEntries.IndexOf(e.Entry);
                if (idx >= 0)
                {
                    var updated = LogEntry.Create(e.Entry.Added, e.Entry.DeviceTime,
                        e.Entry.Text, decoded, e.Entry.TelegramType, e.Entry.EntryType, ShowDate);
                    _allEntries[idx] = updated;
                }
            }
            // Refresh visible list
            int visIdx = FilteredEntries.IndexOf(e.Entry);
            if (visIdx >= 0)
            {
                var updated = LogEntry.Create(e.Entry.Added, e.Entry.DeviceTime,
                    e.Entry.Text, decoded, e.Entry.TelegramType, e.Entry.EntryType, ShowDate);
                FilteredEntries[visIdx] = updated;
            }
        });
    }

    // ── Filtering ─────────────────────────────────────────────────────────────

    private bool IsEntryVisible(LogEntry e)
    {
        // Type filter
        if (e.EntryType.HasFlag(EntryType.Controller) && !FilterController) return false;
        if (e.EntryType.HasFlag(EntryType.Binary)     && !FilterBinary)     return false;
        if (e.EntryType.HasFlag(EntryType.App)        && !FilterApp)        return false;
        if (e.EntryType.HasFlag(EntryType.Error)      && !FilterError)      return false;

        // Search text
        string search = SearchText;
        if (string.IsNullOrEmpty(search)) return true;

        return SearchScope switch
        {
            SearchScope.Added => e.AddedFormatted.Contains(search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Time  => e.DeviceTimeFormatted.Contains(search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Text  => e.Text.Contains(search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Type  => e.EntryTypeLabel.Contains(search, StringComparison.OrdinalIgnoreCase),
            _ => e.AddedFormatted.Contains(search, StringComparison.OrdinalIgnoreCase)
                 || e.Text.Contains(search, StringComparison.OrdinalIgnoreCase)
                 || e.EntryTypeLabel.Contains(search, StringComparison.OrdinalIgnoreCase)
        };
    }

    private async Task ApplyFilterAsync()
    {
        // Cancel any in-progress filter
        _filterCts?.Cancel();
        _filterCts = new CancellationTokenSource();
        var token = _filterCts.Token;

        List<LogEntry> snapshot;
        lock (_allEntriesLock)
            snapshot = new List<LogEntry>(_allEntries);

        // Run filter on thread pool
        List<LogEntry>? filtered = null;
        try
        {
            filtered = await Task.Run(() =>
            {
                var result = new List<LogEntry>(snapshot.Count);
                foreach (var e in snapshot)
                {
                    token.ThrowIfCancellationRequested();
                    if (IsEntryVisible(e)) result.Add(e);
                }
                return result;
            }, token);
        }
        catch (OperationCanceledException) { return; }

        // Swap on UI thread in bulk (one CollectionChanged Reset instead of N Adds)
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            FilteredEntries.Clear();
            foreach (var e in filtered!) FilteredEntries.Add(e);
        });
    }

    // ── Import ────────────────────────────────────────────────────────────────

    public void ImportXml(string filePath)
    {
        var entries = XmlImportService.Import(filePath, ShowDate);
        lock (_allEntriesLock)
            _allEntries.AddRange(entries);
        _ = ApplyFilterAsync();
    }

    // ── Decoder ───────────────────────────────────────────────────────────────

    public async Task<bool> LoadAndCompileDecoderAsync(string path)
    {
        DecoderPath = path;
        string script = await DecoderScriptService.LoadScriptAsync(path);
        return await _decoder.CompileAsync(script);
    }

    public string DecoderLastError => _decoder.LastCompileError;
    public DecoderScriptService Decoder => _decoder;

    // ── Connection events ─────────────────────────────────────────────────────

    private void OnConnectionStatusChanged(object? sender, bool connected)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            IsConnected = connected;
            StatusText  = connected ? $"Verbunden mit {IpAddress}:{Port}" : "Nicht verbunden";
        });
    }

    private void OnStatusMessage(object? sender, string msg)
    {
        Application.Current?.Dispatcher.InvokeAsync(() => StatusText = msg);
    }

    // ── USB ───────────────────────────────────────────────────────────────────

    public void OnUsbArrived(char drive)
    {
        UsbDrive      = drive;
        UsbDriveLabel = $"Export ({drive}:)";
        _csv.CopyToUsb(drive);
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
        {
            Application.Current?.Dispatcher.InvokeAsync(ExportAndClear);
        }
    }

    private void OnAutoSaveCheck(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        if (now.Hour == 2 && now.Date != _lastAutoSave)
        {
            _lastAutoSave = now.Date;
            ExportAndClear();
        }
    }

    // ── Apply command-line settings ───────────────────────────────────────────

    public void ApplyArgs(AppArgs args)
    {
        if (!string.IsNullOrEmpty(args.Ip))           IpAddress   = args.Ip;
        if (args.Port.HasValue)                       Port        = args.Port.Value;
        if (!string.IsNullOrEmpty(args.Path))         LogFilePath = args.Path;
        if (args.FileCount.HasValue)                  _csv.MaxFileCount = args.FileCount.Value;
        if (!string.IsNullOrEmpty(args.DecoderPath))  _ = LoadAndCompileDecoderAsync(args.DecoderPath);
        if (args.AutoConnect)                         _ = ToggleConnectAsync();
    }

    // ── IDisposable ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        _tcp.Dispose();
        _csv.Dispose();
        _memoryCheckTimer.Dispose();
        _filterCts?.Dispose();
    }
}

/// <summary>Parsed command-line arguments</summary>
public sealed class AppArgs
{
    public string? Ip          { get; set; }
    public int?    Port        { get; set; }
    public string? Path        { get; set; }
    public bool    AutoConnect { get; set; }
    public string? WindowTitle { get; set; }
    public string? DecoderPath { get; set; }
    public int?    FileCount   { get; set; }

    public static AppArgs Parse(string[] args)
    {
        var result = new AppArgs();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "-ip"          when i + 1 < args.Length: result.Ip           = args[++i]; break;
                case "-port"        when i + 1 < args.Length: result.Port         = int.TryParse(args[++i], out int p) ? p : null; break;
                case "-path"        when i + 1 < args.Length: result.Path         = args[++i]; break;
                case "-name"        when i + 1 < args.Length: result.WindowTitle  = args[++i]; break;
                case "-decoder"     when i + 1 < args.Length: result.DecoderPath  = args[++i]; break;
                case "-filecount"   when i + 1 < args.Length: result.FileCount    = int.TryParse(args[++i], out int f) ? f : null; break;
                case "-autoconnect":                           result.AutoConnect  = true; break;
            }
        }
        return result;
    }
}
