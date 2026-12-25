namespace KuglerLog.Tests.Support;

/// <summary>Builds export files as SIMOTION SCOUT writes them for the debug buffer.</summary>
public static class SimulatedExport
{
    public static string Create(params string[] records)
    {
        var structs = records.Select((r, i) => $"""<Struct idx="{i}">{r}</Struct>""");
        return $"""
            <Unit><Data><Struct name="udt_Debug"><Array name="Data" startidx="0">
            {string.Join("\n", structs)}
            </Array></Struct></Data></Unit>
            """;
    }

    /// <summary>One message; with data bytes if a data type is given.</summary>
    public static string Record(string text, string time, string date, int dataType = -1, params byte[] data) => $"""
        <Item name="e_DataType" value="{(dataType >= 0 ? 1 : 0)}"/><Item name="ui_DataSize" value="{data.Length}"/>
        <Item name="tod_Time" value="{time}"/><Item name="dt_Date" value="{date}"/>
        <Item name="str_Description" value="{text}"/><Item name="i_DataType" value="{dataType}"/>
        <Array name="aby_Data" startidx="0">{string.Concat(data.Select((b, i) => $"""<Item idx="{i}" value="{b}"/>"""))}</Array>
        """;
}
