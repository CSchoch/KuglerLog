using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace KuglerLog.Tests.Support;

/// <summary>Gives a temporary folder a drive letter, so it looks like a USB stick.</summary>
public sealed class SimulatedUsbStick : IDisposable
{
    private const int RemoveDefinition = 2;

    private readonly TempFolder _folder = new();

    public SimulatedUsbStick()
    {
        Drive = FreeDrive();
        if (!DefineDosDevice(0, $"{Drive}:", _folder.Path)) throw new Win32Exception();
    }

    public char Drive { get; }

    /// <summary>Folder that holds the content of the stick.</summary>
    public string Root => _folder.Path;

    public static char FreeDrive()
    {
        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        return Enumerable.Range('G', 20).Select(c => (char)c).Last(c => !used.Contains(c));
    }

    public void Dispose()
    {
        DefineDosDevice(RemoveDefinition, $"{Drive}:", _folder.Path);
        _folder.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DefineDosDeviceW")]
    private static extern bool DefineDosDevice(int flags, string device, string path);
}
