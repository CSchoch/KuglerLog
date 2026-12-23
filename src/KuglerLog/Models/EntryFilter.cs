namespace KuglerLog.Models;

public enum SearchScope
{
    All = 0,
    Added = 1,
    Time = 2,
    Text = 3,
    Type = 4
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

        return Scope switch
        {
            SearchScope.Added => e.AddedFormatted.Contains(Search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Time  => e.DeviceTimeFormatted.Contains(Search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Text  => e.Text.Contains(Search, StringComparison.OrdinalIgnoreCase),
            SearchScope.Type  => e.EntryTypeLabel.Contains(Search, StringComparison.OrdinalIgnoreCase),
            _ => e.AddedFormatted.Contains(Search, StringComparison.OrdinalIgnoreCase)
                 || e.Text.Contains(Search, StringComparison.OrdinalIgnoreCase)
                 || e.EntryTypeLabel.Contains(Search, StringComparison.OrdinalIgnoreCase)
        };
    }
}
