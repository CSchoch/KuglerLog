using System.Globalization;
using System.Windows;
using System.Windows.Data;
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

        var vm   = new MainViewModel();
        vm.ApplyArgs(args);

        SetLook(vm.Look);
        var win = new MainWindow(vm);
        if (!string.IsNullOrEmpty(args.WindowTitle))
            win.Title = $"PLCScribe – {args.WindowTitle}";

        win.Show();

        // Log unexpected errors and keep running, as the Delphi version did
        DispatcherUnhandledException += (_, error) =>
        {
            vm.AddMessage($"Unerwarteter Fehler: {error.Exception.Message}", isError: true, error.Exception.ToString());
            error.Handled = true;
        };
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
