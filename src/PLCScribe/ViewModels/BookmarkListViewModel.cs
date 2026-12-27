using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PLCScribe.Models;

namespace PLCScribe.ViewModels;

/// <summary>A bookmark with the text of its entry.</summary>
public sealed record BookmarkRow(Bookmark Bookmark, string Text)
{
    public string Added   => LogEntry.FormatAdded(Bookmark.Added, true);
    public string Comment => Bookmark.Comment;
    public string File    => Path.GetFileName(Bookmark.File);
}

/// <summary>Where the texts of the bookmarks come from: the running list or opened logs.</summary>
public interface IBookmarkSource
{
    BookmarkList Bookmarks { get; }

    /// <summary>Texts of the entries. Null for a bookmark without an entry, such as one between two entries.</summary>
    IReadOnlyList<string?> FindTexts(IReadOnlyList<Bookmark> bookmarks);

    /// <summary>Reads bookmarks that are not known yet. Returns what went wrong, otherwise an empty text.</summary>
    Task<string> LoadBookmarksAsync();
}

/// <summary>All bookmarks with a search.</summary>
public sealed partial class BookmarkListViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly IBookmarkSource _source;
    private List<BookmarkRow> _all = [];
    private bool _isLoading = true;

    [ObservableProperty] private IReadOnlyList<BookmarkRow> _rows = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))] private BookmarkRow? _selected;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _errorText = "";

    public bool HasSelection => Selected is not null;
    public BookmarkList Bookmarks => _source.Bookmarks;

    /// <summary>Done when the bookmarks of the log files are read.</summary>
    internal Task Loaded { get; }

    public BookmarkListViewModel(IBookmarkSource source)
    {
        _source = source;
        Bookmarks.Changed += OnChanged;
        Refresh();
        Loaded = LoadAsync();
    }

    private async Task LoadAsync()
    {
        ErrorText  = await _source.LoadBookmarksAsync();
        _isLoading = false;
        ShowCount();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var bookmarks = Bookmarks.All.OrderBy(b => b.Added).ToList();
        var texts = _source.FindTexts(bookmarks);
        _all = bookmarks.Zip(texts, (bookmark, text) => new BookmarkRow(bookmark, text ?? "(kein Eintrag zu dieser Zeit)")).ToList();
        Search();
    }

    partial void OnSearchTextChanged(string value) => Search();

    private void Search()
    {
        var selected = Selected;
        int index    = selected is null ? -1 : Rows.ToList().IndexOf(selected);
        string text  = SearchText.Trim();
        Rows = _all.Where(row => Contains(row.Added) || Contains(row.Text) || Contains(row.Comment)).ToList();
        // The same bookmark with another comment, or the next one after deleting it
        Selected = selected is null ? null
            : Rows.FirstOrDefault(r => r.Bookmark.IsSamePlace(selected.Bookmark))
              ?? (Bookmarks.IsSet(selected.Bookmark) || Rows.Count == 0 ? null : Rows[Math.Clamp(index, 0, Rows.Count - 1)]);
        ShowCount();

        bool Contains(string part) => part.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private void ShowCount()
    {
        string all = _all.Count.ToString("N0", German);
        StatusText = _isLoading ? "Protokolldateien werden durchsucht…"
            : _all.Count == 0            ? "Noch keine Lesezeichen. Eintrag auswählen und Strg+B drücken oder auf den Stern klicken."
            : _all.Count == Rows.Count   ? $"{all} Lesezeichen"
                                         : $"{Rows.Count.ToString("N0", German)} von {all} Lesezeichen";
    }

    /// <summary>Deletes the selected bookmark.</summary>
    public void Delete()
    {
        if (Selected is null) return;
        string error = Bookmarks.Remove(Selected.Bookmark);
        ErrorText = error == "" ? "" : $"Nicht gelöscht: {error}";
    }

    public void Dispose() => Bookmarks.Changed -= OnChanged;
}
