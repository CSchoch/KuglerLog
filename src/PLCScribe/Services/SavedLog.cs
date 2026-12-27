using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using PLCScribe.Helpers;
using PLCScribe.Models;
using Microsoft.Win32.SafeHandles;

namespace PLCScribe.Services;

/// <summary>
/// One or several log files, shown as one log in the order in which the PC received the entries.
/// Only the time, the type and the position of each entry are kept in memory. The text is read
/// from the file when it is needed, so files of several 100 MB can be opened together.
/// Entries that are written after opening are not included.
/// </summary>
public sealed class SavedLog : ITraceRows, IDisposable
{
    private const int FileShift = 44, TypeShift = 56;
    private const ulong PlainText = 1UL << 63;

    /// <summary>Location holds the position in the file, the number of the file and the type.</summary>
    private readonly record struct Item(long Added, ulong Location)
    {
        public long Position  => (long)(Location & ((1UL << FileShift) - 1));
        public int File       => (int)(Location >> FileShift) & 0xFFF;
        public EntryType Type => (EntryType)((Location >> TypeShift) & 0xF);
        public bool IsPlain   => (Location & PlainText) != 0;
    }

    private sealed record LogFile(string Path, SafeFileHandle Handle, long Length, Encoding Encoding, int Start) : IDisposable
    {
        /// <summary>Bytes per character of the plain ASCII parts.</summary>
        public int Step => Encoding is UnicodeEncoding ? 2 : 1;
        public List<Bookmark> Bookmarks { get; } = [];
        public void Dispose() => Handle.Dispose();
    }

    private readonly List<LogFile> _files;
    private readonly Item[] _items;
    private readonly int[] _sourceOfFile;
    private readonly List<string> _sources = [];
    private readonly Reader _single;

    /// <summary>Files that could not be opened, with the reason.</summary>
    public IReadOnlyList<string> Errors { get; }
    public IReadOnlyList<string> Files => _files.Select(f => f.Path).ToList();
    public int Count => _items.Length;

    /// <summary>Bookmarks that the files contained when they were opened.</summary>
    public IEnumerable<Bookmark> Bookmarks => _files.SelectMany(f => f.Bookmarks);

    private SavedLog(List<LogFile> files, Item[] items, IReadOnlyList<string> errors)
    {
        (_files, _items, Errors) = (files, items, errors);
        _sourceOfFile = files.Select(f => SourceNumber(SourceOf(f.Path))).ToArray();
        _single = new Reader(this, 16 * 1024);
        HasBinary = Array.Exists(items, i => i.Type.HasFlag(EntryType.Binary));
    }

    // ── Open ──────────────────────────────────────────────────────────────────

    public static Task<SavedLog> OpenAsync(IReadOnlyList<string> paths, CancellationToken token = default) =>
        Task.Run(() => Open(paths, token), token);

    private static SavedLog Open(IReadOnlyList<string> paths, CancellationToken token)
    {
        var opened = new (LogFile File, List<Item> Items)?[paths.Count];
        var errors = new string?[paths.Count];
        try
        {
            Parallel.For(0, paths.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                LogFile? file = null;
                try
                {
                    file = OpenFile(paths[i]);
                    opened[i] = (file, FindEntries(file, token));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    file?.Dispose();
                    errors[i] = $"{Path.GetFileName(paths[i])}: {FileErrorText.Describe(ex)}";
                }
                catch
                {
                    file?.Dispose();
                    throw;
                }
            });
        }
        catch
        {
            foreach (var file in opened) file?.File.Dispose();
            throw;
        }
        var good = opened.OfType<(LogFile File, List<Item> Items)>().ToList();
        return new SavedLog(good.Select(f => f.File).ToList(), Merge(good.Select(f => f.Items).ToList()),
                            errors.OfType<string>().ToList());
    }

    private static LogFile OpenFile(string path)
    {
        // The running recording can go on writing to the file and rename it
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> start = stackalloc byte[3];
        int read = RandomAccess.Read(handle, start, 0);
        long length = RandomAccess.GetLength(handle);

        // The Delphi version wrote UTF-16 without a byte order mark, see CsvExportService
        if (read >= 2 && start[0] == 0xFF && start[1] == 0xFE) return new LogFile(path, handle, length, Encoding.Unicode, 2);
        if (read >= 2 && start[1] == 0) return new LogFile(path, handle, length, Encoding.Unicode, 0);
        bool hasMark = read == 3 && start.SequenceEqual(Encoding.UTF8.Preamble);
        return new LogFile(path, handle, length, Encoding.UTF8, hasMark ? 3 : 0);
    }

    private static List<Item> FindEntries(LogFile file, CancellationToken token)
    {
        var items = new List<Item>((int)Math.Min(file.Length / 150 + 16, 1 << 24));
        var buffer = new byte[1 << 20];
        long position = file.Start; // of the first byte in the buffer
        int filled = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int wanted = (int)Math.Min(buffer.Length - filled, file.Length - position - filled);
            int read = wanted > 0 ? RandomAccess.Read(file.Handle, buffer.AsSpan(filled, wanted), position + filled) : 0;
            filled += read;
            var rest = buffer.AsSpan(0, filled);
            int used = 0;
            while (LineEnd(rest[used..], file.Step) is var end and > 0)
            {
                AddLine(rest.Slice(used, end), position + used);
                used += end;
            }
            if (read == 0)
            {
                if (used < filled) AddLine(rest[used..], position + used); // no line break at the end
                items.TrimExcess();
                return items;
            }
            rest[used..].CopyTo(buffer);
            position += used;
            filled   -= used;
            if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2); // very long line
        }

        void AddLine(ReadOnlySpan<byte> line, long at)
        {
            int step = file.Step;
            if (line[0] is >= (byte)'0' and <= (byte)'9' && LogLine.ReadDateTime(line, step) is { } added)
            {
                items.Add(new Item(added.Ticks, (ulong)at | (ulong)EntryType.Controller << TypeShift));
                return;
            }
            string text = file.Encoding.GetString(line[..Math.Min(line.Length, 100 * step)]).Trim();
            if (text == "") return;
            if (text[0] != '#')
            {
                // Changed by hand or damaged: shown as it is, at the time of the entry before it
                long time = items.Count > 0 ? items[^1].Added : 0;
                items.Add(new Item(time, (ulong)at | (ulong)EntryType.Controller << TypeShift | PlainText));
            }
            else if (text.StartsWith(Bookmark.LineStart))
            {
                if (Bookmark.Read(file.Encoding.GetString(line).Trim(), file.Path, out bool isDeleted) is not { } bookmark) return;
                file.Bookmarks.RemoveAll(b => b.IsSamePlace(bookmark)); // a later line replaces an earlier one
                if (!isDeleted) file.Bookmarks.Add(bookmark);
            }
            else if (text.StartsWith("# Art: ") && items.Count > 0)
                items[^1] = new Item(items[^1].Added, items[^1].Location & ~(0xFUL << TypeShift) | (ulong)ReadType(text) << TypeShift);
        }
    }

    private static EntryType ReadType(string text)
    {
        var type = EntryType.None;
        if (text.Contains("Steuerung")) type |= EntryType.Controller;
        if (text.Contains("Binär"))     type |= EntryType.Binary;
        if (text.Contains("Programm"))  type |= EntryType.App;
        if (text.Contains("Fehler"))    type |= EntryType.Error;
        return type;
    }

    /// <summary>Length of the first line including its line break; 0 if there is no line break.</summary>
    private static int LineEnd(ReadOnlySpan<byte> bytes, int step)
    {
        if (step == 1) return bytes.IndexOf((byte)'\n') + 1;
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(bytes).IndexOf('\n') * 2 + 2;
    }

    /// <summary>
    /// Puts the entries of all files in the order of their time. The order inside a file stays, also
    /// if the clock of the PC was set back.
    /// </summary>
    private static Item[] Merge(List<List<Item>> files)
    {
        var merged = new Item[files.Sum(f => (long)f.Count)];
        var next = new int[files.Count];
        for (int count = 0; count < merged.Length;)
        {
            int first = -1;
            long limit = long.MaxValue; // the first file is ahead until another one has an earlier entry
            for (int f = 0; f < files.Count; f++)
            {
                if (next[f] == files[f].Count) continue;
                long time = files[f][next[f]].Added;
                if (first < 0) first = f;
                else if (time < files[first][next[first]].Added)
                {
                    limit = files[first][next[first]].Added;
                    first = f;
                }
                else limit = Math.Min(limit, time);
            }
            var file = files[first];
            do
            {
                var item = file[next[first]++];
                merged[count++] = item with { Location = item.Location | (ulong)first << FileShift };
            }
            while (next[first] < file.Count && file[next[first]].Added <= limit);
        }
        return merged;
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    public string FileName(int row) => Path.GetFileName(_files[_items[row].File].Path);
    public EntryType TypeOf(int row) => _items[row].Type;

    public string FileOf(int row) => _files[_items[row].File].Path;
    public DateTime AddedOf(int row) => new(_items[row].Added);
    public DateTime DeviceOf(int row) => Read(row).DeviceTime;

    /// <summary>True if there are entries with binary data, such as samples of a trace.</summary>
    public bool HasBinary { get; }

    /// <summary>Reads one entry for the list. If that fails, the entry says why.</summary>
    public LogEntry Read(int row)
    {
        try
        {
            lock (_single) return _single.Read(row);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return LogEntry.Create(new DateTime(_items[row].Added), DateTime.MinValue,
                                   $"Eintrag kann nicht gelesen werden: {FileErrorText.Describe(ex)}", "", 0, _items[row].Type, showDate: true);
        }
    }

    /// <summary>Rows of the entries with these bookmarks. -1 for a bookmark without an entry, such as one between two entries.</summary>
    public int[] FindRows(IReadOnlyList<Bookmark> bookmarks)
    {
        var rows  = new Dictionary<Bookmark, int>();
        var marks = new BookmarkSet(bookmarks);
        for (int row = 0; row < _items.Length && rows.Count < bookmarks.Count; row++)
            if (marks.Contains(AddedOf(row)) && marks.Find(AddedOf(row), DeviceOf(row), FileOf(row)) is { } bookmark)
                rows.TryAdd(bookmark.Place(), row);
        return bookmarks.Select(b => rows.GetValueOrDefault(b.Place(), -1)).ToArray();
    }

    /// <summary>Row of a bookmark, or the last one before it. -1 if everything is later.</summary>
    public int FindRowAt(Bookmark bookmark) =>
        FindRows([bookmark])[0] is var row and >= 0 ? row : Array.FindLastIndex(_items, i => i.Added <= bookmark.Added.Ticks);

    /// <summary>Rows that match the filter, or null if it lets everything through.</summary>
    public Task<int[]?> FilterAsync(EntryFilter filter, CancellationToken token) => Task.Run(() =>
    {
        if (filter.IsEmpty) return null;

        bool needsText = filter.NeedsText;
        var names = _files.Select(f => Path.GetFileName(f.Path)).ToArray();
        var parts = new ConcurrentDictionary<int, List<int>>();
        ForEachPart(Count, token, (part, from, to) =>
        {
            var found = new List<int>();
            var reader = new Reader(this, Reader.BulkSize);
            for (int row = from; row < to; row++)
            {
                var item = _items[row];
                string name = names[item.File];
                if (filter.MatchesKnown(item.Type, new DateTime(item.Added), name) && (!needsText || reader.MatchesText(row, filter, name)))
                    found.Add(row);
            }
            parts[part] = found;
        });
        return parts.OrderBy(p => p.Key).SelectMany(p => p.Value).ToArray();
    }, token);

    /// <summary>Names of all decoded fields in the files. Reads the files completely.</summary>
    public Task<HashSet<string>> FindFieldsAsync(CancellationToken token) => Task.Run(() =>
    {
        var names = new HashSet<string>();
        ForEachPart(Count, token, (_, from, to) =>
        {
            var found  = new HashSet<string>();
            var reader = new Reader(this, Reader.BulkSize);
            for (int row = from; row < to; row++)
                if (HasFields(_items[row])) reader.AddFieldNames(row, found);
            lock (names) names.UnionWith(found);
        });
        return names;
    }, token);

    // Samples are no fields, and details of the program such as an error report aren't either
    private static bool HasFields(Item item) =>
        !item.IsPlain && item.Type.HasFlag(EntryType.Controller) && !item.Type.HasFlag(EntryType.Binary);

    /// <summary>Works on parts of the rows on all processor cores.</summary>
    internal static void ForEachPart(int count, CancellationToken token, Action<int, int, int> work)
    {
        Parallel.For(0, PartCount(count), new ParallelOptions { CancellationToken = token },
                     part => work(part, part * PartSize, Math.Min(count, (part + 1) * PartSize)));
    }

    private const int PartSize = 50_000;
    internal static int PartCount(int count) => (int)(((long)count + PartSize - 1) / PartSize);

    /// <summary>
    /// Reads entries and keeps a part of each file in memory, which makes reading in order fast.
    /// Not for several threads at once.
    /// </summary>
    private sealed class Reader(SavedLog log, int size)
    {
        public const int BulkSize = 256 * 1024;

        private readonly (byte[] Bytes, long Position, int Length)[] _parts = new (byte[], long, int)[log._files.Count];
        private char[] _chars = new char[4096];

        public LogEntry Read(int row)
        {
            var item  = log._items[row];
            var file  = log._files[item.File];
            var added = new DateTime(item.Added);
            var text  = Line(item, out var details);
            if (item.IsPlain)
                return LogEntry.Create(added, DateTime.MinValue, text.ToString(), "", 0, item.Type, showDate: true);

            var fields = new LogFields(text);
            fields.Next(out _);
            fields.Next(out var time);
            fields.Next(out var message);
            var device = LogLine.ReadDeviceTime(time, added, out bool hasDate);

            string entryText = message.ToString();
            var data = new StringBuilder();
            while (fields.Next(out var field)) data.Append(field).Append("\r\n");

            int dataType = 0;
            byte[] bytes = [];
            if (item.Type.HasFlag(EntryType.Binary)) // samples: shown as they are in the file
                foreach (var line in Details(row, details).EnumerateLines())
                    if (line.Trim() is { Length: > 2 } sample && !sample.StartsWith("# Art: ")) data.Append(sample[2..]).Append("\r\n");
            if (!details.IsEmpty && RawData.Match(file.Encoding.GetString(details)) is { Success: true } raw
                && raw.Groups[2].Length % 2 == 0)
            {
                int.TryParse(raw.Groups[1].Value, out dataType);
                bytes = Convert.FromHexString(raw.Groups[2].Value);
            }
            int telegramType = device == DateTime.MinValue ? 0 : !hasDate ? 1 : data.Length > 0 || bytes.Length > 0 ? 3 : 2;
            return LogEntry.Create(added, device, entryText, data.ToString(), telegramType, item.Type, showDate: true, dataType, bytes);
        }

        /// <summary>Checks the parts of a filter that need the text. Much faster than reading an entry for it.</summary>
        public bool MatchesText(int row, EntryFilter filter, string file)
        {
            var item  = log._items[row];
            var added = new DateTime(item.Added);
            if (item.Type.HasFlag(EntryType.Binary)) return filter.MatchesText(FilterRow.Of(Read(row), file)); // samples are in other lines

            var line = Line(item, out _);
            if (item.IsPlain) return filter.MatchesText(new FilterRow { Added = added, Text = line, Type = item.Type, File = file });

            var fields = new LogFields(line);
            fields.Next(out _);
            fields.Next(out var time);
            fields.Next(out var message);
            var device = LogLine.ReadDeviceTime(time, added, out bool hasDate);
            var data   = filter.NeedsData ? ReadData(ref fields, line.Length) : default;
            return filter.MatchesText(new FilterRow
            {
                Added = added, DeviceTime = device, HasDeviceDate = hasDate, Text = message, Data = data, Type = item.Type, File = file
            });
        }

        private char[] _data = [];

        /// <summary>The remaining fields of a line, one in each line. Valid until the next call.</summary>
        private ReadOnlySpan<char> ReadData(ref LogFields fields, int lineLength)
        {
            if (_data.Length <= lineLength) _data = new char[lineLength * 2 + 1];
            int length = 0;
            while (fields.Next(out var field))
            {
                field.CopyTo(_data.AsSpan(length));
                length += field.Length;
                _data[length++] = '\n';
            }
            return _data.AsSpan(0, length);
        }

        public void AddFieldNames(int row, HashSet<string> names)
        {
            var line   = Line(log._items[row], out _);
            var fields = new LogFields(line);
            for (int i = 0; i < 3; i++) fields.Next(out _);
            DataFields.AddNames(ReadData(ref fields, line.Length), names);
        }

        /// <summary>First line of an entry without the line break. Valid until the next call.</summary>
        public ReadOnlySpan<char> Line(int row, out ReadOnlySpan<byte> details) => Line(log._items[row], out details);

        private char[] _details = [];

        /// <summary>The "#" lines of an entry. Valid until the next call.</summary>
        public ReadOnlySpan<char> Details(int row, ReadOnlySpan<byte> bytes)
        {
            if (_details.Length < bytes.Length) _details = new char[bytes.Length * 2];
            return _details.AsSpan(0, log._files[log._items[row].File].Encoding.GetChars(bytes, _details));
        }

        private ReadOnlySpan<char> Line(Item item, out ReadOnlySpan<byte> details)
        {
            var file  = log._files[item.File];
            var bytes = Entry(item, file, out int lineLength);
            details   = bytes[lineLength..];
            if (_chars.Length < lineLength) _chars = new char[lineLength * 2];
            int count = file.Encoding.GetChars(bytes[..lineLength], _chars);
            return _chars.AsSpan(0, count).TrimEnd("\r\n");
        }

        /// <summary>Bytes of an entry with the "#" lines that follow it.</summary>
        private ReadOnlySpan<byte> Entry(Item item, LogFile file, out int lineLength)
        {
            ref var part = ref _parts[item.File];
            int wanted = size;
            while (true)
            {
                if (part.Bytes is not null && item.Position >= part.Position && item.Position < part.Position + part.Length)
                {
                    var rest = part.Bytes.AsSpan(0, part.Length)[(int)(item.Position - part.Position)..];
                    bool atEnd = part.Position + part.Length >= file.Length;
                    int length = EntryLength(rest, file.Step, atEnd, out lineLength);
                    if (length > 0) return rest[..length];
                    if (part.Position == item.Position) wanted = part.Bytes.Length * 2; // too small for this entry
                }
                if (part.Bytes is null || part.Bytes.Length < wanted) part.Bytes = new byte[wanted];
                int count = (int)Math.Min(part.Bytes.Length, file.Length - item.Position);
                part.Position = item.Position;
                part.Length   = RandomAccess.Read(file.Handle, part.Bytes.AsSpan(0, count), item.Position);
                if (part.Length < count) // the file has become shorter
                {
                    lineLength = part.Length;
                    return part.Bytes.AsSpan(0, part.Length);
                }
            }
        }

        /// <summary>Length of the entry, or 0 if its end is not in these bytes.</summary>
        private static int EntryLength(ReadOnlySpan<byte> bytes, int step, bool atEnd, out int lineLength)
        {
            lineLength = LineEnd(bytes, step);
            if (lineLength == 0) return lineLength = atEnd ? bytes.Length : 0;
            int length = lineLength;
            while (length < bytes.Length)
            {
                if (bytes[length] is not ((byte)' ' or (byte)'#') || IsBookmark(bytes[length..], step)) return length;
                int next = LineEnd(bytes[length..], step);
                if (next == 0) return atEnd ? bytes.Length : 0;
                length += next;
            }
            return atEnd ? length : 0;
        }

        /// <summary>Bookmarks are added at the end of the file, so they don't belong to the entry above them.</summary>
        private static bool IsBookmark(ReadOnlySpan<byte> line, int step)
        {
            if (line.Length < Bookmark.LineStart.Length * step) return false;
            for (int i = 0; i < Bookmark.LineStart.Length; i++)
                if (line[i * step] != Bookmark.LineStart[i]) return false;
            return true;
        }
    }

    private static readonly Regex RawData = new(@"# Rohdaten Typ (-?\d+): ([0-9A-Fa-f]+)", RegexOptions.Compiled);

    // ── Values for the curves ─────────────────────────────────────────────────

    public IReadOnlyList<string> Sources => _sources;

    public void ReadValues(int from, int to, TracePart part)
    {
        var reader  = new Reader(this, Reader.BulkSize);
        var signals = new Dictionary<string, IReadOnlyList<TraceSignalInfo>>();
        for (int row = from; row < to; row++)
        {
            var item   = _items[row];
            int source = _sourceOfFile[item.File];
            var added  = new DateTime(item.Added);
            if (item.IsPlain)
            {
                part.AddRow(source, added, DateTime.MinValue, "", item.Type);
                continue;
            }
            var fields = new LogFields(reader.Line(row, out var details));
            fields.Next(out _);
            fields.Next(out var time);
            fields.Next(out var text);
            var device = LogLine.ReadDeviceTime(time, added, out _);
            part.AddRow(source, added, device, text, item.Type);
            while (fields.Next(out var field)) part.AddField(field);
            if (item.Type.HasFlag(EntryType.Binary)
                && SampleText.ReadGroup(reader.Details(row, details), row, device, signals) is { } group) part.AddSamples(group);
        }
    }

    public void ReadSamples(ReadOnlySpan<SamplePlace> places, float[] values)
    {
        var reader = new Reader(this, Reader.BulkSize);
        foreach (var place in places)
        {
            reader.Line(place.Row, out var details);
            SampleText.ReadValues(reader.Details(place.Row, details), place.Column, values.AsSpan(place.Start, place.Count));
        }
    }

    /// <summary>
    /// "Log.txt" and "Log_2026-12-24.txt" in the same folder are parts of one log, so their values
    /// belong to one curve.
    /// </summary>
    private static string SourceOf(string path) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "", PartName.Replace(Path.GetFileNameWithoutExtension(path), ""));

    private int SourceNumber(string source)
    {
        int number = _sources.IndexOf(source);
        if (number >= 0) return number;
        _sources.Add(source);
        return _sources.Count - 1;
    }

    private static readonly Regex PartName = new(@"(_\d{4}-\d{2}-\d{2})?(_\d+)?$");

    public void Dispose()
    {
        foreach (var file in _files) file.Dispose();
    }
}
