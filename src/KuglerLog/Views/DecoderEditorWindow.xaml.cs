using System.IO;
using System.Windows;
using KuglerLog.Services;

namespace KuglerLog.Views;

public partial class DecoderEditorWindow : Window
{
    private readonly DecoderScriptService _decoder;

    public DecoderEditorWindow(DecoderScriptService decoder)
    {
        InitializeComponent();
        _decoder = decoder;
        codeEditor.Text = DecoderScriptService.DefaultScript;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        string? path = GetCurrentPath();
        if (path is not null && File.Exists(path))
            codeEditor.Text = await DecoderScriptService.LoadScriptAsync(path);
    }

    private async void BtCompile_Click(object sender, RoutedEventArgs e)
    {
        tbOutput.Text = "Kompiliere…";
        bool ok = await _decoder.CompileAsync(codeEditor.Text);
        tbOutput.Background = ok
            ? System.Windows.Media.Brushes.LightGreen
            : System.Windows.Media.Brushes.MistyRose;
        tbOutput.Text = ok ? "OK – Kompilierung erfolgreich." : _decoder.LastCompileError;
    }

    private async void BtSave_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Filter     = "Decoder (*.kld)|*.kld|Alle Dateien (*.*)|*.*",
            DefaultExt = ".kld",
            Title      = "Decoder speichern"
        };
        if (sfd.ShowDialog(this) != true) return;
        await DecoderScriptService.SaveScriptAsync(sfd.FileName, codeEditor.Text);
        tbOutput.Background = System.Windows.Media.Brushes.LightGreen;
        tbOutput.Text = $"Gespeichert: {sfd.FileName}";
    }

    private async void BtOpen_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter     = "Decoder (*.kld)|*.kld|Alle Dateien (*.*)|*.*",
            DefaultExt = ".kld",
            Title      = "Decoder öffnen"
        };
        if (ofd.ShowDialog(this) != true) return;
        codeEditor.Text = await DecoderScriptService.LoadScriptAsync(ofd.FileName);
        tbOutput.Background = System.Windows.Media.Brushes.White;
        tbOutput.Text = $"Geladen: {ofd.FileName}";
    }

    private string? GetCurrentPath()
    {
        if (Owner?.DataContext is ViewModels.MainViewModel vm && !string.IsNullOrEmpty(vm.DecoderPath))
            return vm.DecoderPath;
        return null;
    }
}
