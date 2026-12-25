using System.Globalization;
using System.IO;
using System.Windows;
using KuglerLog.Models;
using KuglerLog.Tests.Support;
using KuglerLog.ViewModels;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests;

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
        Assert.Equal("Kugler Log – Linie 1", window.Title);

        // An unexpected error is shown in the list and the program goes on
        _ = Ui.App.Dispatcher.BeginInvoke((Action)(() => throw new InvalidOperationException("Testfehler")));
        await Ui.Idle();
        Assert.Single(Ui.Errors);
        Ui.Errors.Clear();
        var entry = Assert.Single(((MainViewModel)window.DataContext).FilteredEntries);
        Assert.Equal("Unerwarteter Fehler: Testfehler", entry.Text);
        Assert.Contains(nameof(InvalidOperationException), entry.Data);
        Assert.Contains("Testfehler", File.ReadAllText(_folder.File("Log.txt")));
    });

    [Fact]
    public void Converters_work_in_both_directions()
    {
        var culture = CultureInfo.InvariantCulture;
        var invert = new InvertBoolConverter();
        Assert.Equal(false, invert.Convert(true, typeof(bool), null!, culture));
        Assert.Equal(true, invert.ConvertBack(false, typeof(bool), null!, culture));
        var toInt = new EnumToIntConverter();
        Assert.Equal(3, toInt.Convert(SearchScope.Text, typeof(int), null!, culture));
        Assert.Equal(SearchScope.Text, toInt.ConvertBack(3, typeof(SearchScope), null!, culture));
    }

    [Fact]
    public Task Binding_proxy_can_be_copied() => Ui.Run(() =>
    {
        var proxy = new BindingProxy { Data = "x" };
        Assert.Equal("x", ((BindingProxy)proxy.Clone()).Data);
        return Task.CompletedTask;
    });
}
