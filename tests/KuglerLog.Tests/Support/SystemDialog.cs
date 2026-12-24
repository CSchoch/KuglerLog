using System.Runtime.InteropServices;
using System.Text;

namespace KuglerLog.Tests.Support;

/// <summary>
/// Answers the message boxes and file dialogs of Windows. They block the UI thread until they are
/// closed, so this runs in the background and uses window messages.
/// </summary>
public static class SystemDialog
{
    /// <summary>Buttons of a message box. An OK button without any other has the number of "Cancel".</summary>
    public const int OnlyOk = 2, Yes = 6, No = 7;

    private const int Ok = 1, Cancel = 2;

    private const int WM_GETTEXT = 0x000D, WM_CLOSE = 0x0010, WM_COMMAND = 0x0111,
                      EM_SETSEL = 0x00B1, EM_REPLACESEL = 0x00C2;
    private const int MessageText = 0xFFFF;

    /// <summary>Runs an action that opens a message box, presses a button and returns the text.</summary>
    public static async Task<string> AnswerMessage(Action open, int button)
    {
        var answer = Task.Run(async () =>
        {
            IntPtr dialog = await WaitForDialog();
            string text = GetText(GetDlgItem(dialog, MessageText));
            PostMessage(dialog, WM_COMMAND, button, GetDlgItem(dialog, button));
            await WaitUntilClosed(dialog);
            return text;
        });
        open();
        return await answer;
    }

    /// <summary>Runs an action that opens a file dialog and chooses a file, or cancels if it is null.</summary>
    public static async Task ChooseFile(Action open, string? path)
    {
        var answer = Task.Run(async () =>
        {
            IntPtr dialog = await WaitForDialog();
            if (path is not null)
            {
                IntPtr name = IntPtr.Zero;
                await Wait.Until(() => (name = FileNameBox(dialog)) != IntPtr.Zero, "file name box");
                // The dialog fills in its own text while it opens
                await Wait.Until(() =>
                {
                    // Like typing; if the text is only set, the dialog keeps the old file name
                    SendMessage(name, EM_SETSEL, 0, -1);
                    SendMessage(name, EM_REPLACESEL, 1, path);
                    Thread.Sleep(200);
                    return GetText(name) == path;
                }, "file name");
            }
            int button = path is null ? Cancel : Ok;
            PostMessage(dialog, WM_COMMAND, button, GetDlgItem(dialog, button));
            await WaitUntilClosed(dialog);
        });
        open();
        await answer;
    }

    private static async Task<IntPtr> WaitForDialog()
    {
        IntPtr dialog = IntPtr.Zero;
        await Wait.Until(() => (dialog = FindDialog()) != IntPtr.Zero, "dialog");
        return dialog;
    }

    /// <summary>A dialog that stays open would block all further tests.</summary>
    private static async Task WaitUntilClosed(IntPtr dialog)
    {
        try { await Wait.Until(() => !IsWindow(dialog), "dialog to close"); }
        catch (TimeoutException)
        {
            PostMessage(dialog, WM_CLOSE, 0, 0);
            throw;
        }
    }

    private static IntPtr FindDialog()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int process);
            if (process != Environment.ProcessId || !IsWindowVisible(window) || GetClass(window) != "#32770") return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static IntPtr FileNameBox(IntPtr dialog)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(dialog, (window, _) =>
        {
            if (GetClass(window) != "Edit" || GetClass(GetParent(window)) != "ComboBox" || !IsWindowVisible(window)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static string GetClass(IntPtr window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static string GetText(IntPtr window)
    {
        var text = new StringBuilder(2000);
        SendMessage(window, WM_GETTEXT, text.Capacity, text);
        return text.ToString();
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, string l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, StringBuilder l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
}
