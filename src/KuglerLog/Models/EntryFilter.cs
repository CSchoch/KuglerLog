namespace KuglerLog.Models;

public enum SearchScope
{
    All = 0,
    Added = 1,
    Time = 2,
    Text = 3,
    Type = 4
}

/// <summary>Finds entries by the first characters of a column, for typing in the list.</summary>
public static class EntryJump
{
    /// <summary>Index of the next match from "start" on, continuing at the top; -1 if there is none.</summary>
    public static int Find(IReadOnlyList<LogEntry> entries, string typed, SearchScope scope, int start)
    {
        // Letters can't start a time, so formatting all times is only needed for digits
        bool canBeTime = typed.Length > 0 && char.IsDigit(typed[0]);
        for (int n = 0; n < entries.Count; n++)
        {
            int i = (start + n) % entries.Count;
            if (StartsWith(entries[i])) return i;
        }
        return -1;

        bool StartsWith(LogEntry e) => scope switch
        {
            SearchScope.Added => canBeTime && Match(e.AddedFull),
            SearchScope.Time  => canBeTime && Match(e.DeviceTimeFull),
            SearchScope.Text  => Match(e.Text),
            SearchScope.Type  => Match(e.EntryTypeLabel),
            _ => Match(e.Text) || Match(e.EntryTypeLabel)
                 || (canBeTime && (Match(e.AddedFull) || Match(e.DeviceTimeFull)))
        };

        bool Match(string text) => text.StartsWith(typed, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Filter settings at one moment, so a running filter is not affected by later changes.</summary>
public sealed record EntryFilter(
    bool Controller, bool Binary, bool App, bool Error, string Search, SearchScope Scope)
{
    /// <summary>An entry is hidden if any of its types is switched off.</summary>
    public bool Matches(LogEntry e)
    {
        if (e.EntryType.HasFlag(EntryType.Controller) && !Controller) return false;
        if (e.EntryType.HasFlag(EntryType.Binary)     && !Binary)     return false;
        if (e.EntryType.HasFlag(EntryType.App)        && !App)        return false;
        if (e.EntryType.HasFlag(EntryType.Error)      && !Error)      return false;

        if (string.IsNullOrEmpty(Search)) return true;

        // Times are searched with their full date, also while the list shows only the time
        return Scope switch
        {
            SearchScope.Added => Found(e.AddedFull),
            SearchScope.Time  => Found(e.DeviceTimeFull),
            SearchScope.Text  => Found(e.Text),
            SearchScope.Type  => Found(e.EntryTypeLabel),
            _ => Found(e.Text) || Found(e.EntryTypeLabel) || Found(e.AddedFull) || Found(e.DeviceTimeFull)
        };
    }

    private bool Found(string text) => text.Contains(Search, StringComparison.OrdinalIgnoreCase);
}
