using System.IO;
using KuglerLog.Helpers;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Services;

public sealed class DecoderScriptServiceTests : IDisposable
{
    private readonly DecoderScriptService _decoder = new();
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>Data as the PLC examples send them: every type once.</summary>
    private static byte[] TestData()
    {
        var data = new MemoryStream();
        data.Write([1]);
        data.Write(BitConverter.GetBytes((short)-2));
        data.Write(BitConverter.GetBytes(-300_000));
        data.Write([10, 4, .. "Test"u8, 0, 0, 0, 0, 0, 0]);
        data.Write(BitConverter.GetBytes(12.5f));
        data.Write(BitConverter.GetBytes(-0.25));
        data.Write([.. BitConverter.GetBytes(37_230_000), .. BitConverter.GetBytes(366)]);
        data.Write(BitConverter.GetBytes(366));
        data.Write(BitConverter.GetBytes(37_230_000));
        data.Write(BitConverter.GetBytes(3_600_007));
        data.SetLength(1355);
        return data.ToArray();
    }

    [Fact]
    public async Task Without_a_script_there_is_no_text()
    {
        Assert.False(_decoder.IsCompiled);
        Assert.Equal("", await _decoder.ExecuteAsync(1, [1]));
    }

    [Fact]
    public async Task Script_from_the_repository_decodes_all_types()
    {
        string script = await DecoderScriptService.LoadScriptAsync(Path.Combine(AppContext.BaseDirectory, "decoder", "Decoder.kld"));
        Assert.True(await _decoder.CompileAsync(script), _decoder.LastCompileError);
        Assert.True(_decoder.IsCompiled);

        var date = new DateTime(1992, 12, 31, 10, 20, 30);
        Assert.Equal($"""
            b_Test: TRUE
            i_Test: -2
            di_Test: -300000
            str_Test: Test
            r_Test: 12.500000000000
            lr_Test: -0.250000000000
            dt_Test: {date:d} {date:T}
            d_Test: {date:d}
            tod_Test: {date:T}
            t_Test: T#1h_7ms

            """.ReplaceLineEndings("\r\n"), await _decoder.ExecuteAsync(2, TestData()));
    }

    [Theory]
    [InlineData("Decoder.kld")]
    [InlineData("Test.kld")]
    public async Task Scripts_from_the_repository_compile(string name)
    {
        string script = await DecoderScriptService.LoadScriptAsync(Path.Combine(AppContext.BaseDirectory, "decoder", name));
        Assert.True(await _decoder.CompileAsync(script), _decoder.LastCompileError);
    }

    [Fact]
    public async Task Default_script_compiles_and_returns_no_text()
    {
        Assert.True(await _decoder.CompileAsync(DecoderScriptService.DefaultScript));
        Assert.Equal("", await _decoder.ExecuteAsync(1, TestData()));
    }

    [Fact]
    public async Task CSharp_scripts_have_all_functions()
    {
        Assert.True(await _decoder.CompileAsync("""
            string DataToString(int type, byte[] d) => string.Join(" ", type,
                GetBool(d, 0), GetByte(d, 0), GetUSint(d, 1), GetSint(d, 1), GetWord(d, 1), GetInt(d, 1), GetUInt(d, 1),
                GetDWord(d, 3), GetDInt(d, 3), GetUDInt(d, 3), GetReal(d, 19) == 12.5f, GetLReal(d, 23) == -0.25,
                GetDateTime(d, 31).Ticks, GetDate(d, 39).Ticks, GetTimeOfDay(d, 43).Hour, GetString(d, 7, 10),
                GetTime(d, 47), BytesToLongInt(d, 3), BytesToShort(d, 1), BytesToInt64(d, 1), BytesToWord(d, 1),
                BytesToLongWord(d, 3), SimotionTimeToString(GetTime(d, 47)));
            return DataToString(DataType, Data);
            """), _decoder.LastCompileError);

        long date = new DateTime(1992, 12, 31).Ticks, dateTime = new DateTime(1992, 12, 31, 10, 20, 30).Ticks;
        var data = TestData();
        Assert.Equal($"7 True 1 254 -2 65534 -2 65534 4294667296 -300000 4294667296 True True {dateTime} {date} 10 Test "
                     + $"3600007 -300000 -2 {BitConverter.ToInt64(data, 1)} 65534 4294667296 T#1h_7ms",
                     await _decoder.ExecuteAsync(7, data));
    }

    [Fact]
    public async Task Compile_errors_are_reported_and_the_old_script_is_dropped()
    {
        await _decoder.CompileAsync("return \"alt\";");
        Assert.Equal("alt", await _decoder.ExecuteAsync(1, []));

        Assert.False(await _decoder.CompileAsync("return falsch;"));
        Assert.Contains("CS0103", _decoder.LastCompileError);
        Assert.False(_decoder.IsCompiled);

        Assert.False(await _decoder.CompileAsync("function DataToString("));
        Assert.StartsWith("Zeile 1: ", _decoder.LastCompileError);

        Assert.True(await _decoder.CompileAsync("return \"neu\";"));
        Assert.Equal("", _decoder.LastCompileError);
    }

    [Fact]
    public async Task Error_in_a_running_script_becomes_the_text()
    {
        await _decoder.CompileAsync("return Data[5].ToString();");
        Assert.StartsWith("[Decoder-Fehler: ", await _decoder.ExecuteAsync(1, []));
    }

    [Fact]
    public async Task Scripts_are_saved_as_utf8_and_read_in_the_old_encoding_too()
    {
        string path = _folder.File("a.kld");
        await DecoderScriptService.SaveScriptAsync(path, "// Prüfung");
        Assert.Equal("// Prüfung", await DecoderScriptService.LoadScriptAsync(path));

        File.WriteAllBytes(path, ByteHelper.Windows1252.GetBytes("// Prüfung"));
        Assert.Equal("// Prüfung", await DecoderScriptService.LoadScriptAsync(path));
    }
}
