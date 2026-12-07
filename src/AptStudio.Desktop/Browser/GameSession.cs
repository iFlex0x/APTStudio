// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Owns the lifetime and indexes for one published catalog. Preview and export guards
/// compare the exact <see cref="GameProfile"/> reference.
/// </summary>
internal sealed class GameSession : IDisposable
{
    private readonly object _commitGate = new();
    private int _disposed;
    private int _activeCommits;

    private readonly Lazy<BitmapBodyResolver> _bitmapBodies;

    private GameSession(
        GameProfile profile,
        AssetCatalog catalog,
        int revision,
        MeshBodyResolver meshBodies,
        IReadOnlyList<AssetEntry> entries,
        AssetOccurrenceIndex assetLookup)
    {
        Profile = profile;
        Catalog = catalog;
        AssetLookup = assetLookup;
        Revision = revision;
        MeshBodies = meshBodies;
        _bitmapBodies = new Lazy<BitmapBodyResolver>(() => new BitmapBodyResolver(entries));
        Lifetime = new CancellationScope();
        Token = Lifetime.Token;
    }

    internal GameProfile Profile { get; }

    internal AssetCatalog Catalog { get; }

    internal IReadOnlyList<AssetEntry> Assets => Catalog.Entries;

    internal AssetOccurrenceIndex AssetLookup { get; }

    internal int Revision { get; }

    internal CancellationToken Token { get; }

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Retains the session lifetime before asynchronous work is scheduled. The lease keeps the
    /// cancellation source usable after <see cref="Dispose"/> cancels it, so a non-cooperative
    /// worker can finish without touching a disposed token source. Acquisition fails once disposal
    /// has started. Release the lease exactly once, after the scheduled delegate has ended.
    /// </summary>
    internal bool TryAcquireLease(out GameSessionLease? lease)
    {
        lease = null;
        if (IsDisposed)
        {
            return false;
        }

        try
        {
            Lifetime.Retain();
        }
        catch (ObjectDisposedException)
        {
            // Dispose released the creator reference between the check above and the retain.
            return false;
        }

        if (IsDisposed)
        {
            // Dispose observed after the retain; the lease reference kept the source alive, so
            // drop it now instead of handing out a lease that was never authorised.
            Lifetime.Release();
            return false;
        }

        lease = new GameSessionLease(this);
        return true;
    }

    internal void ReleaseLease() => Lifetime.Release();

    /// <summary>
    /// Grants the one-way authority to publish one export commit. The permit must be acquired
    /// after the final pre-commit check and released after the atomic move attempt. Acquisition
    /// fails once disposal has started. A granted permit is not revoked by a concurrent
    /// <see cref="Dispose"/>; disposal waits for it to be released, so after <see cref="Dispose"/>
    /// returns no commit that began before the release can still publish.
    /// </summary>
    internal bool TryBeginCommit(out GameSessionCommit? commit)
    {
        commit = null;

        // Allocate before counting so an allocation failure cannot leak a counted permit that
        // would make Dispose wait forever.
        GameSessionCommit candidate = new(this);
        lock (_commitGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            _activeCommits++;
        }

        commit = candidate;
        return true;
    }

    internal void EndCommit()
    {
        lock (_commitGate)
        {
            _activeCommits--;
            if (_activeCommits == 0)
            {
                Monitor.PulseAll(_commitGate);
            }
        }
    }

    internal MeshBodyResolver MeshBodies { get; }

    /// <summary>
    /// One bitmap-occurrence cache per published catalog. Material evidence,
    /// material-copy selection and model preview share it instead of building
    /// parallel caches over the same rows.
    /// </summary>
    internal BitmapBodyResolver BitmapBodies => _bitmapBodies.Value;

    private CancellationScope Lifetime { get; }

    internal static GameSession Create(
        GameProfile profile,
        AssetCatalog catalog,
        int revision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);
        if (revision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revision), "Revision must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<AssetEntry> entries = catalog.Entries;
        AssetOccurrenceIndex assetLookup = AssetOccurrenceIndex.Create(
            entries, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        MeshBodyResolver meshBodies = new(entries);
        return new GameSession(
            profile, catalog, revision, meshBodies, entries, assetLookup);
    }

    public void Dispose()
    {
        bool owner = false;
        lock (_commitGate)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                // Publish the disposed state before draining so no new permit can be granted;
                // granted permits finish their atomic move and every Dispose caller returns only
                // after their release. A permit holder must not call Dispose on its own commit
                // thread.
                Volatile.Write(ref _disposed, 1);
                owner = true;
            }

            while (_activeCommits > 0)
            {
                Monitor.Wait(_commitGate);
            }
        }

        if (!owner)
        {
            // The first caller owns the single cancel/release of the lifetime.
            return;
        }

        try
        {
            Lifetime.Cancel();
        }
        finally
        {
            Lifetime.Release();
        }
    }

}

/// <summary>
/// Borrowed reference to one <see cref="GameSession"/> lifetime. It exposes the exact session and
/// its stable token but not the cancellation source. Releasing is idempotent; a second release is
/// a no-op rather than a double decrement of the session's reference count.
/// </summary>
internal sealed class GameSessionLease : IDisposable
{
    private readonly GameSession _session;
    private int _released;

    internal GameSessionLease(GameSession session)
    {
        _session = session;
        Token = session.Token;
    }

    internal GameSession Session => _session;

    internal CancellationToken Token { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _session.ReleaseLease();
        }
    }
}

/// <summary>
/// One granted export commit. The session keeps the permit counted until it is released, so
/// <see cref="GameSession.Dispose"/> can wait for an in-flight atomic move. Release is
/// idempotent and must happen on every path after the move attempt, including failure.
/// </summary>
internal sealed class GameSessionCommit : IDisposable
{
    private readonly GameSession _session;
    private int _released;

    internal GameSessionCommit(GameSession session) => _session = session;

    internal GameSession Session => _session;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _session.EndCommit();
        }
    }
}
