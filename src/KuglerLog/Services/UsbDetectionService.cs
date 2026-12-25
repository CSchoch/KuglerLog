using System.IO;
using System.Runtime.InteropServices;

namespace KuglerLog.Services;

/// <summary>
/// Detects USB drive arrival/removal via WM_DEVICECHANGE Windows messages.
/// Hook this into the WPF window's HwndSource using AddHook.
/// Replaces uUSBDetection.pas.
/// </summary>
public sealed class UsbDetectionService
{
    // Windows message constants
    private const int WM_DEVICECHANGE            = 0x0219;
    private const int DBT_DEVICEARRIVAL          = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE   = 0x8004;
    private const int DBT_DEVTYP_VOLUME          = 0x00000002;

    public event EventHandler<char>? UsbArrived;
    public event EventHandler<char>? UsbRemoved;

    /// <summary>Drive letter of a USB stick that is already plugged in, or null.</summary>
    public static char? FindDrive()
    {
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.Removable && drive.IsReady) return drive.Name[0];
        return null;
    }

    /// <summary>
    /// Call this from the WPF window's HwndSourceHook to process device change messages.
    /// Returns the message result (0 = handled).
    /// </summary>
    public IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_DEVICECHANGE) return IntPtr.Zero;

        int eventCode = wParam.ToInt32();
        if (eventCode != DBT_DEVICEARRIVAL && eventCode != DBT_DEVICEREMOVECOMPLETE)
            return IntPtr.Zero;

        if (lParam == IntPtr.Zero) return IntPtr.Zero;

        // Marshal the DEV_BROADCAST_HDR to get device type
        var hdr = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
        if (hdr.dbch_devicetype != DBT_DEVTYP_VOLUME) return IntPtr.Zero;

        var vol = Marshal.PtrToStructure<DEV_BROADCAST_VOLUME>(lParam);
        char? drive = GetDriveLetterFromMask(vol.dbcv_unitmask);
        if (drive is null) return IntPtr.Zero;

        if (eventCode == DBT_DEVICEARRIVAL)
            UsbArrived?.Invoke(this, drive.Value);
        else
            UsbRemoved?.Invoke(this, drive.Value);

        return IntPtr.Zero;
    }

    private static char? GetDriveLetterFromMask(uint mask)
    {
        for (int i = 0; i < 26; i++)
        {
            if ((mask & (1u << i)) != 0)
                return (char)('A' + i);
        }
        return null;
    }

    // ── P/Invoke structures ───────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_HDR
    {
        public uint dbch_size;
        public uint dbch_devicetype;
        public uint dbch_reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_VOLUME
    {
        public uint dbcv_size;
        public uint dbcv_devicetype;
        public uint dbcv_reserved;
        public uint dbcv_unitmask;
        public ushort dbcv_flags;
    }
}
