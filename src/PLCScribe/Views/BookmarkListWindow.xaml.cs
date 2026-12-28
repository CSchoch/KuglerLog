using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Models;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

/// <summary>Lists the bookmarks. It stays open beside the list with the entries.</summary>
public partial class BookmarkListWindow : Window
{
    private readonly BookmarkListViewModel _vm;

    /// <summary>The user wants to see the entry of a bookmark.</summary>
    public event Action<Bookmark>? Chosen;

    public BookmarkListWindow(IBookmarkSource source, bool showFiles)
    {
        InitializeComponent();
        DataContext = _vm = new BookmarkListViewModel(source);
        if (!showFiles) ((GridView)lvBookmarks.View).Columns.Remove(colFile);
        Closed += (_, _) => _vm.Dispose();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (bookmarkEditor.IsOpen) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            tbSearch.Focus();
            tbSearch.SelectAll();
        }
        else if (e.Key == Key.F2 || e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control) Edit();
        else if (e.Key == Key.Enter && lvBookmarks.IsKeyboardFocusWithin) GoTo();
        else if (e.Key == Key.Delete && lvBookmarks.IsKeyboardFocusWithin) _vm.Delete();
        else if (e.Key == Key.Escape && _vm.SearchText != "") _vm.SearchText = "";
        else if (e.Key == Key.Escape) Close();
        else return;
        e.Handled = true;
    }

    // The arrow keys only select, because a jump may open a log file
    private void LvBookmarks_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(lvBookmarks, (DependencyObject)e.OriginalSource) is ListViewItem) GoTo();
    }

    private void BtGoTo_Click(object sender, RoutedEventArgs e) => GoTo();
    private void BtEdit_Click(object sender, RoutedEventArgs e) => Edit();
    private void BtDelete_Click(object sender, RoutedEventArgs e) => _vm.Delete();

    private void GoTo()
    {
        if (_vm.Selected is { } row) Chosen?.Invoke(row.Bookmark);
    }

    private void Edit()
    {
        if (_vm.Selected is not { } row) return;
        lvBookmarks.ScrollIntoView(row);
        lvBookmarks.UpdateLayout();
        bookmarkEditor.PlacementTarget = lvBookmarks.ItemContainerGenerator.ContainerFromItem(row) as UIElement ?? lvBookmarks;
        bookmarkEditor.Edit(_vm.Bookmarks, row.Bookmark, row.Bookmark.Added);
    }

    private void BookmarkEditor_Closed(object? sender, EventArgs e)
    {
        lvBookmarks.UpdateLayout();
        (lvBookmarks.ItemContainerGenerator.ContainerFromIndex(lvBookmarks.SelectedIndex) as UIElement ?? lvBookmarks).Focus();
    }
}
