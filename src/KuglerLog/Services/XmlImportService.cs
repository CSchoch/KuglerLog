using System.Globalization;
using System.Xml.Linq;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// Parses Siemens SIMOTION / B&R export XML files into LogEntry lists.
///
/// XML structure:
///   &lt;Unit&gt;
///     &lt;Data&gt;
///       &lt;Struct name="udt_Debug"&gt;
///         &lt;Array name="Data" startidx="0"&gt;
///           &lt;Struct idx="0"&gt;
///             &lt;Item name="e_DataType"   value="0"  /&gt;
///             &lt;Item name="ui_DataSize"  value="0"  /&gt;
///             &lt;Item name="tod_Time"     value="TOD#5:57:34.088" /&gt;
///             &lt;Item name="dt_Date"      value="D#2018-06-02"    /&gt;
///             &lt;Item name="str_Description" value="..." /&gt;
///             &lt;Item name="i_DataType"   value="-1" /&gt;
///             &lt;Array name="aby_Data" startidx="0"&gt;
///               &lt;Item idx="0" value="0" /&gt; ...
///             &lt;/Array&gt;
///           &lt;/Struct&gt;
///         &lt;/Array&gt;
///       &lt;/Struct&gt;
///     &lt;/Data&gt;
///   &lt;/Unit&gt;
/// </summary>
public static class XmlImportService
{
    private const int DATA_SIZE = 1355;

    private enum ParseState { Idle, InDataArray, InStruct, InByteArray }

    public static List<LogEntry> Import(string filePath, bool showDate)
    {
        var doc = XDocument.Load(filePath);
        return ParseDocument(doc, showDate);
    }

    public static List<LogEntry> ImportFromString(string xml, bool showDate)
    {
        var doc = XDocument.Parse(xml);
        return ParseDocument(doc, showDate);
    }

    private static List<LogEntry> ParseDocument(XDocument doc, bool showDate)
    {
        var results = new List<LogEntry>();
        var state   = ParseState.Idle;

        ImportRecord? current = null;

        foreach (var el in doc.Descendants())
        {
            string name = el.Name.LocalName;
            string elName = (string?)el.Attribute("name") ?? "";
            string elIdx  = (string?)el.Attribute("idx")  ?? "";

            switch (state)
            {
                case ParseState.Idle:
                    if (name == "Array" && elName == "Data")
                        state = ParseState.InDataArray;
                    break;

                case ParseState.InDataArray:
                    if (name == "Struct" && !string.IsNullOrEmpty(elIdx))
                    {
                        current = new ImportRecord();
                        state = ParseState.InStruct;
                    }
                    break;

                case ParseState.InStruct:
                    if (name == "Item")
                    {
                        ParseStructItem(el, current!);
                    }
                    else if (name == "Array" && elName == "aby_Data")
                    {
                        state = ParseState.InByteArray;
                    }
                    else if (name == "Struct" && !string.IsNullOrEmpty(elIdx))
                    {
                        // Finalize previous struct, start new
                        if (current is not null) results.Add(BuildEntry(current, showDate));
                        current = new ImportRecord();
                    }
                    break;

                case ParseState.InByteArray:
                    if (name == "Item" && !string.IsNullOrEmpty(elIdx))
                    {
                        int idx = int.Parse(elIdx);
                        string val = (string?)el.Attribute("value") ?? "0";
                        if (idx >= 0 && idx < DATA_SIZE && current is not null)
                            current.BinaryData[idx] = byte.Parse(val);
                    }
                    else if (name == "Struct" && !string.IsNullOrEmpty(elIdx))
                    {
                        // End of byte array, new struct
                        if (current is not null) results.Add(BuildEntry(current, showDate));
                        current = new ImportRecord();
                        state = ParseState.InStruct;
                    }
                    else if (name == "Array" && elName == "Data")
                    {
                        if (current is not null) results.Add(BuildEntry(current, showDate));
                        current = null;
                        state = ParseState.InDataArray;
                    }
                    break;
            }
        }

        // Flush last record
        if (current is not null) results.Add(BuildEntry(current, showDate));

        // Reverse to restore original PLC order (Delphi version also reversed the list)
        results.Reverse();
        return results;
    }

    private static void ParseStructItem(XElement el, ImportRecord rec)
    {
        string itemName = ((string?)el.Attribute("name") ?? "").ToLowerInvariant();
        string value    = (string?)el.Attribute("value") ?? "";

        switch (itemName)
        {
            case "e_datatype":
                if (int.TryParse(value, out int dt)) rec.DataType = dt;
                break;

            case "ui_datasize":
                if (uint.TryParse(value, out uint ds)) rec.DataSize = ds;
                break;

            case "tod_time":
                rec.TimeOfDay = ParseTod(value);
                break;

            case "dt_date":
                rec.Date = ParseDate(value);
                break;

            case "str_description":
                rec.Description = value;
                break;

            case "i_datatype":
                if (int.TryParse(value, out int idt)) rec.BinaryDataType = idt;
                break;
        }
    }

    private static TimeSpan ParseTod(string value)
    {
        // Format: "TOD#h:mm:ss.zzz" or "TOD#h:mm:ss"
        string s = value.StartsWith("TOD#", StringComparison.OrdinalIgnoreCase)
            ? value[4..] : value;

        if (TimeSpan.TryParseExact(s, [@"h\:mm\:ss\.fff", @"h\:mm\:ss",
                                        @"hh\:mm\:ss\.fff", @"hh\:mm\:ss"],
                                   CultureInfo.InvariantCulture, out var ts))
            return ts;
        return TimeSpan.Zero;
    }

    private static DateTime ParseDate(string value)
    {
        // Format: "D#yyyy-MM-dd"
        string s = value.StartsWith("D#", StringComparison.OrdinalIgnoreCase)
            ? value[2..] : value;

        if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                   DateTimeStyles.None, out var d))
            return d;
        return DateTime.Today;
    }

    private static LogEntry BuildEntry(ImportRecord rec, bool showDate)
    {
        var devTime = rec.Date.Date + rec.TimeOfDay;
        bool isBinary = rec.DataType == 1; // dtData = 1 in TDataType enum
        string dataStr = "";
        if (isBinary && rec.DataSize > 0)
        {
            var sb = new System.Text.StringBuilder((int)rec.DataSize * 4);
            for (int i = 0; i < (int)rec.DataSize && i < DATA_SIZE; i++)
                sb.Append($"[{rec.BinaryData[i]:X2}]");
            dataStr = sb.ToString();
        }

        var entryType = isBinary ? EntryType.Binary : EntryType.App;
        return LogEntry.Create(DateTime.Now, devTime, rec.Description, dataStr,
                               isBinary ? 3 : 2, entryType, showDate);
    }

    private sealed class ImportRecord
    {
        public int      DataType     { get; set; }
        public uint     DataSize     { get; set; }
        public TimeSpan TimeOfDay    { get; set; }
        public DateTime Date         { get; set; } = DateTime.Today;
        public string   Description  { get; set; } = "";
        public int      BinaryDataType { get; set; }
        public byte[]   BinaryData   { get; } = new byte[DATA_SIZE];
    }
}
