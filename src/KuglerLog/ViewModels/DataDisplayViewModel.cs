using CommunityToolkit.Mvvm.ComponentModel;
using KuglerLog.Models;

namespace KuglerLog.ViewModels;

public sealed partial class DataDisplayViewModel : ObservableObject
{
    [ObservableProperty] private string _title = "Kugler Log – Daten";
    [ObservableProperty] private string _content = "";

    public void Show(LogEntry entry)
    {
        Title   = $"Kugler Log – Daten  [{entry.DeviceTimeFormatted}]  {entry.Text}";
        Content = entry.HasData ? entry.Data : "Keine Daten";
    }
}
