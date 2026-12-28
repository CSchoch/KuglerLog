using System.IO;
using PLCScribe.Services;
using PLCScribe.ViewModels;

namespace PLCScribe.Models;

/// <summary>A machine on the start screen, with the same values as the start parameters.</summary>
public sealed record Configuration
{
    public string Name { get; init; } = "";
    public string Ip { get; init; } = "";
    public int Port { get; init; } = 5000;
    public string LogFile { get; init; } = "";

    /// <summary>Decoder script, or empty for the one beside the program.</summary>
    public string Decoder { get; init; } = "";

    /// <summary>Space for the log files in steps of 500 MB.</summary>
    public int FileCount { get; init; } = CsvExportService.DefaultFileCount;

    /// <summary>Rows in the list, or null for the number that is set in the list.</summary>
    public int? RowCount { get; init; }

    public bool AutoConnect { get; init; } = true;

    public AppArgs ToArgs() => new()
    {
        WindowTitle = Name, Ip = Ip, Port = Port, Path = LogFile, DecoderPath = Decoder,
        FileCount = FileCount, RowCount = RowCount, AutoConnect = AutoConnect
    };

    /// <summary>Log file for a machine: a folder of its own beside the usual log, so that two machines are not mixed.</summary>
    public static string LogFileFor(string name)
    {
        string folder = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        return Path.Combine(Path.GetDirectoryName(CsvExportService.DefaultLogFilePath())!, folder, "Log.txt");
    }
}
