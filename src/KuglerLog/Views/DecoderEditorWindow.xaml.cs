using System.IO;
using System.Windows;
using KuglerLog.Services;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class DecoderEditorWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DecoderScriptService _decoder;

    public DecoderEditorWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm      = vm;
        _decoder = vm.Decoder;
        codeEditor.Text = vm.DecoderEditorText ?? DecoderScriptService.DefaultScript;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Later openings continue with the text of the last one, so no changes are lost
        if (_vm.DecoderEditorText is null && File.Exists(_vm.DecoderPath))
            codeEditor.Text = await DecoderScriptService.LoadScriptAsync(_vm.DecoderPath);
        Closed += (_, _) => _vm.DecoderEditorText = codeEditor.Text;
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
}
