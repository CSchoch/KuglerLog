using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using KuglerLog.ViewModels;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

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

    [Fact]
    public Task Shows_the_loaded_script_and_keeps_changes_after_closing() => Test(async (window, vm) =>
    {
        await Wait.Until(() => window.codeEditor.Text == "return \"a\";", "script");
        window.codeEditor.Text = "return \"b\";";
        window.Close();

        var again = new DecoderEditorWindow(vm);
        again.Show();
        await Ui.Idle();
        Assert.Equal("return \"b\";", again.codeEditor.Text);
        again.Close();
    }, "return \"a\";");

    [Fact]
    public Task Compiles_the_script() => Test(async (window, vm) =>
    {
        ClickButton(window, "Erzeugen");
        await Wait.Until(() => window.tbOutput.Text != "Kompiliere…", "compiler");
        Assert.Equal("OK – Kompilierung erfolgreich.", window.tbOutput.Text);
        Assert.Equal(Brushes.LightGreen, window.tbOutput.Background);
        Assert.True(vm.Decoder.IsCompiled);

        window.codeEditor.Text = "function DataToString(";
        ClickButton(window, "Erzeugen");
        await Wait.Until(() => window.tbOutput.Text.StartsWith("Zeile 1: "), "error message");
        Assert.Equal(Brushes.MistyRose, window.tbOutput.Background);
    });

    [Fact]
    public Task Saves_and_opens_files() => Test(async (window, _) =>
    {
        string path = _folder.File("Neu.kld");
        window.codeEditor.Text = "// gespeichert";
        await SystemDialog.ChooseFile(() => ClickButton(window, "Speichern"), null);
        Assert.Equal("", window.tbOutput.Text);

        await SystemDialog.ChooseFile(() => ClickButton(window, "Speichern"), path);
        await Wait.Until(() => window.tbOutput.Text == $"Gespeichert: {path}", "file to be saved");
        Assert.Equal("// gespeichert", File.ReadAllText(path));

        window.codeEditor.Text = "";
        await SystemDialog.ChooseFile(() => ClickButton(window, "Öffnen"), null);
        Assert.Equal("", window.codeEditor.Text);
        await SystemDialog.ChooseFile(() => ClickButton(window, "Öffnen"), path);
        await Wait.Until(() => window.tbOutput.Text == $"Geladen: {path}", "file to be opened");
        Assert.Equal("// gespeichert", window.codeEditor.Text);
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
