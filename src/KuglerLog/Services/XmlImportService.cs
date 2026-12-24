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

    /// <summary>
    /// Reads an export file. Data records are turned into text by the decoder.
    /// Runs the decoder on the calling thread, only the file is read in the background.
    /// </summary>
    public static async Task<List<LogEntry>> ImportAsync(
        string filePath, bool showDate, Func<int, byte[], Task<string>> decoder)
    {
        var records = await Task.Run(() => ParseDocument(XDocument.Load(filePath)));
        var entries = new List<LogEntry>(records.Count);
        foreach (var record in records) entries.Add(await BuildEntryAsync(record, showDate, decoder));
        return entries;
    }

    private static List<ImportRecord> ParseDocument(XDocument doc)
    {
        var results = new List<ImportRecord>();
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
                        if (current is not null) results.Add(current);
                        current = new ImportRecord();
                    }
                    break;

                case ParseState.InByteArray:
                    if (name == "Item" && !string.IsNullOrEmpty(elIdx))
                    {
                        string val = (string?)el.Attribute("value") ?? "0";
                        if (!int.TryParse(elIdx, out int idx) || !byte.TryParse(val, out byte b))
                            throw new FormatException($"Ungültiges Datenbyte \"{val}\" an Position {elIdx}");
                        if (idx >= 0 && idx < DATA_SIZE && current is not null)
                            current.BinaryData[idx] = b;
                    }
                    else if (name == "Struct" && !string.IsNullOrEmpty(elIdx))
                    {
                        // End of byte array, new struct
                        if (current is not null) results.Add(current);
                        current = new ImportRecord();
                        state = ParseState.InStruct;
                    }
                    else if (name == "Array" && elName == "Data")
                    {
                        if (current is not null) results.Add(current);
                        current = null;
                        state = ParseState.InDataArray;
                    }
                    break;
            }
        }

        // Flush last record
        if (current is not null) results.Add(current);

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
        throw new FormatException($"Ungültige Uhrzeit \"{value}\"");
    }

    private static DateTime ParseDate(string value)
    {
        // Format: "D#yyyy-MM-dd", also without leading zeros
        string s = value.StartsWith("D#", StringComparison.OrdinalIgnoreCase)
            ? value[2..] : value;

        if (DateTime.TryParseExact(s, "yyyy-M-d", CultureInfo.InvariantCulture,
                                   DateTimeStyles.None, out var d))
            return d;
        throw new FormatException($"Ungültiges Datum \"{value}\"");
    }

    private static async Task<LogEntry> BuildEntryAsync(
        ImportRecord rec, bool showDate, Func<int, byte[], Task<string>> decoder)
    {
        var deviceTime = rec.Date.Date + rec.TimeOfDay;
        if (rec.DataType != 1) // only E_DATA records have data
            return LogEntry.Create(DateTime.Now, deviceTime, rec.Description, "",
                                   2, EntryType.Controller, showDate);

        string data = await decoder(rec.BinaryDataType, rec.BinaryData);
        return LogEntry.Create(DateTime.Now, deviceTime, rec.Description, data,
                               2, EntryType.Controller, showDate, rec.BinaryDataType, rec.BinaryData);
    }

    private sealed class ImportRecord
    {
        public int      DataType     { get; set; }
        public uint     DataSize     { get; set; }
        public TimeSpan TimeOfDay    { get; set; }
        public DateTime Date         { get; set; } // stays empty if the record has none
        public string   Description  { get; set; } = "";
        public int      BinaryDataType { get; set; }
        public byte[]   BinaryData   { get; } = new byte[DATA_SIZE];
    }
}
