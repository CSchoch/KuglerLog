using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Helpers;
using PLCScribe.Models;
using PLCScribe.Services;

namespace PLCScribe.Views;

/// <summary>Asks for the values of a new or an existing configuration.</summary>
public partial class ConfigurationWindow : Window
{
    private readonly List<string> _otherNames;

    /// <summary>The configuration that the user has saved.</summary>
    public Configuration? Result { get; private set; }

    public ConfigurationWindow(Configuration? old, AppSettings settings)
    {
        InitializeComponent();
        _otherNames = settings.Configurations.Where(c => c != old).Select(c => c.Name).ToList();
        // A new one starts with the address that was used last
        var shown = old ?? new Configuration
        {
            Ip   = settings.Session.Ip ?? "192.168.0.1",
            Port = ConnectionInput.TryParsePort(settings.Session.Port ?? "", out int port) ? port : 5000
        };
        tbName.Text         = shown.Name;
        tbIp.Text           = shown.Ip;
        tbPort.Text         = shown.Port.ToString();
        cbConnect.IsChecked = shown.AutoConnect;
        tbLogFile.Text      = shown.LogFile;
        tbDecoder.Text      = shown.Decoder;
        tbFileCount.Text    = shown.FileCount.ToString();
        tbRowCount.Text     = shown.RowCount?.ToString() ?? "";
        Loaded += (_, _) => tbName.Focus();
    }

    // Typing after the Tab key replaces the old value. A click puts the cursor as usual.
    private void Box_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => (e.NewFocus as TextBox)?.SelectAll();

    private void BtSave_Click(object sender, RoutedEventArgs e)
    {
        string name = tbName.Text.Trim();
        int? rows = int.TryParse(tbRowCount.Text, out int number) ? number : null;
        bool hasRowError = tbRowCount.Text.Trim() != "" && rows is not (>= AppSettings.MinListRows and <= AppSettings.MaxListRows);
        (TextBox? box, tbError.Text) =
              name == ""                                           ? (tbName, "Der Name fehlt.")
            : _otherNames.Contains(name, StringComparer.CurrentCultureIgnoreCase) ? (tbName, "Eine Konfiguration mit diesem Namen gibt es schon.")
            : ConnectionInput.CheckAddress(tbIp.Text) is not "" and var ip    ? (tbIp, ip)
            : ConnectionInput.CheckPort(tbPort.Text) is not "" and var port   ? (tbPort, port)
            : !int.TryParse(tbFileCount.Text, out int files) || files < 1     ? (tbFileCount, "Der Speicherplatz muss eine Zahl ab 1 sein.")
            : hasRowError ? (tbRowCount, $"Die Zahl der Zeilen muss zwischen {AppSettings.MinListRows} und {AppSettings.MaxListRows} liegen.")
            : ((TextBox?)null, "");
        if (box is not null)
        {
            box.Focus();
            box.SelectAll();
            return;
        }
        Result = new Configuration
        {
            Name        = name,
            Ip          = tbIp.Text.Trim(),
            Port        = int.Parse(tbPort.Text),
            LogFile     = tbLogFile.Text.Trim() is not "" and var path ? path : Configuration.LogFileFor(name),
            Decoder     = tbDecoder.Text.Trim(),
            FileCount   = int.Parse(tbFileCount.Text),
            RowCount    = rows,
            AutoConnect = cbConnect.IsChecked == true
        };
        DialogResult = true;
    }

    private void BtLogFile_Click(object sender, RoutedEventArgs e) => Choose(tbLogFile, new Microsoft.Win32.SaveFileDialog
    {
        Filter          = "Log Dateien (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
        DefaultExt      = ".txt",
        Title           = "Protokolldatei auswählen",
        OverwritePrompt = false // an existing file is continued, not overwritten
    });

    private void BtDecoder_Click(object sender, RoutedEventArgs e) => Choose(tbDecoder, new Microsoft.Win32.OpenFileDialog
    {
        Filter = "Decoder (*.kld)|*.kld|Alle Dateien (*.*)|*.*",
        Title  = "Decoder auswählen"
    });

    private void Choose(TextBox box, Microsoft.Win32.FileDialog dialog)
    {
        string? folder = Path.GetDirectoryName(box.Text);
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(this) == true) box.Text = dialog.FileName;
    }
}
