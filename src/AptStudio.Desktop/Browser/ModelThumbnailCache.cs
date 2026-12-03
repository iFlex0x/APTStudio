// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

internal enum ThumbnailKind
{
    Mesh,
    Skin,
}

internal sealed class ModelThumbnailCache : IDisposable
{
    private const int CacheLimit = 256;
    // See ThumbnailCache.MaxVisibleJobs: this bounds bitmaps to roughly 1.2 MiB at 34x34 while
    // leaving room for the rows a 2160 px client can show.
    private const int MaxVisibleJobs = 256;
    private const int FailureLimit = 2048;
    private const int FailureSuppressionThreshold = 2;
    private static readonly IReadOnlyDictionary<ulong, AssetEntry> EmptyCatalog =
        new Dictionary<ulong, AssetEntry>();
    private readonly ThumbnailWorker<string, Job> _worker;
    private IReadOnlyDictionary<ulong, AssetEntry> _catalog = EmptyCatalog;

    public ModelThumbnailCache()
        : this(RenderDefault)
    {
    }

    internal ModelThumbnailCache(
        Func<AssetEntry, ThumbnailKind, IReadOnlyDictionary<ulong, AssetEntry>, Bitmap?> render,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(render);
        _worker = new ThumbnailWorker<string, Job>(
            new ThumbnailWorkerLimits(
                CacheLimit,
                MaxVisibleJobs,
                MaxVisibleJobs,
                FailureLimit,
                FailureSuppressionThreshold),
            job => job.Key,
            job => RenderJob(render, job),
            () => CreatePlaceholder(create),
            "Model",
            BrowserTiming.Write);
        _worker.BatchPublished += (_, _) => ThumbnailReady?.Invoke(this, EventArgs.Empty);
        _worker.Faulted += (_, fault) => Faulted?.Invoke(this, fault);
        _worker.Recovered += (_, _) => Recovered?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ThumbnailReady;

    /// <summary>
    /// Raised on the owner thread after an unexpected worker fault. The message is safe for status
    /// display; <see cref="WorkerFault"/> keeps the diagnostic exception.
    /// </summary>
    public event EventHandler<ThumbnailFault>? Faulted;

    /// <summary>Raised on the owner thread after a successful recovery.</summary>
    public event EventHandler? Recovered;

    /// <summary>
    /// Cache-owned bitmaps. Callers may draw the returned reference but must not dispose it.
    /// </summary>
    public Bitmap Placeholder => _worker.Placeholder;

    internal Task WorkerCompletion => _worker.WorkerCompletion;

    internal Exception? WorkerFault => _worker.Fault?.BaseException;

    internal ThumbnailFault? Fault => _worker.Fault;

    internal bool IsIdle => _worker.IsIdle;

    internal int VisibleCountForTest => _worker.VisibleCountForTest;

    internal int CompletedCountForTest => _worker.CompletedCountForTest;

    internal int PendingCountForTest => _worker.PendingCountForTest;

    internal int FailureCountForTest => _worker.FailureCountForTest;

    internal int WakeCreditCountForTest => _worker.WakeCreditCountForTest;

    internal bool DrainPostedForTest => _worker.DrainPostedForTest;

    internal Action<Bitmap>? ImageDisposedForTest
    {
        get => _worker.ImageDisposedForTest;
        set => _worker.ImageDisposedForTest = value;
    }

    /// <summary>
    /// Returns a borrowed cache or placeholder reference that stays valid until the next owner-thread
    /// drain, eviction, catalogue replacement or dispose. Callers must not dispose it.
    /// </summary>
    public Bitmap GetCached(AssetEntry entry, ThumbnailKind kind)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _worker.TryGetPublished(Key(kind, entry), out Bitmap? image)
            ? image
            : _worker.Placeholder;
    }

    public void SetCatalog(IReadOnlyDictionary<ulong, AssetEntry> meshRows)
    {
        ArgumentNullException.ThrowIfNull(meshRows);
        // Reset validates owner/disposal before any local state changes. The next SetVisible
        // captures the new catalogue after this method returns, and jobs already queued keep the
        // snapshot they were built with.
        _worker.Reset();
        _catalog = meshRows;
    }

    /// <summary>
    /// Replaces the visible request set. Each job captures the catalogue snapshot that was current
    /// on the owner thread when the rows were requested, so a producer that starts after a catalogue
    /// replacement still renders against the rows its key belongs to and is then rejected by the
    /// content-generation check. Duplicate keys and keys that are already published, in flight or
    /// known to fail are skipped. Rows whose catalogue body is unavailable never reach the worker.
    /// Only the first <see cref="MaxVisibleJobs"/> distinct rows are considered.
    /// </summary>
    /// <returns>The number of jobs queued for a producer run.</returns>
    public int SetVisible(IReadOnlyList<AssetEntry> entries, ThumbnailKind kind)
    {
        ArgumentNullException.ThrowIfNull(entries);
        IReadOnlyDictionary<ulong, AssetEntry> catalog = _catalog;
        List<Job> jobs = new(entries.Count);
        foreach (AssetEntry entry in entries)
        {
            if (!entry.BodyAvailable)
            {
                continue;
            }

            jobs.Add(new Job(Key(kind, entry), entry, kind, catalog));
        }

        int queued = _worker.SetVisible(jobs);
        BrowserTiming.Write($"{KindName(kind)} thumb queue {queued}");
        return queued;
    }

    public void ClearVisible() => _worker.ClearVisible();

    /// <summary>
    /// Returns before a worker blocked in render exits. Cleanup of the cancellation source, signal
    /// and any late bitmap is transferred to the worker when it has not completed; process exit is
    /// the final fallback. This is not a successful shutdown claim.
    /// </summary>
    public void Dispose() => _worker.Dispose();

    internal bool TryRecover() => _worker.TryRecover();

    internal void ReconcileStatus() => _worker.ReconcileStatus();

    private static Bitmap? RenderJob(
        Func<AssetEntry, ThumbnailKind, IReadOnlyDictionary<ulong, AssetEntry>, Bitmap?> render,
        Job job)
    {
        Stopwatch watch = Stopwatch.StartNew();
        Bitmap? image = render(job.Entry, job.Kind, job.Catalog);
        watch.Stop();
        if (image is not null)
        {
            BrowserTiming.Write(
                $"{KindName(job.Kind)} thumb " +
                $"{Path.GetFileName(job.Entry.ArchivePath)} " +
                $"{job.Entry.NameHash:X16} {watch.ElapsedMilliseconds}ms");
        }

        return image;
    }

    private static Bitmap? RenderDefault(
        AssetEntry entry,
        ThumbnailKind kind,
        IReadOnlyDictionary<ulong, AssetEntry> catalog)
    {
        if (!entry.BodyAvailable)
        {
            return null;
        }

        if (kind == ThumbnailKind.Mesh)
        {
            return MeshThumbnailRenderer.Render(MeshBodyLoader.Read(entry));
        }

        SkinMeshResolver resolver = new(catalog);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        SkinData skin = SkinDecoder.Read(
            stream, entry.BodyArchivePath, entry.Row, resolver.VertexCount);
        MeshGeometry?[] parts = new MeshGeometry?[skin.Parts.Length];
        for (int index = 0; index < parts.Length; index++)
        {
            parts[index] = resolver.Resolve(skin.Parts[index].MeshHash);
        }

        return SkinPartRenderer.RenderThumbnail(parts);
    }

    private static string Key(ThumbnailKind kind, AssetEntry entry) =>
        kind == ThumbnailKind.Skin
            ? $"skin|{BrowserKeys.Skin(entry)}"
            : $"mesh|{BrowserKeys.Mesh(entry)}";

    private static string KindName(ThumbnailKind kind) =>
        kind == ThumbnailKind.Skin ? "skin" : "mesh";

    // Tests inject a bitmap factory to reach the construction-cleanup path; production passes null.
    private static Bitmap CreatePlaceholder(Func<int, int, Bitmap>? create)
    {
        return BitmapSurface.Create(
            BrowserVisual.ThumbnailSize,
            BrowserVisual.ThumbnailSize,
            bitmap =>
            {
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Theme.Surface);
            },
            create);
    }

    private sealed record Job(
        string Key,
        AssetEntry Entry,
        ThumbnailKind Kind,
        IReadOnlyDictionary<ulong, AssetEntry> Catalog);
}
