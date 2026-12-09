// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed class ThumbnailCache : IDisposable
{
    private const int ThumbnailSize = 32;
    private const int CacheLimit = 512;
    // Keeps queued thumbnails bounded for tall, high-DPI layouts.
    private const int MaxVisibleJobs = 256;
    private const int FailureLimit = 2048;
    private const int FailureSuppressionThreshold = 2;
    private readonly ThumbnailWorker<ThumbnailKey, TextureEntry> _worker;

    public ThumbnailCache()
        : this(Decode)
    {
    }

    internal ThumbnailCache(
        Func<TextureEntry, Bitmap?> decode,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(decode);
        _worker = new ThumbnailWorker<ThumbnailKey, TextureEntry>(
            new ThumbnailWorkerLimits(
                CacheLimit,
                MaxVisibleJobs,
                MaxVisibleJobs,
                FailureLimit,
                FailureSuppressionThreshold),
            Key,
            texture => Produce(decode, texture),
            () => CreatePlaceholder(create),
            "Texture");
        _worker.BatchPublished += (_, _) => ThumbnailReady?.Invoke(this, EventArgs.Empty);
        _worker.Faulted += (_, fault) => Faulted?.Invoke(this, fault);
        _worker.Recovered += (_, _) => Recovered?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ThumbnailReady;

    public event EventHandler<ThumbnailFault>? Faulted;

    public event EventHandler? Recovered;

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

    internal IReadOnlyList<TextureEntry> VisibleSourcesForTest => _worker.VisibleSourcesForTest;

    internal Action<Bitmap>? ProducerImageDisposedForTest
    {
        get => _worker.ProducerImageDisposedForTest;
        set => _worker.ProducerImageDisposedForTest = value;
    }

    internal Action<Bitmap>? ImageDisposedForTest
    {
        get => _worker.ImageDisposedForTest;
        set => _worker.ImageDisposedForTest = value;
    }

    public Bitmap GetCached(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return _worker.TryGetPublished(Key(texture), out Bitmap? image)
            ? image
            : _worker.Placeholder;
    }

    public void SetVisible(IReadOnlyList<TextureEntry> textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        _worker.SetVisible(textures);
    }

    public void ClearVisible() => _worker.ClearVisible();

    public void Reset() => _worker.Reset();

    public void Dispose() => _worker.Dispose();

    internal bool TryRecover() => _worker.TryRecover();

    internal void ReconcileStatus() => _worker.ReconcileStatus();

    private static Bitmap Decode(TextureEntry texture) =>
        TextureThumbnails.Produce(texture, ThumbnailSize, ThumbnailSize);

    // The injected decoder is wrapped here so every decoder is gated by the shared source policy.
    // This runs on the worker thread; GetCached and SetVisible stay on the UI paint/scroll path and
    // must not stat the source.
    private static Bitmap? Produce(Func<TextureEntry, Bitmap?> decode, TextureEntry texture)
    {
        TextureSource.RequireCurrent(texture);
        Bitmap? image = decode(texture);
        if (image is null)
        {
            return null;
        }

        try
        {
            // A source that changed while the decoder ran must not publish. The producer owns the
            // image until the worker accepts it, so dispose it before rethrowing.
            TextureSource.RequireCurrent(texture);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return image;
    }

    // The head is part of the key so a same-path/offset entry whose metadata changed cannot reuse
    // a bitmap decoded for different dimensions or storage. BitmapHead is immutable, so the key
    // keeps the catalog instance without copying.
    private static ThumbnailKey Key(TextureEntry texture) =>
        new(texture.ArchivePath, texture.Row.BodyOffset, texture.Revision, texture.Head);

    private static Bitmap CreatePlaceholder(Func<int, int, Bitmap>? create)
    {
        return BitmapSurface.Create(
            ThumbnailSize,
            ThumbnailSize,
            bitmap =>
            {
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Theme.Surface);
                using Pen border = new(Theme.Border);
                graphics.DrawRectangle(border, 0, 0, ThumbnailSize - 1, ThumbnailSize - 1);
                using Font font = new("Segoe UI", 10f);
                TextRenderer.DrawText(
                    graphics,
                    "?",
                    font,
                    new Rectangle(0, 0, ThumbnailSize, ThumbnailSize),
                    Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            },
            create);
    }

    private readonly record struct ThumbnailKey(
        string ArchivePath,
        long Offset,
        SourceRevision? Revision,
        BitmapHead Head);
}
