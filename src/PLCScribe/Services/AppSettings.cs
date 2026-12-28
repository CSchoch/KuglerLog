using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PLCScribe.Helpers;
using PLCScribe.Models;

namespace PLCScribe.Services;

/// <summary>Colours of the windows.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Look>))]
public enum Look
{
    /// <summary>Follows the colour that is set for apps in Windows.</summary>
    Windows,
    Light,
    Dark
}

/// <summary>Settings that are kept for the Windows user after the program is closed.</summary>
public sealed class AppSettings
{
    public const int DefaultListRows = 20_000;
    public const int MinListRows = 1_000;
    public const int MaxListRows = 500_000;

    /// <summary>Number of rows that the list keeps; older entries are only in the log file.</summary>
    public int ListRows { get; set; } = DefaultListRows;

    public Look Look { get; set; }

    /// <summary>The machines on the start screen.</summary>
    public List<Configuration> Configurations { get; set; } = [];

    /// <summary>Addresses with ports that were used last, the newest first.</summary>
    public List<string> Addresses { get; set; } = [];
    private const int MaxAddresses = 10;

    public void AddAddress(string address)
    {
        Addresses.RemoveAll(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase));
        Addresses.Insert(0, address);
        if (Addresses.Count > MaxAddresses) Addresses.RemoveRange(MaxAddresses, Addresses.Count - MaxAddresses);
    }

    public SessionSettings Session { get; set; } = new();

    internal static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCScribe", "settings.json");

    /// <summary>Settings of KuglerLog, the name of the program up to 2.1.0. Read until there are own ones.</summary>
    internal static string OldFilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KuglerLog", "settings.json");

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented          = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder                = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping // readable umlauts
    };

    /// <summary>Reads the settings. A missing or damaged file gives the defaults.</summary>
    public static AppSettings Load()
    {
        try { return Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new AppSettings(); }
    }

    private static AppSettings Read()
    {
        string path = File.Exists(FilePath) ? FilePath : OldFilePath;
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Format) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // The next change writes a new file, and the configurations in this one may still be needed
            File.Copy(path, FilePath + ".bak", overwrite: true);
            return new AppSettings();
        }
    }

    /// <summary>
    /// Changes the saved settings. They are read again before, because another PLCScribe may have
    /// changed them meanwhile. Returns the reason if that failed, otherwise an empty text.
    /// </summary>
    public static string Update(Action<AppSettings> change)
    {
        try
        {
            var settings = Read();
            change(settings);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // First completely beside the old file, which stays if that fails
            string temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Format));
            File.Move(temporary, FilePath, overwrite: true);
            return "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileErrorText.Describe(ex);
        }
    }
}
