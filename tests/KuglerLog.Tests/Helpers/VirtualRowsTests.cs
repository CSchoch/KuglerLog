using System.Collections;
using KuglerLog.Helpers;
using Xunit;

namespace KuglerLog.Tests.Helpers;

public sealed class VirtualRowsTests
{
    [Fact]
    public void Items_are_created_only_when_needed()
    {
        int created = 0;
        var rows = new VirtualRows<string>(5000, i => { created++; return $"{i}"; }, int.Parse);
        IList list = rows;
        Assert.Equal(5000, list.Count);
        Assert.Equal("7", list[7]);
        Assert.Equal("7", rows[7]);
        Assert.Equal(1, created);
        Assert.Equal(5000, list.Cast<string>().Count());
        var copy = new object[5001];
        list.CopyTo(copy, 1);
        Assert.Equal("4999", copy[5000]);
        Assert.Equal(12, list.IndexOf("12"));
        Assert.True(list.Contains("12"));
        Assert.Equal(-1, list.IndexOf(null));
    }

    [Fact]
    public void List_cannot_be_changed()
    {
        IList list = new VirtualRows<string>(1, i => "", _ => 0);
        Assert.True(list.IsReadOnly && list.IsFixedSize && !list.IsSynchronized);
        Assert.NotNull(list.SyncRoot);
        foreach (Action change in (Action[])[() => list[0] = "", () => list.Add(""), list.Clear, () => list.Insert(0, ""),
                                             () => list.Remove(""), () => list.RemoveAt(0)])
            Assert.Throws<NotSupportedException>(change);
    }
}
