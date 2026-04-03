using System.IO;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using KuglerLog.Helpers;

namespace KuglerLog.Services;

/// <summary>
/// Roslyn-based C# script engine replacing the Delphi PaxCompiler / Pascal script system.
///
/// Script contract (.kld files now contain C#):
///   The script must define a method:
///     string DataToString(int dataType, byte[] data)
///
/// The following helper functions are available via DecoderGlobals:
///   GetBool, GetByte, GetSint, GetWord, GetInt, GetDWord, GetDInt,
///   GetUInt, GetUDInt, GetReal, GetLReal, GetDateTime, GetDate,
///   GetTimeOfDay, GetString, SimotionTimeToString
/// </summary>
public sealed class DecoderScriptService
{
    private ScriptRunner<string>? _runner;
    private string _lastScriptText = "";

    public string LastCompileError { get; private set; } = "";
    public bool IsCompiled => _runner is not null;

    // ── Default script template ───────────────────────────────────────────────

    public static readonly string DefaultScript =
        """
        string DataToString(int dataType, byte[] data)
        {
            var sb = new System.Text.StringBuilder();
            // Example: sb.AppendLine($"i_Value: {GetInt(data, 0)}");
            // Example: sb.AppendLine($"r_Value: {GetReal(data, 2):F4}");
            // Example: sb.AppendLine($"s_Name: {GetString(data, 6, 20)}");
            return sb.ToString();
        }

        return DataToString(DataType, Data);
        """;

    // ── Compile ───────────────────────────────────────────────────────────────

    public async Task<bool> CompileAsync(string scriptText)
    {
        LastCompileError = "";
        try
        {
            var options = ScriptOptions.Default
                .WithReferences(typeof(DecoderGlobals).Assembly)
                .WithImports("System", "System.Text", "System.Linq");

            var script = CSharpScript.Create<string>(
                scriptText,
                options,
                globalsType: typeof(DecoderGlobals));

            var compiled = script.CreateDelegate();
            _runner = compiled;
            _lastScriptText = scriptText;
            return true;
        }
        catch (CompilationErrorException ex)
        {
            LastCompileError = string.Join("\n", ex.Diagnostics.Select(d => d.ToString()));
            _runner = null;
            return false;
        }
    }

    // ── Execute ───────────────────────────────────────────────────────────────

    public async Task<string> ExecuteAsync(int dataType, byte[] data)
    {
        if (_runner is null) return "";
        try
        {
            var globals = new DecoderGlobals { DataType = dataType, Data = data };
            return await _runner(globals);
        }
        catch (Exception ex)
        {
            return $"[Decoder-Fehler: {ex.Message}]";
        }
    }

    // ── Load / Save ───────────────────────────────────────────────────────────

    public static async Task<string> LoadScriptAsync(string path)
    {
        return await File.ReadAllTextAsync(path);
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
    public static string SimotionTimeToString(uint ms)     => ByteHelper.SimotionTimeToString(ms);
}
