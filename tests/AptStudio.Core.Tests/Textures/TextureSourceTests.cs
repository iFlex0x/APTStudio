// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Textures;

public sealed class TextureSourceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"apts-texture-source-{Guid.NewGuid():N}");

    public TextureSourceTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void NullRevisionPermitsBestEffortReadButIsNotVerified()
    {
        string path = SourcePath();
        TextureEntry texture = Texture(path, null);

        Assert.True(TextureSource.IsCurrent(path, revision: null));
        Assert.False(TextureSource.IsVerifiedCurrent(path, revision: null));
        Assert.Equal(TextureSourceState.Unverified, TextureSource.Classify(texture));
        TextureSource.RequireCurrent(texture);

        File.Delete(path);

        // No captured detector means unavailable detection, not evidence of a change.
        // It still never authorizes reuse of decoded bytes.
        Assert.True(TextureSource.IsCurrent(path, revision: null));
        Assert.False(TextureSource.IsVerifiedCurrent(path, revision: null));
        Assert.Equal(TextureSourceState.Unverified, TextureSource.Classify(texture));
        TextureSource.RequireCurrent(texture);
    }

    [Fact]
    public void ClassifyDistinguishesUnverifiedFromVerifiedCurrent()
    {
        string path = SourcePath();

        Assert.Equal(TextureSourceState.Unverified, TextureSource.Classify(path, revision: null));
        Assert.False(TextureSource.IsVerifiedCurrent(path, revision: null));

        SourceRevision revision = CaptureRevision(path);
        Assert.Equal(TextureSourceState.VerifiedCurrent, TextureSource.Classify(path, revision));
        Assert.True(TextureSource.IsVerifiedCurrent(path, revision));
    }

    [Fact]
    public void ClassifyRejectsSentinelCapturedRevisions()
    {
        string path = SourcePath();
        long length = new FileInfo(path).Length;
        SourceRevision sentinel = new(length, DateTime.MinValue);
        SourceRevision missing = new(length, DateTime.FromFileTimeUtc(0));

        Assert.False(sentinel.IsUsable);
        Assert.False(missing.IsUsable);
        Assert.Equal(TextureSourceState.Unavailable, TextureSource.Classify(path, sentinel));
        Assert.Equal(TextureSourceState.Unavailable, TextureSource.Classify(path, missing));
        Assert.False(TextureSource.IsVerifiedCurrent(path, sentinel));
        Assert.False(TextureSource.IsCurrent(path, sentinel));
    }

    [Fact]
    public void ClassifyDistinguishesChangedFromUnavailable()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);

        File.WriteAllBytes(path, new byte[9]);
        Assert.Equal(TextureSourceState.Changed, TextureSource.Classify(path, revision));

        File.Delete(path);
        Assert.Equal(TextureSourceState.Unavailable, TextureSource.Classify(path, revision));
        Assert.False(TextureSource.IsCurrent(path, revision));
        Assert.False(TextureSource.IsVerifiedCurrent(path, revision));
    }

    [Fact]
    public void UnverifiedRevisionStaysBestEffortCurrentButIsNeverVerified()
    {
        string path = SourcePath();
        TextureEntry texture = Texture(path, null);

        Assert.Equal(TextureSourceState.Unverified, TextureSource.Classify(texture));
        Assert.True(TextureSource.IsCurrent(texture));
        Assert.False(TextureSource.IsVerifiedCurrent(texture));
    }

    [Fact]
    public void MatchingRevisionIsCurrent()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);
        TextureEntry texture = Texture(path, revision);

        Assert.True(TextureSource.IsCurrent(path, revision));
        Assert.True(TextureSource.IsCurrent(texture));
        TextureSource.RequireCurrent(texture);
    }

    [Fact]
    public void ChangedLengthIsNotCurrent()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);

        File.WriteAllBytes(path, new byte[9]);

        Assert.False(TextureSource.IsCurrent(path, revision));
        Assert.False(TextureSource.IsCurrent(Texture(path, revision)));
    }

    [Fact]
    public void MissingSourceIsNotCurrent()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);

        File.Delete(path);

        Assert.False(TextureSource.IsCurrent(path, revision));
    }

    [Fact]
    public void TimestampOnlyTouchIsNotCurrent()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);

        File.SetLastWriteTimeUtc(path, revision.LastWriteTimeUtc.AddSeconds(1));

        // The weak detector treats metadata-only changes as a change.
        Assert.False(TextureSource.IsCurrent(path, revision));
    }

    [Fact]
    public void SameLengthTimestampPreservedReplacementIsNotDetected()
    {
        string path = SourcePath();
        byte[] original = File.ReadAllBytes(path);
        SourceRevision revision = CaptureRevision(path);
        byte[] replacement = Enumerable.Repeat((byte)0x5A, original.Length).ToArray();

        File.WriteAllBytes(path, replacement);
        File.SetLastWriteTimeUtc(path, revision.LastWriteTimeUtc);

        Assert.Equal(original.Length, replacement.Length);
        Assert.All(original, value => Assert.Equal(0, value));
        Assert.All(replacement, value => Assert.Equal(0x5A, value));

        // Documented limitation: length plus last-write time are not content identity.
        Assert.True(TextureSource.IsCurrent(path, revision));
    }

    [Fact]
    public void RequireCurrentClassifiesChangedAndUnavailableSources()
    {
        string path = SourcePath();
        SourceRevision revision = CaptureRevision(path);
        TextureEntry texture = Texture(path, revision);

        File.WriteAllBytes(path, new byte[9]);
        TextureSourceChangedException changed =
            Assert.Throws<TextureSourceChangedException>(() => TextureSource.RequireCurrent(texture));
        Assert.Contains("changed", changed.Message, StringComparison.OrdinalIgnoreCase);

        File.Delete(path);
        TextureSourceChangedException unavailable =
            Assert.Throws<TextureSourceChangedException>(() => TextureSource.RequireCurrent(texture));
        Assert.Contains("unavailable", unavailable.Message, StringComparison.OrdinalIgnoreCase);
    }

    private string SourcePath()
    {
        string path = Path.Combine(_root, $"{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, new byte[8]);
        return path;
    }

    private static TextureEntry Texture(string path, SourceRevision? revision)
    {
        TextureFormat format = TextureFormats.FromKey(0x001B);
        BitmapHead head = new(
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
        DpcEntry row = new(0x1111, BitmapHead.ClassHash, 0, 0, 8, 0, 8, 0, 0);
        return new TextureEntry(path, row, head) { Revision = revision };
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }
}
