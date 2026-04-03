using CommunityToolkit.Mvvm.ComponentModel;
using KuglerLog.Models;

namespace KuglerLog.ViewModels;

public sealed partial class DataDisplayViewModel : ObservableObject
{
    [ObservableProperty] private string _title = "Kugler Log – Daten";
    [ObservableProperty] private string _content = "";

    public DataDisplayViewModel() { }

    public DataDisplayViewModel(LogEntry entry)
    {
        Title   = $"Kugler Log – Daten  [{entry.DeviceTimeFormatted}]  {entry.Text}";
        Content = BuildContent(entry);
    }

    private static string BuildContent(LogEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Data))
            return entry.Data;

        // Fallback: show all fields
        return $"Hinzugefügt: {entry.AddedFormatted}\r\n" +
               $"Zeit:        {entry.DeviceTimeFormatted}\r\n" +
               $"Text:        {entry.Text}\r\n" +
               $"Typ:         {entry.EntryTypeLabel}\r\n";
    }
}
