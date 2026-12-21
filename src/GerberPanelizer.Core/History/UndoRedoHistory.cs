namespace GerberPanelizer.Core.History;

public sealed class UndoRedoHistory<T>
{
    private readonly int capacity;
    private readonly List<T> undoItems = [];
    private readonly List<T> redoItems = [];

    public UndoRedoHistory(int capacity = 100)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public bool CanUndo => undoItems.Count > 0;
    public bool CanRedo => redoItems.Count > 0;

    public void Record(T item)
    {
        undoItems.Add(item);
        if (undoItems.Count > capacity) undoItems.RemoveAt(0);
        redoItems.Clear();
    }

    public bool TryUndo(out T? item) => TryMove(undoItems, redoItems, out item);
    public bool TryRedo(out T? item) => TryMove(redoItems, undoItems, out item);

    public void Clear()
    {
        undoItems.Clear();
        redoItems.Clear();
    }

    private static bool TryMove(List<T> source, List<T> destination, out T? item)
    {
        if (source.Count == 0)
        {
            item = default;
            return false;
        }
        var index = source.Count - 1;
        item = source[index];
        source.RemoveAt(index);
        destination.Add(item);
        return true;
    }
}
