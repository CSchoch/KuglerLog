using PLCScribe.Models;
using PLCScribe.ViewModels;
using Xunit;

namespace PLCScribe.Tests.ViewModels;

public class DataDisplayViewModelTests
{
    [Fact]
    public void Shows_the_data_of_an_entry()
    {
        var vm = new DataDisplayViewModel();
        vm.Show(LogEntry.Create(DateTime.Now, new DateTime(2026, 12, 24, 10, 20, 30), "Wiegen", "x: 1", 3, EntryType.Controller, false));
        Assert.Equal("PLCScribe – Daten  [10:20:30:000]  Wiegen", vm.WindowTitle);
        Assert.Equal("x: 1", vm.Content);
        vm.Show(LogEntry.Create(DateTime.Now, DateTime.Now, "Leer", "", 2, EntryType.Controller, false));
        Assert.Equal("Keine Daten", vm.Content);
    }
}
