// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.ArchiveExplorer;

internal static class ArchiveScope
{
    internal static bool Contains(string path, string? scope)
    {
        if (scope is not { Length: > 0 })
        {
            return true;
        }

        if (path.Equals(scope, StringComparison.Ordinal))
        {
            return true;
        }

        string prefix = scope.EndsWith(Path.DirectorySeparatorChar)
            ? scope
            : scope + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }
}
