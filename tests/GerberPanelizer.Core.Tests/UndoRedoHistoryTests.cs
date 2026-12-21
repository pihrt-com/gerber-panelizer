using GerberPanelizer.Core.History;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class UndoRedoHistoryTests
{
    [Fact]
    public void UndoAndRedoWalkRecordedItemsInOrder()
    {
        var history = new UndoRedoHistory<string>();
        history.Record("first");
        history.Record("second");

        Assert.True(history.TryUndo(out var second));
        Assert.Equal("second", second);
        Assert.True(history.TryUndo(out var first));
        Assert.Equal("first", first);
        Assert.True(history.TryRedo(out first));
        Assert.Equal("first", first);
    }

    [Fact]
    public void RecordingAfterUndoDiscardsRedoBranch()
    {
        var history = new UndoRedoHistory<int>();
        history.Record(1);
        Assert.True(history.TryUndo(out _));

        history.Record(2);

        Assert.False(history.CanRedo);
        Assert.True(history.TryUndo(out var item));
        Assert.Equal(2, item);
    }

    [Fact]
    public void CapacityDropsOldestUndoItem()
    {
        var history = new UndoRedoHistory<int>(2);
        history.Record(1);
        history.Record(2);
        history.Record(3);

        Assert.True(history.TryUndo(out var item));
        Assert.Equal(3, item);
        Assert.True(history.TryUndo(out item));
        Assert.Equal(2, item);
        Assert.False(history.TryUndo(out _));
    }
}
