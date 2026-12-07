// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

/// <summary>
/// One revalidation policy for resolver results. A cached value is returned
/// only while the caller's <c>isCurrent</c> predicate proves it still
/// describes the source. Resolution runs outside the lock; a concurrent
/// resolver that stored a still-current value wins, so callers never receive
/// an older value than one already published.
/// </summary>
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
