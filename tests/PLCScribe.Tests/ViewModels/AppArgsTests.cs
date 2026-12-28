using PLCScribe.ViewModels;
using Xunit;

namespace PLCScribe.Tests.ViewModels;

public class AppArgsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(false, "-?")]
    [InlineData(true, "-IP", "10.0.0.1")]
    [InlineData(true, "-Name", "Linie 1")]
    [InlineData(true, "-AutoConnect")]
    public void Start_screen_appears_only_without_parameters(bool hasValues, params string[] args) =>
        Assert.Equal(hasValues, AppArgs.Parse(args).HasStartValues);

    [Fact]
    public void Reads_all_parameters_in_any_case()
    {
        var args = AppArgs.Parse(["-IP", "10.0.0.5", "-port", "6000", "-Path", @"C:\a b.txt", "-AutoConnect", "-Name", "Linie 1",
                                  "-Decoder", "x.kld", "-FileCount", "2", "-ROWCOUNT", "5000"]);
        Assert.Equal(("10.0.0.5", 6000, @"C:\a b.txt", true), (args.Ip, args.Port, args.Path, args.AutoConnect));
        Assert.Equal(("Linie 1", "x.kld", 2, 5000), (args.WindowTitle, args.DecoderPath, args.FileCount, args.RowCount));
        Assert.False(args.ShowHelp);
    }

    [Theory]
    [InlineData("?")]
    [InlineData("-?")]
    [InlineData("/?")]
    public void Question_mark_shows_the_help(string arg) => Assert.True(AppArgs.Parse([arg]).ShowHelp);

    [Fact]
    public void Ignores_what_it_does_not_understand()
    {
        var args = AppArgs.Parse(["-port", "x", "-filecount", "x", "-rowcount", "x", "unknown", "-ip"]);
        Assert.Null(args.Port);
        Assert.Null(args.FileCount);
        Assert.Null(args.RowCount);
        Assert.Null(args.Ip);
    }
}
