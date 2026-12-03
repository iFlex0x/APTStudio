// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using System.Runtime.CompilerServices;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Assets;

public sealed class AssetIdentityTests : IDisposable
{
    private static readonly DateTime FirstWriteTimeUtc =
        new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly DateTime SecondWriteTimeUtc =
        new(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));

    public AssetIdentityTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void BodyKeyNormalizesFullPath()
    {
        RequireWindowsPathSemantics();
        string expected = Path.GetFullPath(Path.Combine(_root, "body.dpc"));
        string[] spellings =
        [
            expected,
            Path.Combine(_root, ".", "body.dpc"),
            Path.Combine(_root, "unused", "..", "body.dpc"),
            expected.Replace('\\', '/'),
        ];

        foreach (string spelling in spellings)
        {
            Assert.True(
                BodyKey.TryCreate(spelling, 128, out BodyKey key, out string? error),
                error);
            Assert.Equal(expected, key.FullPath);
            Assert.Equal(128, key.Offset);
            Assert.Null(error);
        }
    }

    [Fact]
    public void BodyKeyIgnoresPathCase()
    {
        RequireWindowsPathSemantics();
        string lower = Path.Combine(_root, "shared.dpc");
        string upper = Path.Combine(_root, "SHARED.DPC");

        Assert.True(BodyKey.TryCreate(lower, 64, out BodyKey first, out string? firstError), firstError);
        Assert.True(BodyKey.TryCreate(upper, 64, out BodyKey second, out string? secondError), secondError);

        Assert.True(first.Equals(second));
        Assert.True(first.Equals((object)second));
        Assert.False(first.Equals(null));
        Assert.True(first == second);
        Assert.False(first != second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());

        HashSet<BodyKey> keys = new() { first, second };
        Assert.Single(keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\body.dpc")]
    [InlineData("\\body.dpc")]
    [InlineData("C:body.dpc")]
    public void BodyKeyRejectsUnrootedPath(string? path)
    {
        RequireWindowsPathSemantics();

        Assert.False(BodyKey.TryCreate(path, 0, out BodyKey key, out string? error));
        Assert.Equal(default, key);
        Assert.NotNull(error);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void BodyKeyRejectsNegativeOffset()
    {
        RequireWindowsPathSemantics();
        string path = Path.Combine(_root, "body.dpc");

        Assert.False(BodyKey.TryCreate(path, -1, out BodyKey key, out string? error));
        Assert.Equal(default, key);
        Assert.NotNull(error);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void BodyKeySeparatesOffsets()
    {
        RequireWindowsPathSemantics();
        string path = Path.Combine(_root, "body.dpc");

        Assert.True(BodyKey.TryCreate(path, 128, out BodyKey first, out string? firstError), firstError);
        Assert.True(BodyKey.TryCreate(path, 256, out BodyKey second, out string? secondError), secondError);
        Assert.True(BodyKey.TryCreate(path, 128, out BodyKey duplicate, out string? duplicateError), duplicateError);

        Assert.NotEqual(first, second);
        Assert.True(first != second);
        Assert.False(first == second);
        Assert.Equal(first, duplicate);
        Assert.Equal(first.GetHashCode(), duplicate.GetHashCode());

        HashSet<BodyKey> keys = new() { first, second, duplicate };
        Assert.Equal(2, keys.Count);
    }

    [Fact]
    public void BodyKeyDefaultIsNullSafeAndInvalid()
    {
        RequireWindowsPathSemantics();
        BodyKey invalid = default;

        Assert.Equal(string.Empty, invalid.FullPath);
        Assert.Equal(0, invalid.Offset);
        Assert.True(invalid.Equals(default(BodyKey)));
        Assert.True(invalid.Equals((object)default(BodyKey)));
        Assert.False(invalid.Equals(null));
        Assert.False(invalid.Equals("not a body key"));
        Assert.True(invalid == default);
        Assert.False(invalid != default);
        Assert.Equal(invalid.GetHashCode(), default(BodyKey).GetHashCode());

        Assert.True(
            BodyKey.TryCreate(Path.Combine(_root, "body.dpc"), 0, out BodyKey valid, out string? error),
            error);
        Assert.False(valid == default);
        Assert.True(valid != default);
        Assert.NotEqual(default, valid);
    }

    [Fact]
    public void RevisionCapturesOpenStreamLengthAndFileTimestamp()
    {
        byte[] content = [1, 2, 3, 4, 5];
        string path = WriteBody("body.dpc", content, FirstWriteTimeUtc);

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));

        Assert.Equal(stream.Length, revision.Length);
        Assert.Equal(content.Length, revision.Length);
        Assert.Equal(FirstWriteTimeUtc, revision.LastWriteTimeUtc);
        Assert.Equal(DateTimeKind.Utc, revision.LastWriteTimeUtc.Kind);
        Assert.NotEqual(default, revision);
        Assert.True(revision.Matches(path));
    }

    [Fact]
    public void RevisionDetectsLengthChangeWithPreservedTimestamp()
    {
        string path = WriteBody("body.dpc", [1, 2, 3, 4], FirstWriteTimeUtc);
        SourceRevision revision = CaptureRevision(path);

        using (FileStream append = new(path, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            append.WriteByte(0xAA);
        }

        File.SetLastWriteTimeUtc(path, FirstWriteTimeUtc);
        Assert.Equal(FirstWriteTimeUtc, File.GetLastWriteTimeUtc(path));
        Assert.Equal(5, new FileInfo(path).Length);
        Assert.False(revision.Matches(path));
    }

    [Fact]
    public void RevisionDetectsTimestampChange()
    {
        string path = WriteBody("body.dpc", [1, 2, 3, 4], FirstWriteTimeUtc);
        SourceRevision revision = CaptureRevision(path);

        File.SetLastWriteTimeUtc(path, SecondWriteTimeUtc);
        Assert.Equal(SecondWriteTimeUtc, File.GetLastWriteTimeUtc(path));
        Assert.False(revision.Matches(path));

        SourceRevision updated = CaptureRevision(path);
        Assert.Equal(SecondWriteTimeUtc, updated.LastWriteTimeUtc);
        Assert.True(updated.Matches(path));
    }

    [Fact]
    public void RevisionDoesNotMatchMissingFile()
    {
        string path = WriteBody("body.dpc", [1, 2, 3, 4], FirstWriteTimeUtc);
        SourceRevision revision = CaptureRevision(path);

        File.Delete(path);
        Assert.False(File.Exists(path));
        Assert.False(revision.Matches(path));
    }

    [Fact]
    public void RevisionRejectsMissingOrInvalidTimestampAndPath()
    {
        string path = WriteBody("body.dpc", [1, 2, 3, 4], FirstWriteTimeUtc);
        long length = new FileInfo(path).Length;

        Assert.False(new SourceRevision(length, DateTime.MinValue).Matches(path));
        // Windows cannot store the 1601 missing sentinel as a real file
        // timestamp (a zero FILETIME means "no change"), so the Matches guard
        // cannot be isolated with a real file; the invalid revision must still
        // fail closed.
        Assert.False(new SourceRevision(length, DateTime.FromFileTimeUtc(0)).Matches(path));
        Assert.False(default(SourceRevision).Matches(path));
        Assert.False(
            new SourceRevision(length, FirstWriteTimeUtc).Matches(Path.Combine(_root, "missing.dpc")));

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.False(SourceRevision.TryCapture(
            stream, Path.Combine(_root, "missing.dpc"), out SourceRevision missing));
        Assert.Equal(default, missing);
        Assert.False(SourceRevision.TryCapture(stream, "", out SourceRevision empty));
        Assert.Equal(default, empty);
        Assert.False(SourceRevision.TryCapture(stream, "bad\0path", out SourceRevision invalid));
        Assert.Equal(default, invalid);
    }

    [Fact]
    public void SourceRevisionTryCreateRejectsSentinelAndNegativeLength()
    {
        Assert.False(SourceRevision.TryCreate(-1, FirstWriteTimeUtc, out SourceRevision negative));
        Assert.Equal(default, negative);
        Assert.False(SourceRevision.TryCreate(0, DateTime.MinValue, out SourceRevision minimum));
        Assert.Equal(default, minimum);
        Assert.False(SourceRevision.TryCreate(
            8, DateTime.FromFileTimeUtc(0), out SourceRevision missing));
        Assert.Equal(default, missing);

        Assert.True(SourceRevision.TryCreate(8, FirstWriteTimeUtc, out SourceRevision valid));
        Assert.Equal(8, valid.Length);
        Assert.Equal(FirstWriteTimeUtc, valid.LastWriteTimeUtc);
        Assert.True(valid.IsUsable);
    }

    [Fact]
    public void RevisionDoesNotProveContentIdentity()
    {
        string path = WriteBody("body.dpc", [1, 2, 3, 4], FirstWriteTimeUtc);
        SourceRevision revision = CaptureRevision(path);

        File.WriteAllBytes(path, [9, 8, 7, 6]);
        File.SetLastWriteTimeUtc(path, FirstWriteTimeUtc);
        Assert.Equal(FirstWriteTimeUtc, File.GetLastWriteTimeUtc(path));
        Assert.Equal(4, new FileInfo(path).Length);

        // Documented weakness: same length and timestamp, different content.
        Assert.True(revision.Matches(path));
    }

    [Fact]
    public void AssetEntryKeepsSixParameterConstructorAndDeconstruct()
    {
        ConstructorInfo constructor = Assert.Single(typeof(AssetEntry).GetConstructors());
        Assert.Equal(6, constructor.GetParameters().Length);
        ParameterInfo[] parameters = constructor.GetParameters();
        Assert.Equal(
            [typeof(string), typeof(string), typeof(bool), typeof(DpcEntry), typeof(BitmapHead), typeof(string)],
            parameters.Select(parameter => parameter.ParameterType).ToArray());

        string?[] expectedNames =
            ["ArchivePath", "BodyArchivePath", "IsExternal", "Row", "Bitmap", "BodyError"];
        string?[] parameterNames = parameters.Select(parameter => parameter.Name).ToArray();
        Assert.Equal(expectedNames, parameterNames);

        MethodInfo deconstruct = typeof(AssetEntry).GetMethod(nameof(AssetEntry.Deconstruct))
            ?? throw new InvalidOperationException("AssetEntry.Deconstruct is missing.");
        Assert.Equal(6, deconstruct.GetParameters().Length);
        Assert.Equal(
            parameters.Select(parameter => parameter.ParameterType).ToArray(),
            deconstruct.GetParameters().Select(parameter =>
                parameter.ParameterType.IsByRef
                    ? parameter.ParameterType.GetElementType()
                        ?? throw new InvalidOperationException(
                            "AssetEntry.Deconstruct has a by-ref parameter without an element type.")
                    : parameter.ParameterType).ToArray());
        string?[] deconstructNames = deconstruct.GetParameters()
            .Select(parameter => parameter.Name)
            .ToArray();
        Assert.Equal(parameterNames, deconstructNames);

        PropertyInfo revision = typeof(AssetEntry).GetProperty(nameof(AssetEntry.Revision))
            ?? throw new InvalidOperationException("AssetEntry.Revision is missing.");
        Assert.Equal(typeof(SourceRevision?), revision.PropertyType);
        MethodInfo setter = revision.SetMethod
            ?? throw new InvalidOperationException("AssetEntry.Revision has no setter.");
        Assert.True(setter.IsPublic);
        Assert.Contains(
            typeof(IsExternalInit),
            setter.ReturnParameter.GetRequiredCustomModifiers());
    }

    [Fact]
    public void AssetEntryRevisionParticipatesInRecordEqualityAndToString()
    {
        DpcEntry row = new(0x1111, AssetClass.Bitmap, 0x9999, 300, 132, 0, 132, 0, 0);
        AssetEntry withoutRevision = new("A.DPC", "A.DPC", false, row, null, null);
        AssetEntry withRevision = withoutRevision with
        {
            Revision = new SourceRevision(4, FirstWriteTimeUtc),
        };

        Assert.False(withoutRevision.Revision.HasValue);
        Assert.True(withRevision.Revision.HasValue);
        Assert.NotEqual(withoutRevision, withRevision);
        Assert.False(withoutRevision.Equals(withRevision));

        string withoutText = withoutRevision.ToString();
        string withText = withRevision.ToString();
        Assert.Contains("Revision", withText);
        Assert.NotEqual(withoutText, withText);
    }

    [Fact]
    public void BodyKeyPhysicalComparerSeparatesCaseVariantsAndOffsets()
    {
        RequireWindowsPathSemantics();
        string lower = Path.Combine(_root, "shared.dpc");
        string upper = Path.Combine(_root, "SHARED.DPC");
        Assert.True(
            BodyKey.TryCreate(lower, 64, out BodyKey first, out string? firstError), firstError);
        Assert.True(
            BodyKey.TryCreate(upper, 64, out BodyKey second, out string? secondError), secondError);

        Assert.True(first.Equals(second));
        Assert.False(BodyKey.PhysicalComparer.Equals(first, second));
        HashSet<BodyKey> physical = new(BodyKey.PhysicalComparer) { first, second };
        Assert.Equal(2, physical.Count);

        Assert.True(
            BodyKey.TryCreate(
                Path.Combine(_root, ".", "shared.dpc"),
                64,
                out BodyKey dot,
                out string? dotError),
            dotError);
        Assert.True(
            BodyKey.TryCreate(
                lower.Replace('\\', '/'),
                64,
                out BodyKey slash,
                out string? slashError),
            slashError);
        Assert.True(BodyKey.PhysicalComparer.Equals(first, dot));
        Assert.True(BodyKey.PhysicalComparer.Equals(first, slash));

        Assert.True(
            BodyKey.TryCreate(lower, 128, out BodyKey otherOffset, out string? offsetError),
            offsetError);
        Assert.False(BodyKey.PhysicalComparer.Equals(first, otherOffset));
    }

    private string WriteBody(string name, byte[] content, DateTime lastWriteTimeUtc)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
        Assert.Equal(lastWriteTimeUtc, File.GetLastWriteTimeUtc(path));
        return path;
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static void RequireWindowsPathSemantics()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "BodyKey uses Windows path comparison semantics and cannot be verified here.");
        }
    }
}
