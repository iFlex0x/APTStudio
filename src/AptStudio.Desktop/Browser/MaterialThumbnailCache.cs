// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Materials;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Lazy material thumbnails. Only rows currently in the viewport are queued;
/// the producer reads one material body, resolves its preferred texture and
/// decodes one bounded thumbnail. A material whose texture is ambiguous or
/// unavailable publishes no bitmap so the placeholder preserves that state.
/// </summary>
internal sealed class MaterialThumbnailCache : IDisposable
{
    private const int ThumbnailSize = 32;
    private const int CacheLimit = 256;
    private const int MaxVisibleJobs = 256;
    private const int FailureLimit = 2048;
    private const int FailureSuppressionThreshold = 2;
    private const int DiagnosticLimit = CacheLimit;
    private readonly ThumbnailWorker<MaterialThumbnailKey, Job> _worker;
    private readonly Func<MaterialEntry, Action<string>, Bitmap?> _render;
    private readonly SynchronizationContext _sync;
    private readonly object _diagnosticGate = new();
    private readonly Dictionary<MaterialThumbnailKey, DiagnosticEntry> _diagnostics = new();
    private readonly LinkedList<MaterialThumbnailKey> _diagnosticOrder = new();

    internal MaterialThumbnailCache(Func<MaterialEntry, Action<string>, Bitmap?> render)
        : this(render, create: null)
    {
    }

    internal MaterialThumbnailCache(
        Func<MaterialEntry, Action<string>, Bitmap?> render,
        Func<int, int, Bitmap>? create)
    {
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _sync = SynchronizationContext.Current
            ?? throw new InvalidOperationException(
                "Material thumbnail caches must be created on the UI thread with a synchronization context.");
        _worker = new ThumbnailWorker<MaterialThumbnailKey, Job>(
            new ThumbnailWorkerLimits(
                CacheLimit,
                MaxVisibleJobs,
                MaxVisibleJobs,
                FailureLimit,
                FailureSuppressionThreshold),
            job => job.Key,
            RenderJob,
            () => CreatePlaceholder(create),
            "Material",
            StoreDiagnostics);
        _worker.BatchPublished += (_, _) => ThumbnailReady?.Invoke(this, EventArgs.Empty);
        _worker.Faulted += (_, fault) => Faulted?.Invoke(this, fault);
        _worker.Recovered += (_, _) => Recovered?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ThumbnailReady;

    public event EventHandler? DiagnosticsChanged;

    public event EventHandler<ThumbnailFault>? Faulted;

    public event EventHandler? Recovered;

    public Bitmap Placeholder => _worker.Placeholder;

    internal Task WorkerCompletion => _worker.WorkerCompletion;

    internal Exception? WorkerFault => _worker.Fault?.BaseException;

    internal ThumbnailFault? Fault => _worker.Fault;

    internal bool IsIdle => _worker.IsIdle;

    internal bool IsDisposedForTest => _worker.IsDisposedForTest;

    internal int ClearVisibleCountForTest { get; private set; }

    internal int VisibleCountForTest => _worker.VisibleCountForTest;

    internal int CompletedCountForTest => _worker.CompletedCountForTest;

    internal int PendingCountForTest => _worker.PendingCountForTest;

    internal int FailureCountForTest => _worker.FailureCountForTest;

    internal bool DrainPostedForTest => _worker.DrainPostedForTest;

    internal IReadOnlyList<MaterialEntry> VisibleSourcesForTest =>
        _worker.VisibleSourcesForTest.Select(job => job.Entry).ToArray();

    internal Action<Bitmap>? ImageDisposedForTest
    {
        get => _worker.ImageDisposedForTest;
        set => _worker.ImageDisposedForTest = value;
    }

    public Bitmap GetCached(MaterialEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _worker.TryGetPublished(Key(entry), out Bitmap? image)
            ? image
            : _worker.Placeholder;
    }

    public IReadOnlyList<string> GetDiagnostics(MaterialEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_diagnosticGate)
        {
            return _diagnostics.TryGetValue(Key(entry), out DiagnosticEntry? diagnostics)
                ? diagnostics.Messages
                : Array.Empty<string>();
        }
    }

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

    public int SetVisible(IReadOnlyList<MaterialEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        List<Job> jobs = new(entries.Count);
        foreach (MaterialEntry entry in entries)
        {
            jobs.Add(new Job(Key(entry), entry));
        }

        return _worker.SetVisible(jobs);
    }

    public void ClearVisible()
    {
        ClearVisibleCountForTest++;
        _worker.ClearVisible();
    }

    public void Reset()
    {
        _worker.Reset();
        ClearDiagnostics();
    }

    public void Dispose() => _worker.Dispose();

    internal bool TryRecover() => _worker.TryRecover();

    internal void ReconcileStatus() => _worker.ReconcileStatus();

    private Bitmap? RenderJob(Job job)
    {
        return _render(job.Entry, job.Diagnostics.Add);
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

                LinkedListNode<MaterialThumbnailKey> node = _diagnosticOrder.AddLast(job.Key);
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

    private void RemoveDiagnostics(MaterialThumbnailKey key)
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

    private static MaterialThumbnailKey Key(MaterialEntry entry) =>
        new(entry.ArchivePath, entry.Offset, entry.NameHash, entry.Revision);

    private static Bitmap CreatePlaceholder(Func<int, int, Bitmap>? create) =>
        BitmapSurface.Create(
            ThumbnailSize,
            ThumbnailSize,
            bitmap =>
            {
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Theme.Surface);
                using Pen border = new(Theme.Border);
                graphics.DrawRectangle(border, 0, 0, ThumbnailSize - 1, ThumbnailSize - 1);
            },
            create);

    private sealed record DiagnosticEntry(
        IReadOnlyList<string> Messages,
        LinkedListNode<MaterialThumbnailKey> Node);

    private sealed record Job(MaterialThumbnailKey Key, MaterialEntry Entry)
    {
        public List<string> Diagnostics { get; } = [];
    }
}

internal readonly record struct MaterialThumbnailKey(
    string ArchivePath,
    long Offset,
    ulong NameHash,
    SourceRevision? Revision);
