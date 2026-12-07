// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections;

namespace AptStudio.Core.Collections;

// A read-only publication view that does not expose its storage via ICollection.SyncRoot.
internal sealed class PublishedList<T> : IReadOnlyList<T>
{
    private readonly IReadOnlyList<T> _items;

    private PublishedList(IReadOnlyList<T> items) => _items = items;

    public int Count => _items.Count;

    public T this[int index] => _items[index];

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal static PublishedList<T> Copy(IReadOnlyList<T> source) =>
        source as PublishedList<T> ?? new(source.ToArray());

    // The builder must no longer mutate the transferred storage.
    internal static PublishedList<T> Take(IReadOnlyList<T> owned) =>
        owned as PublishedList<T> ?? new(owned);
}
