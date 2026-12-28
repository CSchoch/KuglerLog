namespace PLCScribe.Models;

/// <summary>Finds entries by the first characters of a column, for typing in the list.</summary>
public static class EntryJump
{
    /// <summary>Index of the next match from "start" on, continuing at the top; -1 if there is none.</summary>
    public static int Find(IReadOnlyList<LogEntry> entries, string typed, int start)
    {
        if (typed == "") return -1;
        // Letters can't start a time, so formatting all times is only needed for digits
        bool canBeTime = char.IsDigit(typed[0]);
        for (int n = 0; n < entries.Count; n++)
        {
            int i = (start + n) % entries.Count;
            var e = entries[i];
            if (Match(e.Text) || Match(e.EntryTypeLabel) || (canBeTime && (Match(e.AddedFull) || Match(e.DeviceTimeFull)))) return i;
        }
        return -1;

        bool Match(string text) => text.StartsWith(typed, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Filter settings at one moment, so a running filter is not affected by later changes.</summary>
/// <param name="Search">Text that has to occur anywhere in the entry, also in its decoded data.</param>
/// <param name="Columns">Filters of single columns, which all have to match.</param>
public sealed record EntryFilter(
    bool Controller, bool Binary, bool App, bool Error, string Search, IReadOnlyList<ColumnFilter> Columns)
{
    /// <summary>Only entries with one of these bookmarks match; null if it doesn't matter.</summary>
    public BookmarkSet? Marked { get; init; }

    /// <summary>True if every entry matches.</summary>
    public bool IsEmpty => Controller && Binary && App && Error && !NeedsText && Columns.Count == 0;

    /// <summary>False if the type, the time of arrival and the file are enough to decide.</summary>
    public bool NeedsText => Search != "" || Marked is not null || Columns.Any(c => !IsKnown(c));

    public bool NeedsData => Search != "" || Columns.Any(c => c.Kind is ColumnKind.Data or ColumnKind.Field);

    private static bool IsKnown(ColumnFilter filter) => filter.Kind is ColumnKind.Added or ColumnKind.Type or ColumnKind.File;

    /// <summary>For an entry of the running list, which comes from no file.</summary>
    public bool Matches(LogEntry e) =>
        MatchesKnown(e.EntryType, e.Added, "") && (!NeedsText || MatchesText(FilterRow.Of(e, "")));

    /// <summary>
    /// First part of the filter. An entry is hidden if any of its types is switched off. Errors
    /// depend only on their own switch, so that hiding the messages of the program doesn't hide
    /// connection errors.
    /// </summary>
    public bool MatchesKnown(EntryType type, DateTime added, string file)
    {
        bool isShown = type.HasFlag(EntryType.Error)
            ? Error
            : (Controller || !type.HasFlag(EntryType.Controller))
              && (Binary  || !type.HasFlag(EntryType.Binary))
              && (App     || !type.HasFlag(EntryType.App));
        if (Marked is not null && !Marked.Contains(added)) return false;
        if (!isShown || Columns.Count == 0) return isShown;

        var row = new FilterRow { Added = added, Type = type, File = file };
        foreach (var column in Columns)
            if (IsKnown(column) && !column.Matches(row)) return false;
        return true;
    }

    /// <summary>Second part of the filter, for which a saved log has to read the entry.</summary>
    public bool MatchesText(in FilterRow row)
    {
        if (Marked is not null && Marked.Find(row.Added, row.DeviceTime) is null) return false;
        foreach (var column in Columns)
            if (!IsKnown(column) && !column.Matches(row)) return false;
        return MatchesSearch(row);
    }

    public bool MatchesSearch(in FilterRow row)
    {
        if (Search == "" || Found(row.Text, Search) || Found(row.Data, Search) || Found(LogEntry.TypeLabel(row.Type), Search)) return true;

        // Times are searched with their full date, also while the list shows only the time
        foreach (char c in Search)
            if (!char.IsAsciiDigit(c) && c is not ('.' or ':' or ' ')) return false; // can't be in a time
        Span<char> time = stackalloc char[LogEntry.MaxTimeLength];
        return Found(time[..LogEntry.WriteTime(time, row.Added, true)], Search)
               || row.DeviceTime != DateTime.MinValue && Found(time[..LogEntry.WriteTime(time, row.DeviceTime, row.HasDeviceDate)], Search);
    }

    private static bool Found(ReadOnlySpan<char> text, string search) => text.Contains(search, StringComparison.OrdinalIgnoreCase);
}
