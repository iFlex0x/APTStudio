// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Games;

public static class GameFolderGuard
{
    // Bounds cycles that span several links, where each link still resolves on
    // its own.
    private const int MaxReparseDepth = 64;

    // Indeterminate counts as inside so an unresolved spelling is never
    // treated as safe.
    public static bool IsInside(string root, string folder) =>
        Classify(root, folder) != GameFolderClassification.Outside;

    // Path-only policy: resolve reparse points before comparing, and fail closed on
    // unresolved paths. A concurrent replacement, hardlink or spelling alias can evade it.
    internal static GameFolderClassification Classify(string root, string folder) =>
        Classify(root, folder, ResolveReparseTarget);

    internal static GameFolderClassification Classify(
        string root,
        string folder,
        LinkTargetResolver resolveLinkTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(resolveLinkTarget);

        try
        {
            (string lexicalRoot, string traversalRoot) = Canonicalize(root, resolveLinkTarget);
            (string lexicalFolder, string traversalFolder) = Canonicalize(folder, resolveLinkTarget);

            // Windows collapses "." and ".." in the DOS path before following a
            // reparse point; a component-wise walk applies them to the link
            // target instead. A destination counts as inside if either model
            // puts it there.
            if (Compare(Trim(lexicalRoot), Trim(lexicalFolder))
                || Compare(Trim(traversalRoot), Trim(traversalFolder)))
            {
                return GameFolderClassification.Inside;
            }

            return GameFolderClassification.Outside;
        }
        catch (UnresolvablePathException)
        {
            return GameFolderClassification.Indeterminate;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or IOException or System.Security.SecurityException)
        {
            return GameFolderClassification.Indeterminate;
        }
    }

    internal delegate string? LinkTargetResolver(string path, FileAttributes attributes);

    private static bool Compare(string root, string candidate)
    {
        if (candidate.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string prefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string Trim(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // DOS-path normalization and a component walk are both computed because
    // neither reading can be ruled out for a later write.
    private static (string Lexical, string Traversal) Canonicalize(
        string path,
        LinkTargetResolver resolveLinkTarget)
    {
        string qualified = Qualify(NormalizeSpelling(path));
        return (
            ResolveComponents(
                GetLexicalPath(qualified),
                resolveLinkTarget,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                DotResolution.Lexical,
                0),
            ResolveComponents(
                qualified,
                resolveLinkTarget,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                DotResolution.Traversal,
                0));
    }

    private static string GetLexicalPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or IOException or System.Security.SecurityException)
        {
            throw new UnresolvablePathException($"Cannot normalize path '{path}'.", ex);
        }
    }

    private static string Qualify(string path)
    {
        if (Path.IsPathFullyQualified(path))
        {
            return path;
        }

        if (path.Length >= 2 && IsDirectorySeparator(path[0]) && IsDirectorySeparator(path[1]))
        {
            throw new UnresolvablePathException($"Incomplete UNC path is not supported: '{path}'.");
        }

        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            // "C:folder" is relative to the per-drive current directory, which
            // Windows keeps separately from Environment.CurrentDirectory.
            throw new UnresolvablePathException($"Drive-relative path is not supported: '{path}'.");
        }

        if (path.Length > 0 && IsDirectorySeparator(path[0]))
        {
            string? currentDriveRoot = Path.GetPathRoot(Environment.CurrentDirectory);
            if (string.IsNullOrEmpty(currentDriveRoot))
            {
                throw new UnresolvablePathException(
                    $"Cannot determine the current drive root for '{path}'.");
            }

            return Path.Combine(
                currentDriveRoot,
                path.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        return Path.Combine(Environment.CurrentDirectory, path);
    }

    private static string NormalizeSpelling(string path)
    {
        string normalized = path.Replace(
            Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (normalized.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            // \??\C:\... reaches the real volume but never compares equal to a
            // DOS root.
            throw new UnresolvablePathException(
                $"NT object-manager paths are not supported: '{path}'.");
        }

        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string extended = normalized[4..];
            if (extended.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                // \\?\UNC\server\share is the extended form of \\server\share.
                return @"\\" + extended[4..];
            }

            if (extended.Length > 2
                && char.IsAsciiLetter(extended[0])
                && extended[1] == ':'
                && IsDirectorySeparator(extended[2]))
            {
                return extended;
            }

            throw new UnresolvablePathException(
                $"Unsupported extended path prefix in '{path}'.");
        }

        if (normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new UnresolvablePathException($"Device paths are not supported: '{path}'.");
        }

        return normalized;
    }

    private static bool IsDirectorySeparator(char value) =>
        value == Path.DirectorySeparatorChar || value == Path.AltDirectorySeparatorChar;

    // Resolves existing components from the root down; a missing component
    // suspends physical inspection until ".." returns to an existing ancestor.
    private static string ResolveComponents(
        string path,
        LinkTargetResolver resolveLinkTarget,
        HashSet<string> resolving,
        DotResolution dots,
        int depth)
    {
        if (depth > MaxReparseDepth)
        {
            throw new UnresolvablePathException(
                $"Reparse point chain is too deep: '{path}'.");
        }

        if (!resolving.Add(path))
        {
            throw new UnresolvablePathException($"Reparse point cycle at '{path}'.");
        }

        try
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
            {
                throw new UnresolvablePathException($"Path has no root: '{path}'.");
            }

            string current = root;
            string[] components = path[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            bool missing = false;
            for (int index = 0; index < components.Length; index++)
            {
                string component = components[index];
                if (component == ".")
                {
                    continue;
                }

                if (component == "..")
                {
                    current = Parent(current);
                    // A parent reached by ".." may exist even when the component
                    // just popped did not; inspection resumes there.
                    missing = !PathExists(current);
                    continue;
                }

                string candidate = Path.Combine(current, component);
                if (missing)
                {
                    current = candidate;
                    continue;
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(candidate);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    missing = true;
                    current = candidate;
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException
                    or System.Security.SecurityException)
                {
                    throw new UnresolvablePathException(
                        $"Cannot inspect path component '{candidate}'.", ex);
                }

                if ((attributes & FileAttributes.ReparsePoint) == 0)
                {
                    current = candidate;
                    continue;
                }

                string? target;
                try
                {
                    target = resolveLinkTarget(candidate, attributes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException
                    or System.Security.SecurityException)
                {
                    throw new UnresolvablePathException(
                        $"Cannot resolve reparse point '{candidate}'.", ex);
                }

                if (target is null)
                {
                    throw new UnresolvablePathException(
                        $"Reparse point has no resolvable target: '{candidate}'.");
                }

                current = ResolveTarget(
                    candidate,
                    target,
                    resolveLinkTarget,
                    resolving,
                    dots,
                    depth + 1);
            }

            return current;
        }
        finally
        {
            resolving.Remove(path);
        }
    }

    private static string Parent(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(parent) ? path : parent;
    }

    private static bool PathExists(string path) =>
        Directory.Exists(path) || File.Exists(path);

    private static string ResolveTarget(
        string linkPath,
        string target,
        LinkTargetResolver resolveLinkTarget,
        HashSet<string> resolving,
        DotResolution dots,
        int depth)
    {
        string targetPath = NormalizeSpelling(target);
        if (!Path.IsPathFullyQualified(targetPath))
        {
            string? linkDirectory = Path.GetDirectoryName(linkPath);
            if (linkDirectory is null)
            {
                throw new UnresolvablePathException(
                    $"Cannot resolve relative link target '{target}' for '{linkPath}'.");
            }

            targetPath = Path.Combine(linkDirectory, targetPath);
        }

        targetPath = Qualify(targetPath);
        if (dots == DotResolution.Lexical)
        {
            targetPath = GetLexicalPath(targetPath);
        }

        return ResolveComponents(targetPath, resolveLinkTarget, resolving, dots, depth);
    }

    private static string? ResolveReparseTarget(string path, FileAttributes attributes)
    {
        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
    }

    private enum DotResolution
    {
        Lexical,

        // The component walk applies "." and ".." to whatever it has reached,
        // including a reparse point target.
        Traversal,
    }

    private sealed class UnresolvablePathException : Exception
    {
        public UnresolvablePathException(string message)
            : base(message)
        {
        }

        public UnresolvablePathException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}

internal enum GameFolderClassification
{
    Outside,
    Inside,
    Indeterminate,
}
