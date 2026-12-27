using CommunityToolkit.Mvvm.ComponentModel;
using PLCScribe.Models;

namespace PLCScribe.ViewModels;

public sealed partial class DataDisplayViewModel : ObservableObject
{
    [ObservableProperty] private string _title = "PLCScribe – Daten";
    [ObservableProperty] private string _content = "";

    public void Show(LogEntry entry)
    {
        Title   = $"PLCScribe – Daten  [{entry.DeviceTimeFormatted}]  {entry.Text}";
        Content = entry.HasData ? entry.Data : "Keine Daten";
    }
}
