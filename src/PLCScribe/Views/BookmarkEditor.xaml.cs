using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PLCScribe.Models;

namespace PLCScribe.Views;

/// <summary>Small window at an entry to set a bookmark, to change its comment or to delete it.</summary>
public partial class BookmarkEditor : Popup
{
    private BookmarkList _list = null!;
    private Bookmark _edited = null!;

    public BookmarkEditor() => InitializeComponent();

    /// <summary>Opens at the place that the caller has set.</summary>
    /// <param name="time">Time to show, because the curves have another time axis than the list.</param>
    public void Edit(BookmarkList list, Bookmark bookmark, DateTime time, string error = "")
    {
        (_list, _edited) = (list, bookmark);
        tbTime.Text = LogEntry.FormatAdded(time, true);
        tbComment.Text = bookmark.Comment;
        btDelete.Visibility = list.IsSet(bookmark) ? Visibility.Visible : Visibility.Collapsed;
        ShowError(error);
        IsOpen = true;
        tbComment.Focus();
        tbComment.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        IsOpen = false;
        e.Handled = true;
    }

    private void BtSave_Click(object sender, RoutedEventArgs e) => Finish(_list.Set(_edited with { Comment = tbComment.Text }));
    private void BtDelete_Click(object sender, RoutedEventArgs e) => Finish(_list.Remove(_edited));

    /// <summary>Stays open if saving has failed, so that the text is not lost.</summary>
    private void Finish(string error)
    {
        ShowError(error);
        IsOpen = error != "";
    }

    private void ShowError(string error)
    {
        tbError.Text = $"Nicht gespeichert: {error}";
        tbError.Visibility = error == "" ? Visibility.Collapsed : Visibility.Visible;
    }
}
