// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class CliCatalogFailures
{
    // Reparse-point skips are diagnostic only; they do not fail the command.
    internal static int FailedCount(IReadOnlyList<CatalogFailure> failures) =>
        failures.Count(failure => failure.Kind != CatalogFailureKind.Skipped);

    internal static int Report(CliContext context, IReadOnlyList<CatalogFailure> failures)
    {
        foreach (CatalogFailure failure in failures)
        {
            string name = Path.GetFileName(failure.Path);
            context.Error.WriteLine(
                failure.Message.Contains(name, StringComparison.Ordinal)
                    ? failure.Message
                    : $"{name}: {failure.Message}");
        }

        return FailedCount(failures);
    }

    // A miss is definitive only if discovery completed.
    internal static string Missing(string description, ulong hash, int failed) =>
        failed == 0
            ? $"no {description} named 0x{hash:X16}."
            : $"no {description} named 0x{hash:X16} in an incomplete catalog; "
                + Incomplete(failed);

    internal static string Incomplete(int failed) =>
        $"{FailedCountText(failed)} were reported.";

    private static string FailedCountText(int failed) =>
        failed == 1 ? "1 discovery or archive failure" : $"{failed} discovery or archive failures";
}
