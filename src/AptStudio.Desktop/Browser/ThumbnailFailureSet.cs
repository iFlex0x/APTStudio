// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

// Suppresses a key only after the configured number of consecutive failures.
internal sealed class ThumbnailFailureSet<TKey>
    where TKey : notnull
{
    private readonly int _capacity;
    private readonly int _suppressionThreshold;
    private readonly Dictionary<TKey, LinkedListNode<Failure>> _entries;
    private readonly LinkedList<Failure> _order = new();

    public ThumbnailFailureSet(int capacity, int suppressionThreshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(suppressionThreshold, 1);
        _capacity = capacity;
        _suppressionThreshold = suppressionThreshold;
        _entries = new Dictionary<TKey, LinkedListNode<Failure>>();
    }

    public int Count => _entries.Count;

    public bool IsSuppressed(TKey key) =>
        _entries.TryGetValue(key, out LinkedListNode<Failure>? node)
        && node.Value.Failures >= _suppressionThreshold;

    public int ConsecutiveFailures(TKey key) =>
        _entries.TryGetValue(key, out LinkedListNode<Failure>? node)
            ? node.Value.Failures
            : 0;

    public void RecordFailure(TKey key)
    {
        if (_entries.TryGetValue(key, out LinkedListNode<Failure>? node))
        {
            node.Value.Failures++;
            return;
        }

        if (_entries.Count == _capacity && _order.First is { } oldest)
        {
            _order.RemoveFirst();
            _entries.Remove(oldest.Value.Key);
        }

        Failure failure = new(key, 1);
        _entries.Add(key, _order.AddLast(failure));
    }

    public void RecordSuccess(TKey key)
    {
        if (_entries.Remove(key, out LinkedListNode<Failure>? node))
        {
            _order.Remove(node);
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _order.Clear();
    }

    private sealed class Failure
    {
        public Failure(TKey key, int failures)
        {
            Key = key;
            Failures = failures;
        }

        public TKey Key { get; }

        public int Failures { get; set; }
    }
}
