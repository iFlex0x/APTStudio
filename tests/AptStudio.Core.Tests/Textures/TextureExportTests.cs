// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Images;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Textures;

public sealed class TextureExportTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"apts-texture-{Guid.NewGuid():N}");
    private readonly string _archive;
    private readonly string _gameRoot;
    private readonly string _output;

    public TextureExportTests()
    {
        _archive = Path.Combine(_root, "source.dpc");
        _gameRoot = Path.Combine(_root, "game");
        _output = Path.Combine(_root, "output");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_gameRoot);
        Directory.CreateDirectory(_output);
        File.WriteAllBytes(_archive, DpcTestData.Build());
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
    public void ProductExportsRequireAValidatedDestination()
    {
        MethodInfo[] methods = typeof(TextureExport)
            .GetMethods(BindingFlags.Public | BindingFlags.Static);

        Assert.All(methods, method => Assert.DoesNotContain(
            method.GetParameters(),
            parameter => parameter.ParameterType == typeof(string)));

        MethodInfo export = Assert.Single(
            methods, method => method.Name == nameof(TextureExport.ExportPng));
        Assert.Equal(2, export.GetParameters().Length);
        Assert.Equal(typeof(OutputDestination), export.GetParameters()[1].ParameterType);

        MethodInfo[] writes = methods
            .Where(method => method.Name == nameof(TextureExport.WritePng))
            .ToArray();
        Assert.Equal(2, writes.Length);
        Assert.All(writes, write => Assert.Equal(
            typeof(OutputDestination), write.GetParameters()[1].ParameterType));
        Assert.Contains(writes, write => write.GetParameters().Length == 2);
        Assert.Contains(writes, write => write.GetParameters().Length == 5);

        MethodInfo encodePng = Assert.Single(
            methods, method => method.Name == nameof(TextureExport.EncodePng));
        Assert.Equal(typeof(byte[]), encodePng.ReturnType);
        Assert.Equal(typeof(TextureEntry), Assert.Single(encodePng.GetParameters()).ParameterType);

        MethodInfo encode = Assert.Single(
            typeof(PngWriter).GetMethods(BindingFlags.Public | BindingFlags.Static),
            method => method.Name == nameof(PngWriter.EncodeRgba));
        Assert.DoesNotContain(
            encode.GetParameters(),
            parameter => parameter.ParameterType == typeof(OutputDestination));
    }

    [Fact]
    public void WritesPngForLongDestinationName()
    {
        TextureEntry texture = Texture();
        int budget = 259 - (_output.Length + 1);
        Assert.True(budget >= 150, "the test folder leaves no room for the long-name case.");
        string name = new string('x', budget - 37) + "-" + Guid.NewGuid().ToString("N") + ".png";
        string target = Path.Combine(_output, name);

        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        DecodedTexture image = TextureExport.ExportPng(texture, destination);

        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(259, target.Length);
        Assert.True(File.Exists(target));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(target)[..4]);
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void ReplacesExistingFile()
    {
        TextureEntry texture = Texture();
        string target = Path.Combine(_output, "replace.png");
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        File.WriteAllText(target, "old");

        TextureExport.ExportPng(texture, destination);
        long first = new FileInfo(target).Length;
        TextureExport.ExportPng(texture, destination);

        Assert.Equal(first, new FileInfo(target).Length);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(target)[..4]);
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void ProductExportsMatchPngWriterBytes()
    {
        TextureEntry texture = Texture();
        string first = Path.Combine(_output, "first.png");
        string second = Path.Combine(_output, "second.png");
        OutputDestination firstDestination = OutputDestination.Create(
            _gameRoot, first, overwrite: true);
        OutputDestination secondDestination = OutputDestination.Create(
            _gameRoot, second, overwrite: true);

        DecodedTexture image = TextureExport.ExportPng(texture, firstDestination);
        TextureExport.WritePng(texture, secondDestination);
        byte[] expected = PngWriter.EncodeRgba(image.Rgba, image.Width, image.Height);

        Assert.Equal(expected, File.ReadAllBytes(first));
        Assert.Equal(expected, File.ReadAllBytes(second));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void GuardedWriteRunsCallbacksOnTheStreamingPath()
    {
        TextureEntry texture = Texture();
        string target = Path.Combine(_output, "guarded.png");
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        byte[] expected = TextureExport.EncodePng(texture);
        int commitChecks = 0;
        int moveAuthorities = 0;

        TextureExport.WritePng(
            texture,
            destination,
            beforeCommit: () => commitChecks++,
            beforeMove: () =>
            {
                moveAuthorities++;
                return new MemoryStream();
            });

        Assert.Equal(2, commitChecks);
        Assert.Equal(1, moveAuthorities);
        Assert.Equal(expected, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void GuardedWriteFailureAfterTempPreservesTheTarget()
    {
        TextureEntry texture = Texture();
        string target = Path.Combine(_output, "guarded-failure.png");
        byte[] sentinel = [31, 32, 33];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        int commitChecks = 0;
        IOException injected = new("stop after temp");

        IOException error = Assert.Throws<IOException>(() => TextureExport.WritePng(
            texture,
            destination,
            beforeCommit: () =>
            {
                if (++commitChecks == 2)
                {
                    throw injected;
                }
            }));

        Assert.Same(injected, error);
        Assert.Equal(2, commitChecks);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void EncodePngReturnsBytesWithoutWriting()
    {
        TextureEntry texture = Texture();

        byte[] png = TextureExport.EncodePng(texture);

        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_output));
    }

    [Fact]
    public void ChangedSourceAfterRevisionCapturePreservesExistingTarget()
    {
        string source = Path.Combine(_root, "standalone.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);
        string target = Path.Combine(_output, "sentinel.png");
        byte[] sentinel = [1, 2, 3, 4];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);

        File.WriteAllBytes(source, new byte[9]);

        Assert.ThrowsAny<IOException>(() => TextureExport.WritePng(texture, destination));
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void TimestampOnlyTouchAfterCapturePreservesExistingTarget()
    {
        string source = Path.Combine(_root, "timestamp.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);
        string target = Path.Combine(_output, "timestamp.png");
        byte[] sentinel = [5, 6, 7];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);

        File.SetLastWriteTimeUtc(source, revision.LastWriteTimeUtc.AddSeconds(1));

        Assert.ThrowsAny<IOException>(() => TextureExport.WritePng(texture, destination));
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void DeletedSourceAfterCapturePreservesExistingTarget()
    {
        string source = Path.Combine(_root, "deleted.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);
        string target = Path.Combine(_output, "deleted.png");
        byte[] sentinel = [8, 9, 10];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);

        File.Delete(source);

        Assert.ThrowsAny<IOException>(() => TextureExport.WritePng(texture, destination));
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void CommitCheckBeforeTempCreationLeavesNoDestination()
    {
        string source = Path.Combine(_root, "before-temp.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        TextureEntry texture = StandaloneTexture(source, CaptureRevision(source));
        string nested = Path.Combine(_output, "before-temp");
        string target = Path.Combine(nested, "out.png");
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        int checks = 0;

        Assert.Throws<TextureSourceChangedException>(() => TextureExport.WritePng(
            texture,
            destination,
            _ => ++checks == 1));

        Assert.Equal(2, checks);
        Assert.False(Directory.Exists(nested));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void CommitCheckAfterTempWriteRemovesTheTempAndPreservesTheTarget()
    {
        string source = Path.Combine(_root, "after-temp.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        TextureEntry texture = StandaloneTexture(source, CaptureRevision(source));
        string target = Path.Combine(_output, "after-temp.png");
        byte[] sentinel = [11, 12, 13];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        int checks = 0;

        Assert.Throws<TextureSourceChangedException>(() => TextureExport.WritePng(
            texture,
            destination,
            _ => ++checks <= 2));

        Assert.Equal(3, checks);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void OpenedHandleMismatchIsRejected()
    {
        string source = Path.Combine(_root, "opened.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        TextureEntry texture = StandaloneTexture(source, CaptureRevision(source));
        string target = Path.Combine(_output, "opened.png");
        byte[] sentinel = [14, 15, 16];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        bool mutated = false;

        Assert.Throws<TextureSourceChangedException>(() => TextureExport.WritePng(
            texture,
            destination,
            _ =>
            {
                if (!mutated)
                {
                    mutated = true;
                    File.WriteAllBytes(source, new byte[40]);
                }

                return true;
            }));

        Assert.True(mutated);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void SameLengthTimestampPreservedReplacementExportsCurrentBytes()
    {
        string source = Path.Combine(_root, "same-length.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);

        byte[] first = TextureExport.EncodePng(texture);

        // A BC1 block with both endpoints at 0xFFFF and zero indices decodes to opaque white.
        File.WriteAllBytes(
            source, StandaloneBytes([0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00]));
        File.SetLastWriteTimeUtc(source, revision.LastWriteTimeUtc);
        byte[] second = TextureExport.EncodePng(texture);

        byte[] expectedWhite = Enumerable.Repeat((byte)0xFF, 4 * 4 * 4).ToArray();
        Assert.NotEqual(first, second);
        Assert.Equal(PngWriter.EncodeRgba(expectedWhite, 4, 4), second);

        // Documented limitation: the weak revision cannot see this replacement.
    }

    [Fact]
    public void HeaderChangeAfterCapturePreservesExistingTarget()
    {
        string source = Path.Combine(_root, "header-change.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);
        string target = Path.Combine(_output, "header-change.png");
        byte[] sentinel = [17, 18, 19];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);

        byte[] changed = StandaloneBytes(new byte[8]);
        changed[0x08] ^= 0xFF;
        File.WriteAllBytes(source, changed);
        File.SetLastWriteTimeUtc(source, revision.LastWriteTimeUtc);

        Assert.ThrowsAny<IOException>(() => TextureExport.WritePng(texture, destination));
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void NullRevisionExportsCurrentBytesWithoutIdentityClaim()
    {
        string source = Path.Combine(_root, "no-revision.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        TextureEntry texture = StandaloneTexture(source, revision: null);

        byte[] first = TextureExport.EncodePng(texture);

        File.WriteAllBytes(
            source, StandaloneBytes(Enumerable.Repeat((byte)0x2A, 8).ToArray()));
        byte[] second = TextureExport.EncodePng(texture);

        // A null revision means there is no captured detector to compare.
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void InvalidOutputPathIsRejectedBeforeTheSourceIsRead()
    {
        string invalid = Path.Combine(
            Path.GetTempPath(), $"apts-{Guid.NewGuid():N}\0.png");

        Assert.Throws<ArgumentException>(
            () => OutputDestination.Create(_gameRoot, invalid, overwrite: true));
    }

    [Fact]
    public void MissingSourceWithMissingOutputDirectoryCreatesNoDirectory()
    {
        TextureEntry texture = Texture();
        TextureEntry missing = new(
            Path.Combine(Path.GetTempPath(), $"apts-missing-{Guid.NewGuid():N}.dpc"),
            texture.Row,
            texture.Head);
        string outputRoot = Path.Combine(
            Path.GetTempPath(), $"apts-export-{Guid.NewGuid():N}");
        string target = Path.Combine(outputRoot, "nested", "out.png");
        try
        {
            OutputDestination destination = OutputDestination.Create(
                _gameRoot, target, overwrite: true);

            Assert.Throws<FileNotFoundException>(
                () => TextureExport.ExportPng(missing, destination));

            Assert.False(Directory.Exists(outputRoot));
        }
        finally
        {
            if (Directory.Exists(outputRoot))
            {
                Directory.Delete(outputRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ExportPngPreservesExistingTargetWhenSourceChangedBeforeOpen()
    {
        string source = Path.Combine(_root, "export-changed.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        SourceRevision revision = CaptureRevision(source);
        TextureEntry texture = StandaloneTexture(source, revision);
        string target = Path.Combine(_output, "export-changed.png");
        byte[] sentinel = [21, 22, 23];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);

        File.WriteAllBytes(source, new byte[9]);

        Assert.ThrowsAny<IOException>(() => TextureExport.ExportPng(texture, destination));
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    [Fact]
    public void CancellationAfterTempWritePreservesExistingTarget()
    {
        string source = Path.Combine(_root, "cancel-after-temp.bin");
        File.WriteAllBytes(source, StandaloneBytes(new byte[8]));
        TextureEntry texture = StandaloneTexture(source, CaptureRevision(source));
        string target = Path.Combine(_output, "cancel-after-temp.png");
        byte[] sentinel = [24, 25, 26];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            _gameRoot, target, overwrite: true);
        int checks = 0;

        Assert.Throws<OperationCanceledException>(() => TextureExport.WritePng(
            texture,
            destination,
            _ =>
            {
                if (++checks == 3)
                {
                    throw new OperationCanceledException();
                }

                return true;
            }));

        Assert.Equal(3, checks);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_output, ".apts-*.tmp"));
    }

    private TextureEntry Texture()
    {
        DpcArchive archive = DpcArchive.Open(_archive);
        return TextureScanner.Scan(archive)[0];
    }

    private static TextureEntry StandaloneTexture(string path, SourceRevision? revision)
    {
        byte[] header = BitmapTestData.Header(
            4, 4, 1, stored: 8, key: 0x001B, storage: BitmapStorage.Raw, bodySize: 12);
        BitmapHead head = BitmapHead.Parse(header, "test");
        DpcEntry row = new(
            0x1111,
            BitmapHead.ClassHash,
            0x2222,
            0,
            (uint)(BitmapHead.HeaderSize + 12),
            0,
            12,
            0,
            0);
        return new TextureEntry(path, row, head) { Revision = revision };
    }

    private static byte[] StandaloneBytes(byte[] payload)
    {
        Assert.Equal(8, payload.Length);
        byte[] bytes = new byte[BitmapHead.HeaderSize + 12];
        BitmapTestData.Header(
            4, 4, 1, stored: 8, key: 0x001B, storage: BitmapStorage.Raw, bodySize: 12)
            .CopyTo(bytes, 0);
        payload.CopyTo(bytes, BitmapHead.HeaderSize);
        return bytes;
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }
}
