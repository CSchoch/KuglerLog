using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PLCScribe.Services;
using PLCScribe.ViewModels;

namespace PLCScribe.Tests.Support;

/// <summary>
/// The WPF application of the tests. WPF allows only one per process, so all tests use its UI
/// thread. It is the real App, but starts only when a test calls <see cref="StartProgram"/>.
/// </summary>
public static class Ui
{
    public static App App => LazyApp.Value;
    private static readonly Lazy<App> LazyApp = new(StartUiThread);

    /// <summary>Errors in the UI thread that no code has caught. They make the running test fail.</summary>
    public static List<Exception> Errors { get; } = [];

    private static App StartUiThread()
    {
        // The tests must not change the settings of the user
        AppSettings.FilePath = Path.Combine(Directory.CreateTempSubdirectory("PLCScribeTest").FullName, "settings.json");
        AppSettings.OldFilePath = AppSettings.FilePath;

        var ready = new TaskCompletionSource<App>();
        var thread = new Thread(() =>
        {
            try { ready.SetResult(CreateApp()); }
            catch (Exception ex)
            {
                ready.SetException(ex);
                return;
            }
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private static App CreateApp()
    {
        // The constructor schedules the start of the program, which must wait for StartProgram
        DispatcherOperation? start = null;
        void OnPosted(object sender, DispatcherHookEventArgs e) => start ??= e.Operation;
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        hooks.OperationPosted += OnPosted;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        hooks.OperationPosted -= OnPosted;
        start!.Abort();

        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Errors.Add(e.Exception);
            e.Handled = true; // it would end the test run
        };
        return app;
    }

    /// <summary>Starts the program as if it was called with these parameters.</summary>
    public static void StartProgram(params string[] args)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var e = (StartupEventArgs)Activator.CreateInstance(typeof(StartupEventArgs), nonPublic: true)!;
        typeof(StartupEventArgs).GetField("_args", hidden)!.SetValue(e, args);
        typeof(App).GetMethod("OnStartup", hidden)!.Invoke(App, [e]);
    }

    /// <summary>Runs a test on the UI thread. Everything after an "await" runs there too.</summary>
    public static async Task Run(Func<Task> test)
    {
        Errors.Clear();
        try
        {
            await App.Dispatcher.InvokeAsync(test).Task.Unwrap().WaitAsync(TimeSpan.FromMinutes(1));
            if (Errors.Count > 0) throw new AggregateException(Errors);
        }
        finally
        {
            // Windows left over from a failed test would disturb the next ones
            await App.Dispatcher.InvokeAsync(() =>
            {
                foreach (var window in App.Windows.Cast<Window>().ToList()) Close(window);
            });
        }
    }

    /// <summary>Closes a window. The main window would copy the test log to a real USB stick otherwise.</summary>
    public static void Close(Window window)
    {
        if (window.DataContext is MainViewModel vm) vm.UsbDrive = null;
        window.Close();
    }

    /// <summary>Waits until everything that is pending on the UI thread is done.</summary>
    public static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    // ── Mouse and keyboard ────────────────────────────────────────────────────

    public static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    public static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    public static void DoubleClick(Control control) =>
        control.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });

    /// <summary>Announces a double click before the control itself handles it. Returns true if the program has done so.</summary>
    public static bool PreviewDoubleClick(Control control)
    {
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
        control.RaiseEvent(e);
        return e.Handled;
    }

    public static void MouseDown(UIElement element) =>
        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });

    public static void MouseUp(UIElement element) =>
        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });

    /// <summary>Announces the context menu of an element, as the right mouse button or the menu key does.</summary>
    public static void AnnounceMenu(IInputElement element, bool byMouse = true)
    {
        double position = byMouse ? 5 : -1;
        element.RaiseEvent((ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.NonPublic | BindingFlags.Instance, null, [element, true, position, position], null)!);
    }

    /// <summary>Presses a key and returns true if the program has handled it itself.</summary>
    public static bool Press(UIElement element, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(e);
        return e.Handled;
    }

    public static bool Type(UIElement element, string text)
    {
        var e = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, element, text))
            { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
        element.RaiseEvent(e);
        return e.Handled;
    }

    /// <summary>Holds down Ctrl for this thread while something runs.</summary>
    public static void WithCtrl(Action action)
    {
        const int leftCtrl = 0xA2; // WPF asks for the left and the right key
        var keys = new byte[256];
        GetKeyboardState(keys);
        byte old = keys[leftCtrl];
        keys[leftCtrl] = 0x80;
        SetKeyboardState(keys);
        try { action(); }
        finally
        {
            keys[leftCtrl] = old;
            SetKeyboardState(keys);
        }
    }

    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);

    // ── Controls ──────────────────────────────────────────────────────────────

    /// <summary>Finds a control by its type and, if there are several, by a condition.</summary>
    public static T Find<T>(DependencyObject parent, Func<T, bool>? condition = null) where T : DependencyObject =>
        Descendants(parent).OfType<T>().First(c => condition is null || condition(c));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var further in Descendants(child)) yield return further;
        }
    }

    public static MenuItem Item(IEnumerable menu, string header) =>
        menu.OfType<MenuItem>().First(i => (string)i.Header == header);
}
