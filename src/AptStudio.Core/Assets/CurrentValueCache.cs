// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

// Resolution runs outside the lock; a concurrent still-current value wins, so a caller
// never receives a value older than one already published.
internal sealed class CurrentValueCache<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _values = new();
    private readonly object _gate = new();

    public TValue GetOrAdd(
        TKey key,
        Func<TValue, bool> isCurrent,
        Func<TValue> resolve)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(resolve);

        lock (_gate)
        {
            if (_values.TryGetValue(key, out TValue? cached) && isCurrent(cached))
            {
                return cached;
            }

            _values.Remove(key);
        }

        TValue resolved = resolve();
        lock (_gate)
        {
            if (_values.TryGetValue(key, out TValue? existing) && isCurrent(existing))
            {
                return existing;
            }

            _values[key] = resolved;
            return resolved;
        }
    }
}
