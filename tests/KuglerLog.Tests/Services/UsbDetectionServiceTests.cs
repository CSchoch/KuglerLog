using System.Runtime.InteropServices;
using KuglerLog.Services;
using Xunit;

namespace KuglerLog.Tests.Services;

public class UsbDetectionServiceTests
{
    private const int DeviceChange = 0x0219, Arrival = 0x8000, RemoveComplete = 0x8004, QueryRemove = 0x8001;
    private const int Volume = 2, Port = 3;

    private readonly UsbDetectionService _usb = new();
    private readonly List<string> _events = [];

    public UsbDetectionServiceTests()
    {
        _usb.UsbArrived += (_, drive) => _events.Add($"+{drive}");
        _usb.UsbRemoved += (_, drive) => _events.Add($"-{drive}");
    }

    /// <summary>Sends the message that Windows sends when a device comes or goes.</summary>
    private void Send(int message, int eventCode, int deviceType, int driveMask)
    {
        IntPtr broadcast = Marshal.AllocHGlobal(20);
        try
        {
            int[] fields = [20, deviceType, 0, driveMask, 0];
            Marshal.Copy(fields, 0, broadcast, fields.Length);
            bool handled = false;
            Assert.Equal(IntPtr.Zero, _usb.WndProc(IntPtr.Zero, message, eventCode, broadcast, ref handled));
            Assert.False(handled); // other parts of the program may need the message too
        }
        finally { Marshal.FreeHGlobal(broadcast); }
    }

    [Fact]
    public void Reports_the_drive_letter_of_a_stick()
    {
        Send(DeviceChange, Arrival, Volume, 1 << 4);
        Send(DeviceChange, RemoveComplete, Volume, 1 << 4);
        Send(DeviceChange, Arrival, Volume, 1 << 25);
        Assert.Equal(["+E", "-E", "+Z"], _events);
    }

    [Fact]
    public void Ignores_everything_else()
    {
        Send(0x0010, Arrival, Volume, 1);
        Send(DeviceChange, QueryRemove, Volume, 1);
        Send(DeviceChange, Arrival, Port, 1);
        Send(DeviceChange, Arrival, Volume, 0);
        bool handled = false;
        _usb.WndProc(IntPtr.Zero, DeviceChange, Arrival, IntPtr.Zero, ref handled);
        Assert.Empty(_events);
    }
}
