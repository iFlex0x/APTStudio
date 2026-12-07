// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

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
    private const int DiagnosticLimit = CacheLimit;
    private readonly ThumbnailWorker<string, Job> _worker;
    private readonly Func<AssetEntry, ThumbnailKind, MeshBodyResolver, Action<string>, Bitmap?> _render;
    private readonly SynchronizationContext _sync;
    private readonly object _diagnosticGate = new();
    private readonly Dictionary<string, DiagnosticEntry> _diagnostics =
        new(StringComparer.Ordinal);
    private readonly LinkedList<string> _diagnosticOrder = new();
    private MeshBodyResolver _catalog = MeshBodyResolver.Empty;

    public ModelThumbnailCache()
        : this(
            static (entry, kind, catalog, diagnostic) =>
                RenderDefault(entry, kind, catalog, diagnostic),
            create: null)
    {
    }

    internal ModelThumbnailCache(
        Func<AssetEntry, ThumbnailKind, MeshBodyResolver, Bitmap?> render,
        Func<int, int, Bitmap>? create = null)
        : this(
            (entry, kind, catalog, _) => render(entry, kind, catalog),
            create)
    {
    }

    internal ModelThumbnailCache(
        Func<AssetEntry, ThumbnailKind, MeshBodyResolver, Action<string>, Bitmap?> render,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _sync = SynchronizationContext.Current
            ?? throw new InvalidOperationException(
                "Model thumbnail caches must be created on the UI thread with a synchronization context.");
        _worker = new ThumbnailWorker<string, Job>(
            new ThumbnailWorkerLimits(
                CacheLimit,
                MaxVisibleJobs,
                MaxVisibleJobs,
                FailureLimit,
                FailureSuppressionThreshold),
            job => job.Key,
            job => RenderJob(job),
            () => CreatePlaceholder(create),
            "Model",
            completionObserver: StoreDiagnostics);
        _worker.BatchPublished += (_, _) => ThumbnailReady?.Invoke(this, EventArgs.Empty);
        _worker.Faulted += (_, fault) => Faulted?.Invoke(this, fault);
        _worker.Recovered += (_, _) => Recovered?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ThumbnailReady;

    /// <summary>
    /// Raised on the owner thread after an accepted render records non-empty
    /// diagnostics, including a failed render that publishes no bitmap.
    /// </summary>
    public event EventHandler? DiagnosticsChanged;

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

    public void SetCatalog(MeshBodyResolver meshBodies)
    {
        ArgumentNullException.ThrowIfNull(meshBodies);
        // Reset validates owner/disposal before any local state changes. The next SetVisible
        // captures the new catalogue after this method returns, and jobs already queued keep the
        // snapshot they were built with.
        _worker.Reset();
        ClearDiagnostics();
        _catalog = meshBodies;
    }

    /// <summary>
    /// Diagnostics recorded by the last accepted render attempt for this exact
    /// row. A rendered bitmap and a current-generation read failure both report
    /// here; a completion rejected by the worker generation does not.
    /// </summary>
    public IReadOnlyList<string> GetDiagnostics(AssetEntry entry, ThumbnailKind kind)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_diagnosticGate)
        {
            return _diagnostics.TryGetValue(Key(kind, entry), out DiagnosticEntry? diagnostics)
                ? diagnostics.Messages
                : Array.Empty<string>();
        }
    }

    internal int DiagnosticLimitForTest => DiagnosticLimit;

    internal int DiagnosticsCountForTest
    {
        get
        {
            lock (_diagnosticGate)
            {
                return _diagnostics.Count;
            }
        }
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
        MeshBodyResolver catalog = _catalog;
        List<Job> jobs = new(entries.Count);
        foreach (AssetEntry entry in entries)
        {
            if (!entry.BodyAvailable)
            {
                continue;
            }

            jobs.Add(new Job(Key(kind, entry), entry, kind, catalog));
        }

        return _worker.SetVisible(jobs);
    }

    public void ClearVisible() => _worker.ClearVisible();

    /// <summary>
    /// Cancels and releases published/completed bitmaps. A producer already
    /// blocked in a non-cooperative decode may outlive this call; cleanup of
    /// the cancellation source, signal and any late bitmap is transferred to
    /// the worker, and process exit is the final fallback. This is not a
    /// successful shutdown claim.
    /// </summary>
    public void Dispose() => _worker.Dispose();

    internal bool TryRecover() => _worker.TryRecover();

    internal void ReconcileStatus() => _worker.ReconcileStatus();

    private Bitmap? RenderJob(Job job)
    {
        return _render(job.Entry, job.Kind, job.Catalog, job.Diagnostics.Add);
    }

    internal static Bitmap? RenderDefault(
        AssetEntry entry,
        ThumbnailKind kind,
        MeshBodyResolver catalog) =>
        RenderDefault(entry, kind, catalog, diagnostic: null);

    internal static Bitmap? RenderDefault(
        AssetEntry entry,
        ThumbnailKind kind,
        MeshBodyResolver catalog,
        Action<string>? diagnostic)
    {
        if (!entry.BodyAvailable)
        {
            diagnostic?.Invoke(
                $"asset 0x{entry.NameHash:X16} has no readable body: "
                + $"{entry.BodyError ?? "the body is unavailable."}");
            return null;
        }

        if (kind == ThumbnailKind.Mesh)
        {
            try
            {
                ModelSource.RequireCurrent(entry);
                Bitmap? rendered = MeshThumbnailRenderer.Render(
                    MeshBodyLoader.ReadThumbnailGeometry(entry));
                if (rendered is not null)
                {
                    try
                    {
                        // A replacement during the render must not publish bytes under the
                        // catalog key that still names the old occurrence.
                        ModelSource.RequireCurrent(entry);
                    }
                    catch
                    {
                        rendered.Dispose();
                        throw;
                    }
                }

                return rendered;
            }
            catch (Exception ex) when (IsThumbnailReadError(ex))
            {
                diagnostic?.Invoke(ex.Message);
                return null;
            }
        }

        SkinMeshResolver resolver = new(catalog);
        try
        {
            ModelSource.RequireCurrent(entry);
            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            SkinData skin = SkinDecoder.Read(
                stream,
                entry.BodyArchivePath,
                entry.Row,
                resolver.VertexCount,
                default,
                meshShape: resolver.ResolveShape);
            MeshGeometry?[] parts = new MeshGeometry?[skin.Parts.Length];
            for (int index = 0; index < parts.Length; index++)
            {
                parts[index] = resolver.Resolve(skin.Parts[index].MeshHash);
            }

            foreach (string message in resolver.Diagnostics)
            {
                diagnostic?.Invoke(message);
            }

            Bitmap? rendered = SkinPartRenderer.RenderThumbnail(parts);
            if (rendered is not null)
            {
                try
                {
                    ModelSource.RequireCurrent(entry);
                }
                catch
                {
                    rendered.Dispose();
                    throw;
                }
            }

            return rendered;
        }
        catch (Exception ex) when (IsThumbnailReadError(ex))
        {
            foreach (string message in resolver.Diagnostics)
            {
                diagnostic?.Invoke(message);
            }

            if (!resolver.Diagnostics.Contains(ex.Message, StringComparer.Ordinal))
            {
                diagnostic?.Invoke(ex.Message);
            }

            return null;
        }
    }

    private void StoreDiagnostics(Job job)
    {
        if (job.Diagnostics.Count == 0)
        {
            RemoveDiagnostics(job.Key);
            return;
        }

        string[] messages = job.Diagnostics.ToArray();
        lock (_diagnosticGate)
        {
            if (_diagnostics.TryGetValue(job.Key, out DiagnosticEntry? existing))
            {
                _diagnostics[job.Key] = existing with { Messages = messages };
            }
            else
            {
                while (_diagnostics.Count >= DiagnosticLimit
                    && _diagnosticOrder.First is { } oldest)
                {
                    _diagnosticOrder.RemoveFirst();
                    _diagnostics.Remove(oldest.Value);
                }

                LinkedListNode<string> node = _diagnosticOrder.AddLast(job.Key);
                _diagnostics[job.Key] = new DiagnosticEntry(messages, node);
            }
        }

        PostDiagnosticsChanged();
    }

    private void PostDiagnosticsChanged()
    {
        try
        {
            _sync.Post(_ => DiagnosticsChanged?.Invoke(this, EventArgs.Empty), null);
        }
        catch (Exception error) when (error is InvalidOperationException
            or ObjectDisposedException)
        {
            // The UI context can reject work while the process is shutting down.
        }
    }

    private void RemoveDiagnostics(string key)
    {
        bool removed;
        lock (_diagnosticGate)
        {
            removed = _diagnostics.Remove(key, out DiagnosticEntry? existing);
            if (removed)
            {
                _diagnosticOrder.Remove(existing!.Node);
            }
        }

        if (removed)
        {
            PostDiagnosticsChanged();
        }
    }

    private void ClearDiagnostics()
    {
        bool hadDiagnostics;
        lock (_diagnosticGate)
        {
            hadDiagnostics = _diagnostics.Count > 0;
            _diagnostics.Clear();
            _diagnosticOrder.Clear();
        }

        if (hadDiagnostics)
        {
            PostDiagnosticsChanged();
        }
    }

    private static bool IsThumbnailReadError(Exception error) =>
        error is InvalidDataException
            or NotSupportedException
            or IOException
            or UnauthorizedAccessException
            or AmbiguousBodyException;

    private static string Key(ThumbnailKind kind, AssetEntry entry) =>
        kind == ThumbnailKind.Skin
            ? $"skin|{BrowserKeys.Skin(entry)}"
            : $"mesh|{BrowserKeys.Mesh(entry)}";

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

    private sealed record DiagnosticEntry(
        IReadOnlyList<string> Messages,
        LinkedListNode<string> Node);

    private sealed record Job(
        string Key,
        AssetEntry Entry,
        ThumbnailKind Kind,
        MeshBodyResolver Catalog)
    {
        public List<string> Diagnostics { get; } = [];
    }
}
