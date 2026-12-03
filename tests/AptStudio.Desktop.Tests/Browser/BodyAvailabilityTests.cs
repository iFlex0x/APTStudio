// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Numerics;
using System.Reflection;
using System.Windows.Forms;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class BodyAvailabilityTests
{
    [Fact]
    public void MeshBodyLoaderRejectsAnUnavailableBodyBeforeOpeningIt()
    {
        AssetEntry entry = GameSessionTestData.Entry(
            @"C:\game\DATAS\INDEX.DPC",
            0x1234,
            32,
            AssetClass.Mesh,
            bodyAvailable: false) with
        {
            BodyArchivePath = @"Z:\missing\COMMON.DPC",
            IsExternal = true,
            BodyError = "COMMON.DPC is missing.",
        };

        InvalidDataException read = Assert.Throws<InvalidDataException>(
            () => MeshBodyLoader.Read(entry));
        InvalidDataException surface = Assert.Throws<InvalidDataException>(
            () => MeshBodyLoader.ReadSurface(entry));

        Assert.Contains("no readable body", read.Message, StringComparison.Ordinal);
        Assert.Contains("COMMON.DPC is missing.", read.Message, StringComparison.Ordinal);
        Assert.Contains("0x0000000000001234", read.Message, StringComparison.Ordinal);
        Assert.Contains("no readable body", surface.Message, StringComparison.Ordinal);
        Assert.Contains("COMMON.DPC is missing.", surface.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MeshSelectionWithUnavailableBodyClearsThePreviewAndShowsTheBodyError()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"C:\game\DATAS\INDEX.DPC",
            0x2222,
            32,
            AssetClass.Mesh,
            bodyAvailable: false) with
        {
            BodyArchivePath = @"C:\game\DATAS\COMMON.DPC",
            IsExternal = true,
            BodyError = "COMMON.DPC is missing.",
        };
        InstallSession(form, game, [unavailable]);
        MeshInspector inspector = Field<MeshInspector>(form, "_meshInspector");
        AssetEntry previous = GameSessionTestData.Entry(
            @"C:\game\DATAS\A.DPC", 0x1111, 64, AssetClass.Mesh);
        inspector.SetMesh(
            previous, new MeshGeometry([], [], Vector3.Zero, Vector3.Zero), null, false);
        Assert.NotNull(inspector.MeshKey);

        RenderMesh(form, unavailable, owner);

        Assert.Null(inspector.MeshKey);
        string message = MeshMessage(inspector)
            ?? throw new InvalidOperationException("The mesh inspector showed no message.");
        Assert.Contains("COMMON.DPC is missing.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinSelectionWithUnavailableBodyClearsThePreviewAndShowsTheBodyError()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"C:\game\DATAS\INDEX.DPC",
            0x3333,
            32,
            AssetClass.Skin,
            bodyAvailable: false) with
        {
            BodyArchivePath = @"C:\game\DATAS\COMMON.DPC",
            IsExternal = true,
            BodyError = "COMMON.DPC is missing.",
        };
        InstallSession(form, game, [unavailable]);
        SkinPartView view = Field<SkinPartView>(form, "_skinView");
        view.SetSkin(
            "previous",
            "previous",
            "",
            0,
            [new SkinPartDisplay(new SkinPartRow(0, 0x4444, 3, 0, 0, false, 0), null)],
            0,
            "previous");
        Assert.Equal(1, Field<DataGridView>(view, "_parts").Rows.Count);

        RenderSkin(form, unavailable, owner);

        Assert.Equal(0, Field<DataGridView>(view, "_parts").Rows.Count);
        string note = Field<Label>(view, "_source").Text;
        Assert.Contains("COMMON.DPC is missing.", note, StringComparison.Ordinal);
        Assert.Null(Field<string?>(form, "_skinLoadedKey"));
    }

    [Fact]
    public void MeshSelectionWithAvailableBodyPublishesTheMesh()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        (_, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        InstallSession(form, game, [mesh]);

        RenderMesh(form, mesh, owner);

        MeshInspector inspector = Field<MeshInspector>(form, "_meshInspector");
        Assert.Equal(BrowserKeys.Mesh(mesh), inspector.MeshKey);
        Assert.Null(MeshMessage(inspector));
        Assert.Contains(
            "verts", Field<Label>(inspector, "_subtitle").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinSelectionWithAvailableBodyPublishesTheParts()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        InstallSession(form, game, [skin, mesh]);

        RenderSkin(form, skin, owner);

        Assert.Equal(BrowserKeys.Skin(skin), Field<string?>(form, "_skinLoadedKey"));
        SkinPartView view = Field<SkinPartView>(form, "_skinView");
        Assert.True(Field<DataGridView>(view, "_parts").Rows.Count > 0);
        Assert.DoesNotContain(
            "body unavailable", Field<Label>(view, "_source").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiSetMeshSkinLoadIsRejectedWithoutPublishingOrKeepingAStalePart()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) =
            PoseViewTests.CreatePoseFiles(game, multiSetMesh: true);
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        InstallSession(form, game, [skin, mesh]);
        SkinPartView view = Field<SkinPartView>(form, "_skinView");
        view.SetSkin(
            "previous",
            "previous",
            "",
            0,
            [new SkinPartDisplay(new SkinPartRow(0, mesh.NameHash, 3, 0, 0, false, 0), null)],
            0,
            "previous");
        Assert.Equal(1, Field<DataGridView>(view, "_parts").Rows.Count);

        RenderSkin(form, skin, owner);

        Assert.Equal(0, Field<DataGridView>(view, "_parts").Rows.Count);
        Assert.Null(Field<string?>(form, "_skinLoadedKey"));
        string note = Field<Label>(view, "_source").Text;
        Assert.Contains(
            $"mesh 0x{mesh.NameHash:X16}",
            note,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("index sets", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ToSurface", note, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiSetMeshStillPreviewsThroughTheSurfaceProjection()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (_, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game, multiSetMesh: true);
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        InstallSession(form, game, [mesh]);

        RenderMesh(form, mesh, owner);

        MeshInspector inspector = Field<MeshInspector>(form, "_meshInspector");
        Assert.Equal(BrowserKeys.Mesh(mesh), inspector.MeshKey);
        Assert.Null(MeshMessage(inspector));
        string subtitle = Field<Label>(inspector, "_subtitle").Text;
        Assert.Contains("7 verts", subtitle, StringComparison.Ordinal);
        Assert.Contains("3 tris", subtitle, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionMeshRowsExcludeUnavailableMeshBodies()
    {
        using TemporaryGame game = new();
        AssetEntry available = GameSessionTestData.Entry(
            @"C:\game\DATAS\A.DPC", 0x1111, 32, AssetClass.Mesh);
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"C:\game\DATAS\B.DPC",
            0x2222,
            32,
            AssetClass.Mesh,
            bodyAvailable: false) with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([available, unavailable]));

        Assert.True(session.MeshRows.ContainsKey(available.NameHash));
        Assert.False(session.MeshRows.ContainsKey(unavailable.NameHash));
    }

    [Fact]
    public void ReadPartPacketsRefusesAnUnavailableSkinBeforeOpeningItsBody()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        AssetEntry unavailable = skin with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        InstallSession(form, game, [unavailable, mesh]);
        SkinOccurrence occurrence = new(
            unavailable.NameHash,
            unavailable.ArchivePath,
            unavailable.BodyArchivePath,
            unavailable.Row.BodyOffset);
        MethodInfo read = typeof(BrowserForm).GetMethod(
            "ReadPartPacketsAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ReadPartPacketsAsync not found.");

        Task<IReadOnlyList<ulong>?> task =
            Assert.IsAssignableFrom<Task<IReadOnlyList<ulong>?>>(
                read.Invoke(form, [occurrence, 0]));

        Assert.Null(CompleteResult(task, owner));
    }

    private static void InstallSession(
        BrowserForm form,
        TemporaryGame game,
        IReadOnlyList<AssetEntry> entries)
    {
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog(entries));
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        SetField(loader, "_current", session);
    }

    private static void RenderMesh(
        BrowserForm form,
        AssetEntry entry,
        OwnerSynchronizationContext owner)
    {
        BrowserState state = new(
            BrowserView.Meshes,
            "",
            "",
            TextureFilter.All,
            Texture: null,
            ListIndex: 0,
            Mip: 0,
            Channel: ChannelView.Rgb,
            Fit: true,
            Zoom: 1f,
            Pan: PointF.Empty,
            Material: null,
            MaterialSlot: 0,
            LinkedTexture: null,
            Animation: null,
            Mesh: new MeshOccurrence(
                entry.NameHash,
                entry.ArchivePath,
                entry.BodyArchivePath,
                entry.Row.BodyOffset));
        SetField(form, "_navigation", new BrowserNavigation(state));
        MethodInfo render = typeof(BrowserForm).GetMethod(
            "RenderMeshInspectorAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RenderMeshInspectorAsync not found.");
        Task task = Assert.IsAssignableFrom<Task>(render.Invoke(form, [state]));
        Complete(task, owner);
    }

    private static void RenderSkin(
        BrowserForm form,
        AssetEntry entry,
        OwnerSynchronizationContext owner)
    {
        BrowserState state = new(
            BrowserView.Skin,
            "",
            "",
            TextureFilter.All,
            Texture: null,
            ListIndex: 0,
            Mip: 0,
            Channel: ChannelView.Rgb,
            Fit: true,
            Zoom: 1f,
            Pan: PointF.Empty,
            Material: null,
            MaterialSlot: 0,
            LinkedTexture: null,
            Animation: null,
            Skin: new SkinOccurrence(
                entry.NameHash,
                entry.ArchivePath,
                entry.BodyArchivePath,
                entry.Row.BodyOffset));
        SetField(form, "_navigation", new BrowserNavigation(state));
        MethodInfo render = typeof(BrowserForm).GetMethod(
            "RenderSkinAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RenderSkinAsync not found.");
        Task task = Assert.IsAssignableFrom<Task>(render.Invoke(form, [state]));
        Complete(task, owner);
    }

    private static void Complete(Task task, OwnerSynchronizationContext owner)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    owner.Context.PumpAll();
                    return task.IsCompleted;
                },
                TimeSpan.FromSeconds(10)),
            "the render did not complete");
        task.GetAwaiter().GetResult();
    }

    private static T CompleteResult<T>(Task<T> task, OwnerSynchronizationContext owner)
    {
        Complete(task, owner);
        return task.GetAwaiter().GetResult();
    }

    private static string? MeshMessage(MeshInspector inspector)
    {
        object view = Field<object>(inspector, "_view");
        return Field<string?>(view, "_message");
    }

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }
}
