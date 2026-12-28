using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.ViewModels;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests;

public sealed class AppTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public Task Program_starts_with_its_parameters_and_survives_errors() => Ui.Run(async () =>
    {
        string help = await SystemDialog.AnswerMessage(
            () => Ui.StartProgram("-Path", _folder.File("Log.txt"), "-Name", "Linie 1", "-?"), SystemDialog.OnlyOk);
        Assert.StartsWith("Mögliche Parameter:", help);

        var window = Ui.App.Windows.OfType<MainWindow>().Single();
        Assert.True(window.IsVisible);
        Assert.Equal("PLCScribe – Linie 1", window.Title);

        // An unexpected error is shown in the list and the program goes on
        _ = Ui.App.Dispatcher.BeginInvoke((Action)(() => throw new InvalidOperationException("Testfehler")));
        await Ui.Idle();
        Assert.Single(Ui.Errors);
        Ui.Errors.Clear();
        var entry = ((MainViewModel)window.DataContext).FilteredEntries[0]; // the tests start the program more than once
        Assert.Equal("Unerwarteter Fehler: Testfehler", entry.Text);
        Assert.Contains(nameof(InvalidOperationException), entry.Data);
        Assert.Contains("Testfehler", File.ReadAllText(_folder.File("Log.txt")));
    });

    private static T Window<T>() where T : Window => Ui.App.Windows.OfType<T>().Single();

    [Fact]
    public Task Start_screen_leads_to_the_list_and_back() => Ui.Run(async () =>
    {
        var saw   = new Configuration { Name = "Säge",   Ip = "127.0.0.1", Port = 1, LogFile = _folder.File("Saege.txt"),  AutoConnect = false };
        var press = new Configuration { Name = "Presse", Ip = "127.0.0.1", Port = 2, LogFile = _folder.File("Presse.txt"), AutoConnect = false };
        AppSettings.Update(s =>
        {
            s.Configurations = [saw, press];
            s.Session        = new SessionSettings { LogFile = _folder.File("Log.txt"), ShowDate = true };
        });
        Ui.StartProgram();
        await Ui.Idle();
        var start = Window<StartWindow>();
        Assert.Equal(["Presse", "Säge", "Ohne Konfiguration"], start.list.Items.Cast<StartEntry>().Select(e => e.Name));
        Assert.False(start.tbRecording.IsVisible);
        Assert.False(Ui.Press(start.list, Key.A));
        Assert.True(Ui.Press(start.list, Key.Enter));
        await Ui.Idle();
        var window = Window<MainWindow>();
        var vm = (MainViewModel)window.DataContext;
        Assert.Equal(("PLCScribe – Presse", "2", press.LogFile, true), (window.Title, vm.Port, vm.LogFilePath, vm.ShowDate));
        Assert.Empty(Ui.App.Windows.OfType<StartWindow>());

        // The same configuration goes on
        Ui.Click(window.miStart);
        Ui.Click(window.miStart); // is open already
        await Ui.Idle();
        start = Window<StartWindow>();
        Assert.True(start.tbRecording.IsVisible);
        Assert.True(Ui.Press(start.list, Key.Enter));
        Assert.Same(window, Window<MainWindow>());

        // Another one starts again, unless the user wants to keep changes
        Ui.Click(window.miStart);
        await Ui.Idle();
        start = Window<StartWindow>();
        vm.DecoderDraft = new DecoderDraft("neu", "", "alt");
        void ClickSaw() => Ui.MouseUp(Ui.Find<TextBlock>(start.list, t => t.Text == "Säge"));
        await SystemDialog.AnswerMessage(ClickSaw, SystemDialog.No);
        Assert.Same(window, Window<MainWindow>());
        Window<DecoderEditorWindow>().codeEditor.Text = "alt";
        ClickSaw();
        await Ui.Idle();
        Assert.False(window.IsVisible);
        window = Window<MainWindow>();
        Assert.Equal("PLCScribe – Säge", window.Title);
        Assert.Null(AppSettings.Load().Session.Ip); // it is in the configuration

        // Without a configuration the last session goes on
        Ui.Click(window.miStart);
        await Ui.Idle();
        start = Window<StartWindow>();
        window.Close(); // the start screen stays
        start.list.SelectedIndex = 2;
        Assert.True(Ui.Press(start.list, Key.Enter));
        Assert.Equal("PLCScribe", Window<MainWindow>().Title);
        Window<MainWindow>().Close();
        Assert.Equal("192.168.0.1", AppSettings.Load().Session.Ip);
        AppSettings.Update(s => (s.Configurations, s.Session) = ([], new SessionSettings()));
    });

    [Fact]
    public void Converters_work_in_both_directions()
    {
        var culture = CultureInfo.InvariantCulture;
        var invert = new InvertBoolConverter();
        Assert.Equal(false, invert.Convert(true, typeof(bool), null!, culture));
        Assert.Equal(true, invert.ConvertBack(false, typeof(bool), null!, culture));
    }

    [Fact]
    public Task Binding_proxy_can_be_copied() => Ui.Run(() =>
    {
        var proxy = new BindingProxy { Data = "x" };
        Assert.Equal("x", ((BindingProxy)proxy.Clone()).Data);
        return Task.CompletedTask;
    });
}
