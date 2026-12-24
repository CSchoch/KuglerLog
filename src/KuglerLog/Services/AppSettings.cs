using System.IO;
using System.Text.Json;
using KuglerLog.Helpers;

namespace KuglerLog.Services;

/// <summary>Settings that are kept for the Windows user after the program is closed.</summary>
public sealed class AppSettings
{
    public const int DefaultListRows = 20_000;
    public const int MinListRows = 1_000;
    public const int MaxListRows = 500_000;

    /// <summary>Number of rows that the list keeps; older entries are only in the log file.</summary>
    public int ListRows { get; set; } = DefaultListRows;

    internal static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KuglerLog", "settings.json");

    /// <summary>Reads the settings. A missing or damaged file gives the defaults.</summary>
    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Saves the settings. Returns the reason if that failed, otherwise an empty text.</summary>
    public string Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            return "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileErrorText.Describe(ex);
        }
    }
}
