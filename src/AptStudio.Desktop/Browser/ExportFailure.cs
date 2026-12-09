// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;

namespace AptStudio.Desktop.Browser;

internal static class ExportFailure
{
    public static bool IsExpected(Exception exception) =>
        exception is InvalidDataException or NotSupportedException or IOException
            or UnauthorizedAccessException or ArgumentException
            or System.Security.SecurityException;

    public static string DescribeAudio(AudioEntry media, string? path, string reason)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(reason);

        return $"The Ogg file was not written.{NewLine}{NewLine}" +
            $"Audio: {media.IdText} · {media.PackName} · {media.Language}{NewLine}" +
            $"File: {Target(path)}{NewLine}{NewLine}" +
            reason;
    }

    private static string Target(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "(no file selected)" : path;

    private static string NewLine => Environment.NewLine;
}

internal readonly record struct BatchExportFailure(string FileName, string Path, string Reason);
