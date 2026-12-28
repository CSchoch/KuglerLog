using System.IO;
using PLCScribe.Models;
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
        Assert.Equal("", AppSettings.Update(s => (s.ListRows, s.Look) = (5000, Look.Dark)));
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

        Assert.Equal("", AppSettings.Update(s => (s.ListRows, s.Look) = (5000, Look.Dark)));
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
    public void Damaged_file_is_kept_when_a_new_one_is_written()
    {
        AppSettings.FilePath = _folder.File("settings.json", "{ damaged");
        Assert.Equal("", AppSettings.Update(s => s.ListRows = 5000));
        Assert.Equal("{ damaged", File.ReadAllText(AppSettings.FilePath + ".bak"));
        Assert.Equal(5000, AppSettings.Load().ListRows);
    }

    [Fact]
    public void Changes_of_another_window_are_kept()
    {
        AppSettings.Update(s => s.Configurations.Add(new Configuration { Name = "Säge", Ip = "10.0.0.1", RowCount = 5000 }));
        AppSettings.Update(s => s.ListRows = 5000);
        Assert.Equal(new Configuration { Name = "Säge", Ip = "10.0.0.1", RowCount = 5000 }, Assert.Single(AppSettings.Load().Configurations));
        Assert.Contains("Säge", File.ReadAllText(AppSettings.FilePath));

        // While the file can't be read, nothing is written over it
        using (File.Open(AppSettings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.NotEqual("", AppSettings.Update(s => s.ListRows = 6000));
            Assert.Empty(AppSettings.Load().Configurations);
        }
        Assert.Single(AppSettings.Load().Configurations);
    }

    [Fact]
    public void Last_addresses_are_kept_once_and_the_newest_comes_first()
    {
        var settings = new AppSettings();
        for (int i = 1; i <= 12; i++) settings.AddAddress($"10.0.0.{i}:5000");
        settings.AddAddress("10.0.0.5:5000");
        Assert.Equal(10, settings.Addresses.Count);
        Assert.Equal(["10.0.0.5:5000", "10.0.0.12:5000"], settings.Addresses.Take(2));
    }

    [Fact]
    public void Configuration_has_the_values_of_the_start_parameters()
    {
        var args = new Configuration { Name = "Säge", Ip = "10.0.0.1", Port = 5001, LogFile = "a.txt", Decoder = "b.kld", FileCount = 2, AutoConnect = false }.ToArgs();
        Assert.Equal(("Säge", "10.0.0.1", 5001, "a.txt", "b.kld", 2, null, false),
            (args.WindowTitle, args.Ip, args.Port, args.Path, args.DecoderPath, args.FileCount, args.RowCount, args.AutoConnect));
        Assert.EndsWith(Path.Combine("Halle 1_2", "Log.txt"), Configuration.LogFileFor("Halle 1/2."));
    }

    [Fact]
    public void Failed_save_gives_the_reason()
    {
        AppSettings.FilePath = _folder.Path; // a folder, not a file
        Assert.Equal("Zugriff verweigert", AppSettings.Update(_ => { }));
    }
}
