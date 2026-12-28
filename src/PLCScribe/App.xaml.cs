using System.Globalization;
using System.Windows;
using System.Windows.Data;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.ViewModels;
using PLCScribe.Views;

namespace PLCScribe;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = AppArgs.Parse(e.Args);
        if (args.ShowHelp)
            MessageBox.Show(AppArgs.HelpText, "PLCScribe", MessageBoxButton.OK, MessageBoxImage.Information);

        SetLook(AppSettings.Load().Look);
        // A shortcut with parameters is for one machine already
        if (args.HasStartValues) ShowMain(args);
        else ShowStart(null);

        // Log unexpected errors and keep running, as the Delphi version did
        DispatcherUnhandledException += (_, error) =>
        {
            if (_vm is null) return; // nothing is recorded yet
            _vm.AddMessage($"Unerwarteter Fehler: {error.Exception.Message}", isError: true, error.Exception.ToString());
            error.Handled = true;
        };
    }

    private MainViewModel? _vm;
    private StartWindow? _start;
    private Configuration? _active; // null for the window without a configuration

    private void ShowMain(AppArgs args)
    {
        var session = AppSettings.Load().Session;
        var vm = _vm = new MainViewModel();
        vm.Restore(session);
        vm.ApplyArgs(args);

        var win = new MainWindow(vm);
        win.Restore(session);
        if (!string.IsNullOrEmpty(args.WindowTitle))
            win.Title = $"PLCScribe – {args.WindowTitle}";
        win.Closing += (_, e) =>
        {
            if (!e.Cancel) AppSettings.Update(settings => win.SaveTo(settings.Session));
        };
        win.Show();
    }

    /// <summary>Shows the configurations. The list, if there is one, goes on until another configuration is chosen.</summary>
    public void ShowStart(MainWindow? list)
    {
        if (_start is null)
        {
            _start = new StartWindow(isRecording: list is not null);
            _start.Closed += (_, _) => _start = null;
            _start.Chosen += configuration =>
            {
                if (list is { IsVisible: true })
                {
                    if (configuration == _active)
                    {
                        _start?.Close();
                        list.Activate();
                        return;
                    }
                    list.Close();
                    if (list.IsVisible) return; // the user wants to keep something that is not saved
                }
                _active = configuration;
                ShowMain(configuration?.ToArgs() ?? new AppArgs());
                _start?.Close();
            };
            _start.Show();
        }
        _start.Activate();
    }

    /// <summary>Changes the colours of all windows, also of those that are open.</summary>
    public static void SetLook(Look look) =>
#pragma warning disable WPF0001 // still marked as experimental in .NET 10
        Current.ThemeMode = look switch
        {
            Look.Light => ThemeMode.Light,
            Look.Dark  => ThemeMode.Dark,
            _          => ThemeMode.System
        };
#pragma warning restore WPF0001
}

// ── Inline value converters ───────────────────────────────────────────────────

/// <summary>Inverts a boolean (used to disable IP/Port while connected).</summary>
public sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        value is bool b && !b;

    public object ConvertBack(object value, Type t, object p, CultureInfo c) =>
        value is bool b && !b;
}

/// <summary>
/// Freezable proxy that inherits DataContext from the visual tree.
/// Used to pass the ViewModel into ContextMenu, which lives outside the visual tree.
/// Usage: &lt;local:BindingProxy x:Key="Proxy" Data="{Binding}"/&gt;
/// Then in ContextMenu: IsChecked="{Binding Data.SomeProp, Source={StaticResource Proxy}}"
/// </summary>
public sealed class BindingProxy : Freezable
{
    protected override Freezable CreateInstanceCore() => new BindingProxy();

    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }
}
