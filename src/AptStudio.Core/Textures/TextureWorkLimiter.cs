// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Textures;

/// <summary>
/// Process-wide admission limit for texture decode/render operations. The limit is deliberately
/// small and holds the permit for the whole transient operation, not only the decoder call, so a
/// released permit cannot overlap a later image-sized allocation that is still being materialized.
/// Producers are already bounded: one inspector decode, one thumbnail worker, one model-texture
/// build, one single export and a sequential batch. The limiter therefore bounds cross-producer
/// overlap without owning result lifetimes or pooling buffers.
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
    /// Acquires one permit. Cancellation while queued throws without consuming or leaking a permit.
    /// Callers must not nest acquisitions and must hold the lease until every transient allocation
    /// for the operation has been materialized.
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
    /// Disposes a test-owned limiter. The process singleton cannot be disposed through this
    /// method; callers must release every lease first on an owned instance.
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
