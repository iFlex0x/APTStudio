// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Textures;

// Bounds overlapping image allocations; hold a permit through rendering or encoding.
public sealed class TextureWorkLimiter : IDisposable
{
    // Two permits allow one preview and one export. This is a resource policy,
    // not a hard process-memory cap.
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

    // Acquisitions must not be nested; a canceled wait does not consume a permit.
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

    // Release all leases before disposing an owned limiter; the singleton lives for the process.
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
