using System.Collections;

namespace DS1Mod.Host;

/// <summary>
/// Copy-on-write list. Readers (the event pump, the ImGui render thread) enumerate a stable snapshot while
/// the hot-reload thread swaps entries, so reloading a mod never throws "collection was modified".
/// </summary>
internal sealed class SnapshotList<T> : IReadOnlyList<T>
{
    private readonly object _gate = new();
    private volatile T[] _items = Array.Empty<T>();

    public int Count => _items.Length;
    public T this[int index] => _items[index];
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Add(T item) { lock (_gate) _items = _items.Append(item).ToArray(); }
    public void Remove(T item) { lock (_gate) _items = _items.Where(x => !EqualityComparer<T>.Default.Equals(x, item)).ToArray(); }
}
