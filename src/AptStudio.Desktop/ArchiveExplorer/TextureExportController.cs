// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class TextureExportController : ExportCommandController
{
    private const string BusyMessage = "A texture export is already running.";
    private const string SelectionChangedMessage = "The selection changed. Export cancelled.";
    private const string SessionChangedMessage = "The game session changed. Export cancelled.";

    internal TextureExportController(Func<GameSession?> session, CancellationToken lifetime)
        : base(session, lifetime, BusyMessage)
    {
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Form, string, Task<string?>>? ChooseFileForTest { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Form, Task<string?>>? ChooseFolderForTest { get; set; }

    internal async Task ExportSingleAsync(
        Form owner,
        AssetEntry entry,
        Func<bool>? isCurrent = null,
        Action<string>? status = null)
    {
        if (!TryBeginSingle())
        {
            return;
        }

        void Report(string text)
        {
            ReportStatus(text);
            status?.Invoke(text);
        }

        try
        {
            if (CurrentSession is not { } session || entry.Texture is not { } texture)
            {
                Report("The selected texture is not available.");
                return;
            }

            TextureOccurrence occurrence = new(
                entry.NameHash,
                entry.ArchivePath,
                entry.BodyArchivePath,
                entry.Row.BodyOffset,
                entry.Bitmap!,
                entry.Revision)
            {
                Extent = entry.Row.CompressedSize,
            };
            TextureExportSelection selection = TextureExportSelection.Capture(
                session, occurrence, texture);
            if (isCurrent is not null && !isCurrent())
            {
                Report(SelectionChangedMessage);
                return;
            }

            string? path = await ChooseFileAsync(
                owner, $"{Path.GetFileNameWithoutExtension(entry.ArchivePath)}_{entry.NameHash:X16}.png");
            if (path is null)
            {
                return;
            }

            if (!IsSameSession(session, CurrentSession))
            {
                Report(SessionChangedMessage);
                return;
            }

            if (isCurrent is not null && !isCurrent())
            {
                Report(SelectionChangedMessage);
                return;
            }

            OutputDestination destination;
            try
            {
                destination = OutputDestination.Create(
                    session.Profile.Root, path, overwrite: true);
            }
            catch (Exception error) when (error is ArgumentException or UnauthorizedAccessException)
            {
                ShowFailure(owner, error.Message);
                return;
            }

            try
            {
                Report("Exporting texture…");
                TextureExportResult result = await TextureExportJob.RunAsync(
                    selection, destination, Lifetime);
                Report(result.Kind == TextureExportKind.Exported
                    ? $"Exported {Path.GetFileName(result.Path)}"
                    : "The game session closed before export.");
            }
            catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
            {
            }
            catch (Exception error) when (IsExpectedFailure(error))
            {
                Report($"Texture export failed: {error.Message}");
                ShowFailure(owner, error.Message);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Report($"Texture export failed: {error.Message}");
                AsyncFaults.Report(error, "texture export");
            }
        }
        finally
        {
            EndSingle();
        }
    }

    internal async Task ExportBatchAsync(
        Form owner,
        IReadOnlyList<AssetEntry> entries,
        Func<bool>? isCurrent = null)
    {
        if (!TryBeginBatch(out CancellationTokenSource? cancel) || cancel is null)
        {
            return;
        }

        try
        {
            if (CurrentSession is not { } session || entries.Count == 0)
            {
                ReportStatus("Select one or more textures first.");
                return;
            }

            if (isCurrent is not null && !isCurrent())
            {
                ReportStatus(SelectionChangedMessage);
                return;
            }

            string? folder = await ChooseFolderAsync(owner);
            if (folder is null)
            {
                return;
            }

            if (!IsSameSession(session, CurrentSession))
            {
                ReportStatus(SessionChangedMessage);
                return;
            }

            if (isCurrent is not null && !isCurrent())
            {
                ReportStatus(SelectionChangedMessage);
                return;
            }

            ReportStatus($"Exporting {entries.Count:N0} textures…");
            // Post progress to the UI thread; queued reports must not replace the final status.
            bool finished = false;
            Progress<int> progress = new(count =>
            {
                if (!finished)
                {
                    ReportStatus($"Exporting {count:N0}/{entries.Count:N0}…");
                }
            });
            TextureBatchExportResult result;
            try
            {
                result = await Task.Run(
                    () => TextureBatchExport.Run(session, folder, entries, progress, cancel.Token),
                    cancel.Token);
            }
            finally
            {
                finished = true;
            }

            ReportStatus(result.Canceled
                ? $"Export cancelled: {result.Exported:N0} exported, {result.Failed:N0} failed."
                : $"Exported {result.Exported:N0} textures, {result.Failed:N0} failed.");
            if (result.FirstFailure is { } failure)
            {
                MessageBox.Show(owner, failure.Reason, "Texture export",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            ReportStatus("Texture export cancelled.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Never leave "Exporting…" as the last visible status for an unexpected
            // controller failure. Expected per-item failures are already counted by
            // TextureBatchExport and do not reach this catch.
            ReportStatus($"Texture export failed: {error.Message}");
            AsyncFaults.Report(error, "texture batch export");
        }
        finally
        {
            EndBatch(cancel);
        }
    }

    private async Task<string?> ChooseFileAsync(Form owner, string fileName)
    {
        if (ChooseFileForTest is { } choose)
        {
            return await choose(owner, fileName);
        }

        using SaveFileDialog dialog = new()
        {
            Filter = "PNG (*.png)|*.png",
            FileName = fileName,
            Title = "Export PNG",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task<string?> ChooseFolderAsync(Form owner)
    {
        if (ChooseFolderForTest is { } choose)
        {
            return await choose(owner);
        }

        using FolderBrowserDialog dialog = new()
        {
            Description = "Export selected textures to a folder",
            UseDescriptionForTitle = true,
            SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private static void ShowFailure(Form owner, string message)
    {
        MessageBox.Show(owner, message, "Texture export", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
