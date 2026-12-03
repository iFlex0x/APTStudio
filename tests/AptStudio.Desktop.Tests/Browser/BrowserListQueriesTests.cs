// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class BrowserListQueriesTests
{
    [Fact]
    public void LateTextureCompletionAfterRapidSelectionIsDiscarded()
    {
        using OwnerSynchronizationContext owner = new();
        List<CancellationToken> tokens = [];
        List<TaskCompletionSource<IReadOnlyList<AssetRow>>> gates = [];
        using BrowserListQueries queries = new(
            textureScheduler: (_, token) =>
            {
                tokens.Add(token);
                TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return gate.Task;
            });

        int applied = 0;
        int failed = 0;
        Task first = queries.StartTexture(
            Request("first"), [], null, _ => applied++, _ => failed++);
        Task second = queries.StartTexture(
            Request("second"), [], null, _ => applied++, _ => failed++);

        Assert.True(tokens[0].IsCancellationRequested);
        Assert.False(tokens[1].IsCancellationRequested);
        Assert.True(queries.IsTextureBuilding);

        gates[0].TrySetResult([Row("stale")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => first.IsCompleted, "the stale query did not complete");
        Assert.True(first.IsCompletedSuccessfully);
        Assert.Equal(0, applied);
        Assert.Equal(0, failed);

        gates[1].TrySetResult([Row("current")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => second.IsCompleted, "the current query did not complete");
        Assert.True(second.IsCompletedSuccessfully);
        Assert.Equal(1, applied);
        Assert.Equal(0, failed);
        Assert.False(queries.IsTextureBuilding);
    }

    [Fact]
    public void TextureQueryPublishesRowsFromTheCapturedRequest()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserListQueries queries = new(
            textureScheduler: (work, token) => Task.Run(work, token));
        AssetEntry entry = GameSessionTestData.Entry(
            @"A.DPC", 0xAAAA, 32, AssetClass.Bitmap);
        IReadOnlyList<AssetRow>? applied = null;

        Task completion = queries.StartTexture(
            new TextureListRequest(
                Revision,
                @"A.DPC",
                "AAAA",
                TextureFilter.All,
                TextureSort.Archive,
                SortDescending: false),
            [entry],
            null,
            rows => applied = rows,
            _ => { });
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => completion.IsCompleted,
            "the texture query did not complete");

        IReadOnlyList<AssetRow> rows = Assert.IsAssignableFrom<IReadOnlyList<AssetRow>>(applied);
        AssetRow row = Assert.Single(rows);
        Assert.Same(entry, row.Tag);
        Assert.Equal("0x000000000000AAAA", row.Cells[0]);
    }

    [Fact]
    public void ResetDetachesBothQueriesBeforeCancellationCallbacks()
    {
        using OwnerSynchronizationContext owner = new();
        List<CancellationToken> textureTokens = [];
        List<CancellationToken> allRowsTokens = [];
        using BrowserListQueries queries = new(
            textureScheduler: (_, token) =>
            {
                textureTokens.Add(token);
                return new TaskCompletionSource<IReadOnlyList<AssetRow>>().Task;
            },
            allRowsScheduler: (_, token) =>
            {
                allRowsTokens.Add(token);
                return new TaskCompletionSource<IReadOnlyList<AssetRow>>().Task;
            });

        _ = queries.StartTexture(Request("texture"), [], null, _ => { }, _ => { });
        _ = queries.StartAllRows(
            AllRowsRequest(), EmptySource(), () => true, _ => { });

        bool textureDetached = false;
        bool allRowsDetached = false;
        _ = textureTokens[0].Register(
            () => textureDetached = !queries.IsTextureBuilding);
        _ = allRowsTokens[0].Register(
            () => allRowsDetached = !queries.IsAllRowsBuilding);

        queries.Reset();

        Assert.True(textureDetached, "texture cancellation callback saw the old query as current");
        Assert.True(allRowsDetached, "all-rows cancellation callback saw the old query as current");
        Assert.False(queries.IsTextureBuilding);
        Assert.False(queries.IsAllRowsBuilding);
    }

    [Fact]
    public void AllRowsCompletionAfterResetIsNotAppliedOrCached()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using BrowserListQueries queries = new(
            allRowsScheduler: (_, scheduledToken) =>
            {
                token = scheduledToken;
                return gate.Task;
            });

        int applied = 0;
        Task completion = queries.StartAllRows(
            AllRowsRequest(), EmptySource(), () => true, _ => applied++);
        Assert.True(queries.IsAllRowsBuilding);

        queries.Reset();
        Assert.True(token.IsCancellationRequested);
        Assert.False(queries.IsAllRowsBuilding);

        gate.TrySetResult([Row("stale")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => completion.IsCompleted,
            "the reset all-rows query did not complete");

        Assert.True(completion.IsCompletedSuccessfully);
        Assert.Equal(0, applied);
        Assert.False(queries.TryGetAllRows(
            Revision, BrowserView.Animations, Query, out _));
    }

    [Fact]
    public void TextureCompletionAfterResetIsNotApplied()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using BrowserListQueries queries = new(
            textureScheduler: (_, scheduledToken) =>
            {
                token = scheduledToken;
                return gate.Task;
            });

        int applied = 0;
        Task completion = queries.StartTexture(
            Request("texture"), [], null, _ => applied++, _ => { });
        Assert.True(queries.IsTextureBuilding);

        queries.Reset();
        Assert.True(token.IsCancellationRequested);
        Assert.False(queries.IsTextureBuilding);

        gate.TrySetResult([Row("stale texture")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => completion.IsCompleted,
            "the reset texture query did not complete");

        Assert.True(completion.IsCompletedSuccessfully);
        Assert.Equal(0, applied);
    }

    [Fact]
    public async Task AllRowsCacheIsBoundToSessionViewAndQuery()
    {
        using BrowserListQueries queries = new(
            allRowsScheduler: (work, token) => Task.FromResult(work()));
        AssetEntry entry = GameSessionTestData.Entry(
            @"A.DPC", 0xAA, 32, AssetClass.Animation);
        AllRowsSource source = new(
            [entry],
            new Dictionary<ulong, int> { [0xAA] = 1 },
            []);

        Task completion = queries.StartAllRows(
            new AllRowsRequest(Revision, BrowserView.Animations, ""),
            source,
            () => true,
            _ => { });
        await completion;

        Assert.True(queries.TryGetAllRows(
            Revision, BrowserView.Animations, "", out IReadOnlyList<AssetRow> cached));
        Assert.Same(entry, Assert.Single(cached).Tag);
        Assert.False(queries.TryGetAllRows(
            Revision + 1, BrowserView.Animations, "", out _));
        Assert.False(queries.TryGetAllRows(
            Revision, BrowserView.Meshes, "", out _));
        Assert.False(queries.TryGetAllRows(
            Revision, BrowserView.Animations, "other", out _));
    }

    [Fact]
    public void DisposeCancelsActiveQueriesAndSuppressesLatePublication()
    {
        using OwnerSynchronizationContext owner = new();
        List<CancellationToken> tokens = [];
        List<TaskCompletionSource<IReadOnlyList<AssetRow>>> gates = [];
        BrowserListQueries queries = new(
            textureScheduler: (_, token) =>
            {
                tokens.Add(token);
                TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return gate.Task;
            },
            allRowsScheduler: (_, token) =>
            {
                tokens.Add(token);
                TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return gate.Task;
            });

        int applied = 0;
        Task texture = queries.StartTexture(
            Request("texture"), [], null, _ => applied++, _ => { });
        Task allRows = queries.StartAllRows(
            AllRowsRequest(), EmptySource(), () => true, _ => applied++);

        queries.Dispose();

        Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
        gates[0].TrySetResult([Row("stale texture")]);
        gates[1].TrySetResult([Row("stale animation")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => texture.IsCompleted && allRows.IsCompleted,
            "disposed queries did not complete");

        Assert.True(texture.IsCompletedSuccessfully);
        Assert.True(allRows.IsCompletedSuccessfully);
        Assert.Equal(0, applied);
        Assert.False(queries.IsTextureBuilding);
        Assert.False(queries.IsAllRowsBuilding);
    }

    private const int Revision = 7;
    private const string Query = "needle";

    private static TextureListRequest Request(string query) =>
        new(
            Revision,
            "",
            query,
            TextureFilter.All,
            TextureSort.Archive,
            SortDescending: false);

    private static AllRowsRequest AllRowsRequest() =>
        new(Revision, BrowserView.Animations, Query);

    private static AllRowsSource EmptySource() =>
        new(
            [],
            new Dictionary<ulong, int>(),
            []);

    private static AssetRow Row(string tag) =>
        new(tag, [tag], tag);
}
