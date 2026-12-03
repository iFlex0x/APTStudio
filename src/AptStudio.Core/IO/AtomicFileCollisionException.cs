// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.IO;

// The no-overwrite move lost a race with another writer that created the
// target first. Callers can retry with a different name; unrelated IO failures
// are not this type.
public sealed class AtomicFileCollisionException : IOException
{
    public AtomicFileCollisionException(string targetPath, IOException innerException)
        : base(Describe(targetPath), innerException)
    {
        TargetPath = targetPath;
    }

    public string TargetPath { get; }

    private static string Describe(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        return $"The target already exists: '{targetPath}'.";
    }
}
