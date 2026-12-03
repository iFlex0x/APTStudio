// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Immutable snapshot of one loaded game. The exact <see cref="GameProfile"/> reference is kept
/// because preview/export guards compare it by identity; the catalog is rebuilt from read-only
/// copies so no caller can mutate the session through the lists it supplied.
/// </summary>
internal sealed class GameSession : IDisposable
{
    private readonly object _commitGate = new();
    private int _disposed;
    private int _activeCommits;

    private GameSession(
        GameProfile profile,
        AssetCatalog catalog,
        IReadOnlyList<AssetEntry> assets,
        int revision,
        IReadOnlyDictionary<string, int> textureCounts,
        int totalTextureCount,
        IReadOnlyList<ArchiveChoice> archives,
        IReadOnlyDictionary<string, int> animationCounts,
        IReadOnlyDictionary<ulong, int> animationOccurrences,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows,
        IReadOnlyDictionary<string, int> meshCounts,
        IReadOnlyDictionary<string, int> skinCounts)
    {
        Profile = profile;
        Catalog = catalog;
        Assets = assets;
        Revision = revision;
        TextureCounts = textureCounts;
        TotalTextureCount = totalTextureCount;
        Archives = archives;
        AnimationCounts = animationCounts;
        AnimationOccurrences = animationOccurrences;
        MeshRows = meshRows;
        MeshCounts = meshCounts;
        SkinCounts = skinCounts;
        Lifetime = new CancellationScope();
        Token = Lifetime.Token;
    }

    internal GameProfile Profile { get; }

    internal AssetCatalog Catalog { get; }

    internal IReadOnlyList<AssetEntry> Assets { get; }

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

    internal IReadOnlyDictionary<string, int> TextureCounts { get; }

    internal int TotalTextureCount { get; }

    internal IReadOnlyList<ArchiveChoice> Archives { get; }

    internal IReadOnlyDictionary<string, int> AnimationCounts { get; }

    internal IReadOnlyDictionary<ulong, int> AnimationOccurrences { get; }

    internal IReadOnlyDictionary<ulong, AssetEntry> MeshRows { get; }

    internal IReadOnlyDictionary<string, int> MeshCounts { get; }

    internal IReadOnlyDictionary<string, int> SkinCounts { get; }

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

        AssetEntry[] entries = SnapshotEntries(catalog.Entries, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        AssetArchive[] archiveItems = catalog.Archives.ToArray();
        CatalogFailure[] failureItems = catalog.Failures.ToArray();
        AssetClassCount[] classItems = catalog.Classes.ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<AssetEntry> assets = Array.AsReadOnly(entries);
        AssetCatalog snapshot = new(
            Array.AsReadOnly(archiveItems),
            assets,
            Array.AsReadOnly(failureItems),
            Array.AsReadOnly(classItems),
            catalog.FileCount);

        Dictionary<string, HashSet<(ulong Name, long Offset)>> textureKeys =
            new(StringComparer.Ordinal);
        Dictionary<string, int> textureCounts = new(StringComparer.Ordinal);
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            AssetEntry entry = entries[index];
            if (!entry.IsBitmap || entry.Bitmap is null)
            {
                continue;
            }

            if (!textureKeys.TryGetValue(entry.ArchivePath, out HashSet<(ulong, long)>? keys))
            {
                keys = new HashSet<(ulong, long)>();
                textureKeys[entry.ArchivePath] = keys;
            }

            if (keys.Add((entry.NameHash, entry.Row.BodyOffset)))
            {
                textureCounts[entry.ArchivePath] = keys.Count;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        int totalTextureCount = textureCounts.Values.Sum();

        ArchiveChoice[] archiveRows = archiveItems
            .Select(archive => new ArchiveChoice(
                archive.Path,
                textureCounts.GetValueOrDefault(archive.Path)))
            .OrderBy(archive => archive.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ArchiveChoice[] archiveChoices = new ArchiveChoice[archiveRows.Length + 1];
        archiveChoices[0] = new ArchiveChoice("", totalTextureCount);
        archiveRows.CopyTo(archiveChoices, 1);
        IReadOnlyList<ArchiveChoice> archives = Array.AsReadOnly(archiveChoices);
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<string, HashSet<string>> animationKeys =
            new(StringComparer.Ordinal);
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            AssetEntry entry = entries[index];
            if (entry.ClassHash != AssetClass.Animation)
            {
                continue;
            }

            if (!animationKeys.TryGetValue(entry.ArchivePath, out HashSet<string>? keys))
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                animationKeys[entry.ArchivePath] = keys;
            }

            keys.Add($"{entry.Row.BodyOffset}|{entry.NameHash:X16}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<string, int> animationCounts = new ReadOnlyDictionary<string, int>(
            animationKeys.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Count,
                StringComparer.Ordinal));

        Dictionary<ulong, int> animationOccurrences = new();
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            AssetEntry entry = entries[index];
            if (entry.ClassHash != AssetClass.Animation)
            {
                continue;
            }

            animationOccurrences[entry.NameHash] =
                animationOccurrences.GetValueOrDefault(entry.NameHash) + 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<ulong, int> animationOccurrenceCounts =
            new ReadOnlyDictionary<ulong, int>(animationOccurrences);

        Dictionary<string, HashSet<(ulong Name, long Offset)>> meshKeys =
            new(StringComparer.Ordinal);
        Dictionary<ulong, AssetEntry> meshRows = new();
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            AssetEntry entry = entries[index];
            if (entry.ClassHash != AssetClass.Mesh)
            {
                continue;
            }

            if (entry.BodyAvailable)
            {
                meshRows.TryAdd(entry.NameHash, entry);
            }

            if (!meshKeys.TryGetValue(entry.ArchivePath, out HashSet<(ulong, long)>? keys))
            {
                keys = new HashSet<(ulong, long)>();
                meshKeys[entry.ArchivePath] = keys;
            }

            keys.Add((entry.NameHash, entry.Row.BodyOffset));
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<string, int> meshCounts = new ReadOnlyDictionary<string, int>(
            meshKeys.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Count,
                StringComparer.Ordinal));
        IReadOnlyDictionary<ulong, AssetEntry> meshRowSnapshot =
            new ReadOnlyDictionary<ulong, AssetEntry>(meshRows);

        Dictionary<string, HashSet<string>> skinKeys = new(StringComparer.Ordinal);
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            AssetEntry entry = entries[index];
            if (entry.ClassHash != AssetClass.Skin)
            {
                continue;
            }

            if (!skinKeys.TryGetValue(entry.ArchivePath, out HashSet<string>? keys))
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                skinKeys[entry.ArchivePath] = keys;
            }

            keys.Add(BrowserKeys.Skin(entry));
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<string, int> skinCounts = new ReadOnlyDictionary<string, int>(
            skinKeys.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Count,
                StringComparer.Ordinal));

        return new GameSession(
            profile,
            snapshot,
            assets,
            revision,
            new ReadOnlyDictionary<string, int>(textureCounts),
            totalTextureCount,
            archives,
            animationCounts,
            animationOccurrenceCounts,
            meshRowSnapshot,
            meshCounts,
            skinCounts);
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

    private static AssetEntry[] SnapshotEntries(
        IReadOnlyList<AssetEntry> source,
        CancellationToken cancellationToken)
    {
        AssetEntry[] entries = new AssetEntry[source.Count];
        for (int index = 0; index < entries.Length; index++)
        {
            CheckCancellation(cancellationToken, index);
            entries[index] = source[index];
        }

        cancellationToken.ThrowIfCancellationRequested();
        return entries;
    }

    private static void CheckCancellation(CancellationToken cancellationToken, int index)
    {
        if ((index & 4095) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
