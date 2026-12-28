using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.ViewModels;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests.Views;

public sealed class DecoderEditorWindowTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Task Test(Func<DecoderEditorWindow, MainViewModel, Task> test, string? loadedScript = null) => Ui.Run(async () =>
    {
        using var vm = new MainViewModel { LogFilePath = _folder.File("Log.txt") };
        if (loadedScript is not null) await vm.LoadAndCompileDecoderAsync(_folder.File("Decoder.kld", loadedScript));
        var window = new DecoderEditorWindow(vm);
        window.Show();
        await Ui.Idle();
        await test(window, vm);
        window.Close();
    });

    private static void ClickButton(DecoderEditorWindow window, string text) =>
        Ui.Click(Ui.Find<Button>(window, b => b.Content as string == text));

    [Fact]
    public Task Starts_with_the_example_in_pascal_colours() => Test((window, _) =>
    {
        Assert.Equal(DecoderScriptService.DefaultScript, window.codeEditor.Text);
        Assert.Equal("Pascal", window.codeEditor.SyntaxHighlighting.Name);
        window.codeEditor.Text = "return \"\";";
        Assert.Equal("C#", window.codeEditor.SyntaxHighlighting.Name);
        return Task.CompletedTask;
    });

    private static void AssertColour(DecoderEditorWindow window, string resource) =>
        Assert.Equal(window.FindResource(resource), window.output.Background);

    [Fact]
    public Task Shows_the_loaded_script_and_keeps_changes_after_closing() => Test(async (window, vm) =>
    {
        await Wait.Until(() => window.codeEditor.Text == "return \"a\";", "script");
        Assert.Equal(("PLCScribe – Decoder.kld", "Gespeichert"), (window.Title, window.tbChanged.Text));
        window.codeEditor.Text = "return \"b\";";
        window.Close();

        var again = new DecoderEditorWindow(vm);
        again.Show();
        await Ui.Idle();
        Assert.Equal("return \"b\";", again.codeEditor.Text);
        Assert.Equal(("PLCScribe – Decoder.kld*", "Nicht gespeicherte Änderungen"), (again.Title, again.tbChanged.Text));
        again.codeEditor.Text = "return \"a\";"; // as in the file
        Assert.Equal("Gespeichert", again.tbChanged.Text);
        again.Close();
    }, "return \"a\";");

    [Fact]
    public Task Compiles_the_script() => Test(async (window, vm) =>
    {
        ClickButton(window, "_Erzeugen");
        await Wait.Until(() => window.tbOutput.Text != "Kompiliere…", "compiler");
        Assert.Equal("OK – Kompilierung erfolgreich.", window.tbOutput.Text);
        AssertColour(window, "SystemFillColorSuccessBackgroundBrush");
        Assert.True(vm.Decoder.IsCompiled);

        window.codeEditor.Text = "function DataToString(";
        ClickButton(window, "_Erzeugen");
        await Wait.Until(() => window.tbOutput.Text.StartsWith("Zeile 1: "), "error message");
        AssertColour(window, "SystemFillColorCriticalBackgroundBrush");
    });

    [Fact]
    public Task Error_messages_lead_to_their_line() => Test(async (window, _) =>
    {
        async Task Compile(string script, string start)
        {
            window.codeEditor.Text = script;
            ClickButton(window, "_Erzeugen");
            await Wait.Until(() => window.tbOutput.Text.StartsWith(start), "error message");
            window.UpdateLayout();
        }
        var caret = window.codeEditor.TextArea.Caret;
        Assert.False(window.GoToError(-1));

        await Compile("string a = \"\";\nreturn a + fehlt;", "(2,12): ");
        Ui.PreviewDoubleClick(window.tbOutput); // the mouse may be anywhere
        Assert.True(window.GoToError(0));
        Assert.Equal((2, 12), (caret.Line, caret.Column));
        Assert.True(window.codeEditor.IsKeyboardFocusWithin);

        await Compile("function DataToString(i : Integer; Data : TIdBytes) : String;\nbegin\n  fehlt;\nend;", "Zeile 3: ");
        window.tbOutput.CaretIndex = 0;
        Assert.True(Ui.Press(window.tbOutput, Key.Enter));
        Assert.Equal((3, 1), (caret.Line, caret.Column));
        Assert.False(window.GoToError(window.tbOutput.Text.Length - 1)); // the hint names no line

        window.codeEditor.Text = "kurz";
        Assert.True(window.GoToError(0));
        Assert.Equal(1, caret.Line);
    });

    [Fact]
    public Task Saves_to_the_same_file_and_opens_files() => Test(async (window, _) =>
    {
        string path = _folder.File("Neu.kld"), other = _folder.File("Kopie.kld");
        Assert.Equal("Beispiel, noch keine Datei", window.tbChanged.Text);
        window.codeEditor.Text = "// gespeichert";
        Assert.Equal("PLCScribe – Neuer Decoder*", window.Title);
        await SystemDialog.ChooseFile(() => ClickButton(window, "_Speichern"), null);
        Assert.Equal("", window.tbOutput.Text);

        await SystemDialog.ChooseFile(() => ClickButton(window, "_Speichern"), path);
        await Wait.Until(() => window.tbOutput.Text == $"Gespeichert: {path}", "file to be saved");
        Assert.Equal("// gespeichert", File.ReadAllText(path));
        Assert.Equal("PLCScribe – Neu.kld", window.Title);

        // No question the second time
        window.codeEditor.Text = "// geändert";
        Assert.False(Ui.Press(window.codeEditor.TextArea, Key.S));
        Ui.WithCtrl(() => Assert.True(Ui.Press(window.codeEditor.TextArea, Key.S)));
        await Wait.Until(() => window.tbChanged.Text == "Gespeichert", "file to be saved");
        Assert.Equal("// geändert", File.ReadAllText(path));

        await SystemDialog.ChooseFile(() => ClickButton(window, "Speichern _unter…"), other);
        await Wait.Until(() => window.tbFile.Text == "Kopie.kld", "copy");
        await SystemDialog.ChooseFile(() => ClickButton(window, "_Öffnen…"), null);
        Assert.Equal("Kopie.kld", window.tbFile.Text);
        await SystemDialog.ChooseFile(() => ClickButton(window, "_Öffnen…"), path);
        await Wait.Until(() => window.tbOutput.Text == $"Geladen: {path}", "file to be opened");
        Assert.Equal("// geändert", window.codeEditor.Text);
        AssertColour(window, "TextControlBackground");
    });

    [Fact]
    public Task Opening_asks_before_changes_are_lost() => Test(async (window, _) =>
    {
        await Wait.Until(() => window.tbFile.Text == "Decoder.kld", "script");
        string path = window.Draft.Path, other = _folder.File("Anderer.kld", "// anderer");

        window.codeEditor.Text = "// neu";
        string text = await SystemDialog.AnswerMessage(() => ClickButton(window, "_Öffnen…"), SystemDialog.Cancel);
        Assert.StartsWith("Die Änderungen in „Decoder.kld“ sind nicht gespeichert.", text);
        Assert.Equal("// neu", window.codeEditor.Text);

        // Saving goes first, and the file dialog comes after it
        Task open = Task.CompletedTask;
        await SystemDialog.AnswerMessage(() =>
        {
            ClickButton(window, "_Öffnen…");
            open = SystemDialog.ChooseFile(() => { }, other);
        }, SystemDialog.Yes);
        await open;
        await Wait.Until(() => window.codeEditor.Text == "// anderer", "other file");
        Assert.Equal("// neu", File.ReadAllText(path));
    }, "// alt");

    [Fact]
    public Task File_errors_are_shown() => Test(async (window, vm) =>
    {
        await Wait.Until(() => window.tbFile.Text == "Decoder.kld", "script");
        string path = window.Draft.Path;
        window.codeEditor.Text = "// neu";
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ClickButton(window, "_Speichern");
            await Wait.Until(() => window.tbOutput.Text.StartsWith("Nicht gespeichert: "), "error");
            Assert.EndsWith("Datei wird von einem anderen Programm verwendet", window.tbOutput.Text);
            Assert.Equal("Nicht gespeicherte Änderungen", window.tbChanged.Text);

            vm.DecoderDraft = null;
            var second = new DecoderEditorWindow(vm);
            second.Show();
            await Wait.Until(() => second.tbOutput.Text.StartsWith("Nicht geladen: "), "error");
            second.Close();
        }
    }, "// alt");

    [Fact]
    public Task Script_can_be_read_on_a_dark_background() => Test(async (window, _) =>
    {
        window.codeEditor.Background = Brushes.Black; // draws every line again
        window.codeEditor.TextArea.TextView.Redraw();
        await Ui.Idle();
        Assert.Equal(Colors.White, DarkCodeColors.ForDark(Colors.White));
        var blue = DarkCodeColors.ForDark(Colors.Blue);
        Assert.Equal(255, blue.B);
        Assert.True(blue.R > 120 && blue.R == blue.G);
    });

    [Fact]
    public Task Ctrl_space_completes_a_function_name() => Test(async (window, _) =>
    {
        var area = window.codeEditor.TextArea;
        window.codeEditor.Text = "x := GetLR";
        window.codeEditor.CaretOffset = window.codeEditor.Text.Length;
        Assert.False(Ui.Press(area, Key.Space)); // without Ctrl it is a normal space

        Ui.WithCtrl(() => Assert.True(Ui.Press(area, Key.Space)));
        await Ui.Idle();
        var list = Ui.App.Windows.OfType<CompletionWindow>().Single();
        Assert.Equal(DecoderCompletion.Signatures.Length, list.CompletionList.CompletionData.Count);
        Assert.Equal("GetLReal", list.CompletionList.SelectedItem.Text);

        list.CompletionList.RequestInsertion(EventArgs.Empty);
        Assert.Equal("x := GetLReal(", window.codeEditor.Text);
    });

    [Fact]
    public void Function_list_shows_the_parameters()
    {
        var item = new DecoderCompletion("GetInt(AValue: TIdBytes; AIndex: Integer)");
        Assert.Equal("GetInt", item.Text);
        Assert.Equal("GetInt(AValue: TIdBytes; AIndex: Integer)", item.Content);
        Assert.Null(item.Description);
        Assert.Null(item.Image);
        Assert.Equal(0, item.Priority);
    }

    [Theory]
    [MemberData(nameof(ListedFunctions))]
    public void Every_listed_function_exists_in_pascal(string name) =>
        Assert.Contains(name, PascalLibrary.Functions.Keys);

    public static TheoryData<string> ListedFunctions =>
        new(DecoderCompletion.Signatures.Select(s => new DecoderCompletion(s).Text));
}
