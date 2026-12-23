using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Xml;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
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
        codeEditor.Options.IndentationSize     = 2;
        codeEditor.Options.ConvertTabsToSpaces = true;
        codeEditor.TextChanged += (_, _) => UpdateHighlighting();
        codeEditor.TextArea.PreviewKeyDown += OnEditorKeyDown;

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

    // ── Colours and function list ─────────────────────────────────────────────

    private static readonly IHighlightingDefinition PascalColors = LoadPascalColors();

    private static IHighlightingDefinition LoadPascalColors()
    {
        using var stream = typeof(DecoderEditorWindow).Assembly.GetManifestResourceStream("Pascal.xshd")!;
        using var reader = XmlReader.Create(stream);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private void UpdateHighlighting()
    {
        var colors = PascalScript.IsPascal(codeEditor.Text)
            ? PascalColors
            : HighlightingManager.Instance.GetDefinition("C#");
        if (codeEditor.SyntaxHighlighting != colors) codeEditor.SyntaxHighlighting = colors;
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        ShowFunctionList();
    }

    private void ShowFunctionList()
    {
        // The part of the name in front of the cursor filters the list and is replaced
        var document = codeEditor.Document;
        int end = codeEditor.CaretOffset, start = end;
        while (start > 0 && char.IsLetterOrDigit(document.GetCharAt(start - 1))) start--;

        var window = new CompletionWindow(codeEditor.TextArea) { StartOffset = start, Width = 420 };
        foreach (string signature in DecoderCompletion.Signatures)
            window.CompletionList.CompletionData.Add(new DecoderCompletion(signature));
        window.CompletionList.SelectItem(document.GetText(start, end - start));
        window.Show();
    }

    // ── Buttons ───────────────────────────────────────────────────────────────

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
