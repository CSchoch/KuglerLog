using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests.Views;

public sealed class StartWindowTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static readonly Configuration Press = new() { Name = "Presse", Ip = "10.0.0.1", LogFile = "a.txt" };

    private static Task Test(Func<StartWindow, Task> test) => Ui.Run(async () =>
    {
        string path = AppSettings.FilePath;
        AppSettings.Update(s => (s.Configurations, s.Session) = ([Press], new SessionSettings { Ip = "10.0.0.9", Port = "6000" }));
        var window = new StartWindow(isRecording: false);
        window.Show();
        await Ui.Idle();
        try { await test(window); }
        finally
        {
            AppSettings.FilePath = path;
            AppSettings.Update(s => (s.Configurations, s.Session) = ([], new SessionSettings()));
        }
        window.Close();
    });

    /// <summary>Does something with the editor, which blocks until it is closed.</summary>
    private static async Task InEditor(Action open, Func<ConfigurationWindow, Task> test)
    {
        var done = Ui.App.Dispatcher.InvokeAsync(async () =>
        {
            ConfigurationWindow? editor = null;
            await Wait.Until(() => (editor = Ui.App.Windows.OfType<ConfigurationWindow>().SingleOrDefault(w => w.IsLoaded)) is not null, "editor");
            try { await test(editor!); }
            finally { editor!.Close(); }
        });
        open();
        await done.Task.Unwrap();
    }

    private static List<StartEntry> Entries(StartWindow window) => window.list.Items.Cast<StartEntry>().ToList();

    [Fact]
    public Task Configuration_can_be_added() => Test(async window =>
    {
        Assert.Equal(["10.0.0.1:5000", "Wie zuletzt, 10.0.0.9:6000"], Entries(window).Select(e => e.Details));
        await InEditor(() => Ui.Click(window.btNew), async editor =>
        {
            Assert.Equal(("10.0.0.9", "6000", true), (editor.tbIp.Text, editor.tbPort.Text, editor.cbConnect.IsChecked)); // used last
            void Wrong(TextBox box, string text, string error)
            {
                string old = box.Text;
                box.Text = text;
                Ui.Click(editor.btSave);
                Assert.StartsWith(error, editor.tbError.Text);
                Assert.True(box.IsKeyboardFocused);
                box.Text = old;
            }
            Wrong(editor.tbName, " ", "Der Name fehlt.");
            Wrong(editor.tbName, "presse", "Eine Konfiguration mit diesem Namen gibt es schon.");
            editor.tbName.Text = "Säge";
            Wrong(editor.tbIp, "10.0.0", "Die IP-Adresse ist ungültig.");
            Wrong(editor.tbPort, "0", "Der Port");
            Wrong(editor.tbFileCount, "0", "Der Speicherplatz");
            Wrong(editor.tbRowCount, "5", "Die Zahl der Zeilen");
            Wrong(editor.tbRowCount, "x", "Die Zahl der Zeilen");

            string decoder = _folder.File("a.kld", "x");
            await SystemDialog.ChooseFile(() => Ui.Click(editor.btDecoder), decoder);
            await SystemDialog.ChooseFile(() => Ui.Click(editor.btDecoder), null); // starts in the same folder
            Assert.Equal(decoder, editor.tbDecoder.Text);
            await SystemDialog.ChooseFile(() => Ui.Click(editor.btLogFile), _folder.File("Log.txt"));
            Assert.Equal(_folder.File("Log.txt"), editor.tbLogFile.Text);
            editor.tbLogFile.Text = "";
            editor.tbRowCount.Text = "5000";
            editor.cbConnect.IsChecked = false;
            Ui.Click(editor.btSave);
        });
        var saw = AppSettings.Load().Configurations.Single(c => c.Name == "Säge");
        Assert.Equal(("10.0.0.9", 6000, 5000, false, Configuration.LogFileFor("Säge")), (saw.Ip, saw.Port, saw.RowCount, saw.AutoConnect, saw.LogFile));
        Assert.Equal("Säge", ((StartEntry)window.list.SelectedItem).Name);
        Assert.Contains("verbindet nicht automatisch", ((StartEntry)window.list.SelectedItem).Description);
    });

    [Fact]
    public Task Configuration_can_be_changed_and_deleted() => Test(async window =>
    {
        Button InRow(string text) => Ui.Find<Button>(window.list, b => b.Content as string == text);
        await InEditor(() => Ui.Click(InRow("Bearbeiten…")), _ => Task.CompletedTask); // closed without saving
        Assert.Equal(Press, Assert.Single(AppSettings.Load().Configurations));
        await InEditor(() => Assert.True(Ui.Press(window.list, Key.F2)), editor =>
        {
            Assert.Equal(("Presse", "a.txt"), (editor.tbName.Text, editor.tbLogFile.Text));
            editor.tbName.Text = "Presse 2";
            Ui.Click(editor.btSave);
            return Task.CompletedTask;
        });
        Assert.Equal(Press with { Name = "Presse 2" }, Assert.Single(AppSettings.Load().Configurations));

        Ui.MouseUp(InRow("Löschen")); // the buttons don't open the configuration
        string text = await SystemDialog.AnswerMessage(() => Ui.Click(InRow("Löschen")), SystemDialog.Cancel);
        Assert.StartsWith("Konfiguration „Presse 2“ löschen?", text);
        Assert.Equal(2, Entries(window).Count);
        await SystemDialog.AnswerMessage(() => Assert.True(Ui.Press(window.list, Key.Delete)), SystemDialog.Ok);
        Assert.Equal("Ohne Konfiguration", Assert.Single(Entries(window)).Name);
        Assert.False(Ui.Press(window.list, Key.Delete));
        window.list.SelectedIndex = -1;
        Assert.False(Ui.Press(window.list, Key.Enter));
    });

    [Fact]
    public Task Failed_save_is_shown() => Test(async window =>
    {
        AppSettings.FilePath = _folder.Path; // a folder, not a file
        await SystemDialog.AnswerMessage(() => Ui.Press(window.list, Key.Delete), SystemDialog.Ok);
        Assert.Equal("Nicht gespeichert: Zugriff verweigert", window.tbError.Text);
    });
}
