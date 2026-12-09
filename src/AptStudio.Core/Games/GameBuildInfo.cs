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

// ProductVersion is the build identity; the supported build reports
// FileVersion 1.0.0.0, so that value is only a fallback.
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
    // different build.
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
