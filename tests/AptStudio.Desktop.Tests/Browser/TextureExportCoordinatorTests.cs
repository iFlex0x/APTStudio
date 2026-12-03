// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class TextureExportCoordinatorTests
{
    [Fact]
    public async Task RequestCloseAfterExportCancelsBatchAndPreservesTheRequest()
    {
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        TextureBatchSelection selection = TextureBatchSelection.Capture(session, []);
        TaskCompletionSource<TextureBatchExportResult> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken batchToken = default;
        TextureExportCoordinator coordinator = new(
            batchRunner: (_, _, _, token) =>
            {
                batchToken = token;
                return gate.Task;
            });

        Task<TextureBatchExportResult> run = coordinator.RunBatchAsync(
            selection, Path.GetTempPath(), null);
        Assert.True(coordinator.IsBatchRunning);
        Assert.True(coordinator.IsBusy);

        coordinator.RequestCloseAfterExport();

        Assert.True(batchToken.IsCancellationRequested);
        Assert.True(coordinator.CloseAfterExportRequested);

        gate.TrySetResult(new TextureBatchExportResult(0, 0, 0, null, Canceled: true));
        TextureBatchExportResult result = await run;

        Assert.True(result.Canceled);
        Assert.False(coordinator.IsBatchRunning);
        Assert.False(coordinator.IsBusy);
        Assert.True(coordinator.ConsumeCloseAfterExport());
        Assert.False(coordinator.ConsumeCloseAfterExport());
    }

    [Fact]
    public async Task SingleExportRejectsBatchAndDefersCloseUntilCompletion()
    {
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        AssetEntry entry = GameSessionTestData.Entry(
            @"A.DPC", 0xAAAA, 32, AssetClass.Bitmap);
        BitmapHead head = entry.Bitmap
            ?? throw new InvalidOperationException("The fixture bitmap has no header.");
        TextureOccurrence occurrence = new(
            entry.NameHash, entry.ArchivePath, entry.BodyArchivePath, entry.Row.BodyOffset, head);
        TextureEntry texture = new(entry.ArchivePath, entry.Row, head);
        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);
        TextureBatchSelection batch = TextureBatchSelection.Capture(session, []);
        OutputDestination destination = OutputDestination.Create(
            game.Root,
            Path.Combine(Path.GetTempPath(), $"aptstudio-export-{Guid.NewGuid():N}.png"),
            overwrite: true);
        TaskCompletionSource<TextureExportResult> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TextureExportCoordinator coordinator = new(
            singleRunner: (_, _) => gate.Task);

        Task<TextureExportResult> run = coordinator.RunSingleAsync(selection, destination);
        Assert.True(coordinator.IsSingleRunning);
        Assert.True(coordinator.IsBusy);

        coordinator.RequestCloseAfterExport();
        Assert.True(coordinator.CloseAfterExportRequested);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.RunBatchAsync(batch, Path.GetTempPath(), null));

        gate.TrySetResult(new TextureExportResult(TextureExportKind.Exported, "export.png", false));
        TextureExportResult result = await run;

        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.False(coordinator.IsSingleRunning);
        Assert.False(coordinator.IsBusy);
        Assert.True(coordinator.ConsumeCloseAfterExport());
    }

    [Fact]
    public async Task BatchRunCancelsWithoutCloseRequestAndRejectsSingleExport()
    {
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        AssetEntry entry = GameSessionTestData.Entry(
            @"A.DPC", 0xBBBB, 32, AssetClass.Bitmap);
        BitmapHead head = entry.Bitmap
            ?? throw new InvalidOperationException("The fixture bitmap has no header.");
        TextureOccurrence occurrence = new(
            entry.NameHash, entry.ArchivePath, entry.BodyArchivePath, entry.Row.BodyOffset, head);
        TextureEntry texture = new(entry.ArchivePath, entry.Row, head);
        TextureExportSelection single =
            TextureExportSelection.Capture(session, occurrence, texture);
        TextureBatchSelection batch = TextureBatchSelection.Capture(session, []);
        OutputDestination destination = OutputDestination.Create(
            game.Root,
            Path.Combine(Path.GetTempPath(), $"aptstudio-export-{Guid.NewGuid():N}.png"),
            overwrite: true);
        TaskCompletionSource<TextureBatchExportResult> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken batchToken = default;
        TextureExportCoordinator coordinator = new(
            batchRunner: (_, _, _, token) =>
            {
                batchToken = token;
                return gate.Task;
            });

        Task<TextureBatchExportResult> run = coordinator.RunBatchAsync(
            batch, Path.GetTempPath(), null);
        Assert.False(batchToken.IsCancellationRequested);

        coordinator.CancelBatch();

        Assert.True(batchToken.IsCancellationRequested);
        Assert.False(coordinator.CloseAfterExportRequested);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.RunSingleAsync(single, destination));

        gate.TrySetResult(new TextureBatchExportResult(0, 0, 0, null, Canceled: true));
        TextureBatchExportResult result = await run;

        Assert.True(result.Canceled);
        Assert.False(coordinator.IsBusy);
        Assert.False(coordinator.ConsumeCloseAfterExport());
    }
}
