using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using PLCScribe.Helpers;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

public partial class DecoderEditorWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DecoderScriptService _decoder;

    public DecoderEditorWindow(MainViewModel vm)
    {
        InitializeComponent();
        codeEditor.Options.IndentationSize     = 2;
        codeEditor.Options.ConvertTabsToSpaces = true;
        codeEditor.TextArea.TextView.LineTransformers.Add(new DarkCodeColors(codeEditor));
        codeEditor.TextChanged += (_, _) =>
        {
            UpdateHighlighting();
            ShowState();
        };
        codeEditor.TextArea.PreviewKeyDown += OnEditorKeyDown;

        _vm      = vm;
        _decoder = vm.Decoder;
        // Later openings continue with the text of the last one, so no changes are lost
        var draft = vm.DecoderDraft ?? new DecoderDraft(DecoderScriptService.DefaultScript, "", DecoderScriptService.DefaultScript);
        Show(draft.Text, draft.Path, draft.SavedText);
        Loaded += OnLoaded;
        Closed += (_, _) => vm.DecoderDraft = Draft;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_vm.DecoderDraft is null && File.Exists(_vm.DecoderPath)) await LoadAsync(_vm.DecoderPath);
    }

    // ── File and unsaved changes ──────────────────────────────────────────────

    private string _path = "", _savedText = "";

    /// <summary>The script as it is now.</summary>
    public DecoderDraft Draft => new(codeEditor.Text, _path, _savedText);

    private void Show(string text, string path, string savedText)
    {
        (_path, _savedText) = (path, savedText);
        codeEditor.Text = text;
        ShowState();
    }

    private void ShowState()
    {
        bool isChanged = Draft.IsChanged;
        string name = _path == "" ? "Neuer Decoder" : Path.GetFileName(_path);
        Title          = $"PLCScribe – {name}{(isChanged ? "*" : "")}";
        tbFile.Text    = name;
        tbFile.ToolTip = _path == "" ? null : _path;
        tbChanged.Text = isChanged ? "Nicht gespeicherte Änderungen" : _path == "" ? "Beispiel, noch keine Datei" : "Gespeichert";
    }

    /// <summary>Shows a message below the script, in the colour of a result, of an error, or in none.</summary>
    private void ShowMessage(string text, bool? isOk = null)
    {
        output.SetResourceReference(Border.BackgroundProperty, isOk switch
        {
            true  => "SystemFillColorSuccessBackgroundBrush",
            false => "SystemFillColorCriticalBackgroundBrush",
            null  => "TextControlBackground"
        });
        tbOutput.Text = text;
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private async Task LoadAsync(string path)
    {
        try
        {
            string text = await DecoderScriptService.LoadScriptAsync(path);
            Show(text, path, text);
            ShowMessage($"Geladen: {path}");
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            ShowMessage($"Nicht geladen: {path}\n{FileErrorText.Describe(ex)}", isOk: false);
        }
    }

    /// <summary>Saves the script. Asks for the file only if it has none yet. Returns false if it is not saved.</summary>
    private async Task<bool> SaveAsync(bool askForFile = false)
    {
        string path = _path;
        if (path == "" || askForFile)
        {
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter     = "Decoder (*.kld)|*.kld|Alle Dateien (*.*)|*.*",
                DefaultExt = ".kld",
                Title      = "Decoder speichern",
                FileName   = Path.GetFileName(path)
            };
            if (sfd.ShowDialog(this) != true) return false;
            path = sfd.FileName;
        }
        string text = codeEditor.Text;
        try
        {
            await DecoderScriptService.SaveScriptAsync(path, text);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            ShowMessage($"Nicht gespeichert: {path}\n{FileErrorText.Describe(ex)}", isOk: false);
            return false;
        }
        (_path, _savedText) = (path, text);
        ShowState();
        ShowMessage($"Gespeichert: {path}", isOk: true);
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        _ = SaveAsync();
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

    // ── Jump to an error ──────────────────────────────────────────────────────

    // Pascal: "Zeile 12: …", C#: "(12,5): error …"
    private static readonly Regex ErrorPlace = new(@"^(?:Zeile (?<line>\d+): |\((?<line>\d+),(?<column>\d+)\): )");

    private void TbOutput_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        e.Handled = GoToError(tbOutput.GetCharacterIndexFromPoint(e.GetPosition(tbOutput), snapToText: true));

    private void TbOutput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) e.Handled = GoToError(tbOutput.CaretIndex);
    }

    /// <summary>Puts the cursor to the place that the message at a character is about. False if it names none.</summary>
    internal bool GoToError(int character)
    {
        int index = character < 0 ? -1 : tbOutput.GetLineIndexFromCharacterIndex(character);
        if (index < 0 || ErrorPlace.Match(tbOutput.GetLineText(index)) is not { Success: true } place) return false;

        // The script may have become shorter since the message
        var document = codeEditor.Document;
        var line     = document.GetLineByNumber(Math.Clamp(int.Parse(place.Groups["line"].Value), 1, document.LineCount));
        int column   = place.Groups["column"].Success ? int.Parse(place.Groups["column"].Value) - 1 : 0;
        codeEditor.CaretOffset = line.Offset + Math.Min(column, line.Length);
        codeEditor.ScrollToLine(line.LineNumber);
        codeEditor.Focus();
        return true;
    }

    // ── Buttons ───────────────────────────────────────────────────────────────

    private async void BtCompile_Click(object sender, RoutedEventArgs e)
    {
        ShowMessage("Kompiliere…");
        bool ok = await _decoder.CompileAsync(codeEditor.Text);
        ShowMessage(ok ? "OK – Kompilierung erfolgreich."
                       : $"{_decoder.LastCompileError}\n\nDoppelklick auf eine Meldung springt zur Zeile im Skript.", ok);
    }

    private void BtSave_Click(object sender, RoutedEventArgs e) => _ = SaveAsync();
    private void BtSaveAs_Click(object sender, RoutedEventArgs e) => _ = SaveAsync(askForFile: true);

    private async void BtOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Draft.IsChanged)
        {
            var answer = MessageBox.Show(this, $"Die Änderungen in „{tbFile.Text}“ sind nicht gespeichert. Vor dem Öffnen speichern?",
                "Decoder öffnen", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Cancel || answer == MessageBoxResult.Yes && !await SaveAsync()) return;
        }
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter     = "Decoder (*.kld)|*.kld|Alle Dateien (*.*)|*.*",
            DefaultExt = ".kld",
            Title      = "Decoder öffnen"
        };
        if (ofd.ShowDialog(this) == true) await LoadAsync(ofd.FileName);
    }
}
