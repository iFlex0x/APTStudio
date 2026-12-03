// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class CliCatalogFailures
{
    // A skipped reparse point is a traversal decision, not a read failure. The
    // typed enumeration still reports it for diagnostics, but it must not turn a
    // successful listing into a partial-failure exit.
    internal static int FailedCount(IReadOnlyList<CatalogFailure> failures) =>
        failures.Count(failure => failure.Kind != CatalogFailureKind.Skipped);
}
