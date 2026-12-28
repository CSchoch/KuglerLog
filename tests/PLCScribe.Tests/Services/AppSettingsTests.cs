using System.IO;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using Xunit;

namespace PLCScribe.Tests.Services;

public sealed class AppSettingsTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _oldPath = AppSettings.FilePath;
    private readonly string _oldKuglerLogPath = AppSettings.OldFilePath;

    public AppSettingsTests()
    {
        AppSettings.FilePath    = Path.Combine(_folder.Path, "new", "settings.json");
        AppSettings.OldFilePath = Path.Combine(_folder.Path, "old", "settings.json");
    }

    public void Dispose()
    {
        AppSettings.FilePath    = _oldPath;
        AppSettings.OldFilePath = _oldKuglerLogPath;
        _folder.Dispose();
    }

    [Fact]
    public void Settings_are_still_there_at_the_next_start()
    {
        Assert.Equal("", new AppSettings { ListRows = 5000, Look = Look.Dark }.Save());
        Assert.Equal(5000, AppSettings.Load().ListRows);
        Assert.Equal(Look.Dark, AppSettings.Load().Look);
    }

    [Fact]
    public void Without_a_file_the_defaults_apply() =>
        Assert.Equal(AppSettings.DefaultListRows, AppSettings.Load().ListRows);

    [Fact]
    public void Settings_of_KuglerLog_apply_until_there_are_own_ones()
    {
        AppSettings.OldFilePath = _folder.File("old.json", """{ "ListRows": 7000 }""");
        Assert.Equal(7000, AppSettings.Load().ListRows);

        Assert.Equal("", new AppSettings { ListRows = 5000, Look = Look.Dark }.Save());
        Assert.Equal(5000, AppSettings.Load().ListRows);
        Assert.Equal(Look.Dark, AppSettings.Load().Look);
        Assert.Contains("7000", File.ReadAllText(AppSettings.OldFilePath)); // KuglerLog can still be used
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("null")]
    public void With_a_damaged_file_the_defaults_apply(string content)
    {
        AppSettings.FilePath = _folder.File("settings.json", content);
        Assert.Equal(AppSettings.DefaultListRows, AppSettings.Load().ListRows);
    }

    [Fact]
    public void Failed_save_gives_the_reason()
    {
        AppSettings.FilePath = _folder.Path; // a folder, not a file
        Assert.Equal("Zugriff verweigert", new AppSettings().Save());
    }
}
