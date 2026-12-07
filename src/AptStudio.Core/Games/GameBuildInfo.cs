// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace AptStudio.Core.Games;

public enum GameBuildStatus
{
    Supported,
    Unsupported,
    Unknown
}

// Recognized installation, supported build and unknown build metadata are three
// separate facts. Detection keeps accepting a recognized Resonance root so a
// storefront or patch that exposes different metadata can still be browsed; the
// build status is advisory until a measured corpus proves rejection is safe.
// ProductVersion is the product build identity; FileVersion is only a fallback
// when ProductVersion is absent or unparseable. The installed retail executable
// reports FileVersion 1.0.0.0 and ProductVersion 1.3.0.0, so preferring the file
// version would classify the supported build as unsupported.
public sealed record GameBuildInfo(
    GameBuildStatus Status,
    string? FileVersion,
    string? ProductVersion)
{
    public const string SupportedProductVersion = "1.3.0.0";

    private static readonly Version SupportedVersion = new(SupportedProductVersion);

    public string? DisplayVersion
    {
        get
        {
            string? product = Clean(ProductVersion);
            if (product is not null && Version.TryParse(product, out _))
            {
                return product;
            }

            string? file = Clean(FileVersion);
            if (file is not null && Version.TryParse(file, out _))
            {
                return file;
            }

            return product ?? file;
        }
    }

    public static GameBuildInfo FromMetadata(string? fileVersion, string? productVersion)
    {
        string? file = Clean(fileVersion);
        string? product = Clean(productVersion);
        Version? version = ParseVersion(product) ?? ParseVersion(file);
        if (version is null)
        {
            return new GameBuildInfo(GameBuildStatus.Unknown, file, product);
        }

        GameBuildStatus status = IsSupported(version)
            ? GameBuildStatus.Supported
            : GameBuildStatus.Unsupported;
        return new GameBuildInfo(status, file, product);
    }

    // 1.3.0 and 1.3.0.0 are the same release; a higher build or revision is a
    // different build. Mixed declarations are not guessed: ProductVersion wins
    // even when it conflicts with FileVersion.
    private static bool IsSupported(Version version) =>
        version.Major == SupportedVersion.Major
        && version.Minor == SupportedVersion.Minor
        && version.Build == SupportedVersion.Build
        && (version.Revision == -1 || version.Revision == SupportedVersion.Revision);

    private static Version? ParseVersion(string? value) =>
        value is not null && Version.TryParse(value, out Version? version) ? version : null;

    internal static GameBuildInfo Read(string executablePath)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(executablePath);
            return FromMetadata(info.FileVersion, info.ProductVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return new GameBuildInfo(GameBuildStatus.Unknown, null, null);
        }
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
