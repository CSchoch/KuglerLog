using System.Windows;
using System.Windows.Interop;
using KuglerLog.Models;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Services.UsbDetectionService _usb = new();

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        _usb.UsbArrived += (_, d) => vm.OnUsbArrived(d);
        _usb.UsbRemoved += (_, d) => vm.OnUsbRemoved(d);

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Hook WndProc for USB device change messages
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(_usb.WndProc);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.Dispose();
    }

    // ── Double-click → Data Display ───────────────────────────────────────────

    private void LvLog_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (lvLog.SelectedItem is not LogEntry entry) return;
        if (string.IsNullOrEmpty(entry.Data)) return;

        var dlg = new DataDisplayWindow(new DataDisplayViewModel(entry)) { Owner = this };
        dlg.ShowDialog();
    }

    // ── Context menu handlers ─────────────────────────────────────────────────

    private void MiDecoder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DecoderEditorWindow(_vm.Decoder) { Owner = this };
        dlg.ShowDialog();
    }

    private void MiImport_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter      = "XML Dateien (*.xml)|*.xml|Alle Dateien (*.*)|*.*",
            Title       = "Import",
            Multiselect = false
        };
        if (ofd.ShowDialog(this) != true) return;
        _ = _vm.ImportXmlAsync(ofd.FileName);
    }
}
