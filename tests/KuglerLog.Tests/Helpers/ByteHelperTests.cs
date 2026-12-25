using KuglerLog.Helpers;
using Xunit;

namespace KuglerLog.Tests.Helpers;

public class ByteHelperTests
{
    // One unused byte in front, so a wrong offset is noticed
    private static readonly byte[] Data = [0xEE, 0xFE, 0xFF, 0xFF, 0xFF, 0x01, 0x02, 0x03, 0x84];

    [Fact]
    public void Whole_numbers_are_little_endian()
    {
        Assert.Equal(-2, ByteHelper.ReadInt32LE(Data, 1));
        Assert.Equal(-2, ByteHelper.ReadInt16LE(Data, 1));
        Assert.Equal(0xFFFE, ByteHelper.ReadUInt16LE(Data, 1));
        Assert.Equal(0xFFFFFFFE, ByteHelper.ReadUInt32LE(Data, 1));
        Assert.Equal(unchecked((long)0x84030201FFFFFFFE), ByteHelper.ReadInt64LE(Data, 1));
    }

    [Fact]
    public void Time_of_types_01_and_04_is_big_endian() =>
        Assert.Equal(0x01020384, ByteHelper.ReadInt32BE([0xEE, 0x01, 0x02, 0x03, 0x84], 1));

    [Fact]
    public void Floating_point_numbers()
    {
        Assert.Equal(12.5f, ByteHelper.GetReal([0, .. BitConverter.GetBytes(12.5f)], 1));
        Assert.Equal(-0.1, ByteHelper.GetLReal([0, .. BitConverter.GetBytes(-0.1)], 1));
    }

    [Fact]
    public void Script_functions_read_the_right_type()
    {
        Assert.True(ByteHelper.GetBool([0, 1], 1));
        Assert.False(ByteHelper.GetBool([1, 0], 1));
        Assert.Equal(0xFE, ByteHelper.GetByte(Data, 1));
        Assert.Equal(0xFE, ByteHelper.GetUSint(Data, 1));
        Assert.Equal(-2, ByteHelper.GetSint(Data, 1));
        Assert.Equal(0xFFFE, ByteHelper.GetWord(Data, 1));
        Assert.Equal(-2, ByteHelper.GetInt(Data, 1));
        Assert.Equal(0xFFFE, ByteHelper.GetUInt(Data, 1));
        Assert.Equal(0xFFFFFFFE, ByteHelper.GetDWord(Data, 1));
        Assert.Equal(-2, ByteHelper.GetDInt(Data, 1));
        Assert.Equal(0xFFFFFFFE, ByteHelper.GetUDInt(Data, 1));
        Assert.Equal(0xFFFFFFFE, ByteHelper.GetTime(Data, 1));
    }

    [Theory]
    [InlineData("abc\0xyz", 7, "abc")]     // ends at the zero
    [InlineData("abcdef", 3, "abc")]       // ends at the length
    [InlineData("abc", 80, "abc")]         // ends with the data
    [InlineData("K\u00FChler", 6, "K\u00FChler")] // Windows-1252
    public void Text_ends_at_a_zero_or_at_its_length(string text, int length, string expected) =>
        Assert.Equal(expected, ByteHelper.ReadString(ByteHelper.Windows1252.GetBytes(text), 0, length));

    [Fact]
    public void Simotion_string_skips_its_two_length_bytes() =>
        Assert.Equal("Test", ByteHelper.GetString([0xEE, 10, 5, .. " Test\0rest"u8], 1, 10));

    [Fact]
    public void Dates_count_from_the_last_day_of_1991()
    {
        byte[] time = BitConverter.GetBytes(37_230_123); // 10:20:30.123
        byte[] date = BitConverter.GetBytes(366);
        Assert.Equal(new DateTime(1992, 12, 31, 10, 20, 30, 123), ByteHelper.GetDateTime([.. time, .. date], 0));
        Assert.Equal(new DateTime(1992, 12, 31), ByteHelper.GetDate(date, 0));
        Assert.Equal(new TimeSpan(0, 10, 20, 30, 123), ByteHelper.GetTimeOfDay(time, 0).TimeOfDay);
    }

    [Theory]
    [InlineData(0u, "T#0ms")]
    [InlineData(93_784_005u, "T#1d_2h_3m_4s_5ms")]
    [InlineData(3_600_007u, "T#1h_7ms")]
    [InlineData(uint.MaxValue, "T#49d_17h_2m_47s_295ms")]
    public void Simotion_time_leaves_out_parts_that_are_zero(uint ms, string expected) =>
        Assert.Equal(expected, ByteHelper.SimotionTimeToString(ms));
}
