using System.Globalization;

namespace KuglerLog.Helpers;

/// <summary>Checks the address and port typed by the user before a connection is attempted.</summary>
public static class ConnectionInput
{
    /// <summary>What is wrong with the address; empty if it can be used. Host names are allowed too.</summary>
    public static string CheckAddress(string text)
    {
        text = text.Trim();
        // .NET would accept "192.168.0" as 192.168.0.0, and "192.168.0.300" as a host name
        bool valid = text.All(c => char.IsAsciiDigit(c) || c == '.')
            ? text.Split('.') is { Length: 4 } parts && parts.All(p => byte.TryParse(p, out _))
            : Uri.CheckHostName(text) != UriHostNameType.Unknown;
        return valid ? "" : "Die IP-Adresse ist ungültig. Beispiel: 192.168.0.1";
    }

    /// <summary>What is wrong with the port; empty if it can be used.</summary>
    public static string CheckPort(string text) =>
        TryParsePort(text, out _) ? "" : "Der Port muss eine Zahl von 1 bis 65535 sein.";

    public static bool TryParsePort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
}
