using System.IO;
using System.Reflection;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.ViewModels;
using Xunit;

namespace PLCScribe.Tests.ViewModels;

public sealed class MainViewModelTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 12, 24, 10, 20, 30);

    private readonly TempFolder _folder = new();
    private readonly string _log;

    public MainViewModelTests() => _log = _folder.File("Log.txt");

    public void Dispose() => _folder.Dispose();

    /// <summary>Runs a test on the UI thread with a view model that writes to the test folder.</summary>
    private Task Test(Func<MainViewModel, Task> test, params string[] args) => Ui.Run(async () =>
    {
        using var vm = new MainViewModel();
        vm.ApplyArgs(AppArgs.Parse(["-Path", _log, .. args]));
        await test(vm);
    });

    private static string[] Texts(MainViewModel vm) => vm.FilteredEntries.Select(e => e.Text).ToArray();

    private static Task WaitForTexts(MainViewModel vm, params string[] expected) =>
        Wait.Until(() => Texts(vm).SequenceEqual(expected), string.Join(", ", expected));

    /// <summary>Calls what a timer calls that only fires after minutes.</summary>
    private static void Elapse(MainViewModel vm, string handler) =>
        typeof(MainViewModel).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [null, null]);

    // ── Connection ────────────────────────────────────────────────────────────

    [Fact]
    public Task Samples_are_saved_but_not_shown_in_the_list() => Test(async vm =>
    {
        using var plc = new SimulatedPlc();
        (vm.IpAddress, vm.Port, vm.FilterBinary) = (SimulatedPlc.Ip, $"{plc.Port}", true);
        await vm.ToggleConnectCommand.ExecuteAsync(null);
        await plc.AcceptAsync();
        await plc.SendAndReadAckAsync(Telegram.Trace(1, "Achse 1", Time, 3, 0, 1.5f, 2));
        await plc.SendAndReadAckAsync(Telegram.Trace(2, "Achse 1", Time.AddMilliseconds(20), 3, 2, 2.5f));
        await WaitForTexts(vm, $"Verbunden mit 127.0.0.1:{plc.Port}", "Trace „Achse 1“ läuft, alle 10 ms: Weg");

        Assert.Equal([1.5f, 2, 2.5f], vm.GetSamples().SelectMany(s => s.Values));
        Assert.Contains("    # Trace 3 ab Wert 2 alle 10 ms: Weg [m]\r\n    # 2.5\r\n", File.ReadAllText(_log));
        vm.ClearList();
        Assert.Empty(vm.GetSamples());
    });

    [Fact]
    public Task Only_the_newest_samples_stay_in_memory() => Test(vm =>
    {
        const int size = MainViewModel.MaxSampleValues / 10;
        for (uint i = 0; i <= 10; i++)
            vm.AddEntry(LogEntry.CreateSamples(Time, "Achse 1",
                new TraceSamples(Time.AddSeconds(i * size / 1000.0), 1, i * size, 1, [new("Weg", "", false)], new float[size]), false));
        Assert.Equal(Enumerable.Range(2, 9).Select(i => (uint)i * size), vm.GetSamples().Select(s => s.Number));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Messages_of_the_plc_are_shown_and_saved() => Test(async vm =>
    {
        using var plc = new SimulatedPlc();
        (vm.IpAddress, vm.Port) = (SimulatedPlc.Ip, $"{plc.Port}");
        Assert.Equal(("Verbinden", "Nicht verbunden"), (vm.ConnectLabel, vm.ConnectionState));

        await vm.ToggleConnectCommand.ExecuteAsync(null);
        Assert.Equal(("Trennen", "Verbindet…"), (vm.ConnectLabel, vm.ConnectionState));
        await plc.AcceptAsync();
        await Wait.Until(() => vm.IsConnected, "connection");
        Assert.Equal("Verbunden", vm.ConnectionState);
        Assert.Equal($"Verbunden mit 127.0.0.1:{plc.Port}", vm.ConnectionDetails);

        await plc.SendAndReadAckAsync(Telegram.Type02(1, "Wiegen beendet", Time));
        Assert.Contains("Wiegen beendet", File.ReadAllText(_log)); // saved before the answer

        await vm.ToggleConnectCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
        Assert.Equal(("Nicht verbunden", "Nicht verbunden"), (vm.ConnectionState, vm.ConnectionDetails));
        Assert.Equal([$"Verbunden mit 127.0.0.1:{plc.Port}", "Wiegen beendet", "Verbindung beendet"], Texts(vm));
    });

    [Fact]
    public async Task Many_messages_arrive_completely_and_in_order()
    {
        const int count = 3000;
        using var plc = new SimulatedPlc();
        await Test(async vm =>
        {
            await plc.AcceptAsync();
            var sending = Task.Run(async () =>
            {
                for (int i = 0; i < count; i++)
                    await plc.SendAsync(i % 10 == 0 ? Telegram.Type03((byte)i, $"Nr. {i}", Time, 1, [(byte)i])
                                                    : Telegram.Type02((byte)i, $"Nr. {i}", Time));
            });
            for (int i = 0; i < count; i++) await plc.ReadAckAsync();
            await sending;
            Assert.Equal(Enumerable.Range(0, count).Select(i => $"Nr. {i}"), Texts(vm).Skip(1));
        }, "-IP", SimulatedPlc.Ip, "-Port", $"{plc.Port}", "-AutoConnect");
        Assert.Equal(Enumerable.Range(0, count).Select(i => $"Nr. {i}"),
                     File.ReadLines(_log).Where(l => l.Contains(";Nr. ")).Select(l => l.Split(';')[2]));
    }

    [Fact]
    public Task Same_connection_error_is_shown_only_once() => Test(async vm =>
    {
        vm.IpAddress = "0.0.0.0"; // fails at once
        await vm.ToggleConnectCommand.ExecuteAsync(null);
        await Wait.Until(() => Texts(vm).Length > 0, "error entry");
        await Task.Delay(2500);
        var entry = Assert.Single(vm.FilteredEntries);
        Assert.True(entry.IsError);
        Assert.Equal(("Neuer Versuch…", entry.Text), (vm.ConnectionState, vm.ConnectionDetails));
    });

    [Fact]
    public async Task State_follows_a_dropped_connection()
    {
        using var plc = new SimulatedPlc();
        await Test(async vm =>
        {
            await plc.AcceptAsync();
            await Wait.Until(() => vm.ConnectionState == "Verbunden", "connection");
            plc.Drop();
            await Wait.Until(() => vm.ConnectionState == "Neuer Versuch…", "retry");
            await plc.AcceptAsync();
            await Wait.Until(() => vm.ConnectionState == "Verbunden", "second connection");
            Assert.False(vm.IsRetrying);
        }, "-IP", SimulatedPlc.Ip, "-Port", $"{plc.Port}", "-AutoConnect");
    }

    [Fact]
    public Task Connecting_needs_a_valid_address_and_port() => Test(async vm =>
    {
        await Task.Delay(100);
        Assert.False(vm.IsConnectionRequested); // -AutoConnect with the wrong port
        Assert.Equal(vm.PortError, vm.InputError);
        Assert.False(vm.ToggleConnectCommand.CanExecute(null));

        vm.IpAddress = "1.2.3";
        Assert.Equal(vm.AddressError, vm.InputError); // the first mistake comes first
        (vm.IpAddress, vm.Port) = ("127.0.0.1", "5000");
        Assert.Equal("", vm.InputError);
        Assert.True(vm.ToggleConnectCommand.CanExecute(null));
    }, "-Port", "70000", "-AutoConnect");

    // ── Decoder ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Decoder_and_connection_start_with_the_program()
    {
        using var plc = new SimulatedPlc();
        await Test(async vm =>
        {
            await plc.AcceptAsync();
            await plc.SendAndReadAckAsync(Telegram.Type03(1, "Daten", Time, 5, [42]));
            Assert.Equal("5/42", vm.FilteredEntries[^1].Data);
            Assert.Equal(_folder.File("a.kld"), vm.DecoderPath);
            Assert.True(vm.Decoder.IsCompiled);
            Assert.Equal("", vm.DecoderLastError);
        }, "-IP", SimulatedPlc.Ip, "-Port", $"{plc.Port}", "-AutoConnect",
           "-Decoder", _folder.File("a.kld", "return DataType + \"/\" + Data[0];"));
        Assert.Contains(";Daten;5/42\r\n    # Rohdaten Typ 5: 2A\r\n", File.ReadAllText(_log));
    }

    [Fact]
    public async Task Decoder_next_to_the_program_is_loaded_automatically()
    {
        File.WriteAllText(MainViewModel.DefaultDecoderPath, DecoderScriptService.DefaultScript);
        try { await Test(vm => Wait.Until(() => vm.Decoder.IsCompiled, "decoder")); }
        finally { File.Delete(MainViewModel.DefaultDecoderPath); }
    }

    [Fact]
    public Task Decoder_problems_are_shown_in_the_list() => Test(async vm =>
    {
        string bad = _folder.File("bad.kld", "return a;\nreturn b;"), missing = _folder.File("x.kld");
        string missingFolder = Path.Combine(_folder.Path, "x", "x.kld");
        Assert.False(await vm.LoadAndCompileDecoderAsync(bad));
        Assert.False(await vm.LoadAndCompileDecoderAsync(missing));
        Assert.False(await vm.LoadAndCompileDecoderAsync(missingFolder));
        Assert.False(await vm.LoadAndCompileDecoderAsync(_folder.Path)); // a folder can't be read

        var entries = vm.FilteredEntries;
        Assert.StartsWith("Decoder: ", entries[0].Text);
        Assert.Equal(2, entries[0].Data.Split('\n').Length); // all errors
        Assert.Equal($"Decoder: Datei nicht gefunden ({missing})", entries[1].Text);
        Assert.Equal($"Decoder: Datei nicht gefunden ({missingFolder})", entries[2].Text);
        Assert.All(entries, e => Assert.Equal("Programm, Fehler", e.EntryTypeLabel));
        Assert.Equal(4, entries.Count);
    });

    // ── Filter ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Filters_and_search_change_the_list()
    {
        using var plc = new SimulatedPlc();
        await Test(async vm =>
        {
            string connected = $"Verbunden mit 127.0.0.1:{plc.Port}";
            byte[] telegram = Telegram.Type02(1, "Wiegen", Time);
            string raw = LogEntry.ToHex(telegram);
            await plc.AcceptAsync();
            await plc.SendAndReadAckAsync(telegram);
            vm.AddMessage("Fehler\r\nim Test", isError: true);
            Assert.Equal([connected, "Wiegen", "Fehler im Test"], Texts(vm)); // raw bytes are hidden at first

            vm.FilterBinary = true;
            await WaitForTexts(vm, connected, "Wiegen", raw, "Fehler im Test");
            vm.FilterController = false;
            await WaitForTexts(vm, connected, "Fehler im Test");
            vm.FilterError = false;
            await WaitForTexts(vm, connected);
            vm.FilterApp = false;
            await WaitForTexts(vm);
            vm.AddMessage("versteckt", isError: false);
            vm.FilterError = true;
            await WaitForTexts(vm, "Fehler im Test"); // doesn't depend on "Programm"
            vm.FilterError = false;
            await WaitForTexts(vm);
            Assert.Empty(vm.FilteredEntries);
            vm.FilterApp = vm.FilterController = vm.FilterError = true;
            vm.FilterBinary = false;
            await WaitForTexts(vm, connected, "Wiegen", "Fehler im Test", "versteckt");

            vm.SearchText = "fehler";
            await WaitForTexts(vm, "Fehler im Test");
        }, "-IP", SimulatedPlc.Ip, "-Port", $"{plc.Port}", "-AutoConnect");
    }

    [Fact]
    public async Task Filter_says_what_it_hides_and_can_be_reset()
    {
        using var plc = new SimulatedPlc();
        await Test(async vm =>
        {
            await plc.AcceptAsync();
            await plc.SendAndReadAckAsync(Telegram.Type02(1, "Wiegen", Time));
            vm.AddMessage("Störung", isError: true);
            await Ui.Idle();
            Assert.Equal(("", ""), (vm.FilterInfo, vm.NoMatchInfo));
            Assert.Equal(3, vm.ListCount); // without the raw telegram

            vm.FilterApp = false;
            await Wait.Until(() => vm.FilterInfo == "2 von 3 Einträgen sichtbar: ohne Programm", "type");
            vm.AddMessage("versteckt", isError: false); // counted although the list doesn't change
            await Wait.Until(() => vm.FilterInfo == "2 von 4 Einträgen sichtbar: ohne Programm", "hidden entry");

            vm.SearchText = "wie";
            await Wait.Until(() => vm.FilterInfo == "1 von 4 Einträgen sichtbar: ohne Programm; Suche „wie“", "search");
            Assert.Equal("wie", vm.HighlightText);

            vm.FilterController = vm.FilterError = false;
            await Wait.Until(() => vm.NoMatchInfo != "", "nothing found");
            Assert.Equal("0 von 4 Einträgen sichtbar: ohne Steuerung, Programm, Fehler; Suche „wie“", vm.FilterInfo);
            Assert.Equal("Keine Einträge für diese Filter. 4 Einträge sind ausgeblendet.", vm.NoMatchInfo);

            vm.FilterBinary = true;
            vm.ResetFilterCommand.Execute(null);
            await Wait.Until(() => vm.FilteredEntries.Count == 5, "all entries");
            Assert.Equal(("", "", "", ""), (vm.SearchText, vm.FilterInfo, vm.NoMatchInfo, vm.HighlightText));
            Assert.True(vm.FilterBinary); // hides nothing, so it stays on
            Assert.Equal(5, vm.ListCount);
        }, "-IP", SimulatedPlc.Ip, "-Port", $"{plc.Port}", "-AutoConnect");
    }

    [Fact]
    public Task Column_filters_are_named_and_reset() => Test(async vm =>
    {
        vm.AddMessage("a", false);
        vm.Columns["Text"].FilterText = " xyz ";
        vm.SearchText = "x";
        await Wait.Until(() => vm.NoMatchInfo == "Keine Einträge für diese Filter. 1 Eintrag ist ausgeblendet.", "nothing found");
        Assert.Equal("0 von 1 Einträgen sichtbar: Suche „x“; Text „xyz“", vm.FilterInfo);
        Assert.Equal("x", vm.HighlightText);
        vm.ClearSearch();
        await Wait.Until(() => vm.HighlightText == "xyz", "mark");

        vm.Columns["Zeit"].FilterText = "abc";
        await Wait.Until(() => vm.Columns.ErrorText == "Zeit nicht erkannt. Beispiel: 10:20-10:25", "error");
        Assert.True(vm.Columns["Zeit"].HasError);
        Assert.Equal("0 von 1 Einträgen sichtbar: Text „xyz“", vm.FilterInfo);

        vm.ResetFilterCommand.Execute(null);
        await Wait.Until(() => vm.FilteredEntries.Count == 1, "all entries");
        Assert.Equal(("", "", "", "", false),
                     (vm.FilterInfo, vm.HighlightText, vm.Columns.ErrorText, vm.Columns["Text"].FilterText, vm.Columns["Zeit"].HasError));
        vm.Columns["Text"].FilterText = "b";
        vm.AddMessage("a2", false); // the filter counts at once for new entries
        Assert.Single(vm.FilteredEntries);
        await Wait.Until(() => vm.NoMatchInfo != "", "nothing found");
        vm.ClearList();
        Assert.Equal("", vm.NoMatchInfo); // the list is empty for another reason
    });

    [Fact]
    public Task Search_can_leave_the_other_entries_visible() => Test(async vm =>
    {
        foreach (string text in new[] { "a1", "b", "a2", "c" }) vm.AddMessage(text, false);
        vm.OnlyMatches = false;
        vm.SearchText = "a";
        await Wait.Until(() => vm.HighlightText == "a", "search");
        Assert.Equal(4, vm.FilteredEntries.Count);
        Assert.Equal("", vm.FilterInfo);
        Assert.Equal(0, vm.FindMatch(-1, forward: true));
        Assert.Equal(2, vm.FindMatch(-1, forward: false));
        Assert.Equal(2, vm.FindMatch(0, forward: true));
        Assert.Equal(0, vm.FindMatch(2, forward: true)); // continues at the other end
        Assert.Equal(2, vm.FindMatch(0, forward: false));
        vm.SearchText = "fehlt";
        Assert.Equal(-1, vm.FindMatch(0, forward: true));

        vm.SearchText = "a";
        vm.OnlyMatches = true;
        await Wait.Until(() => vm.FilteredEntries.Count == 2, "only matches");
    });

    [Fact]
    public Task Names_of_decoded_fields_are_collected() => Test(vm =>
    {
        vm.AddEntry(LogEntry.Create(DateTime.Now, DateTime.Now, "a", "r_X: 1\r\n", 3, EntryType.Controller, false));
        vm.AddMessage("Fehler", true, "Details: x");
        Assert.Equal(["r_X"], vm.FieldNames);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Entries_that_arrive_while_filtering_are_not_lost() => Test(async vm =>
    {
        vm.AddMessage("a1", false);
        vm.AddMessage("b1", false);
        vm.OnlyMatches = false; // starts filtering in the background
        vm.AddMessage("a2", false);
        await Wait.Until(() => vm.FilteredEntries.Count == 3, "all entries");
        await Task.Delay(100);
        Assert.Equal(["a1", "b1", "a2"], Texts(vm));
    });

    [Fact]
    public Task Date_option_changes_the_entries_in_the_list() => Test(async vm =>
    {
        vm.AddMessage("a", false);
        Assert.Equal(12, vm.FilteredEntries[0].AddedFormatted.Length);
        vm.ShowDate = true;
        await Wait.Until(() => vm.FilteredEntries[0].AddedFormatted.Length == 23, "date");
        vm.AddMessage("b", false);
        Assert.Equal(23, vm.FilteredEntries[1].AddedFormatted.Length);
    });

    // ── List length ───────────────────────────────────────────────────────────

    [Fact]
    public Task List_keeps_only_the_newest_entries_but_the_file_has_all() => Test(async vm =>
    {
        Assert.Equal(AppSettings.MinListRows, vm.ListRows); // 5 is too few
        for (int i = 1; i <= 1001; i++) vm.AddMessage($"Nr. {i}", false);
        await Wait.Until(() => vm.FilteredEntries.Count == 900, "shorter list");
        Assert.Equal("Nr. 102", vm.FilteredEntries[0].Text);
        Assert.Equal("Nr. 1001", vm.FilteredEntries[^1].Text);
        Assert.Equal(1001, File.ReadLines(_log).Count(l => l.Contains(";Nr. ")));
    }, "-RowCount", "5");

    [Fact]
    public Task List_may_grow_while_the_user_reads_it() => Test(async vm =>
    {
        vm.IsListInUse = () => true;
        for (int i = 1; i <= 5000; i++) vm.AddMessage($"Nr. {i}", false);
        Assert.Equal(5000, vm.FilteredEntries.Count);
        vm.AddMessage("zu viel", false);
        await Wait.Until(() => vm.FilteredEntries.Count == 900, "shorter list");
    }, "-RowCount", "1000");

    [Fact]
    public Task List_length_is_remembered() => Test(async vm =>
    {
        string oldPath = AppSettings.FilePath;
        AppSettings.FilePath = _folder.File("settings.json");
        try
        {
            for (int i = 1; i <= 1500; i++) vm.AddMessage($"Nr. {i}", false);
            vm.SetListRows(2000);
            Assert.Equal(1500, vm.FilteredEntries.Count);
            vm.SetListRows(1000);
            await Wait.Until(() => vm.FilteredEntries.Count == 1000, "shorter list");
            Assert.Equal("Nr. 501", vm.FilteredEntries[0].Text);
            using (var next = new MainViewModel()) Assert.Equal(1000, next.ListRows);

            AppSettings.FilePath = _folder.Path; // can't be written
            vm.SetListRows(3000);
            Assert.StartsWith("Einstellung konnte nicht gespeichert werden: ", vm.FilteredEntries[^1].Text);
        }
        finally { AppSettings.FilePath = oldPath; }
    });

    // ── Log file ──────────────────────────────────────────────────────────────

    [Fact]
    public Task Entries_wait_until_the_file_can_be_written() => Test(vm =>
    {
        vm.LogFilePath = _folder.Path; // a folder
        vm.AddMessage("a", false);
        Assert.StartsWith("Protokolldatei kann nicht geschrieben werden: ", vm.FilteredEntries[1].Text);
        vm.AddMessage("b", false);
        Assert.Equal(3, vm.FilteredEntries.Count); // the problem is reported once
        Assert.Equal(3, vm.RetrySave());

        vm.ClearList();
        Assert.Equal(3, vm.FilteredEntries.Count);
        Assert.Equal("Protokolldatei konnte nicht geschrieben werden – Liste nicht geleert", vm.StatusText);
        vm.ExportCommand.Execute(null);
        Assert.Equal("Protokolldatei konnte nicht geschrieben werden – nicht exportiert", vm.StatusText);

        vm.LogFilePath = _log;
        Assert.Equal(0, vm.RetrySave());
        Assert.Equal($"Protokolldatei wird wieder geschrieben ({_log})", vm.FilteredEntries[^1].Text);
        Assert.Equal(["a", "Pro", "b", "Pro"],
                     File.ReadLines(_log).Where(l => char.IsDigit(l[0])).Select(l => l.Split(';')[2]).Select(t => t[..Math.Min(3, t.Length)]));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Not_more_than_50000_entries_wait() => Test(async vm =>
    {
        vm.LogFilePath = _folder.Path;
        string record = SimulatedExport.Record("x", "TOD#1:00:00", "D#2020-01-01");
        await vm.ImportXmlAsync(_folder.File("big.xml", SimulatedExport.Create(Enumerable.Repeat(record, 50_010).ToArray())));
        Assert.InRange(vm.RetrySave(), 50_000, 50_001); // plus the error entry
        vm.LogFilePath = _log;
    });

    [Fact]
    public Task Cleared_entries_stay_in_the_file() => Test(async vm =>
    {
        Assert.True(vm.IsListEmpty);
        vm.AddMessage("a", false);
        Assert.False(vm.IsListEmpty);
        vm.FilterBinary = true; // a filter is still running
        vm.ClearList();
        await Task.Delay(200);
        Assert.Empty(vm.FilteredEntries);
        Assert.Equal((0, true), (vm.ListCount, vm.IsListEmpty));
        Assert.Contains(";a\r\n", File.ReadAllText(_log));
    });

    [Fact]
    public Task Memory_check_does_nothing_with_enough_memory() => Test(async vm =>
    {
        vm.AddMessage("a", false);
        Elapse(vm, "OnMemoryCheck");
        await Task.Delay(100);
        Assert.Single(vm.FilteredEntries);
    });

    // ── USB ───────────────────────────────────────────────────────────────────

    [Fact]
    public Task Button_shows_the_drive_of_the_stick() => Test(vm =>
    {
        vm.OnUsbArrived('E');
        Assert.Equal("Export (E:)", vm.UsbDriveLabel);
        vm.OnUsbRemoved('F');
        Assert.Equal('E', vm.UsbDrive);
        vm.OnUsbRemoved('E');
        Assert.Equal("Export", vm.UsbDriveLabel);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task Export_copies_the_log_to_the_stick()
    {
        using var stick = new SimulatedUsbStick();
        string copy = Path.Combine(stick.Root, Path.GetFileName(_folder.Path), "Log.txt");
        await Test(async vm =>
        {
            vm.AddMessage("a", false);
            vm.OnUsbArrived(stick.Drive);
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.EndsWith("kopiert", vm.StatusText);
            Assert.Equal("a", vm.FilteredEntries[0].Text); // the list stays
            Assert.Contains(";a\r\n", File.ReadAllText(copy));
            vm.AddMessage("b", false);
        });
        Assert.Contains(";b\r\n", File.ReadAllText(copy)); // closing the program copies too
    }

    [Fact]
    public async Task Finished_day_is_copied_to_the_stick()
    {
        using var stick = new SimulatedUsbStick();
        await Test(async vm =>
        {
            vm.AddMessage("gestern", false);
            vm.OnUsbArrived(stick.Drive);
            Elapse(vm, "OnMinuteCheck"); // same day, nothing happens
            Assert.Equal("", vm.StatusText);

            File.SetLastWriteTime(_log, DateTime.Now.AddDays(-1));
            Elapse(vm, "OnMinuteCheck");
            await Wait.Until(() => vm.StatusText.EndsWith("kopiert"), "copy");
            Assert.True(File.Exists(Path.Combine(stick.Root, Path.GetFileName(_folder.Path), $"Log_{DateTime.Today.AddDays(-1):yyyy-MM-dd}.txt")));
        });
    }

    [Fact]
    public async Task Missing_stick_is_reported()
    {
        char drive = SimulatedUsbStick.FreeDrive();
        await Test(async vm =>
        {
            vm.AddMessage("a", false);
            vm.OnUsbArrived(drive);
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.Equal($"USB-Export auf {drive}: fehlgeschlagen", vm.StatusText);
        });
        // Once for the export and once for closing
        Assert.Equal(2, File.ReadLines(_log).Count(l => l.Contains("USB-Export auf")));
    }

    [Fact]
    public Task Export_without_a_stick_says_so() => Test(async vm =>
    {
        Assert.SkipWhen(UsbDetectionService.FindDrive() is not null, "A real USB stick is plugged in");
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("Kein USB-Stick gefunden. Stick einstecken und erneut exportieren.", vm.StatusText);
    });

    // ── Import ────────────────────────────────────────────────────────────────

    [Fact]
    public Task Several_files_are_imported_and_bad_ones_reported() => Test(async vm =>
    {
        string good  = _folder.File("a.xml", SimulatedExport.Create(SimulatedExport.Record("Import", "TOD#1:00:00", "D#2020-01-01")));
        string empty = _folder.File("b.xml", "<Unit/>"), missing = _folder.File("c.xml");
        await vm.ImportXmlAsync(good, empty, missing);
        Assert.Equal(["Import", $"Import: Die Datei enthält keine Protokolleinträge ({empty})",
                      $"Import: Datei oder Ordner nicht gefunden ({missing})"], Texts(vm));
        Assert.Contains("01.01.2020 01:00:00:000;Import", File.ReadAllText(_log));
    });
}
