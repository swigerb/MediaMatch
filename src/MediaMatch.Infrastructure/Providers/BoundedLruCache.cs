namespace MediaMatch.Infrastructure.Providers;

internal sealed class BoundedLruCache<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;
    private readonly LinkedList<Entry> _recency = [];
    private readonly Lock _sync = new();
    private readonly int _capacity;

    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _entries = new Dictionary<TKey, LinkedListNode<Entry>>(comparer);
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    public TValue GetOrAdd(TKey key, Func<TKey, TValue> valueFactory)
    {
        ArgumentNullException.ThrowIfNull(valueFactory);
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                Promote(existing);
                return existing.Value.Value;
            }

            var value = valueFactory(key);
            Add(key, value);
            return value;
        }
    }

    public void Set(TKey key, TValue value)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                existing.Value.Value = value;
                Promote(existing);
                return;
            }

            Add(key, value);
        }
    }

    private void Add(TKey key, TValue value)
    {
        var node = _recency.AddFirst(new Entry(key, value));
        _entries.Add(key, node);
        while (_entries.Count > _capacity)
        {
            var leastRecentlyUsed = _recency.Last!;
            _entries.Remove(leastRecentlyUsed.Value.Key);
            _recency.RemoveLast();
        }
    }

    private void Promote(LinkedListNode<Entry> node)
    {
        _recency.Remove(node);
        _recency.AddFirst(node);
    }

    private sealed class Entry(TKey key, TValue value)
    {
        public TKey Key { get; } = key;

        public TValue Value { get; set; } = value;
    }
}
