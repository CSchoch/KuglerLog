using System.IO;
using System.Xml;

namespace KuglerLog.Helpers;

/// <summary>German texts for file errors, because .NET itself reports them in English only.</summary>
public static class FileErrorText
{
    public static string Describe(Exception ex) => ex switch
    {
        XmlException x                                      => $"Kein gültiges XML (Zeile {x.LineNumber})",
        FileNotFoundException or DirectoryNotFoundException => "Datei oder Ordner nicht gefunden",
        DriveNotFoundException                              => "Laufwerk nicht gefunden",
        UnauthorizedAccessException                         => "Zugriff verweigert",
        IOException io => (io.HResult & 0xFFFF) switch // Windows error code
        {
            19        => "Datenträger ist schreibgeschützt",
            21        => "Laufwerk ist nicht bereit",
            32 or 33  => "Datei wird von einem anderen Programm verwendet",
            39 or 112 => "Datenträger ist voll",
            _         => io.Message
        },
        _ => ex.Message
    };
}
