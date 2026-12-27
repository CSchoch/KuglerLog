using System.Text;
using KuglerLog.Helpers;

namespace KuglerLog.Tests.Support;

/// <summary>Builds telegrams like the PLC code does.</summary>
public static class Telegram
{
    private static readonly DateTime PlcEpoch = new(1991, 12, 31);

    /// <summary>Type 01: only a time of day, high byte first.</summary>
    public static byte[] Type01(byte seq, string text, TimeSpan time) =>
        Frame(seq, "01", [.. BigEndian(time), 0x2E, .. Text(text)]);

    /// <summary>Type 02: time and date.</summary>
    public static byte[] Type02(byte seq, string text, DateTime? time) =>
        Frame(seq, "02", [.. TimeAndDate(time), .. Text(text)]);

    /// <summary>Type 03: like type 02, with a type number and up to 1355 data bytes.</summary>
    public static byte[] Type03(byte seq, string text, DateTime? time, short dataType, byte[] data)
    {
        var allData = new byte[1355];
        data.CopyTo(allData, 0);
        return Frame(seq, "03",
            [.. TimeAndDate(time), .. Text(text), 0x2E, .. BitConverter.GetBytes(dataType), 0x2E, .. allData]);
    }

    /// <summary>Type 03 with samples like the trace blocks send them: one signal, a sample every 10 ms.</summary>
    public static byte[] Trace(byte seq, string name, DateTime first, uint recording, uint number, params float[] values) =>
        Type03(seq, name, first, -2, TraceData(recording, number, 10_000, values));

    public static byte[] TraceData(uint recording, uint number, uint periodMicroseconds, params float[] values) =>
        [.. "KT"u8, 1, 1, .. BitConverter.GetBytes(recording), .. BitConverter.GetBytes(number),
         .. BitConverter.GetBytes(periodMicroseconds), .. BitConverter.GetBytes((ushort)values.Length),
         27, 0, 0, 3, .. "Weg"u8, 1, .. "m"u8, .. values.SelectMany(BitConverter.GetBytes)];

    /// <summary>Type 04 (Adept): type 01 with a line break behind the telegram.</summary>
    public static byte[] Type04(byte seq, string text, TimeSpan time) =>
        [.. Frame(seq, "04", [.. BigEndian(time), 0x2E, .. Text(text)]), 0x0D, 0x0A];

    private static byte[] Frame(byte seq, string type, byte[] payload) =>
        [0x02, seq, 0x2E, .. Encoding.ASCII.GetBytes(type), 0x2E, .. payload, 0x03];

    private static byte[] BigEndian(TimeSpan time) =>
        BitConverter.GetBytes((int)time.TotalMilliseconds).Reverse().ToArray();

    private static byte[] TimeAndDate(DateTime? time)
    {
        int ms   = time is { } t ? (int)t.TimeOfDay.TotalMilliseconds : 0;
        int days = time is { } d ? (d.Date - PlcEpoch).Days : 0;
        return [.. BitConverter.GetBytes(ms), 0x2E, .. BitConverter.GetBytes(days), 0x2E];
    }

    private static byte[] Text(string text)
    {
        var bytes = new byte[80];
        ByteHelper.Windows1252.GetBytes(text).CopyTo(bytes, 0);
        return bytes;
    }
}
