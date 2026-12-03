// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Games;

public static class GameFolderGuard
{
    // ResolveLinkTarget rejects direct cycles. This also bounds cycles that
    // cross several target paths, where each individual link is resolvable.
    private const int MaxReparseDepth = 64;

    // Public callers need a yes/no answer only. Indeterminate counts as inside
    // so an unresolved spelling is never treated as safe.
    public static bool IsInside(string root, string folder) =>
        Classify(root, folder) != GameFolderClassification.Outside;

    // Path-only policy. Existing reparse points are resolved to their final
    // targets before the comparison. Logical-in/physical-out is intentional: a
    // logical path under the root that resolves outside is classified outside
    // when both read models agree, because the write reaches the resolved
    // object, not the link location. The reverse, a path outside the root that
    // resolves inside, is classified inside and refused; when the two models
    // disagree, the union is refused.
    //
    // Residual limits: this check inspects paths, then the caller writes later,
    // so a concurrent process can replace a checked directory or leaf with a
    // junction or symlink (TOCTOU). Hardlinked files cannot be distinguished by
    // path. 8.3 short names, SUBST and other drive mappings, UNC loopback or
    // administrative shares, volume aliases and DFS names are compared by
    // spelling, not file identity. Closing those gaps needs handle-relative I/O
    // and file identity checks; this guard does neither.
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
            // target instead. The guard cannot know which model a later caller
            // uses, so a destination counts as inside if either model puts it
            // there. Refusing the union is the fail-closed choice.
            if (Compare(Trim(lexicalRoot), Trim(lexicalFolder))
                || Compare(Trim(traversalRoot), Trim(traversalFolder)))
            {
                return GameFolderClassification.Inside;
            }

            return GameFolderClassification.Outside;
        }
        catch (UnresolvablePathException)
        {
            // Unknown spellings and links that exist but cannot be resolved are
            // indeterminate rather than compared as ordinary paths.
            return GameFolderClassification.Indeterminate;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or IOException or System.Security.SecurityException)
        {
            // Malformed, too-long and IO-rejected spellings are indeterminate
            // rather than thrown at the export boundary.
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

    // Windows collapses "." and ".." in a DOS path before following reparse
    // points, while a component-wise consumer can apply ".." to the link
    // target. Neither reading can be ruled out for a later write, so both are
    // computed: DOS-path normalization and a walk that keeps "." and ".."
    // until it reaches them.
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
            // Refuse rather than resolve it against the wrong folder.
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
            // The NT object-manager prefix reaches real volumes: on Windows,
            // File.GetAttributes/WriteAllText with "\??\C:\..." act on C:\...
            // even though the spelling never compares equal to a DOS root.
            throw new UnresolvablePathException(
                $"NT object-manager paths are not supported: '{path}'.");
        }

        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string extended = normalized[4..];
            if (extended.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                // \\?\UNC\server\share is the extended form of
                // \\server\share; compare it in the ordinary UNC spelling.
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

    // Resolves every existing component from the root down in walk order. A
    // missing component suspends physical inspection because nothing beneath it
    // can be a reparse point, but ".." can return to an existing ancestor, at
    // which point inspection resumes. Components still below a missing path are
    // applied lexically while "." and ".." keep updating the state.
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
                    // A parent reached by ".." may exist even when the
                    // component just popped did not. Resume physical inspection
                    // so links after the traversal are still resolved.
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
        // Windows collapses "." and ".." in the DOS path before any reparse
        // point is followed.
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
