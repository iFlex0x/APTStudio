// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

/// <summary>
/// One archive-discovery policy for every whole-game catalog: enumerate
/// <c>*.DPC</c> under the profile's asset roots, skip reparse-point
/// subdirectories with a typed diagnostic, and report missing required roots as
/// unavailable. Optional roots that disappeared after game detection are not
/// failures.
/// </summary>
public static class AssetFileEnumeration
{
    private const string ArchivePattern = "*.DPC";

    public static List<string> EnumerateDpcFiles(
        string baseRoot,
        IReadOnlyList<string> assetRoots,
        List<CatalogFailure> failures,
        CancellationToken cancellationToken,
        Action<string>? directoryEntered = null,
        IReadOnlyList<string>? requiredRoots = null)
    {
        ArgumentNullException.ThrowIfNull(baseRoot);
        ArgumentNullException.ThrowIfNull(assetRoots);
        ArgumentNullException.ThrowIfNull(failures);

        cancellationToken.ThrowIfCancellationRequested();

        string baseRootPath = Path.GetFullPath(baseRoot);
        HashSet<string> anchors = new(StringComparer.OrdinalIgnoreCase)
        {
            baseRootPath,
        };
        foreach (string root in assetRoots)
        {
            anchors.Add(Path.GetFullPath(Path.Combine(baseRootPath, root)));
        }

        List<string> files = new();
        List<CatalogFailure> pendingFailures = new();
        void ReportMissingRoot(string path) =>
            pendingFailures.Add(new CatalogFailure(
                path,
                $"{path} could not be enumerated: directory was not found.")
            {
                Kind = CatalogFailureKind.Unavailable,
            });

        foreach (string root in assetRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string rootPath = Path.GetFullPath(Path.Combine(baseRootPath, root));
            bool requiredRoot = requiredRoots is not null
                && requiredRoots.Contains(root, StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(rootPath))
            {
                // Required roots were present at detection, so a later absence
                // makes the inventory incomplete. Optional roots are allowed to
                // disappear without turning a valid listing into a failure.
                if (requiredRoot)
                {
                    ReportMissingRoot(rootPath);
                }

                continue;
            }

            Stack<string> pendingDirectories = new();
            pendingDirectories.Push(rootPath);
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = pendingDirectories.Pop();
                bool isRoot = string.Equals(
                    directory, rootPath, StringComparison.OrdinalIgnoreCase);
                cancellationToken.ThrowIfCancellationRequested();

                // Run the callback before any enumeration catch so its own
                // IO/unauthorized failures propagate instead of becoming
                // directory diagnostics. It can also delete or swap the
                // directory before the entry checks below.
                directoryEntered?.Invoke(directory);
                cancellationToken.ThrowIfCancellationRequested();

                List<string> directoryFiles = new();
                List<string> subdirectories = new();
                try
                {
                    if (!anchors.Contains(directory))
                    {
                        FileAttributes attributes = File.GetAttributes(directory);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            // A reparse point is a traversal decision, not a
                            // read failure. The typed row stays available for
                            // diagnostics, but the CLI excludes Skipped rows
                            // from failed: and does not turn a successful
                            // listing into exit 2.
                            pendingFailures.Add(new CatalogFailure(
                                directory,
                                $"Skipped reparse-point directory (not traversed): '{directory}'")
                            {
                                Kind = CatalogFailureKind.Skipped,
                            });
                            continue;
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (string file in Directory.EnumerateFiles(
                        directory,
                        ArchivePattern,
                        SearchOption.TopDirectoryOnly))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        directoryFiles.Add(file);
                    }
                    cancellationToken.ThrowIfCancellationRequested();

                    foreach (string subdirectory in Directory.EnumerateDirectories(
                        directory,
                        "*",
                        SearchOption.TopDirectoryOnly))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        subdirectories.Add(subdirectory);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (FileNotFoundException)
                {
                    if (isRoot && requiredRoot)
                    {
                        ReportMissingRoot(rootPath);
                    }

                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    if (isRoot && requiredRoot)
                    {
                        ReportMissingRoot(rootPath);
                    }

                    continue;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    pendingFailures.Add(new CatalogFailure(
                        directory,
                        $"{directory} could not be enumerated: {ex.Message}")
                    {
                        Kind = CatalogFailureKind.Read,
                    });
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                foreach (string file in directoryFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    files.Add(file);
                }

                foreach (string subdirectory in subdirectories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pendingDirectories.Push(subdirectory);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        files.Sort(static (left, right) =>
        {
            int order = StringComparer.OrdinalIgnoreCase.Compare(left, right);
            return order != 0 ? order : StringComparer.Ordinal.Compare(left, right);
        });
        cancellationToken.ThrowIfCancellationRequested();
        failures.AddRange(pendingFailures);
        return files;
    }
}
