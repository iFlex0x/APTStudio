// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Games;

namespace AptStudio.Core.Tests.Games;

public sealed class GameBuildInfoTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aptstudio-build-tests", Guid.NewGuid().ToString("N"));

    public GameBuildInfoTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ClassifiesSupportedFileVersion()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.3.0.0", null);

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Equal("1.3.0.0", build.DisplayVersion);
    }

    [Fact]
    public void UsesProductVersionWhenFileVersionIsMissing()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata(null, "1.3.0.0");

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Equal("1.3.0.0", build.DisplayVersion);
    }

    [Fact]
    public void UsesProductVersionWhenFileVersionIsWhitespace()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("   ", "1.3.0.0");

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Null(build.FileVersion);
        Assert.Equal("1.3.0.0", build.DisplayVersion);
    }

    [Fact]
    public void ClassifiesDifferentVersionAsUnsupported()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.4.0.0", null);

        Assert.Equal(GameBuildStatus.Unsupported, build.Status);
    }

    // The installed retail executable reports FileVersion 1.0.0.0 and
    // ProductVersion 1.3.0.0. The product version is the build identity here.
    [Fact]
    public void ClassifiesRetailFileAndProductVersionPairAsSupported()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.0.0.0", "1.3.0.0");

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Equal("1.3.0.0", build.DisplayVersion);
    }

    [Fact]
    public void ProductVersionTakesPrecedenceOverFileVersion()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.3.0.0", "1.4.0.0");

        Assert.Equal(GameBuildStatus.Unsupported, build.Status);
        Assert.Equal("1.4.0.0", build.DisplayVersion);
    }

    [Fact]
    public void FallsBackToFileVersionWhenProductVersionIsUnparseable()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.3.0.0", "dev-build");

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Equal("1.3.0.0", build.DisplayVersion);
    }

    [Theory]
    [InlineData("1.3.0", GameBuildStatus.Supported)]
    [InlineData("1.3.0.0", GameBuildStatus.Supported)]
    [InlineData("1.3.0.1", GameBuildStatus.Unsupported)]
    [InlineData("1.3", GameBuildStatus.Unsupported)]
    public void ClassifiesSupportedProductVersionShapes(string product, GameBuildStatus expected)
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata(null, product);

        Assert.Equal(expected, build.Status);
        Assert.Equal(product, build.DisplayVersion);
    }

    [Fact]
    public void ConflictingProductAndFileVersionsRemainUnsupported()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata("1.3.0.0", "1.0.0.0");

        Assert.Equal(GameBuildStatus.Unsupported, build.Status);
        Assert.Equal("1.0.0.0", build.DisplayVersion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ClassifiesEmptyMetadataAsUnknown(string? metadata)
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata(metadata, metadata);

        Assert.Equal(GameBuildStatus.Unknown, build.Status);
        Assert.Null(build.DisplayVersion);
    }

    [Theory]
    [InlineData("dev-build")]
    [InlineData("1.3.0.0.0")]
    public void ClassifiesUnparseableMetadataAsUnknown(string metadata)
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata(metadata, null);

        Assert.Equal(GameBuildStatus.Unknown, build.Status);
    }

    [Fact]
    public void TrimsMetadata()
    {
        GameBuildInfo build = GameBuildInfo.FromMetadata(" 1.3.0.0 ", " 1.3.0.0 ");

        Assert.Equal(GameBuildStatus.Supported, build.Status);
        Assert.Equal("1.3.0.0", build.FileVersion);
        Assert.Equal("1.3.0.0", build.ProductVersion);
    }

    [Fact]
    public void DetectsInstallWithUnknownBuild()
    {
        CreateInstall(File.WriteAllBytes);

        Assert.True(GameProfile.TryDetect(_root, out GameProfile? profile, out string? error), error);
        Assert.NotNull(profile);
        Assert.Equal(GameBuildStatus.Unknown, profile.Build.Status);
        Assert.Null(profile.Build.DisplayVersion);
    }

    [Fact]
    public void DetectsInstallWithDifferentBuildMetadata()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "AptStudio.Core.dll");
        Assert.True(File.Exists(source), $"{source} was not built.");
        string executable = Path.Combine(_root, "Resonance.exe");
        File.Copy(source, executable);
        foreach (string folder in new[] { "DATAS", "FONT", "LEVELS" })
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));
        }

        FileVersionInfo info = FileVersionInfo.GetVersionInfo(executable);
        Version? productVersion = Version.TryParse(info.ProductVersion?.Trim(), out Version? product)
            ? product
            : null;
        Version? fileVersion = Version.TryParse(info.FileVersion?.Trim(), out Version? file)
            ? file
            : null;
        Version? detected = productVersion ?? fileVersion;
        GameBuildStatus expected = detected is null
            ? GameBuildStatus.Unknown
            : detected == new Version(1, 3, 0, 0) || detected == new Version(1, 3, 0)
                ? GameBuildStatus.Supported
                : GameBuildStatus.Unsupported;

        Assert.True(GameProfile.TryDetect(_root, out GameProfile? profile, out string? error), error);
        Assert.NotNull(profile);
        Assert.Equal(expected, profile.Build.Status);
        Assert.Equal(
            string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion.Trim(),
            profile.Build.FileVersion);
    }

    private void CreateInstall(Action<string, byte[]> writeExecutable)
    {
        writeExecutable(Path.Combine(_root, "Resonance.exe"), []);
        foreach (string folder in new[] { "DATAS", "FONT", "LEVELS" })
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));
        }
    }
}
