namespace PLCScribe.Services;

/// <summary>What the main window looked like when it was closed. Null stands for the default.</summary>
public sealed class SessionSettings
{
    public string? Ip { get; set; }
    public string? Port { get; set; }
    public string? LogFile { get; set; }

    public bool ShowDate { get; set; }
    public bool Controller { get; set; } = true;
    public bool App { get; set; } = true;
    public bool Binary { get; set; }
    public bool Error { get; set; } = true;
    public bool OnlyMatches { get; set; } = true;
    public bool HasFilterBoxes { get; set; } = true;

    /// <summary>The visible columns in their order.</summary>
    public List<ColumnSettings> Columns { get; set; } = [];
    public WindowSettings? Window { get; set; }
}

/// <param name="Filter">Text in the filter box.</param>
/// <param name="IsField">True for the column of a decoded value.</param>
public sealed record ColumnSettings(string Name, double Width, string Filter = "", bool IsField = false);

public sealed record WindowSettings(double Left, double Top, double Width, double Height, bool IsMaximized);
