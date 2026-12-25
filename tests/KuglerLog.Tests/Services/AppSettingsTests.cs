using System.IO;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Services;

public sealed class AppSettingsTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _oldPath = AppSettings.FilePath;

    public AppSettingsTests() => AppSettings.FilePath = Path.Combine(_folder.Path, "new", "settings.json");

    public void Dispose()
    {
        AppSettings.FilePath = _oldPath;
        _folder.Dispose();
    }

    [Fact]
    public void Settings_are_still_there_at_the_next_start()
    {
        Assert.Equal("", new AppSettings { ListRows = 5000 }.Save());
        Assert.Equal(5000, AppSettings.Load().ListRows);
    }

    [Fact]
    public void Without_a_file_the_defaults_apply() =>
        Assert.Equal(AppSettings.DefaultListRows, AppSettings.Load().ListRows);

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
