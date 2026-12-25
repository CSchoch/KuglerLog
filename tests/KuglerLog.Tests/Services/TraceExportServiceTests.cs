using System.IO;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Services;

public sealed class TraceExportServiceTests
{
    [Fact]
    public void Table_has_a_line_for_each_time_and_only_real_values()
    {
        var start = new DateTime(2026, 12, 24, 10, 0, 0);
        LogEntry Entry(int second, string values) =>
            LogEntry.Create(start.AddSeconds(second), start.AddSeconds(second), "", values, 3, EntryType.Controller, true);
        var data = TraceData.Build(new ListRows([Entry(0, "x: 0"), Entry(1, "x: 1.5\r\nb;\"y: TRUE"), Entry(2, "b;\"y: FALSE"), Entry(3, "x: 9")]),
                                   TestContext.Current.CancellationToken);
        using var folder = new TempFolder();
        string path = folder.File("Kurven.csv");
        TraceExportService.WriteTable(path, data.Signals.Select(s => data.Curve(s)).ToList(), start.AddSeconds(1).Ticks, start.AddSeconds(2).Ticks);
        Assert.Equal(["Zeit;x;\"b;\"\"y\"", "24.12.2026 10:00:01,000;1,5;1", "24.12.2026 10:00:02,000;;0"], File.ReadAllLines(path));
    }
}
