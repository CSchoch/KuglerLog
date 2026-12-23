using System.Text;

namespace KuglerLog.Helpers;

/// <summary>
/// Byte array helpers replacing Indy's BytesToLongInt / BytesToShort / BytesToString.
/// Multi-byte values are little-endian, except the time in telegram types 01 and 04.
/// </summary>
public static class ByteHelper
{
    // ── Integer decoders ────────────────────────────────────────────────────

    public static int ReadInt32LE(byte[] buf, int offset) =>
        buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24);

    public static int ReadInt32BE(byte[] buf, int offset) =>
        (buf[offset] << 24) | (buf[offset + 1] << 16) | (buf[offset + 2] << 8) | buf[offset + 3];

    public static short ReadInt16LE(byte[] buf, int offset) =>
        (short)(buf[offset] | (buf[offset + 1] << 8));

    public static ushort ReadUInt16LE(byte[] buf, int offset) =>
        (ushort)(buf[offset] | (buf[offset + 1] << 8));

    public static uint ReadUInt32LE(byte[] buf, int offset) =>
        (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

    public static long ReadInt64LE(byte[] buf, int offset) =>
        (long)buf[offset]
        | ((long)buf[offset + 1] << 8)
        | ((long)buf[offset + 2] << 16)
        | ((long)buf[offset + 3] << 24)
        | ((long)buf[offset + 4] << 32)
        | ((long)buf[offset + 5] << 40)
        | ((long)buf[offset + 6] << 48)
        | ((long)buf[offset + 7] << 56);

    // ── Float decoders ───────────────────────────────────────────────────────

    public static float ReadSingleLE(byte[] buf, int offset)
    {
        Span<byte> span = buf.AsSpan(offset, 4);
        return BitConverter.ToSingle(span);
    }

    public static double ReadDoubleLE(byte[] buf, int offset)
    {
        Span<byte> span = buf.AsSpan(offset, 8);
        return BitConverter.ToDouble(span);
    }

    // ── String decoder ───────────────────────────────────────────────────────

    // .NET only ships code page 1252 through this provider; Encoding.GetEncoding(1252)
    // throws unless the provider has been registered.
    internal static readonly Encoding Windows1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>
    /// Reads a null-terminated or fixed-length string from the buffer.
    /// The PLC sends strings in Windows-1252 (codepage 1252) encoding.
    /// </summary>
    public static string ReadString(byte[] buf, int offset, int length)
    {
        // Find null terminator within the fixed-length field
        int end = offset;
        int limit = Math.Min(offset + length, buf.Length);
        while (end < limit && buf[end] != 0) end++;

        return Windows1252.GetString(buf, offset, end - offset);
    }

    // ── Script helper functions (exposed to Roslyn decoder scripts) ──────────

    // These mirror the helper functions the Delphi version offers to .kld scripts.

    public static bool GetBool(byte[] data, int index) => data[index] != 0;

    public static byte GetByte(byte[] data, int index) => data[index];
    public static byte GetUSint(byte[] data, int index) => data[index];
    public static sbyte GetSint(byte[] data, int index) => (sbyte)data[index];

    public static ushort GetWord(byte[] data, int index) => ReadUInt16LE(data, index);
    public static short GetInt(byte[] data, int index) => ReadInt16LE(data, index);

    public static uint GetDWord(byte[] data, int index) => ReadUInt32LE(data, index);
    public static int GetDInt(byte[] data, int index) => ReadInt32LE(data, index);

    /// <summary>UINT — unsigned 16-bit</summary>
    public static ushort GetUInt(byte[] data, int index) => ReadUInt16LE(data, index);
    /// <summary>UDINT — unsigned 32-bit</summary>
    public static uint GetUDInt(byte[] data, int index) => ReadUInt32LE(data, index);

    public static float GetReal(byte[] data, int index) => ReadSingleLE(data, index);
    public static double GetLReal(byte[] data, int index) => ReadDoubleLE(data, index);

    /// <summary>
    /// Siemens DATE_AND_TIME: 4-byte time (ms since midnight) + 4-byte date (days since 1991-12-31).
    /// Epoch: 1991-12-31 (Delphi: Dec 31, 1991).
    /// </summary>
    public static DateTime GetDateTime(byte[] data, int index)
    {
        var epoch = new DateTime(1991, 12, 31);
        int ms   = ReadInt32LE(data, index);
        int days = ReadInt32LE(data, index + 4);
        return epoch.AddDays(days).AddMilliseconds(ms);
    }

    /// <summary>DATE: 4-byte days since 1991-12-31</summary>
    public static DateTime GetDate(byte[] data, int index)
    {
        var epoch = new DateTime(1991, 12, 31);
        int days = ReadInt32LE(data, index);
        return epoch.AddDays(days);
    }

    /// <summary>TIME_OF_DAY: 4-byte milliseconds since midnight</summary>
    public static DateTime GetTimeOfDay(byte[] data, int index)
    {
        int ms = ReadInt32LE(data, index);
        return DateTime.Today.AddMilliseconds(ms);
    }

    /// <summary>
    /// SIMOTION STRING: 2 length bytes, which are skipped, followed by the text.
    /// <paramref name="index"/> is the start of the variable, i.e. of the length bytes.
    /// </summary>
    public static string GetString(byte[] data, int index, int length) =>
        ReadString(data, index + 2, length).Trim();

    /// <summary>TIME: unsigned 32-bit milliseconds, see <see cref="SimotionTimeToString"/></summary>
    public static uint GetTime(byte[] data, int index) => ReadUInt32LE(data, index);

    /// <summary>
    /// Converts a Simotion TIME value (milliseconds) to its Simotion notation,
    /// e.g. T#1d_2h_3m_4s_5ms. Parts that are zero are left out.
    /// </summary>
    public static string SimotionTimeToString(uint ms)
    {
        var parts = new List<string>(5);
        void Add(uint value, string unit) { if (value > 0) parts.Add(value + unit); }

        Add(ms / 86_400_000, "d");
        Add(ms / 3_600_000 % 24, "h");
        Add(ms / 60_000 % 60, "m");
        Add(ms / 1_000 % 60, "s");
        Add(ms % 1_000, "ms");
        return "T#" + (parts.Count > 0 ? string.Join("_", parts) : "0ms");
    }
}
