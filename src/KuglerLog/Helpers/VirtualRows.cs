using System.Collections;

namespace KuglerLog.Helpers;

/// <summary>
/// List for a ListView that creates its items only when they are shown. WPF needs a complete IList
/// for that, although it uses only a few of its members.
/// </summary>
public sealed class VirtualRows<T>(int count, Func<int, T> create, Func<T, int> indexOf) : IList where T : class
{
    private const int CacheSize = 2000; // more than WPF keeps for some pages
    private readonly Dictionary<int, T> _cache = [];

    public int Count => count;

    public T this[int index]
    {
        get
        {
            if (_cache.TryGetValue(index, out var item)) return item;
            if (_cache.Count >= CacheSize) _cache.Clear();
            return _cache[index] = create(index);
        }
    }

    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }

    public int IndexOf(object? value) => value is T item ? indexOf(item) : -1;
    public bool Contains(object? value) => IndexOf(value) >= 0;

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < count; i++) yield return this[i];
    }

    public void CopyTo(Array array, int index)
    {
        for (int i = 0; i < count; i++) array.SetValue(this[i], index + i);
    }

    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
