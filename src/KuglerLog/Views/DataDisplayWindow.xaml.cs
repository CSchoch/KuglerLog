using System.Windows;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class DataDisplayWindow : Window
{
    public DataDisplayWindow(DataDisplayViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
