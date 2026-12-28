using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PLCScribe.Models;
using PLCScribe.Services;

namespace PLCScribe.Views;

/// <summary>A row of the start screen. Without a configuration, the list continues with the last session.</summary>
public sealed record StartEntry(Configuration? Configuration, string Name, string Details)
{
    public bool IsConfiguration => Configuration is not null;
    public string Description => $"{Name}, {Details}";
}

/// <summary>Start screen: lists the configurations, one for each machine.</summary>
public partial class StartWindow : Window
{
    /// <summary>The user wants to open a configuration, or the list without one.</summary>
    public event Action<Configuration?>? Chosen;

    public StartWindow(bool isRecording)
    {
        InitializeComponent();
        tbRecording.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
        ShowList();
        Loaded += (_, _) => FocusList(); // Enter opens the first one
    }

    private void ShowList(string? selected = null)
    {
        var settings = AppSettings.Load();
        var entries = settings.Configurations.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new StartEntry(c, c.Name, $"{c.Ip}:{c.Port}{(c.AutoConnect ? "" : ", verbindet nicht automatisch")}")).ToList();
        entries.Add(new StartEntry(null, "Ohne Konfiguration",
            settings.Session.Ip is { } ip ? $"Wie zuletzt, {ip}:{settings.Session.Port}" : "Adresse in der Liste eingeben"));
        list.ItemsSource   = entries;
        list.SelectedIndex = Math.Max(0, entries.FindIndex(e => e.Name == selected));
    }

    private void FocusList()
    {
        list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListBoxItem)?.Focus();
    }

    // ── Open ──────────────────────────────────────────────────────────────────

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var o = e.OriginalSource as DependencyObject; o is Visual; o = VisualTreeHelper.GetParent(o))
        {
            if (o is ButtonBase or ScrollBar) return;
            if (o is not ListBoxItem { DataContext: StartEntry entry }) continue;
            Chosen?.Invoke(entry.Configuration);
            return;
        }
    }

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (list.SelectedItem is not StartEntry entry) return;
        if (e.Key == Key.Enter) Chosen?.Invoke(entry.Configuration);
        else if (entry.Configuration is { } configuration && e.Key == Key.F2) Edit(configuration);
        else if (entry.Configuration is { } deleted && e.Key == Key.Delete) Delete(deleted);
        else return;
        e.Handled = true;
    }

    // ── Change ────────────────────────────────────────────────────────────────

    private static Configuration Of(object sender) => ((StartEntry)((FrameworkElement)sender).DataContext).Configuration!;

    private void BtNew_Click(object sender, RoutedEventArgs e) => Edit(null);
    private void BtEdit_Click(object sender, RoutedEventArgs e) => Edit(Of(sender));
    private void BtDelete_Click(object sender, RoutedEventArgs e) => Delete(Of(sender));

    private void Edit(Configuration? old)
    {
        var window = new ConfigurationWindow(old, AppSettings.Load()) { Owner = this };
        if (window.ShowDialog() != true) return;
        var changed = window.Result!;
        Update(list =>
        {
            list.RemoveAll(c => c == old);
            list.Add(changed);
        }, changed.Name);
    }

    private void Delete(Configuration configuration)
    {
        var answer = MessageBox.Show(this, $"Konfiguration „{configuration.Name}“ löschen?\n\nDie Protokolldateien bleiben erhalten.",
            "Konfiguration löschen", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK) Update(list => list.RemoveAll(c => c == configuration));
    }

    private void Update(Action<List<Configuration>> change, string? selected = null)
    {
        string error = AppSettings.Update(settings => change(settings.Configurations));
        tbError.Text = error == "" ? "" : $"Nicht gespeichert: {error}";
        ShowList(selected);
        FocusList();
    }
}
