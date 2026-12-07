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
    private Quaternion?[]? _sampleTracks;
    private SkinPoseBuffer? _poseBuffer;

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
        AnimationSkeletonOccurrence? skeletonOccurrence = null,
        MeshBodyResolver? meshBodies = null)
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
        SkeletonBodyResolver skeletons = new(catalog.Entries);
        SkeletonBodyResolution skeletonResolution = skeletonOccurrence is null
            ? skeletons.Resolve(skeletonRoot, cancellationToken)
            : skeletons.Resolve(
                skeletonRoot,
                skeletonOccurrence.ArchivePath,
                skeletonOccurrence.Offset,
                cancellationToken);
        if (skeletonResolution.Kind == BodyOccurrenceKind.Ambiguous)
        {
            throw new AmbiguousBodyException(
                $"skeleton 0x{skeletonRoot:X16} is ambiguous. "
                + string.Join(" ", skeletonResolution.Diagnostics));
        }

        if (!skeletonResolution.IsResolved || skeletonResolution.Skeleton is null)
        {
            throw new InvalidDataException(string.Join(" ", skeletonResolution.Diagnostics));
        }

        List<string> diagnostics = new(skeletonResolution.Diagnostics);
        SkeletonData skeleton = skeletonResolution.Skeleton;
        MeshBodyResolver bodyResolver = meshBodies ?? new MeshBodyResolver(assets);

        Dictionary<ulong, MeshOccurrenceReadResult> meshes = new();
        MeshOccurrenceReadResult Projection(ulong hash)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (meshes.TryGetValue(hash, out MeshOccurrenceReadResult? cached))
            {
                return cached;
            }

            MeshOccurrenceReadResult result = MeshOccurrenceReader.ReadProjection(
                bodyResolver, hash, cancellationToken);
            MeshOccurrenceFailure? failure = MeshOccurrencePolicy.Apply(
                result, MeshOccurrenceHandling.RequiredGeometry);
            if (failure is not null)
            {
                meshes.Add(hash, result);
                return result;
            }

            diagnostics.AddRange(
                result.Diagnostics.Select(
                    diagnostic => $"mesh 0x{hash:X16}: {diagnostic}"));
            meshes.Add(hash, result);
            return result;
        }

        MeshGeometry? Geometry(ulong hash) => Projection(hash).Geometry;
        int? Verts(ulong hash) => Geometry(hash)?.Positions.Length;

        SkinData skin;
        using (FileStream stream = new(
            skinRow.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            skin = SkinDecoder.Read(
                stream, skinRow.BodyArchivePath, skinRow.Row, Verts, cancellationToken,
                meshShape: hash => Projection(hash).Surface?.SkinShape);
        }

        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, Geometry);
        return new PoseScene(
            deformer, skeleton, deformer.Deform(null), diagnostics.ToArray());
    }

    // A selected catalog row is exact occurrence authority and is used as-is.
    // A hash-only request is logical resolution: it groups physical bodies and
    // refuses ambiguity instead of choosing one. The installed corpus has
    // thousands of shared animation hashes whose bodies differ, so collapsing
    // that distinction would silently change which bytes play.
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

        BodyOccurrenceIndex bodies = BodyOccurrenceIndex.Create(matches);
        BodyOccurrenceResolution resolution = BodyOccurrenceResolver.Resolve(
            AssetClass.Animation,
            hash,
            bodies.Find(AssetClass.Animation, hash),
            ProbeAnimation);
        if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
        {
            throw new AmbiguousBodyException(
                $"animation 0x{hash:X16} is ambiguous. "
                + string.Join(" ", resolution.Diagnostics));
        }

        if (!resolution.IsResolved || resolution.RepresentativeRow is not { } entry)
        {
            throw BodyUnavailable(matches[0]);
        }

        return entry;
    }

    internal static InvalidDataException BodyUnavailable(AssetEntry entry) =>
        new($"{Path.GetFileName(entry.BodyArchivePath)} 0x{entry.NameHash:X16}: " +
            $"{entry.BodyError ?? "the body is unavailable."}");

    private static string? ProbeAnimation(AssetEntry entry)
    {
        try
        {
            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _ = AnimationDecoder.ReadBody(stream, entry.BodyArchivePath, entry.Row);
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    public AnimationClipBinding BindAnimation(AnimationClip clip)
    {
        Binding = AnimationClipBinding.Create(clip, Skeleton);
        _sampleTracks = new Quaternion?[Binding.BoneCount];
        return Binding;
    }

    public MeshGeometry Deform(int frame)
    {
        if (Binding is null)
        {
            return BindPose;
        }

        int clamped = Math.Clamp(frame, 0, Binding.FrameCount - 1);
        _sampleTracks ??= new Quaternion?[Binding.BoneCount];
        Binding.SampleTracksInto(_sampleTracks, clamped);
        return Deformer.DeformAbsoluteTracks(_sampleTracks);
    }

    /// <summary>
    /// Deforms one frame into a reusable buffer. The returned positions change
    /// on the next call, so callers must apply them before advancing again.
    /// </summary>
    public SkinPoseBuffer DeformPose(int frame)
    {
        if (Binding is null)
        {
            throw new InvalidOperationException(
                "Bind an animation clip before deforming a pose frame.");
        }

        int clamped = Math.Clamp(frame, 0, Binding.FrameCount - 1);
        _sampleTracks ??= new Quaternion?[Binding.BoneCount];
        Binding.SampleTracksInto(_sampleTracks, clamped);
        _poseBuffer ??= Deformer.CreatePoseBuffer();
        Deformer.DeformAbsoluteTracksInto(_poseBuffer, _sampleTracks);
        return _poseBuffer;
    }
}
