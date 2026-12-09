// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;
using AptStudio.Core.Games;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed record AudioBatchExportResult(
    int Exported,
    int Failed,
    bool Canceled,
    string? FirstFailure);

internal sealed class AudioExportController : ExportCommandController
{
    private const string BusyMessage = "An audio export is already running.";
    private const string SelectionChangedMessage = "The selection changed. Export cancelled.";
    private const string SessionChangedMessage = "The game session changed. Export cancelled.";

    internal AudioExportController(Func<GameSession?> session, CancellationToken lifetime)
        : base(session, lifetime, BusyMessage)
    {
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Form?, string, Task<string?>>? ChooseFileForTest { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Form?, Task<string?>>? ChooseFolderForTest { get; set; }

    internal async Task ExportSingleAsync(
        Form? owner,
        AudioEntry entry,
        Func<bool>? isCurrent = null)
    {
        if (!TryBeginSingle())
        {
            return;
        }

        try
        {
            if (CurrentSession is not { } session)
            {
                ReportStatus("The selected audio entry is not available.");
                return;
            }

            if (isCurrent is not null && !isCurrent())
            {
                ReportStatus(SelectionChangedMessage);
                return;
            }

            string? path = await ChooseFileAsync(owner, AudioText.ExportName(entry));
            if (path is null)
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

            OutputDestination destination;
            try
            {
                destination = OutputDestination.Create(
                    session.Profile.Root, path, overwrite: true);
            }
            catch (Exception error) when (error is ArgumentException or UnauthorizedAccessException)
            {
                ShowFailure(owner, ExportFailure.DescribeAudio(entry, path, error.Message));
                return;
            }

            try
            {
                ReportStatus("Converting audio…");
                byte[] ogg = await Task.Run(
                    () => AudioConversion.ToOgg(entry, Lifetime), Lifetime);
                if (!IsSameSession(session, CurrentSession))
                {
                    ReportStatus(SessionChangedMessage);
                    return;
                }

                await AudioExportJob.RunAuthorizedAsync(destination, ogg, session, Lifetime);
                ReportStatus($"Exported {Path.GetFileName(destination.FullPath)}");
            }
            catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
            {
            }
            catch (Exception error) when (IsExpectedFailure(error))
            {
                ShowFailure(owner, ExportFailure.DescribeAudio(
                    entry, destination.FullPath, error.Message));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                ReportStatus($"Audio export failed: {error.Message}");
                AsyncFaults.Report(error, "audio export");
            }
        }
        finally
        {
            EndSingle();
        }
    }

    internal async Task ExportBatchAsync(
        Form? owner,
        IReadOnlyList<AudioEntry> entries,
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
                ReportStatus("Select one or more audio entries first.");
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

            ReportStatus($"Exporting {entries.Count:N0} audio files…");
            AudioBatchExportResult result = await Task.Run(
                () => RunBatch(session, folder, entries, cancel.Token),
                cancel.Token);
            ReportStatus(result.Canceled
                ? $"Export cancelled: {result.Exported:N0} exported, {result.Failed:N0} failed."
                : $"Exported {result.Exported:N0} audio files, {result.Failed:N0} failed.");
            if (result.FirstFailure is { } failure)
            {
                MessageBox.Show(owner, failure, "Audio export",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            ReportStatus("Audio export cancelled.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportStatus($"Audio export failed: {error.Message}");
            AsyncFaults.Report(error, "audio batch export");
        }
        finally
        {
            EndBatch(cancel);
        }
    }

    private static AudioBatchExportResult RunBatch(
        GameSession session,
        string folder,
        IReadOnlyList<AudioEntry> entries,
        CancellationToken cancellationToken)
    {
        string root = session.Profile.Root;
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
        int exported = 0;
        int failed = 0;
        bool canceled = false;
        string? firstFailure = null;
        GameSessionLease? lease = null;
        try
        {
            _ = session.TryAcquireLease(out lease);
            foreach (AudioEntry entry in entries)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }

                try
                {
                    RequireLive(session);
                    byte[] ogg = AudioConversion.ToOgg(entry, cancellationToken);
                    BatchExport.Write(
                        root,
                        folder,
                        entry.PackPath,
                        entry.Id,
                        used,
                        destination => AudioExportJob.WriteAuthorized(
                            destination, ogg, session, cancellationToken),
                        cancellationToken,
                        ".ogg");
                    exported++;
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                    break;
                }
                catch (Exception error) when (IsExpectedFailure(error))
                {
                    failed++;
                    firstFailure ??= $"{entry.PackName} 0x{entry.Id:X8}: {error.Message}";
                }
            }
        }
        finally
        {
            lease?.Dispose();
        }

        return new AudioBatchExportResult(exported, failed, canceled, firstFailure);
    }

    private async Task<string?> ChooseFileAsync(Form? owner, string fileName)
    {
        if (ChooseFileForTest is { } choose)
        {
            return await choose(owner, fileName);
        }

        using SaveFileDialog dialog = new()
        {
            Filter = "Ogg Vorbis (*.ogg)|*.ogg",
            FileName = fileName,
            Title = "Export Ogg",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task<string?> ChooseFolderAsync(Form? owner)
    {
        if (ChooseFolderForTest is { } choose)
        {
            return await choose(owner);
        }

        using FolderBrowserDialog dialog = new()
        {
            Description = "Export selected audio to a folder",
            UseDescriptionForTitle = true,
            SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private static void RequireLive(GameSession session)
    {
        if (session.IsDisposed)
        {
            throw new IOException("The game session closed before export.");
        }
    }

    private static void ShowFailure(Form? owner, string message)
    {
        MessageBox.Show(owner, message, "Audio export", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
