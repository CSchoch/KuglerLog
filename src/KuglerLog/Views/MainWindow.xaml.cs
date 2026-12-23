using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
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

        vm.FilteredEntries.CollectionChanged += (_, _) => ScrollToNewest();

        // Also when the user drags another column
        foreach (var column in ((GridView)lvLog.View).Columns.Where(c => c != colText))
            ((System.ComponentModel.INotifyPropertyChanged)column).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GridViewColumn.ActualWidth)) FitTextColumn();
            };

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Hook WndProc for USB device change messages
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(_usb.WndProc);
    }

    /// <summary>Warns before entries are lost that could not be written to the log file.</summary>
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        int unsaved = _vm.RetrySave();
        if (unsaved == 0) return;

        var answer = MessageBox.Show(this,
            $"Die Protokolldatei kann nicht geschrieben werden:\n{_vm.LogFilePath}\n\n" +
            $"{unsaved} Einträge sind nicht gespeichert und gehen beim Schließen verloren. Trotzdem schließen?",
            "Kugler Log", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        e.Cancel = answer != MessageBoxResult.Yes;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.Dispose();
    }

    // ── Follow new entries ────────────────────────────────────────────────────

    // On while the list is scrolled to its end. Scrolling up turns it off to read older
    // entries, scrolling back to the end turns it on again.
    private bool _followNewest = true;
    private bool _scrollPending;

    private void LvLog_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportHeightChange != 0)
        {
            ScrollToNewest(); // window resized
            return;
        }
        bool scrolledByUser = e.ExtentHeightChange == 0 || (e.ExtentHeightChange > 0 && e.VerticalChange < 0);
        if (scrolledByUser && e.VerticalChange != 0)
            _followNewest = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1;
    }

    /// <summary>Scrolls once after all pending changes, not for every single entry.</summary>
    private void ScrollToNewest()
    {
        if (!_followNewest || _scrollPending) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollPending = false;
            if (_followNewest && lvLog.Items.Count > 0) lvLog.ScrollIntoView(lvLog.Items[^1]);
        });
    }

    // ── Column width ──────────────────────────────────────────────────────────

    private void LvLog_SizeChanged(object sender, SizeChangedEventArgs e) => FitTextColumn();

    /// <summary>Gives the "Text" column the width that the other columns leave.</summary>
    private void FitTextColumn()
    {
        const double border = 10, minimum = 100;
        double others = ((GridView)lvLog.View).Columns.Where(c => c != colText).Sum(c => c.ActualWidth);
        double free = lvLog.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - border;
        colText.Width = Math.Max(minimum, free);
    }

    // ── Double-click → Data Display ───────────────────────────────────────────

    private DataDisplayWindow? _dataWindow; // stays open next to the main window

    private void LvLog_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (lvLog.SelectedItem is not LogEntry entry) return;
        if (_dataWindow is null)
        {
            if (string.IsNullOrEmpty(entry.Data)) return;
            _dataWindow = new DataDisplayWindow(new DataDisplayViewModel()) { Owner = this };
            _dataWindow.Closed += (_, _) => _dataWindow = null;
            _dataWindow.Show();
        }
        _dataWindow.ShowEntry(entry);
    }

    /// <summary>While the data window is open, it follows the selection.</summary>
    private void LvLog_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[^1] is LogEntry entry) _dataWindow?.ShowEntry(entry);
    }

    // ── Log file ──────────────────────────────────────────────────────────────

    private void BtLogFile_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Filter          = "Log Dateien (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
            DefaultExt      = ".txt",
            Title           = "Logdatei auswählen",
            OverwritePrompt = false // an existing file is continued, not overwritten
        };
        string? dir = System.IO.Path.GetDirectoryName(_vm.LogFilePath);
        if (System.IO.Directory.Exists(dir))
        {
            sfd.InitialDirectory = dir;
            sfd.FileName = System.IO.Path.GetFileName(_vm.LogFilePath);
        }
        if (sfd.ShowDialog(this) == true) _vm.LogFilePath = sfd.FileName;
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
            Multiselect = true
        };
        if (ofd.ShowDialog(this) != true) return;
        _ = _vm.ImportXmlAsync(ofd.FileNames);
    }
}
