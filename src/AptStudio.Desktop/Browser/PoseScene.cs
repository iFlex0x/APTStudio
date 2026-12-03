// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

internal sealed class PoseScene
{
    private PoseScene(
        SkinDeformer deformer,
        SkeletonData skeleton,
        MeshGeometry bindPose,
        IReadOnlyList<string> diagnostics)
    {
        Deformer = deformer;
        Skeleton = skeleton;
        BindPose = bindPose;
        Diagnostics = diagnostics;
    }

    public SkinDeformer Deformer { get; }

    public SkeletonData Skeleton { get; }

    public MeshGeometry BindPose { get; }

    public IReadOnlyList<string> Diagnostics { get; }

    public AnimationClipBinding? Binding { get; private set; }

    public static PoseScene Load(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skinRow,
        ulong skeletonRoot,
        CancellationToken cancellationToken,
        AnimationSkeletonOccurrence? skeletonOccurrence = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(skinRow);
        if (!skinRow.BodyAvailable)
        {
            throw BodyUnavailable(skinRow);
        }

        SkeletonCatalog catalog = SkeletonCatalog.Load(
            profile, false, null, cancellationToken);
        List<SkeletonEntry> skeletonRows = catalog.Entries
            .Where(entry => entry.NameHash == skeletonRoot)
            .ToList();
        if (skeletonRows.Count == 0)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonRoot:X16} was not found.");
        }

        List<string> diagnostics = new();
        SkeletonData skeleton = ReadSkeleton(
            skeletonRows,
            skeletonRoot,
            skeletonOccurrence,
            diagnostics,
            cancellationToken);

        Dictionary<ulong, List<AssetEntry>> meshRows = new();
        foreach (AssetEntry entry in assets)
        {
            if (entry.ClassHash != AssetClass.Mesh)
            {
                continue;
            }

            if (!meshRows.TryGetValue(entry.NameHash, out List<AssetEntry>? rows))
            {
                rows = [];
                meshRows.Add(entry.NameHash, rows);
            }

            rows.Add(entry);
        }

        Dictionary<ulong, MeshGeometry?> meshes = new();
        MeshGeometry? Geometry(ulong hash)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (meshes.TryGetValue(hash, out MeshGeometry? cached))
            {
                return cached;
            }

            if (!meshRows.TryGetValue(hash, out List<AssetEntry>? rows))
            {
                // A missing catalog row is the existing unknown-count case.
                // An unavailable catalog row is not the same thing: opening its
                // nominal path can substitute the metadata archive for a body.
                return null;
            }

            MeshGeometry mesh = ReadMesh(rows, hash, diagnostics, cancellationToken);
            meshes.Add(hash, mesh);
            return mesh;
        }

        int? Verts(ulong hash) => Geometry(hash)?.Positions.Length;

        SkinData skin;
        using (FileStream stream = new(
            skinRow.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            skin = SkinDecoder.Read(stream, skinRow.BodyArchivePath, skinRow.Row, Verts);
        }

        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, Geometry);
        return new PoseScene(
            deformer, skeleton, deformer.Deform(null), diagnostics.ToArray());
    }

    internal static AssetEntry ResolveAnimation(
        IReadOnlyList<AssetEntry> assets,
        AssetEntry? selected,
        ulong hash)
    {
        if (selected is not null && selected.NameHash == hash)
        {
            if (selected.ClassHash != AssetClass.Animation)
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(selected.ArchivePath)} 0x{hash:X16} is not an Animation_Z row.");
            }

            if (!selected.BodyAvailable)
            {
                throw BodyUnavailable(selected);
            }

            return selected;
        }

        List<AssetEntry> matches = assets
            .Where(row => row.ClassHash == AssetClass.Animation && row.NameHash == hash)
            .ToList();
        if (matches.Count == 0)
        {
            throw new InvalidDataException($"no Animation_Z row named 0x{hash:X16}.");
        }

        AssetEntry? available = matches
            .Where(row => row.BodyAvailable)
            .OrderBy(row => row.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return available ?? throw BodyUnavailable(matches[0]);
    }

    internal static InvalidDataException BodyUnavailable(AssetEntry entry) =>
        new($"{Path.GetFileName(entry.BodyArchivePath)} 0x{entry.NameHash:X16}: " +
            $"{entry.BodyError ?? "the body is unavailable."}");

    private static SkeletonData ReadSkeleton(
        List<SkeletonEntry> rows,
        ulong skeletonRoot,
        AnimationSkeletonOccurrence? skeletonOccurrence,
        List<string> diagnostics,
        CancellationToken cancellationToken)
    {
        List<List<SkeletonEntry>> bodies = GroupByPhysical(
            rows, row => (row.ArchivePath, row.Offset));

        if (skeletonOccurrence is not null)
        {
            List<SkeletonEntry> selected = rows
                .Where(row =>
                    row.Offset == skeletonOccurrence.Offset
                    && string.Equals(
                        Path.GetFullPath(row.ArchivePath),
                        Path.GetFullPath(skeletonOccurrence.ArchivePath),
                        StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (selected.Count == 0)
            {
                throw new InvalidDataException(
                    $"skeleton 0x{skeletonRoot:X16} selected occurrence " +
                    $"{skeletonOccurrence.ArchivePath}@{skeletonOccurrence.Offset:X} " +
                    "is not in the current catalog.");
            }

            return ReadSkeletonOccurrence(
                selected, skeletonRoot, cancellationToken);
        }

        List<(SkeletonEntry Entry, SkeletonData Skeleton)> decodable = new();
        List<string> failures = new();
        foreach (List<SkeletonEntry> body in bodies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SkeletonData skeleton = ReadSkeletonOccurrence(
                    body, skeletonRoot, cancellationToken);
                decodable.Add((body[0], skeleton));
            }
            catch (InvalidDataException error)
            {
                failures.Add(error.Message);
            }
        }

        if (decodable.Count == 0)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonRoot:X16} has no decodable occurrence. " +
                string.Join(" ", failures));
        }

        if (decodable.Count > 1)
        {
            string detail = string.Join(
                ", ",
                decodable.Select(item =>
                    $"{item.Entry.ArchivePath}@{item.Entry.Offset}"));
            throw new InvalidDataException(
                $"skeleton 0x{skeletonRoot:X16} is ambiguous: {detail}. " +
                "No occurrence was selected.");
        }

        (SkeletonEntry selectedEntry, SkeletonData selectedSkeleton) = decodable[0];
        if (bodies.Count > 1)
        {
            // Only one physical body decoded. This is an available-body fallback,
            // not evidence that it is the occurrence the skin intended.
            diagnostics.Add(
                $"skeleton 0x{skeletonRoot:X16} has {bodies.Count} distinct occurrences; " +
                $"using the only decodable occurrence at " +
                $"{selectedEntry.ArchivePath}@{selectedEntry.Offset:X}. " +
                string.Join(" ", failures));
        }

        return selectedSkeleton;
    }

    private static SkeletonData ReadSkeletonOccurrence(
        List<SkeletonEntry> rows,
        ulong skeletonRoot,
        CancellationToken cancellationToken)
    {
        List<string> errors = [];
        foreach (SkeletonEntry row in rows
            .OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Offset))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using FileStream stream = new(
                    row.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return SkeletonDecoder.Read(stream, row.ArchivePath, row.Hit);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                errors.Add($"{row.ArchivePath}@{row.Offset}: {ex.Message}");
            }
        }

        throw new InvalidDataException(
            $"skeleton 0x{skeletonRoot:X16} has no decodable occurrence. " +
            string.Join(" ", errors));
    }

    private static MeshGeometry ReadMesh(
        List<AssetEntry> rows,
        ulong hash,
        List<string> diagnostics,
        CancellationToken cancellationToken)
    {
        List<AssetEntry> available = rows
            .Where(row => row.BodyAvailable)
            .ToList();
        if (available.Count == 0)
        {
            string detail = string.Join(
                " ",
                rows.Select(row =>
                    $"{row.ArchivePath}@{row.Row.BodyOffset} " +
                    $"(body {row.BodyArchivePath}): {row.BodyError}"));
            throw new InvalidDataException(
                $"mesh 0x{hash:X16} is unavailable. {detail}");
        }

        List<List<AssetEntry>> bodies = GroupByPhysical(
            available, row => (row.BodyArchivePath, row.Row.BodyOffset));
        List<(AssetEntry Entry, MeshGeometry Mesh)> decodable = new();
        List<string> failures = new();
        foreach (List<AssetEntry> body in bodies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                MeshGeometry mesh = ReadMeshOccurrence(body, hash, cancellationToken);
                decodable.Add((body[0], mesh));
            }
            catch (InvalidDataException error)
            {
                failures.Add(error.Message);
            }
        }

        if (decodable.Count == 0)
        {
            throw new InvalidDataException(
                $"mesh 0x{hash:X16} has no decodable occurrence. " +
                string.Join(" ", failures));
        }

        if (decodable.Count > 1)
        {
            string detail = string.Join(
                ", ",
                decodable.Select(item =>
                    $"{item.Entry.ArchivePath}@{item.Entry.Row.BodyOffset} " +
                    $"(body {item.Entry.BodyArchivePath})"));
            throw new InvalidDataException(
                $"mesh 0x{hash:X16} is ambiguous: {detail}. " +
                "No occurrence was selected.");
        }

        (AssetEntry selectedEntry, MeshGeometry selectedMesh) = decodable[0];
        if (bodies.Count > 1)
        {
            diagnostics.Add(
                $"mesh 0x{hash:X16} has {bodies.Count} distinct occurrences; " +
                $"using the only decodable occurrence at " +
                $"{selectedEntry.ArchivePath}@{selectedEntry.Row.BodyOffset} " +
                $"(body {selectedEntry.BodyArchivePath}).");
        }

        int unavailable = rows.Count - available.Count;
        if (unavailable > 0)
        {
            diagnostics.Add(
                $"mesh 0x{hash:X16} has {unavailable} unavailable occurrence(s); " +
                $"using {selectedEntry.ArchivePath}@{selectedEntry.Row.BodyOffset}.");
        }

        return selectedMesh;
    }

    private static MeshGeometry ReadMeshOccurrence(
        List<AssetEntry> rows,
        ulong hash,
        CancellationToken cancellationToken)
    {
        List<string> errors = [];
        foreach (AssetEntry row in rows
            .OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Row.BodyOffset))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using FileStream stream = new(
                    row.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                MeshData data = MeshDecoder.Read(stream, row.BodyArchivePath, row.Row);
                return data.Streams.Count == 0
                    ? new MeshGeometry([], [], Vector3.Zero, Vector3.Zero)
                    : data.ToGeometry();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException or NotSupportedException)
            {
                errors.Add(
                    $"{row.ArchivePath}@{row.Row.BodyOffset}: {ex.Message}");
            }
        }

        throw new InvalidDataException(
            $"mesh 0x{hash:X16} has no decodable occurrence. " +
            string.Join(" ", errors));
    }

    private static List<List<T>> GroupByPhysical<T>(
        IEnumerable<T> rows,
        Func<T, (string Path, long Offset)> key)
    {
        List<List<T>> groups = [];
        Dictionary<(string Path, long Offset), List<T>> byKey =
            new(PhysicalBodyComparer.Instance);
        foreach (T row in rows)
        {
            (string path, long offset) = key(row);
            (string Path, long Offset) normalized = (Path.GetFullPath(path), offset);
            if (!byKey.TryGetValue(normalized, out List<T>? group))
            {
                group = [];
                byKey.Add(normalized, group);
                groups.Add(group);
            }

            group.Add(row);
        }

        return groups;
    }

    public AnimationClipBinding BindAnimation(AnimationClip clip)
    {
        Binding = AnimationClipBinding.Create(clip, Skeleton);
        return Binding;
    }

    public MeshGeometry Deform(int frame)
    {
        if (Binding is null)
        {
            return BindPose;
        }

        int clamped = Math.Clamp(frame, 0, Binding.FrameCount - 1);
        return Deformer.DeformAbsoluteTracks(Binding.SampleTracks(clamped));
    }

    private sealed class PhysicalBodyComparer :
        IEqualityComparer<(string Path, long Offset)>
    {
        public static PhysicalBodyComparer Instance { get; } = new();

        public bool Equals(
            (string Path, long Offset) left,
            (string Path, long Offset) right) =>
            left.Offset == right.Offset
            && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, long Offset) value) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.Path),
                value.Offset);
    }
}
