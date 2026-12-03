// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class MaterialNoticeTests
{
    [Fact]
    public void ZeroSlotNoticeKeepsOpenTextureDisabled()
    {
        using MaterialSlotsView slots = new();
        using MaterialSlotInspector inspector = new();

        slots.ShowNotice("No filled texture slots", false);
        inspector.ShowNotice(
            "No filled texture slots", "This material has no texture slots.", false);

        Assert.True(slots.NoticeActive);
        Assert.Equal("No filled texture slots", slots.NoticeText);
        Assert.True(inspector.NoticeActive);
        Assert.Equal("No filled texture slots", inspector.NoticeTitle);
        Assert.False(inspector.OpenTextureEnabled);
    }

    [Fact]
    public void ReadErrorNoticeIsDistinctAndDisablesOpenTexture()
    {
        using MaterialSlotsView slots = new();
        using MaterialSlotInspector inspector = new();

        slots.ShowNotice("Could not read this material", true);
        inspector.ShowNotice("Could not read this material", "short read at 42", true);

        Assert.True(slots.NoticeActive);
        Assert.Equal("Could not read this material", slots.NoticeText);
        Assert.True(inspector.NoticeActive);
        Assert.Equal("Could not read this material", inspector.NoticeTitle);
        Assert.False(inspector.OpenTextureEnabled);
    }

    [Fact]
    public void MaterialSlotInspectorDisposeDuringDecodeDoesNotPublish()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        MaterialSlotInspector inspector = new(decode.Decode);
        MaterialData data = Material();
        MaterialSlot slot = data.Slots[0];
        TextureEntry texture = Texture();
        TextureOccurrence occurrence = new(
            0, texture.ArchivePath, texture.ArchivePath, texture.Row.BodyOffset, texture.Head);

        inspector.SetSlot(data, slot, occurrence, texture, [occurrence], 0, "test");
        Assert.True(decode.WaitForCalls(1), "first decode did not start");
        inspector.ShowNotice("Cancelled", "decode canceled", false);
        Assert.True(decode.Call(0).Token.IsCancellationRequested, "notice did not cancel the decode");
        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "cancelled decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "decode bitmap was not created"));
        Assert.True(inspector.NoticeActive);
        Assert.Equal("Cancelled", inspector.NoticeTitle);
        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);

        inspector.SetSlot(data, slot, occurrence, texture, [occurrence], 0, "test");
        Assert.True(decode.WaitForCalls(2), "second decode did not start");
        posted = owner.Context.PostCount;
        inspector.Dispose();
        Assert.True(decode.Call(1).Token.IsCancellationRequested, "dispose did not cancel the decode");
        decode.Call(1).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "disposed decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(1).Bitmap, "decode bitmap was not created"));
        Assert.False(inspector.NoticeActive);
        Assert.Null(Field<Bitmap?>(Field<PreviewControl>(inspector, "_preview"), "_image"));
    }

    [Fact]
    public void MaterialSlotChangedRevisionBeforeDecodeReportsSourceChanged()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using MaterialSlotInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        File.WriteAllBytes(file.Path, new byte[40]);
        MaterialData data = Material();
        TextureEntry texture = Texture(file.Path, revision);
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetSlot(data, data.Slots[0], occurrence, texture, [occurrence], 0, "test");

        Assert.Equal(0, decode.Calls);
        Assert.Equal(
            TextureInspector.SourceChangedMessage,
            Field<string?>(
                Field<PreviewControl>(inspector, "_preview"), "_message"));
    }

    [Fact]
    public void MaterialSlotChangedRevisionAfterDecodeDisposesTheResult()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using MaterialSlotInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        MaterialData data = Material();
        TextureEntry texture = Texture(file.Path, revision);
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetSlot(data, data.Slots[0], occurrence, texture, [occurrence], 0, "test");
        Assert.True(decode.WaitForCalls(1), "the decode did not start");

        File.WriteAllBytes(file.Path, new byte[40]);
        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "decode bitmap was not created"));
        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
        Assert.Equal(
            TextureInspector.SourceChangedMessage,
            Field<string?>(
                Field<PreviewControl>(inspector, "_preview"), "_message"));
    }

    [Fact]
    public void MaterialSlotDisposedSessionCancelsDecodeAndReleasesTheLease()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using MaterialSlotInspector inspector = new(decode.Decode);
        MaterialData data = Material();
        TextureEntry texture = Texture();
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetSlot(
            data, data.Slots[0], occurrence, texture, [occurrence], 0, "test", session);
        Assert.True(decode.WaitForCalls(1), "the decode did not start");

        session.Dispose();

        Assert.True(decode.Call(0).Token.IsCancellationRequested);
        Assert.True(
            session.Token.WaitHandle.WaitOne(0),
            "the lease must keep the session token source alive while the worker is blocked");
        int lateCallbacks = 0;
        using (CancellationTokenRegistration registration =
            session.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the cancelled decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "decode bitmap was not created"));
        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);

        // The lease is released only after the scheduled decode delegate ends.
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public void MaterialSlotUnverifiedSourcePreviewCarriesAnExplicitNote()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using MaterialSlotInspector inspector = new(decode.Decode);
        MaterialData data = Material();
        TextureEntry texture = Texture();
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetSlot(data, data.Slots[0], occurrence, texture, [occurrence], 0, "test");
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the image was not published");

        Label subtitle = Field<Label>(inspector, "_subtitle");
        Assert.Contains("source revision unavailable", subtitle.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MaterialSlotRepeatDecodesAndPublishesTheSecondImage()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using MaterialSlotInspector inspector = new(decode.Decode);
        MaterialData data = Material();
        TextureEntry texture = Texture();
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetSlot(data, data.Slots[0], occurrence, texture, [occurrence], 0, "test");
        Assert.True(decode.WaitForCalls(1), "the first decode did not start");
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the first image was not published");
        Bitmap first = ThumbnailTestSupport.RequireBitmap(
            decode.Call(0).Bitmap, "the first bitmap was not created");

        inspector.SetSlot(data, data.Slots[0], occurrence, texture, [occurrence], 0, "test");
        Assert.True(decode.WaitForCalls(2), "the repeat decode did not start");
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () =>
            {
                Bitmap? second = decode.Call(1).Bitmap;
                return second is not null
                    && ReferenceEquals(Field<Bitmap?>(preview, "_image"), second);
            },
            "the second image was not published");

        Bitmap secondImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(1).Bitmap, "the second bitmap was not created");
        Assert.NotSame(first, secondImage);
        Assert.True(ThumbnailTestSupport.IsDisposed(first));
        Assert.False(ThumbnailTestSupport.IsDisposed(secondImage));
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static MaterialData Material()
    {
        MaterialHead head = new(
            1,
            2,
            MaterialHead.MaterialClass,
            0,
            0,
            0,
            0,
            0,
            MaterialStorage.Raw);
        return new MaterialData(
            head,
            5,
            "MAT_TEST",
            1,
            1,
            [new MaterialSlot(0, 0x1234)]);
    }

    private static TextureEntry Texture(
        string path = "material.DPC",
        SourceRevision? revision = null) => new(
        path,
        new DpcEntry(0, 0, 0, 8, 0, 0, 0, 0, 0),
        new BitmapHead(
            0,
            0,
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
            0x1B,
            TextureFormats.FromKey(0x1B),
            0))
    {
        Revision = revision,
    };

    private static TextureOccurrence Occurrence(TextureEntry texture) => new(
        0, texture.ArchivePath, texture.ArchivePath, texture.Row.BodyOffset, texture.Head);

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }

    private sealed class TemporaryTexture : IDisposable
    {
        private readonly string _directory;

        public TemporaryTexture(int length)
        {
            _directory = Directory.CreateTempSubdirectory("aptstudio-material-").FullName;
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
