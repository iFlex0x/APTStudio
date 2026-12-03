// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class GameSessionTests
{
    [Fact]
    public void CreateComputesDeduplicatedTextureCountsPerArchive()
    {
        using TemporaryGame game = new();
        AssetEntry duplicateFirst = GameSessionTestData.Entry(
            @"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry duplicateSecond = GameSessionTestData.Entry(
            @"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry otherOffset = GameSessionTestData.Entry(
            @"A.DPC", 0x10, 64, AssetClass.Bitmap);
        AssetEntry otherHash = GameSessionTestData.Entry(
            @"A.DPC", 0x20, 32, AssetClass.Bitmap);
        AssetEntry otherArchive = GameSessionTestData.Entry(
            @"B.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry caseVariantDuplicate = GameSessionTestData.Entry(
            @"a.dpc", 0x10, 32, AssetClass.Bitmap);
        AssetEntry caseVariantOtherHash = GameSessionTestData.Entry(
            @"a.dpc", 0x21, 32, AssetClass.Bitmap);
        AssetEntry noBitmapHead = GameSessionTestData.Entry(
            @"A.DPC", 0x30, 32, AssetClass.Bitmap, includeBitmapHeader: false);
        AssetEntry mesh = GameSessionTestData.Entry(
            @"A.DPC", 0x40, 32, AssetClass.Mesh);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [
                duplicateFirst,
                duplicateSecond,
                otherOffset,
                otherHash,
                otherArchive,
                caseVariantDuplicate,
                caseVariantOtherHash,
                noBitmapHead,
                mesh,
            ],
            [
                GameSessionTestData.Archive(@"A.DPC", 6, 4),
                GameSessionTestData.Archive(@"a.dpc", 2, 2),
                GameSessionTestData.Archive(@"B.DPC", 1, 1),
            ]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        // Path-keyed derived counts use exact path identity: a case-only variant is a distinct
        // source, not a merge candidate. Display sorting may still be case-insensitive.
        Assert.Equal(3, session.TextureCounts[@"A.DPC"]);
        Assert.Equal(2, session.TextureCounts[@"a.dpc"]);
        Assert.Equal(1, session.TextureCounts[@"B.DPC"]);
        Assert.Equal(6, session.TotalTextureCount);
        Assert.False(session.TextureCounts.ContainsKey(@"a.DPC"));
        Assert.False(session.TextureCounts.ContainsKey(@"A.dpc"));
        Assert.Equal(
            ["", @"A.DPC", @"a.dpc", @"B.DPC"],
            session.Archives.Select(archive => archive.Path));
        Assert.Equal(3, session.Archives.Single(archive => archive.Path == @"A.DPC").Count);
        Assert.Equal(2, session.Archives.Single(archive => archive.Path == @"a.dpc").Count);
        Assert.Equal(1, session.Archives.Single(archive => archive.Path == @"B.DPC").Count);
        Assert.Equal(6, session.Archives[0].Count);
    }

    [Fact]
    public void CreateOrdersArchivesAndTotals()
    {
        using TemporaryGame game = new();
        string archiveA = @"C:\game\DATAS\A.DPC";
        string archiveB = @"C:\game\DATAS\B.DPC";
        string archiveC = @"C:\game\DATAS\C.DPC";
        string archiveLowerZ = @"C:\game\DATAS\z.dpc";
        AssetEntry a1 = GameSessionTestData.Entry(
            archiveA, 0x10, 32, AssetClass.Bitmap);
        AssetEntry a2 = GameSessionTestData.Entry(
            archiveA, 0x11, 32, AssetClass.Bitmap);
        AssetEntry b1 = GameSessionTestData.Entry(
            archiveB, 0x12, 32, AssetClass.Bitmap);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [a1, a2, b1],
            [
                GameSessionTestData.Archive(archiveC),
                GameSessionTestData.Archive(archiveLowerZ),
                GameSessionTestData.Archive(archiveB),
                GameSessionTestData.Archive(archiveA),
            ]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.Equal(3, session.TotalTextureCount);
        Assert.Equal(
            ["", archiveA, archiveB, archiveC, archiveLowerZ],
            session.Archives.Select(archive => archive.Path));
        Assert.Equal("All archives", session.Archives[0].Name);
        Assert.Equal(3, session.Archives[0].Count);
        Assert.Equal(2, session.Archives.Single(archive => archive.Path == archiveA).Count);
        Assert.Equal(1, session.Archives.Single(archive => archive.Path == archiveB).Count);
        Assert.Equal(0, session.Archives.Single(archive => archive.Path == archiveC).Count);
        Assert.Equal(0, session.Archives.Single(archive => archive.Path == archiveLowerZ).Count);
    }

    [Fact]
    public void CreateGroupsAnimationOccurrencesAndCounts()
    {
        using TemporaryGame game = new();
        const ulong firstHash = 0xAA;
        const ulong secondHash = 0xBB;
        AssetEntry first = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 32, AssetClass.Animation);
        AssetEntry firstDuplicate = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 32, AssetClass.Animation);
        AssetEntry firstOtherOffset = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 64, AssetClass.Animation);
        AssetEntry second = GameSessionTestData.Entry(
            @"A.DPC", secondHash, 32, AssetClass.Animation);
        AssetEntry otherArchive = GameSessionTestData.Entry(
            @"B.DPC", firstHash, 32, AssetClass.Animation);
        AssetEntry caseVariantDuplicate = GameSessionTestData.Entry(
            @"a.dpc", firstHash, 32, AssetClass.Animation);
        AssetEntry caseVariantOtherOffset = GameSessionTestData.Entry(
            @"a.dpc", firstHash, 96, AssetClass.Animation);
        AssetEntry mesh = GameSessionTestData.Entry(
            @"A.DPC", 0xCC, 32, AssetClass.Mesh);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [
                first,
                firstDuplicate,
                firstOtherOffset,
                second,
                otherArchive,
                caseVariantDuplicate,
                caseVariantOtherOffset,
                mesh,
            ],
            [
                GameSessionTestData.Archive(@"A.DPC", 7, 0),
                GameSessionTestData.Archive(@"B.DPC", 1, 0),
            ]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.Equal(3, session.AnimationCounts[@"A.DPC"]);
        Assert.Equal(2, session.AnimationCounts[@"a.dpc"]);
        Assert.Equal(1, session.AnimationCounts[@"B.DPC"]);
        Assert.Equal(6, session.AnimationOccurrences[firstHash]);
        Assert.Equal(1, session.AnimationOccurrences[secondHash]);
        Assert.False(session.AnimationOccurrences.ContainsKey(0xCC));
    }

    [Fact]
    public void CreateKeepsOnlyAvailableMeshRows()
    {
        using TemporaryGame game = new();
        const ulong firstHash = 0xAA;
        const ulong unavailableOnlyHash = 0xBB;
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 32, AssetClass.Mesh, bodyAvailable: false);
        AssetEntry available = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 32, AssetClass.Mesh);
        AssetEntry laterDuplicate = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 32, AssetClass.Mesh);
        AssetEntry otherOffset = GameSessionTestData.Entry(
            @"A.DPC", firstHash, 64, AssetClass.Mesh);
        AssetEntry unavailableOnly = GameSessionTestData.Entry(
            @"A.DPC", unavailableOnlyHash, 32, AssetClass.Mesh, bodyAvailable: false);
        AssetEntry otherArchive = GameSessionTestData.Entry(
            @"B.DPC", 0xCC, 32, AssetClass.Mesh);
        AssetEntry caseVariant = GameSessionTestData.Entry(
            @"a.dpc", firstHash, 32, AssetClass.Mesh);
        AssetEntry caseVariantOther = GameSessionTestData.Entry(
            @"a.dpc", 0xDD, 32, AssetClass.Mesh);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [
                unavailable,
                available,
                laterDuplicate,
                otherOffset,
                unavailableOnly,
                otherArchive,
                caseVariant,
                caseVariantOther,
            ],
            [
                GameSessionTestData.Archive(@"A.DPC", 7, 0),
                GameSessionTestData.Archive(@"B.DPC", 1, 0),
            ]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.Same(available, session.MeshRows[firstHash]);
        Assert.False(session.MeshRows.ContainsKey(unavailableOnlyHash));
        Assert.Equal(3, session.MeshCounts[@"A.DPC"]);
        Assert.Equal(2, session.MeshCounts[@"a.dpc"]);
        Assert.Equal(1, session.MeshCounts[@"B.DPC"]);
    }

    [Fact]
    public void CreateCountsSkinsByExactArchivePath()
    {
        using TemporaryGame game = new();
        AssetEntry first = GameSessionTestData.Entry(@"A.DPC", 0xAA, 32, AssetClass.Skin);
        AssetEntry duplicate = GameSessionTestData.Entry(@"A.DPC", 0xAA, 32, AssetClass.Skin);
        AssetEntry otherOffset = GameSessionTestData.Entry(
            @"A.DPC", 0xAA, 64, AssetClass.Skin);
        AssetEntry otherHash = GameSessionTestData.Entry(@"A.DPC", 0xCC, 32, AssetClass.Skin);
        AssetEntry lowerCaseArchive = GameSessionTestData.Entry(
            @"a.dpc", 0xAA, 32, AssetClass.Skin);
        AssetEntry otherArchive = GameSessionTestData.Entry(@"B.DPC", 0xAA, 32, AssetClass.Skin);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [first, duplicate, otherOffset, otherHash, lowerCaseArchive, otherArchive],
            [
                GameSessionTestData.Archive(@"A.DPC", 5, 0),
                GameSessionTestData.Archive(@"B.DPC", 1, 0),
            ]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.Equal(3, session.SkinCounts[@"A.DPC"]);
        Assert.Equal(1, session.SkinCounts[@"a.dpc"]);
        Assert.Equal(1, session.SkinCounts[@"B.DPC"]);
    }

    [Fact]
    public void CreateExposesReadOnlySnapshotsAndRevision()
    {
        using TemporaryGame game = new();
        AssetEntry bitmap = GameSessionTestData.Entry(@"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry mesh = GameSessionTestData.Entry(@"A.DPC", 0x20, 32, AssetClass.Mesh);
        List<AssetEntry> entries = [bitmap, mesh];
        List<AssetArchive> archives = [GameSessionTestData.Archive(@"A.DPC", 2, 1)];
        List<CatalogFailure> failures = [new(@"bad.dpc", "bad")];
        List<AssetClassCount> classes = [new(AssetClass.Bitmap, "Bitmap_Z", 1)];
        AssetCatalog catalog = GameSessionTestData.Catalog(
            entries, archives, failures, classes, fileCount: 3);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog, 7);

        entries.Clear();
        archives.Clear();
        failures.Clear();
        classes.Clear();

        Assert.Equal(7, session.Revision);
        Assert.Equal(2, session.Assets.Count);
        Assert.Equal(3, session.Catalog.FileCount);
        Assert.Single(session.Catalog.Archives);
        Assert.Single(session.Catalog.Failures);
        Assert.Single(session.Catalog.Classes);
        Assert.Throws<NotSupportedException>(
            () => ((IList<AssetEntry>)session.Assets).Add(bitmap));
        Assert.Throws<NotSupportedException>(
            () => ((IList<AssetEntry>)session.Catalog.Entries).Add(bitmap));
        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<string, int>)session.TextureCounts).Add(@"X.DPC", 1));
        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<ulong, int>)session.AnimationOccurrences).Add(1, 1));
        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<ulong, AssetEntry>)session.MeshRows).Add(1, bitmap));
        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<string, int>)session.MeshCounts).Add(@"X.DPC", 1));
        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<string, int>)session.SkinCounts).Add(@"X.DPC", 1));
    }

    [Fact]
    public void CreateSnapshotsResistCallerMutation()
    {
        using TemporaryGame game = new();
        AssetEntry bitmap = GameSessionTestData.Entry(@"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry animationA = GameSessionTestData.Entry(
            @"A.DPC", 0xAA, 32, AssetClass.Animation);
        AssetEntry animationB = GameSessionTestData.Entry(
            @"A.DPC", 0xBB, 32, AssetClass.Animation);
        AssetEntry mesh = GameSessionTestData.Entry(@"A.DPC", 0xCC, 32, AssetClass.Mesh);
        AssetEntry skin = GameSessionTestData.Entry(@"A.DPC", 0xDD, 32, AssetClass.Skin);
        List<AssetEntry> entries = [bitmap, animationA, animationB, mesh, skin];
        List<AssetArchive> archives =
        [
            GameSessionTestData.Archive(@"A.DPC", 5, 1),
            GameSessionTestData.Archive(@"B.DPC"),
        ];
        List<CatalogFailure> failures = [new(@"bad.dpc", "bad")];
        List<AssetClassCount> classes = [new(AssetClass.Bitmap, "Bitmap_Z", 1)];
        AssetCatalog catalog = GameSessionTestData.Catalog(
            entries, archives, failures, classes, fileCount: 5);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        entries.Clear();
        archives.Clear();
        failures.Clear();
        classes.Clear();

        Assert.Equal(3, session.Archives.Count);
        Assert.Equal(["", @"A.DPC", @"B.DPC"], session.Archives.Select(archive => archive.Path));
        Assert.Equal(1, session.TextureCounts[@"A.DPC"]);
        Assert.Equal(2, session.AnimationCounts[@"A.DPC"]);
        Assert.Equal(1, session.AnimationOccurrences[0xAA]);
        Assert.Equal(1, session.AnimationOccurrences[0xBB]);
        Assert.Equal(1, session.MeshCounts[@"A.DPC"]);
        Assert.Equal(1, session.SkinCounts[@"A.DPC"]);
        Assert.Throws<NotSupportedException>(
            () => ((IList<AssetEntry>)session.Assets)[0] = bitmap);
        Assert.Throws<NotSupportedException>(
            () => ((IList<AssetEntry>)session.Catalog.Entries)[0] = bitmap);
        Assert.Throws<NotSupportedException>(
            () => ((IList<ArchiveChoice>)session.Archives).Add(
                new ArchiveChoice(@"X.DPC", 0)));
        Assert.Throws<NotSupportedException>(
            () => ((IList<ArchiveChoice>)session.Archives)[0] =
                new ArchiveChoice(@"X.DPC", 0));
    }

    [Fact]
    public void CreateRebuildsCatalogFromSnapshots()
    {
        using TemporaryGame game = new();
        AssetEntry bitmap = GameSessionTestData.Entry(@"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetArchive[] archives =
        [
            GameSessionTestData.Archive(@"A.DPC", 1, 1),
            GameSessionTestData.Archive(@"B.DPC", 0, 0),
        ];
        CatalogFailure[] failures = [new(@"bad.dpc", "bad")];
        AssetClassCount[] classes = [new(AssetClass.Bitmap, "Bitmap_Z", 1)];
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [bitmap], archives, failures, classes, fileCount: 9);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.NotSame(catalog, session.Catalog);
        Assert.NotSame(catalog.Entries, session.Catalog.Entries);
        Assert.NotSame(catalog.Archives, session.Catalog.Archives);
        Assert.NotSame(catalog.Failures, session.Catalog.Failures);
        Assert.NotSame(catalog.Classes, session.Catalog.Classes);
        Assert.Equal(9, session.Catalog.FileCount);
        Assert.Equal(catalog.Entries, session.Catalog.Entries);
        Assert.Equal(catalog.Archives, session.Catalog.Archives);
        Assert.Equal(catalog.Failures, session.Catalog.Failures);
        Assert.Equal(catalog.Classes, session.Catalog.Classes);
    }

    [Fact]
    public void CreateKeepsExactProfileReference()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);

        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        Assert.Same(game.Profile, session.Profile);
    }

    [Fact]
    public void CreateValidatesArgumentsAndRevision()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);

        Assert.Throws<ArgumentNullException>(
            () => GameSession.Create(null!, catalog, 1, CancellationToken.None));
        Assert.Throws<ArgumentNullException>(
            () => GameSession.Create(game.Profile, null!, 1, CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => GameSession.Create(game.Profile, catalog, 0, CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => GameSession.Create(game.Profile, catalog, -1, CancellationToken.None));
    }

    [Fact]
    public void CreateStopsOnPreCancelledToken()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        using CancellationTokenSource source = new();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => GameSession.Create(game.Profile, catalog, 1, source.Token));
    }

    [Fact]
    public void CreateStopsDuringSnapshotWhenTheListCancels()
    {
        using TemporaryGame game = new();
        using CancellationTokenSource source = new();
        const int total = 100_000;
        List<AssetEntry> entries = Enumerable.Range(0, total)
            .Select(index => GameSessionTestData.Entry(
                @"A.DPC",
                (ulong)(index + 1),
                (uint)(32 * ((index % 1000) + 1)),
                AssetClass.Mesh))
            .ToList();
        CancellingEntryList entriesList = new(entries, source, cancelAfterAccesses: 10);
        AssetCatalog catalog = GameSessionTestData.BorrowedCatalog(
            entriesList,
            archives: [GameSessionTestData.Archive(@"A.DPC", total, 0)],
            classes: [new AssetClassCount(AssetClass.Mesh, "Mesh_Z", total)],
            fileCount: total);
        entriesList.Arm();

        Assert.Throws<OperationCanceledException>(
            () => GameSession.Create(game.Profile, catalog, 1, source.Token));
        Assert.InRange(entriesList.Accesses, 10, 4096);
        Assert.True(entriesList.Accesses < total / 2);
    }

    [Fact]
    public void CreatePreCancelledTokenDoesNotReadBorrowedEntries()
    {
        using TemporaryGame game = new();
        using CancellationTokenSource source = new();
        List<AssetEntry> entries = Enumerable.Range(0, 32)
            .Select(index => GameSessionTestData.Entry(
                @"A.DPC", (ulong)(index + 1), (uint)(32 * (index + 1)), AssetClass.Mesh))
            .ToList();
        CancellingEntryList entriesList = new(entries, source, cancelAfterAccesses: 1);
        AssetCatalog catalog = GameSessionTestData.BorrowedCatalog(
            entriesList,
            archives: [GameSessionTestData.Archive(@"A.DPC", entries.Count, 0)],
            classes: [new AssetClassCount(AssetClass.Mesh, "Mesh_Z", entries.Count)],
            fileCount: entries.Count);
        source.Cancel();
        entriesList.Arm();

        Assert.Throws<OperationCanceledException>(
            () => GameSession.Create(game.Profile, catalog, 1, source.Token));
        Assert.Equal(0, entriesList.Accesses);
    }

    [Fact]
    public void LeaseKeepsTheSessionTokenUsableAfterDispose()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);
        Assert.True(session.TryAcquireLease(out GameSessionLease? lease));
        GameSessionLease held = lease
            ?? throw new InvalidOperationException("The lease was not acquired.");
        Assert.Same(session, held.Session);

        session.Dispose();

        Assert.True(held.Token.IsCancellationRequested);
        Assert.True(held.Token.WaitHandle.WaitOne(0));
        int callbacks = 0;
        using (CancellationTokenRegistration registration =
            held.Token.Register(() => callbacks++))
        {
            Assert.Equal(1, callbacks);
        }

        Assert.False(session.TryAcquireLease(out GameSessionLease? rejected));
        Assert.Null(rejected);

        held.Dispose();
        held.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
        Assert.False(session.TryAcquireLease(out _));
    }

    [Fact]
    public void CommitAuthorityRefusesAfterDispose()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        session.Dispose();

        Assert.False(session.TryBeginCommit(out GameSessionCommit? commit));
        Assert.Null(commit);
    }

    [Fact]
    public async Task DisposeWaitsForAnActiveCommitPermit()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);
        Assert.True(session.TryBeginCommit(out GameSessionCommit? acquired));
        GameSessionCommit commit = acquired
            ?? throw new InvalidOperationException("The commit permit was not acquired.");
        Assert.Same(session, commit.Session);

        using ManualResetEventSlim disposing = new(false);
        Task dispose = Task.Run(() =>
        {
            disposing.Set();
            session.Dispose();
        });
        Assert.True(disposing.Wait(TimeSpan.FromSeconds(10)), "the dispose task did not start");
        Assert.True(
            SpinWait.SpinUntil(() => session.IsDisposed, TimeSpan.FromSeconds(10)),
            "dispose did not publish its disposed state");

        // Dispose cannot return while this permit is active, so the assertion is causal,
        // not a timing guess.
        Assert.False(dispose.IsCompleted, "Dispose returned with an active commit permit");
        Assert.False(session.TryBeginCommit(out GameSessionCommit? refused));
        Assert.Null(refused);

        commit.Dispose();
        commit.Dispose();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task DisposeWaitsForEveryActiveCommitPermit()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);
        Assert.True(session.TryBeginCommit(out GameSessionCommit? firstAcquired));
        Assert.True(session.TryBeginCommit(out GameSessionCommit? secondAcquired));
        GameSessionCommit first = firstAcquired
            ?? throw new InvalidOperationException("The first permit was not acquired.");
        GameSessionCommit second = secondAcquired
            ?? throw new InvalidOperationException("The second permit was not acquired.");

        Task dispose = Task.Run(session.Dispose);
        Assert.True(
            SpinWait.SpinUntil(() => session.IsDisposed, TimeSpan.FromSeconds(10)),
            "dispose did not publish its disposed state");

        first.Dispose();
        Assert.False(dispose.IsCompleted, "Dispose returned with one permit still active");
        second.Dispose();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);

        session.Dispose();
        session.Dispose();

        Assert.True(session.IsDisposed);
    }

    [Fact]
    public void DisposeReleasesLifetimeWhenACancellationCallbackThrows()
    {
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);
        int callbacks = 0;
        using CancellationTokenRegistration registration = session.Token.Register(() =>
        {
            Interlocked.Increment(ref callbacks);
            throw new InvalidOperationException("callback failed");
        });

        Assert.Throws<AggregateException>(() => session.Dispose());

        Assert.Equal(1, callbacks);
        Assert.True(session.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
        session.Dispose();
        Assert.Equal(1, callbacks);
    }

    private sealed class CancellingEntryList : IReadOnlyList<AssetEntry>
    {
        private readonly IReadOnlyList<AssetEntry> _entries;
        private readonly CancellationTokenSource _source;
        private readonly int _cancelAfterAccesses;
        private int _armed;
        private int _accesses;

        public CancellingEntryList(
            IReadOnlyList<AssetEntry> entries,
            CancellationTokenSource source,
            int cancelAfterAccesses)
        {
            _entries = entries;
            _source = source;
            _cancelAfterAccesses = cancelAfterAccesses;
        }

        public int Accesses => Volatile.Read(ref _accesses);

        public AssetEntry this[int index]
        {
            get
            {
                Touch();
                return _entries[index];
            }
        }

        public int Count => _entries.Count;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public IEnumerator<AssetEntry> GetEnumerator()
        {
            foreach (AssetEntry entry in _entries)
            {
                Touch();
                yield return entry;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private void Touch()
        {
            if (Volatile.Read(ref _armed) == 0)
            {
                return;
            }

            if (Interlocked.Increment(ref _accesses) == _cancelAfterAccesses)
            {
                _source.Cancel();
            }
        }
    }
}
