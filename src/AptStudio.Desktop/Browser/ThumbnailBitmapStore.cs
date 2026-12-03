// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Drawing;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Owns published thumbnail bitmaps on one thread. Every bitmap inserted here is disposed by the
/// store on eviction, <see cref="Clear"/> or <see cref="Dispose"/>; callers receive borrowed
/// references and must not dispose them. Each published bitmap must have exactly one key; inserting
/// the same instance under different keys is unsupported. All members, including <see cref="Dispose"/>,
/// throw <see cref="InvalidOperationException"/> when called from a thread other than the constructing one.
/// </summary>
internal sealed class ThumbnailBitmapStore<TKey> : IDisposable
    where TKey : notnull
{
    private readonly int _capacity;
    private readonly int _ownerThreadId;
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;
    private readonly LinkedList<Entry> _order = new();
    private bool _disposed;

    public ThumbnailBitmapStore(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _entries = new Dictionary<TKey, LinkedListNode<Entry>>();
    }

    public bool TryGet(TKey key, [NotNullWhen(true)] out Bitmap? image)
    {
        EnsureOwner();
        ThrowIfDisposed();
        if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
        {
            image = null;
            return false;
        }

        _order.Remove(node);
        _order.AddFirst(node);
        image = node.Value.Image;
        return true;
    }

    public void Put(TKey key, Bitmap image)
    {
        EnsureOwner();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(image);
        if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
        {
            // The store already owns the published bitmap for this key. A distinct incoming duplicate
            // is producer-owned until this call; a re-Put of the stored instance keeps it alive.
            if (!ReferenceEquals(existing.Value.Image, image))
            {
                image.Dispose();
            }

            _order.Remove(existing);
            _order.AddFirst(existing);
            return;
        }

        LinkedListNode<Entry> node = _order.AddFirst(new Entry(key, image));
        _entries.Add(key, node);
        Trim();
    }

    public void Clear()
    {
        EnsureOwner();
        ThrowIfDisposed();
        ReleaseAll();
    }

    public void Dispose()
    {
        EnsureOwner();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseAll();
    }

    private void Trim()
    {
        while (_entries.Count > _capacity && _order.Last is { } last)
        {
            _order.RemoveLast();
            _entries.Remove(last.Value.Key);
            last.Value.Image.Dispose();
        }
    }

    private void ReleaseAll()
    {
        foreach (Entry entry in _order)
        {
            entry.Image.Dispose();
        }

        _order.Clear();
        _entries.Clear();
    }

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                "Thumbnail bitmaps must be accessed on their owning thread.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed record Entry(TKey Key, Bitmap Image);
}
