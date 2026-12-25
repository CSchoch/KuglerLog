using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using KuglerLog.Helpers;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// Samples as the controller sends them in a data message, and as text in the log file.
/// The layout of the bytes is described in the controller blocks AddDebugTrace.scl and DebComLib.fun.
/// </summary>
public static class TraceFormat
{
    /// <summary>Type number of the data messages that hold samples.</summary>
    public const int DataType = -2;

    private const int HeaderSize = 20;

    /// <summary>False for an own data message of the user that happens to have the same type number.</summary>
    public static bool IsTrace(int dataType, ReadOnlySpan<byte> data) =>
        dataType == DataType && data.StartsWith("KT"u8);

    /// <param name="first">Time of the message, which is that of the first sample.</param>
    public static TraceSamples Read(DateTime first, byte[] data)
    {
        if (data[2] != 1) throw new InvalidDataException($"Trace-Format {data[2]} ist unbekannt, KuglerLog ist zu alt");

        uint UInt32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        int UInt16(int at)  => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        uint period = UInt32(12);
        int count = UInt16(16), start = UInt16(18);

        var signals = new TraceSignalInfo[data[3]];
        int position = HeaderSize;
        for (int i = 0; i < signals.Length; i++)
        {
            bool isBit = Next(1)[0] != 0;
            string name = ReadText();
            signals[i] = new TraceSignalInfo(name, ReadText(), isBit);
        }
        if (signals.Length == 0 || count == 0 || period == 0 || start < position || start + count * signals.Length * 4 > data.Length)
            throw new InvalidDataException("Trace-Daten sind beschädigt");

        var values = new float[count * signals.Length];
        for (int i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(start + i * 4));
        return new TraceSamples(first, UInt32(4), UInt32(8), period / 1000.0, signals, values);

        string ReadText() => Clean(ByteHelper.Windows1252.GetString(Next(Next(1)[0])));

        ReadOnlySpan<byte> Next(int length)
        {
            if (position + length > data.Length) throw new InvalidDataException("Trace-Daten sind beschädigt");
            position += length;
            return data.AsSpan(position - length, length);
        }
    }

    /// <summary>Semicolons separate the names in the log file, and a line break would end the line.</summary>
    private static string Clean(string text) =>
        string.Concat(text.Select(c => c == ';' ? ',' : char.IsControl(c) ? ' ' : c)).Trim();

    /// <summary>
    /// Adds the lines for the log file:
    ///   # Trace 3 ab Wert 360 alle 10 ms: Position [mm];Drehzahl [1/min];Freigabe
    ///   # 12.5;100;TRUE
    /// </summary>
    public static void AppendLog(StringBuilder text, TraceSamples samples, string prefix)
    {
        var signals = samples.Signals;
        text.Append(CultureInfo.InvariantCulture,
                    $"{prefix}Trace {samples.Recording} ab Wert {samples.Number} alle {samples.PeriodMs} ms: ")
            .AppendJoin(';', signals.Select(s => s.Unit == "" ? s.Name : $"{s.Name} [{s.Unit}]")).Append("\r\n");
        for (int i = 0; i < samples.Values.Length; i++)
        {
            int signal = i % signals.Count;
            text.Append(signal == 0 ? prefix : ";");
            if (signals[signal].IsBit) text.Append(samples.Values[i] != 0 ? "TRUE" : "FALSE");
            else text.Append(CultureInfo.InvariantCulture, $"{samples.Values[i] + 0f}"); // adding 0 turns "-0" into "0"
            if (signal == signals.Count - 1) text.Append("\r\n");
        }
    }
}
