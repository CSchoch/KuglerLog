using System.Windows;
using KuglerLog.Models;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class DataDisplayWindow : Window
{
    private readonly DataDisplayViewModel _vm;

    public DataDisplayWindow(DataDisplayViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
    }

    public void ShowEntry(LogEntry entry) => _vm.Show(entry);
}
