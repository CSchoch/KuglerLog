using CommunityToolkit.Mvvm.ComponentModel;
using PLCScribe.Models;

namespace PLCScribe.ViewModels;

public sealed partial class DataDisplayViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private string _title = "Daten";
    [ObservableProperty] private string _content = "";

    public string WindowTitle => $"PLCScribe – {Title}";

    public void Show(LogEntry entry)
    {
        Title   = $"Daten  [{entry.DeviceTimeFormatted}]  {entry.Text}";
        Content = entry.HasData ? entry.Data : "Keine Daten";
    }
}
