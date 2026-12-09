// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal readonly record struct TextureBatchExportResult(
    int Attempted,
    int Exported,
    int Failed,
    BatchExportFailure? FirstFailure,
    bool Canceled);

internal static class TextureBatchExport
{
    public static TextureBatchExportResult Run(
        GameSession session,
        string folder,
        IReadOnlyList<AssetEntry> entries,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(entries);

        int attempted = 0;
        int exported = 0;
        int failed = 0;
        BatchExportFailure? firstFailure = null;
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);

        // Retain the session lifetime for the whole run so a disposal cannot release the token
        // source while a per-item render is still using it.
        GameSessionLease? lease = null;
        try
        {
            _ = session.TryAcquireLease(out lease);
            foreach (AssetEntry entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = "";
                try
                {
                    BatchExport.Write(
                        session.Profile.Root,
                        folder,
                        entry.ArchivePath,
                        entry.NameHash,
                        used,
                        destination =>
                        {
                            // Keep the failure report naming the file even when the read or
                            // commit fails.
                            path = destination.FullPath;
                            RequireLiveSession(session);
                            TextureExport.WritePng(
                                RequireTexture(entry),
                                destination,
                                beforeCommit: () => RequireLiveSession(session),
                                beforeMove: () =>
                                {
                                    // One-way commit permission granted after the final
                                    // source/session check; disposal after this point waits for
                                    // the move.
                                    if (!session.TryBeginCommit(out GameSessionCommit? commit))
                                    {
                                        throw new IOException(
                                            BrowserMessages.SessionClosed);
                                    }

                                    return commit;
                                },
                                cancellationToken: cancellationToken);
                        },
                        cancellationToken);
                    exported++;
                }
                catch (Exception ex) when (ExportFailure.IsExpected(ex))
                {
                    failed++;
                    firstFailure ??= new BatchExportFailure(
                        Path.GetFileName(path), path, ex.Message);
                }

                attempted++;
                progress?.Report(attempted);
            }
        }
        catch (OperationCanceledException)
        {
            return new TextureBatchExportResult(
                attempted, exported, failed, firstFailure, Canceled: true);
        }
        finally
        {
            lease?.Dispose();
        }

        return new TextureBatchExportResult(
            attempted, exported, failed, firstFailure, Canceled: false);
    }

    private static void RequireLiveSession(GameSession session)
    {
        if (session.IsDisposed)
        {
            throw new IOException(BrowserMessages.SessionClosed);
        }
    }

    private static TextureEntry RequireTexture(AssetEntry entry) =>
        entry.Texture
        ?? throw new InvalidDataException(
            $"Texture 0x{entry.NameHash:X16} has no readable body.");
}
