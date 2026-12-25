using System.Collections.Specialized;
using KuglerLog.Helpers;
using Xunit;

namespace KuglerLog.Tests.Helpers;

public class BulkObservableCollectionTests
{
    [Fact]
    public void Replacing_everything_notifies_only_once()
    {
        var list = new BulkObservableCollection<int> { 1, 2 };
        var changes = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => changes.Add(e.Action);

        list.ReplaceAll([3, 4, 5]);

        Assert.Equal([3, 4, 5], list);
        Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
    }
}
