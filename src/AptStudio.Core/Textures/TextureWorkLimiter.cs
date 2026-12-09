// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Textures;

/// <summary>
/// Bounds overlapping image allocations across texture workers. Hold the permit
/// through rendering or encoding, where image-sized allocations can still occur.
/// </summary>
public sealed class TextureWorkLimiter : IDisposable
{
    /// <summary>
    /// Measured 8192 texture operations peak near 1 GiB working set each. Two permits allow one
    /// preview and one export while preventing the four-way overlap that measured near 3.9 GiB.
    /// This is a resource policy, not a hard process-memory cap.
    /// </summary>
    public const int DefaultLimit = 2;

    private static readonly TextureWorkLimiter SharedLimiter = new(DefaultLimit);
    private readonly SemaphoreSlim _gate;
    private int _waiting;
    private int _disposed;

    public TextureWorkLimiter(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        Limit = limit;
        _gate = new SemaphoreSlim(limit, limit);
    }

    public static TextureWorkLimiter Shared => SharedLimiter;

    public int Limit { get; }

    public int ActiveCount => Limit - _gate.CurrentCount;

    public int WaitingCount => Volatile.Read(ref _waiting);

    /// <summary>
    /// Acquisitions must not be nested. A canceled wait does not consume a permit.
    /// </summary>
    public Lease Acquire(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _waiting);
        try
        {
            _gate.Wait(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }

        return new Lease(_gate);
    }

    /// <summary>
    /// Release all leases before disposing an owned limiter. The singleton lives for the process.
    /// </summary>
    public void Dispose()
    {
        if (ReferenceEquals(this, SharedLimiter))
        {
            return;
        }

        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _gate.Dispose();
    }

    public sealed class Lease : IDisposable
    {
        private SemaphoreSlim? _gate;

        internal Lease(SemaphoreSlim gate) => _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
