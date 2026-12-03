// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class TextureExportSelectionTests
{
    [Fact]
    public void UnchangedSelectionIsCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        TextureEntry texture = Entry(file.Path, revision);
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, session);
        Publish(owner, inspector);

        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);

        Assert.Same(session, selection.Session);
        Assert.Equal(revision, selection.Revision);
        Assert.True(selection.IsSessionCurrent(session));
        Assert.True(selection.IsSelectionCurrent(inspector));
        Assert.True(selection.IsSourceReadPermitted());
        Assert.Equal(TextureSourceState.VerifiedCurrent, selection.SourceState);
    }

    [Fact]
    public void NullRevisionSelectionIsUnverifiedButStillReadPermitted()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, revision: null);
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, session);
        Publish(owner, inspector);

        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);

        Assert.Null(selection.Revision);
        Assert.True(selection.IsSourceReadPermitted());
        Assert.Equal(TextureSourceState.Unverified, selection.SourceState);
        Assert.True(selection.IsSelectionCurrent(inspector));
    }

    [Fact]
    public void DifferentSessionWithTheSameProfileIsNotCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession first = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]), revision: 1);
        using GameSession second = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]), revision: 1);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, first);
        Publish(owner, inspector);

        TextureExportSelection selection =
            TextureExportSelection.Capture(first, occurrence, texture);

        Assert.True(selection.IsSessionCurrent(first));
        Assert.False(selection.IsSessionCurrent(second));
        Assert.False(selection.IsSessionCurrent(null));
        Assert.True(selection.IsSelectionCurrent(inspector));
    }

    [Fact]
    public void DisposedSessionIsNeverCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, session);
        Publish(owner, inspector);
        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);

        session.Dispose();

        Assert.False(selection.IsSessionCurrent(session));
    }

    [Fact]
    public void DifferentOccurrenceIsNotTheCapturedSelection()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture firstFile = new(8);
        using TemporaryTexture secondFile = new(8);
        TextureEntry first = Entry(firstFile.Path, CaptureRevision(firstFile.Path));
        TextureEntry second = Entry(secondFile.Path, CaptureRevision(secondFile.Path));
        TextureOccurrence firstOccurrence = Occurrence(first);
        TextureOccurrence secondOccurrence = Occurrence(second);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, firstOccurrence, first, session);
        Publish(owner, inspector);
        TextureExportSelection selection =
            TextureExportSelection.Capture(session, firstOccurrence, first);

        SetTexture(inspector, secondOccurrence, second, session);

        Assert.False(selection.IsSelectionCurrent(inspector));
    }

    [Fact]
    public void ChangedSourceAfterTheDialogIsNotCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, session);
        Publish(owner, inspector);
        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);

        File.WriteAllBytes(file.Path, new byte[40]);

        Assert.True(selection.IsSelectionCurrent(inspector));
        Assert.False(selection.IsSourceReadPermitted());
        Assert.Equal(TextureSourceState.Changed, selection.SourceState);
    }

    [Fact]
    public void EmptyInspectorInvalidatesTheCapturedSelection()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        SetTexture(inspector, occurrence, texture, session);
        Publish(owner, inspector);
        TextureExportSelection selection =
            TextureExportSelection.Capture(session, occurrence, texture);

        inspector.ShowEmpty();

        Assert.False(selection.IsSelectionCurrent(inspector));
    }

    [Fact]
    public void BatchSelectionRequiresMultisetEquality()
    {
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        AssetEntry first = BatchEntry("A.DPC", 0x1);
        AssetEntry second = BatchEntry("B.DPC", 0x2);
        TextureBatchSelection selection = TextureBatchSelection.Capture(session, [first, second]);

        Assert.True(selection.IsSelectionCurrent([first, second]));
        Assert.True(selection.IsSelectionCurrent([second, first]));
        Assert.False(selection.IsSelectionCurrent([first]));
        Assert.False(selection.IsSelectionCurrent([first, first, second]));
        Assert.False(selection.IsSelectionCurrent([first, second, second]));
        Assert.True(selection.IsSessionCurrent(session));
        Assert.True(selection.IsSelectionCurrent([second, first]));
    }

    [Fact]
    public void BatchSelectionRejectsADifferentRevisionInTheSameSlot()
    {
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        AssetEntry first = BatchEntry("A.DPC", 0x1);
        AssetEntry second = BatchEntry("B.DPC", 0x2);
        AssetEntry changed = first with
        {
            Revision = new SourceRevision(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        };
        TextureBatchSelection selection = TextureBatchSelection.Capture(session, [first, second]);

        Assert.False(selection.IsSelectionCurrent([changed, second]));
    }

    [Fact]
    public void BatchSelectionRejectsDifferentAndDisposedSessions()
    {
        using TemporaryGame game = new();
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using GameSession second = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        AssetEntry entry = BatchEntry("A.DPC", 0x1);
        TextureBatchSelection selection = TextureBatchSelection.Capture(session, [entry]);

        Assert.True(selection.IsSessionCurrent(session));
        Assert.False(selection.IsSessionCurrent(second));
        Assert.False(selection.IsSessionCurrent(null));

        session.Dispose();

        Assert.False(selection.IsSessionCurrent(session));
    }

    private static AssetEntry BatchEntry(string name, ulong hash) =>
        GameSessionTestData.Entry($@"C:\game\DATAS\{name}", hash, 0, AssetClass.Bitmap);

    private static void SetTexture(
        TextureInspector inspector,
        TextureOccurrence occurrence,
        TextureEntry texture,
        GameSession session) =>
        inspector.SetTexture(
            occurrence,
            texture,
            [occurrence],
            0,
            0,
            ChannelView.Rgb,
            true,
            1f,
            PointF.Empty,
            false,
            session);

    private static void Publish(OwnerSynchronizationContext owner, TextureInspector inspector) =>
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => inspector.HasPreviewImage,
            "the texture was not published");

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static TextureEntry Entry(string path, SourceRevision? revision) =>
        new(path, Row(), Head()) { Revision = revision };

    private static TextureOccurrence Occurrence(TextureEntry entry) =>
        new(
            0,
            entry.ArchivePath,
            entry.ArchivePath,
            entry.Row.BodyOffset,
            entry.Head,
            entry.Revision);

    private static DpcEntry Row() =>
        new(0x1111, BitmapHead.ClassHash, 0, 0, 8, 0, 8, 0, 0);

    private static BitmapHead Head()
    {
        TextureFormat format = TextureFormats.FromKey(0x001B);
        return new BitmapHead(
            0x1111,
            0x2222,
            BitmapKind.Flat,
            4,
            4,
            1,
            1,
            BitmapStorage.Raw,
            8,
            12,
            0,
            BitmapHead.LinkHeaderSize,
            0x001B,
            format,
            0);
    }

    private sealed class TemporaryTexture : IDisposable
    {
        private readonly string _directory;

        public TemporaryTexture(int length)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "aptstudio-selection",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
