using System.Xml;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Services;

public sealed class XmlImportServiceTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Task<List<LogEntry>> Import(string xml) => XmlImportService.ImportAsync(
        _folder.File("export.xml", xml), showDate: true,
        (type, data) => Task.FromResult($"{type}: {data[0]} {data[1]} ({data.Length})"));

    [Fact]
    public async Task Reads_all_records_with_the_oldest_first()
    {
        var entries = await Import(SimulatedExport.Create(
            SimulatedExport.Record("Neu", "TOD#5:57:34.088", "D#2018-06-02", dataType: 7, 17, 4),
            SimulatedExport.Record("Alt", "TOD#15:07:04", "D#2018-6-1")));

        Assert.Equal(["Alt", "Neu"], entries.Select(e => e.Text));
        Assert.Equal(new DateTime(2018, 6, 1, 15, 7, 4), entries[0].DeviceTime);
        Assert.Equal(new DateTime(2018, 6, 2, 5, 57, 34, 88), entries[1].DeviceTime);
        Assert.Equal("", entries[0].Data);
        Assert.Equal("7: 17 4 (1355)", entries[1].Data);
        Assert.Equal((7, 1355), (entries[1].DataType, entries[1].DataBytes.Length));
        Assert.All(entries, e => Assert.Equal(EntryType.Controller, e.EntryType));
    }

    [Fact]
    public async Task Accepts_records_without_data_bytes_and_unknown_elements()
    {
        var entries = await Import("""
            <Unit><Comment/><Data><Array name="Other"/><Array name="Data" startidx="0"><Comment/>
              <Struct idx="0"><Item name="str_Description" value="Neu"/><Item name="unknown" value="1"/><Item/><Struct/></Struct>
              <Struct idx="1"><Item name="str_Description" value="Alt"/><Item name="e_DataType" value="x"/>
                <Item name="ui_DataSize" value="x"/><Item name="i_DataType" value="x"/></Struct>
            </Array></Data></Unit>
            """);
        Assert.Equal(["Alt", "Neu"], entries.Select(e => e.Text));
        Assert.All(entries, e => Assert.Equal("", e.DeviceTimeFull));
    }

    [Fact]
    public async Task Reads_several_buffers_in_one_file()
    {
        string xml = SimulatedExport.Create(SimulatedExport.Record("B", "TOD#1:00:00", "D#2020-01-01", 1, 5));
        string second = xml.Replace("\"B\"", "\"A\"");
        var entries = await Import($"<Units>{xml}{second}</Units>");
        Assert.Equal(["A", "B"], entries.Select(e => e.Text));
    }

    [Fact]
    public async Task Ignores_data_bytes_outside_the_buffer()
    {
        var entries = await Import("""
            <Data><Array name="Data"><Struct idx="0"><Item name="e_DataType" value="1"/><Array name="aby_Data">
              <Item idx="0" value="9"/><Item idx="1"/><Item value="8"/><Item idx="1355" value="7"/><Item idx="-1" value="7"/>
            </Array></Struct></Array></Data>
            """);
        Assert.Equal("0: 9 0 (1355)", Assert.Single(entries).Data);
    }

    [Theory]
    [InlineData("""<Item name="tod_Time" value="TOD#25 Uhr"/>""", "Ungültige Uhrzeit \"TOD#25 Uhr\"")]
    [InlineData("""<Item name="dt_Date" value="D#gestern"/>""", "Ungültiges Datum \"D#gestern\"")]
    [InlineData("""<Array name="aby_Data"><Item idx="3" value="256"/></Array>""", "Ungültiges Datenbyte \"256\" an Position 3")]
    public async Task Invalid_values_are_reported(string content, string expected)
    {
        var error = await Assert.ThrowsAsync<FormatException>(() =>
            Import($"""<Data><Array name="Data"><Struct idx="0">{content}</Struct></Array></Data>"""));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public Task Damaged_file_is_reported() => Assert.ThrowsAsync<XmlException>(() => Import("<Unit>"));

    [Fact]
    public async Task File_without_records_gives_no_entries() => Assert.Empty(await Import("<Unit/>"));
}
