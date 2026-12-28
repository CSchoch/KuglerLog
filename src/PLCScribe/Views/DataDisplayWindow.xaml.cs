using System.Windows;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

/// <summary>Shows the same data as the panel below the list, in a window of its own.</summary>
public partial class DataDisplayWindow : Window
{
    public DataDisplayWindow(DataDisplayViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
