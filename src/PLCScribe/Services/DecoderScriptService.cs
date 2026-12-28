using System.IO;
using System.Text;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using PLCScribe.Helpers;

namespace PLCScribe.Services;

/// <summary>
/// Compiles and runs decoder scripts (.kld files). Two languages are supported and told apart
/// by their content:
///
/// Pascal, as in the Delphi version (see <see cref="PascalScript"/>):
///     function DataToString(i_Datatyp : Integer; Data : TIdBytes) : String;
///
/// C# (Roslyn): the script returns the text, usually with
///     string DataToString(int dataType, byte[] data) { ... }
///     return DataToString(DataType, Data);
/// The helper functions available to C# scripts are listed in <see cref="DecoderGlobals"/>.
/// </summary>
public sealed class DecoderScriptService
{
    private Func<int, byte[], Task<string>>? _run;

    public string LastCompileError { get; private set; } = "";
    public bool IsCompiled => _run is not null;

    // ── Default script template ───────────────────────────────────────────────

    /// <summary>Example with every helper function, as in the Delphi version. Returns no text.</summary>
    public static readonly string DefaultScript =
        """
        function DataToString(i_Datatyp : Integer; Data : TIdBytes) : String;
        var
          i : integer;
          e : Extended;
          dt : TDateTime;
          t : Cardinal;
          BoolStrings : array[0..1] of String;
          s : String;
        begin
          // BoolStrings[0] := 'FALSE';
          // BoolStrings[1] := 'TRUE';

          // Result := '';
          // Result := Result + 'b_Test: ' + BoolStrings[Data[0]] + #13#10;

          // i := GetInt(Data, 1);
          // Result := Result + 'i_Test: ' + IntToStr(i) + #13#10;

          // i := GetDInt(Data, 3);
          // Result := Result + 'di_Test: ' + IntToStr(i) + #13#10;

          // s := GetString(Data, 7, 10);
          // Result := Result + 'str_Test: ' + s + #13#10;

          // e := GetReal(Data, 19);
          // Result := Result + 'r_Test: ' + FloatToStr(e) + #13#10;

          // e := GetLReal(Data, 23);
          // Result := Result + 'lr_Test: ' + FloatToStr(e) + #13#10;

          // dt := GetDateTime(Data, 31);
          // Result := Result + 'dt_Test: ' + DateTimeToStr(dt) + #13#10;

          // dt := GetDate(Data, 39);
          // Result := Result + 'd_Test: ' + DateTimeToStr(dt) + #13#10;

          // dt := GetTimeOfDay(Data, 43);
          // Result := Result + 'tod_Test: ' + TimeToStr(dt) + #13#10;

          // t := GetTime(Data, 47);
          // Result := Result + 't_Test: ' + SimotionTimeToString(t) + #13#10;
        end;
        """;

    // ── Compile ───────────────────────────────────────────────────────────────

    /// <summary>Compiles off the UI thread, because the first C# script takes a few seconds.</summary>
    public async Task<bool> CompileAsync(string scriptText)
    {
        LastCompileError = "";
        try
        {
            _run = await Task.Run(() => PascalScript.IsPascal(scriptText)
                ? CompilePascal(scriptText)
                : CompileCSharp(scriptText));
            return true;
        }
        catch (CompilationErrorException ex)
        {
            LastCompileError = string.Join("\n", ex.Diagnostics.Select(d => d.ToString()));
        }
        catch (PascalScriptException ex)
        {
            LastCompileError = ex.Message;
        }
        _run = null;
        return false;
    }

    private static Func<int, byte[], Task<string>> CompilePascal(string scriptText)
    {
        var script = PascalScript.Compile(scriptText);
        return (dataType, data) => Task.FromResult(script.DataToString(dataType, data));
    }

    private static Func<int, byte[], Task<string>> CompileCSharp(string scriptText)
    {
        var options = ScriptOptions.Default
            .WithReferences(typeof(DecoderGlobals).Assembly)
            .WithImports("System", "System.Text", "System.Linq");

        var runner = CSharpScript.Create<string>(
            scriptText,
            options,
            globalsType: typeof(DecoderGlobals)).CreateDelegate();
        return (dataType, data) => runner(new DecoderGlobals { DataType = dataType, Data = data });
    }

    // ── Execute ───────────────────────────────────────────────────────────────

    public async Task<string> ExecuteAsync(int dataType, byte[] data)
    {
        var run = _run; // the editor may compile another script meanwhile
        if (run is null) return "";
        try
        {
            return await run(dataType, data);
        }
        catch (Exception ex)
        {
            return $"[Decoder-Fehler: {ex.Message}]";
        }
    }

    // ── Load / Save ───────────────────────────────────────────────────────────

    public static async Task<string> LoadScriptAsync(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        try
        {
            // Recognizes a byte order mark; without one the text must be valid UTF-8
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true));
            return await reader.ReadToEndAsync();
        }
        catch (DecoderFallbackException)
        {
            return ByteHelper.Windows1252.GetString(bytes); // saved by the Delphi version
        }
    }

    public static async Task SaveScriptAsync(string path, string scriptText)
    {
        await File.WriteAllTextAsync(path, scriptText);
    }
}

/// <summary>
/// Globals injected into Roslyn scripts.
/// Script can access DataType, Data, and all ByteHelper methods directly.
/// </summary>
public sealed class DecoderGlobals
{
    public int    DataType { get; set; }
    public byte[] Data     { get; set; } = Array.Empty<byte>();

    // ── Helpers forwarded from ByteHelper ────────────────────────────────────

    public static bool   GetBool(byte[] d, int i)          => ByteHelper.GetBool(d, i);
    public static byte   GetByte(byte[] d, int i)          => ByteHelper.GetByte(d, i);
    public static byte   GetUSint(byte[] d, int i)         => ByteHelper.GetUSint(d, i);
    public static sbyte  GetSint(byte[] d, int i)          => ByteHelper.GetSint(d, i);
    public static ushort GetWord(byte[] d, int i)          => ByteHelper.GetWord(d, i);
    public static short  GetInt(byte[] d, int i)           => ByteHelper.GetInt(d, i);
    public static uint   GetDWord(byte[] d, int i)         => ByteHelper.GetDWord(d, i);
    public static int    GetDInt(byte[] d, int i)          => ByteHelper.GetDInt(d, i);
    public static ushort GetUInt(byte[] d, int i)          => ByteHelper.GetUInt(d, i);
    public static uint   GetUDInt(byte[] d, int i)         => ByteHelper.GetUDInt(d, i);
    public static float  GetReal(byte[] d, int i)          => ByteHelper.GetReal(d, i);
    public static double GetLReal(byte[] d, int i)         => ByteHelper.GetLReal(d, i);
    public static DateTime GetDateTime(byte[] d, int i)    => ByteHelper.GetDateTime(d, i);
    public static DateTime GetDate(byte[] d, int i)        => ByteHelper.GetDate(d, i);
    public static DateTime GetTimeOfDay(byte[] d, int i)   => ByteHelper.GetTimeOfDay(d, i);
    public static string GetString(byte[] d, int i, int l) => ByteHelper.GetString(d, i, l);
    public static uint   GetTime(byte[] d, int i)          => ByteHelper.GetTime(d, i);
    public static int    BytesToLongInt(byte[] d, int i)   => ByteHelper.ReadInt32LE(d, i);
    public static short  BytesToShort(byte[] d, int i)     => ByteHelper.ReadInt16LE(d, i);
    public static long   BytesToInt64(byte[] d, int i)     => ByteHelper.ReadInt64LE(d, i);
    public static ushort BytesToWord(byte[] d, int i)      => ByteHelper.ReadUInt16LE(d, i);
    public static uint   BytesToLongWord(byte[] d, int i)  => ByteHelper.ReadUInt32LE(d, i);
    public static string SimotionTimeToString(uint ms)     => ByteHelper.SimotionTimeToString(ms);
}
