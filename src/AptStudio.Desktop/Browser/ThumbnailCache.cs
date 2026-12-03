// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record ThumbnailReadyEventArgs(string ArchivePath, long Offset);

internal sealed class ThumbnailCache : IDisposable
{
    private const int ThumbnailSize = 32;
    private const int CacheLimit = 512;
    // AssetList clamps rows to >= 24 px, so a 2160 px client shows at most 90 rows. 256 bounds the
    // queued thumbnails to roughly 1.2 MiB at 34x34 while leaving room for larger DPI layouts.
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
            "Texture",
            BrowserTiming.Write);
        _worker.BatchPublished += (texture, _) => ThumbnailReady?.Invoke(
            this,
            new ThumbnailReadyEventArgs(texture.ArchivePath, texture.Row.BodyOffset));
        _worker.Faulted += (_, fault) => Faulted?.Invoke(this, fault);
        _worker.Recovered += (_, _) => Recovered?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler<ThumbnailReadyEventArgs>? ThumbnailReady;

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

    internal IReadOnlyList<TextureEntry> VisibleSourcesForTest => _worker.VisibleSourcesForTest;

    /// <summary>
    /// Internal test-only signal raised after the producer disposes an image it rejected, for
    /// example one from an older generation. Production never subscribes and this is not part of
    /// the public cache contract. Tests use it instead of probing GDI handle validity, which cannot
    /// distinguish disposal from a bitmap that is merely in use.
    /// </summary>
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

    public static int ThumbnailMip(BitmapHead head)
    {
        int best = 0;
        for (int mip = 0; mip < head.MipCount && mip < 32; mip++)
        {
            int width = Math.Max(1, head.Width >> mip);
            if (width >= ThumbnailSize)
            {
                best = mip;
            }
            else
            {
                break;
            }
        }

        return Math.Min(best, Math.Max(0, head.MipCount - 1));
    }

    /// <summary>
    /// Returns a borrowed cache or placeholder reference that stays valid until the next owner-thread
    /// drain, eviction, clear, reset or dispose. Callers must not dispose it.
    /// </summary>
    public Bitmap GetCached(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return _worker.TryGetPublished(Key(texture), out Bitmap? image)
            ? image
            : _worker.Placeholder;
    }

    /// <summary>
    /// Replaces the visible request set. Queued work that is no longer visible is dropped; work
    /// already in flight stays valid and may publish. Duplicate keys and keys that are already
    /// published, in flight or known to fail are skipped. Only the first
    /// <see cref="MaxVisibleJobs"/> distinct rows are considered.
    /// </summary>
    public void SetVisible(IReadOnlyList<TextureEntry> textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        int queued = _worker.SetVisible(textures);
        BrowserTiming.Write($"texture thumb queue {queued}");
    }

    public void ClearVisible() => _worker.ClearVisible();

    /// <summary>
    /// Drops every visible, pending, failed and published thumbnail for the next catalogue. In-flight
    /// results from the previous generation are disposed by the producer. Must run on the owner
    /// thread outside a paint or thumbnail provider callback: clearing the store disposes bitmaps
    /// that a paint may still be drawing. A faulted worker that already exited is recovered.
    /// </summary>
    public void Reset() => _worker.Reset();

    /// <summary>
    /// Returns before a worker blocked in decode exits. Cleanup of the cancellation source, signal
    /// and any late bitmap is transferred to the worker when it has not completed; process exit is
    /// the final fallback. This is not a successful shutdown claim.
    /// </summary>
    public void Dispose() => _worker.Dispose();

    internal bool TryRecover() => _worker.TryRecover();

    internal void ReconcileStatus() => _worker.ReconcileStatus();

    private static Bitmap Decode(TextureEntry texture)
    {
        using FileStream stream = new(
            texture.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire();
        TextureSource.RequireOpenedHeader(stream, texture);
        int mip = ThumbnailMip(texture.Head);
        DecodedTexturePixels decoded = TextureDecoder.DecodeMipPixels(stream, texture, mip);
        using Bitmap full = PreviewBitmap.Create(decoded);
        return BitmapSurface.ScaleDown(full, ThumbnailSize, ThumbnailSize);
    }

    // The injected decoder is wrapped here rather than inside Decode so every decoder, including
    // the test decoders, is gated by the shared source policy. This runs on the worker thread;
    // GetCached and SetVisible run on the UI paint/scroll path and must not stat the source.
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
            // image until the worker accepts it, so dispose it before rethrowing; the worker then
            // records an expected per-item failure and never sees this bitmap.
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
    // a bitmap decoded for different dimensions or storage. BitmapHead is an immutable record, so
    // the key keeps the catalog instance without copying.
    private static ThumbnailKey Key(TextureEntry texture) =>
        new(texture.ArchivePath, texture.Row.BodyOffset, texture.Revision, texture.Head);

    // Tests inject a bitmap factory to reach the construction-cleanup path; production passes null.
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
