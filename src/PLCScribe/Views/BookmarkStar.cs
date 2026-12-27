using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using PLCScribe.Models;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

/// <summary>Star in the row of an entry. It is filled if the entry has a bookmark; the tooltip shows the comment.</summary>
public sealed class BookmarkStar : Button
{
    public static readonly DependencyProperty BookmarkProperty = DependencyProperty.Register(
        nameof(Bookmark), typeof(Bookmark), typeof(BookmarkStar), new PropertyMetadata(null, (star, _) => ((BookmarkStar)star).Describe()));

    public Bookmark? Bookmark
    {
        get => (Bookmark?)GetValue(BookmarkProperty);
        set => SetValue(BookmarkProperty, value);
    }

    private static readonly DependencyPropertyKey HasBookmarkKey = DependencyProperty.RegisterReadOnly(
        nameof(HasBookmark), typeof(bool), typeof(BookmarkStar), new PropertyMetadata(false));

    /// <summary>For the look of the star.</summary>
    public bool HasBookmark => (bool)GetValue(HasBookmarkKey.DependencyProperty);

    public BookmarkStar() => Describe();

    private void Describe()
    {
        SetValue(HasBookmarkKey, Bookmark is not null);
        ToolTip = Bookmark is null ? "Lesezeichen setzen (Strg+B)" : Bookmark.Comment == "" ? "Lesezeichen ohne Kommentar" : Bookmark.Comment;
        AutomationProperties.SetName(this, Bookmark is null ? "Lesezeichen setzen" : $"Lesezeichen {Bookmark.Comment}".Trim());
    }
}

/// <summary>Finds the bookmark of a row. The second value is the BookmarkSet, so a change updates all visible rows.</summary>
public sealed class BookmarkOfRow : IMultiValueConverter
{
    public object? Convert(object[] values, Type t, object p, CultureInfo c) => (values[0], values[1]) switch
    {
        (LogEntry entry, BookmarkSet marks)  => marks.Find(entry),
        (SavedLogRow row, BookmarkSet marks) => marks.Find(row.Entry, row.Path),
        _                                    => null // the row is not in use
    };

    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}
