namespace PLCScribe.Models;

/// <summary>
/// Finds the decoded fields in the data of an entry. The decoder returns one line for each field,
/// such as "r_NettoWeight: 12.5". Lines in another form are ordinary text.
/// </summary>
public static class DataFields
{
    private const int MaxNameLength = 80;  // a longer one is a sentence with a colon
    private const int MaxNames      = 1000; // more than a menu can show, for data with changing names

    /// <summary>Splits a line into name and value. A time such as 10:20:30 has no name.</summary>
    public static bool Read(ReadOnlySpan<char> line, out ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
    {
        int colon = line.IndexOf(':');
        name  = colon < 0 ? default : line[..colon].Trim();
        value = colon < 0 ? default : line[(colon + 1)..].Trim();
        return !name.IsEmpty && (char.IsLetter(name[0]) || name[0] == '_');
    }

    /// <summary>Finds the value of a field in the data. The first one counts if there are several.</summary>
    public static bool Find(ReadOnlySpan<char> data, string name, out ReadOnlySpan<char> value)
    {
        // Looking for the name first is much faster than splitting all lines
        for (int start = 0; data[start..].IndexOf(name) is var found and >= 0; start += found + 1)
        {
            int at    = start + found;
            int begin = data[..at].LastIndexOf('\n') + 1;
            int end   = data[at..].IndexOf('\n');
            var line  = end < 0 ? data[begin..] : data[begin..(at + end)];
            if (Read(line, out var lineName, out value) && lineName.SequenceEqual(name)) return true;
        }
        value = default;
        return false;
    }

    /// <summary>Adds the names of all fields in the data.</summary>
    public static void AddNames(ReadOnlySpan<char> data, HashSet<string> names)
    {
        var known = names.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var line in data.EnumerateLines())
            if (names.Count < MaxNames && Read(line, out var name, out _) && name.Length <= MaxNameLength) known.Add(name);
    }
}
