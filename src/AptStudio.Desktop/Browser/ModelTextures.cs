// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record ModelSkinContext(
    string ArchivePath,
    DpcEntry Row,
    int PartIndex,
    ulong MeshHash,
    string MeshOccurrenceArchivePath,
    string MeshBodyArchivePath,
    long MeshBodyOffset,
    IReadOnlyList<ulong> Packets)
{
    public string BodyArchivePath { get; init; } = string.Empty;

    public SourceRevision? Revision { get; init; }
}

internal sealed record ModelSurfaceContext(
    string MeshOccurrenceArchivePath,
    string MeshBodyArchivePath,
    long MeshBodyOffset,
    DpcEntry MeshRow,
    MeshSurface Surface,
    int? PartIndex,
    ModelSkinContext? Skin)
{
    public SourceRevision? MeshRevision { get; init; }
}

internal sealed record ModelSurfaceTextures(
    IReadOnlyList<ulong?> Materials,
    IReadOnlyList<DecodedTexture?> Textures)
{
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();

    public IReadOnlyList<int> HiddenDraws { get; init; } = Array.Empty<int>();

    public IReadOnlyList<int> NeutralDraws { get; init; } = Array.Empty<int>();

    public IReadOnlyList<int> AuxiliaryDraws { get; init; } = Array.Empty<int>();

    public ModelDependencyResolution? Evidence { get; init; }
}

internal sealed record ModelTextureSet(
    IReadOnlyList<ModelSurfaceTextures> Surfaces,
    long ResidentBytes,
    int DecodedTextures)
{
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
}

internal sealed class ModelTextures
{
    private const int PreviewDimension = 512;

    // A measured 74-part skin uses about 25 distinct 512 mips. The 32 MiB cap
    // covers that scale; each retained image uses at most 1 MiB after downscaling.
    internal const long ResidentLimit = 32L * 1024 * 1024;

    // Largest source mip decoded when no stored mip is at or below 512. The
    // RGBA allocation stays at or below 16 MiB; the retained preview is then
    // downscaled to PreviewDimension.
    private const long PreviewSourceBytes = 16L * 1024 * 1024;

    // LZ4 decoding materializes the full decompressed body plus a stored block.
    // 16 MiB keeps transient decode memory in the same order as retained images.
    internal const long DecodeBodyLimit = 16L * 1024 * 1024;

    private static long _nextCatalogToken;
    private readonly ModelDependencyResolver _dependencies;
    private readonly long _catalogToken;
    private readonly long _residentLimit;
    private readonly object _gate = new();
    private string? _cachedKey;
    private ModelTextureSet? _cachedSet;

    public ModelTextures(
        AssetCatalog assets,
        MaterialCatalog materials,
        BitmapBodyResolver? bitmapBodies = null)
        : this(assets, materials, ResidentLimit, bitmapBodies)
    {
    }

    internal ModelTextures(
        AssetCatalog assets,
        MaterialCatalog materials,
        long residentLimit,
        BitmapBodyResolver? bitmapBodies = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentOutOfRangeException.ThrowIfNegative(residentLimit);
        _catalogToken = Interlocked.Increment(ref _nextCatalogToken);
        _residentLimit = residentLimit;
        _dependencies = new ModelDependencyResolver(
            materials.Entries, assets.Entries, bitmapBodies);
    }

    internal static int ChooseMipForTest(BitmapHead head) => ChooseMip(head);

    public ModelTextureSet Resolve(
        ModelSurfaceContext context,
        CancellationToken cancellationToken = default) =>
        ResolveAll([context], cancellationToken);

    // Surfaces in one view share the 32 MiB residency budget. The preview worker owns the reads.
    public ModelTextureSet ResolveAll(
        IReadOnlyList<ModelSurfaceContext> contexts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        cancellationToken.ThrowIfCancellationRequested();
        string key = ScopeKey(contexts);
        lock (_gate)
        {
            if (_cachedKey == key
                && _cachedSet is { } cached
                && IsReusable(cached))
            {
                return cached;
            }
        }

        Session session = new(this, cancellationToken);
        ModelSurfaceTextures[] surfaces = new ModelSurfaceTextures[contexts.Count];
        for (int index = 0; index < contexts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            surfaces[index] = session.Resolve(contexts[index]);
        }

        ModelTextureSet result = new(
            surfaces, session.ResidentBytes, session.DecodedTextures)
        {
            Diagnostics = surfaces.SelectMany(surface => surface.Diagnostics).ToArray(),
        };

        lock (_gate)
        {
            _cachedKey = key;
            _cachedSet = result;
        }

        return result;
    }

    // Cached pixels may only be served when every bitmap that contributed to
    // them has a captured revision that still matches. A null revision is
    // best-effort for a first read but never authorizes reuse; otherwise a
    // same-path replacement could keep showing the old image.
    private static bool IsReusable(ModelTextureSet set)
    {
        HashSet<(string Path, long Length, long Ticks)> checkedBodies = new();
        foreach (ModelSurfaceTextures surface in set.Surfaces)
        {
            if (surface.Evidence is not { } evidence)
            {
                continue;
            }

            if (!ModelDependencyResolver.IsCurrent(evidence))
            {
                return false;
            }

            foreach (ModelDrawDependency draw in evidence.Draws)
            {
                foreach (AssetEntry candidate in draw.Texture.Candidates)
                {
                    (string Path, long Length, long Ticks) key = candidate.Revision is
                        { } revision
                            ? (candidate.BodyArchivePath, revision.Length,
                                revision.LastWriteTimeUtc.Ticks)
                            : (candidate.BodyArchivePath, -1, 0);
                    if (!checkedBodies.Add(key))
                    {
                        continue;
                    }

                    if (!TextureSource.IsVerifiedCurrent(
                        candidate.BodyArchivePath, candidate.Revision))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private string ScopeKey(IReadOnlyList<ModelSurfaceContext> contexts)
    {
        StringBuilder key = new();
        key.Append(_catalogToken).Append('|');
        foreach (ModelSurfaceContext context in contexts)
        {
            ArgumentNullException.ThrowIfNull(context);
            ModelSkinContext? skin = context.Skin;
            AppendOccurrence(
                key,
                context.MeshRow.NameHash,
                context.MeshOccurrenceArchivePath,
                context.MeshBodyArchivePath,
                context.MeshBodyOffset,
                context.MeshRow.CompressedSize,
                context.MeshRevision);
            key.Append('|')
                .Append(context.PartIndex?.ToString() ?? "none").Append('|')
                .Append(context.Surface.Draws.Count).Append('|')
                .Append(string.Join(",", context.Surface.SplitVertexCounts)).Append('|');
            foreach (ulong name in context.Surface.MaterialNames)
            {
                key.Append(name).Append(',');
            }

            if (skin is null)
            {
                key.Append("|none|");
            }
            else
            {
                key.Append("|skin|");
                AppendOccurrence(
                    key,
                    skin.Row.NameHash,
                    skin.ArchivePath,
                    skin.BodyArchivePath,
                    skin.Row.BodyOffset,
                    skin.Row.CompressedSize,
                    skin.Revision);
                key.Append('|')
                    .Append(skin.PartIndex).Append('|')
                    .Append(skin.MeshHash).Append('|');
                AppendOccurrence(
                    key,
                    skin.MeshHash,
                    skin.MeshOccurrenceArchivePath,
                    skin.MeshBodyArchivePath,
                    skin.MeshBodyOffset,
                    extent: 0,
                    revision: null);
                foreach (ulong packet in skin.Packets)
                {
                    key.Append(packet).Append(',');
                }
            }

            key.Append('\n');
        }

        return key.ToString();
    }

    private static void AppendOccurrence(
        StringBuilder key,
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset,
        long extent,
        SourceRevision? revision)
    {
        if (AssetOccurrenceKey.TryCreate(
            nameHash,
            archivePath,
            bodyArchivePath,
            bodyOffset,
            extent,
            revision,
            out AssetOccurrenceKey occurrence,
            out _))
        {
            key.Append(occurrence);
            return;
        }

        key.Append(nameHash).Append('|')
            .Append(archivePath).Append('|')
            .Append(bodyArchivePath).Append('|')
            .Append(bodyOffset).Append('|')
            .Append(extent).Append('|')
            .Append(revision?.Length ?? -1).Append('@')
            .Append(revision?.LastWriteTimeUtc.Ticks ?? 0);
    }

    private static int ChooseMip(BitmapHead head)
    {
        // The base-color policy is narrower than preview decode support, but it
        // is not a substitute for the header restrictions: cube, volume,
        // multi-surface and out-of-policy dimensions stay rejected.
        if (!TextureDecoder.CanDecodeMip0(head)
            || !TextureDecoder.CanUseAsBaseColor(head))
        {
            return -1;
        }

        int fallback = -1;
        long fallbackBytes = long.MaxValue;
        for (int mip = 0; mip < head.MipCount; mip++)
        {
            int width = Math.Max(1, head.Width >> mip);
            int height = Math.Max(1, head.Height >> mip);
            if (width <= PreviewDimension && height <= PreviewDimension)
            {
                return mip;
            }

            // Some installed textures are a single 1024/2048 mip. Decode the
            // smallest source that fits the bounded preview allocation and
            // downscale it instead of reporting a decodable key as unsupported.
            long bytes = (long)width * height * 4;
            if (bytes <= PreviewSourceBytes && bytes < fallbackBytes)
            {
                fallback = mip;
                fallbackBytes = bytes;
            }
        }

        return fallback;
    }

    private static ModelDependencyRequest? CreateRequest(ModelSurfaceContext context)
    {
        // The opened mesh extent and the catalog row must describe one body
        // before the surface is allowed to select dependencies.
        if (context.MeshBodyOffset != context.MeshRow.BodyOffset)
        {
            return null;
        }

        ModelSkinPartOccurrence? skinPart = null;
        if (context.Skin is { } skin)
        {
            if (context.PartIndex is not { } part || part != skin.PartIndex)
            {
                return null;
            }

            skinPart = new ModelSkinPartOccurrence(
                skin.Row.NameHash,
                skin.ArchivePath,
                skin.BodyArchivePath,
                skin.Row.BodyOffset,
                skin.PartIndex,
                skin.MeshHash,
                skin.MeshOccurrenceArchivePath,
                skin.MeshBodyArchivePath,
                skin.MeshBodyOffset,
                skin.Packets,
                skin.Revision);
        }

        return new ModelDependencyRequest(
            new ModelMeshOccurrence(
                context.MeshRow.NameHash,
                context.MeshOccurrenceArchivePath,
                context.MeshBodyArchivePath,
                context.MeshBodyOffset,
                context.MeshRow.BodyOffset,
                context.MeshRevision),
            context.Surface,
            skinPart);
    }

    // Resident pixels belong to the physical bitmap body, not to a logical
    // catalog row. Two archives can reference the same body with different
    // owning/archive names; sharing must ignore those while still matching the
    // extent, captured revision and parsed header that describe the bytes.
    internal static string BitmapBodyKey(AssetEntry entry)
    {
        string body = BodyKey.TryCreate(
            entry.BodyArchivePath,
            entry.Row.BodyOffset,
            out BodyKey key,
            out _)
            ? $"{key.FullPath}|{key.Offset}"
            : $"{entry.BodyArchivePath}|{entry.Row.BodyOffset}";
        string revision = entry.Revision is { } captured
            ? $"{captured.Length}@{captured.LastWriteTimeUtc.Ticks}"
            : "-";
        BitmapHead? head = entry.Bitmap;
        return $"{body}|{entry.Row.CompressedSize}|{revision}|"
            + $"{head?.NameHash ?? 0:X16}|{head?.LinkHash ?? 0:X16}|"
            + $"{head?.Kind ?? 0}|{head?.Width ?? 0}x{head?.Height ?? 0}|"
            + $"{head?.Surfaces ?? 0}|{head?.MipCount ?? 0}|"
            + $"{head?.Storage ?? 0}|{head?.StoredSize ?? 0}|"
            + $"{head?.BodySize ?? 0}|{head?.CompressedSize ?? 0}|"
            + $"{head?.FormatKeyRaw ?? 0:X4}";
    }

    private sealed record PaintedTexture(AssetEntry Source, DecodedTexture Image);

    private sealed class Session
    {
        private readonly ModelTextures _owner;
        private readonly CancellationToken _cancel;
        private readonly Dictionary<string, DecodedTexture> _resident = new(StringComparer.Ordinal);
        private long _residentBytes;
        private int _decodedTextures;

        public Session(ModelTextures owner, CancellationToken cancel)
        {
            _owner = owner;
            _cancel = cancel;
        }

        public long ResidentBytes => _residentBytes;

        public int DecodedTextures => _decodedTextures;

        public ModelSurfaceTextures Resolve(ModelSurfaceContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            _cancel.ThrowIfCancellationRequested();
            int drawCount = context.Surface.Draws.Count;
            ulong?[] materials = new ulong?[drawCount];
            DecodedTexture?[] textures = new DecodedTexture?[drawCount];
            List<int> hiddenDraws = new();
            List<int> neutralDraws = new();
            List<int> auxiliaryDraws = new();
            ModelDependencyRequest? request = CreateRequest(context);
            if (request is null)
            {
                return new ModelSurfaceTextures(materials, textures);
            }

            ModelDependencyResolution evidence = _owner._dependencies.Resolve(
                request, _cancel);
            HashSet<string> diagnostics = new(evidence.Diagnostics, StringComparer.Ordinal);
            if (!evidence.Ordered)
            {
                return new ModelSurfaceTextures(materials, textures)
                {
                    Diagnostics = diagnostics.ToArray(),
                    Evidence = evidence,
                };
            }

            foreach (ModelDrawDependency draw in evidence.Draws)
            {
                _cancel.ThrowIfCancellationRequested();
                if (draw.DrawIndex < 0 || draw.DrawIndex >= drawCount)
                {
                    continue;
                }

                materials[draw.DrawIndex] = draw.MaterialName;
                foreach (string diagnostic in draw.Diagnostics)
                {
                    diagnostics.Add(diagnostic);
                }

                foreach (string diagnostic in draw.Texture.Diagnostics)
                {
                    diagnostics.Add(diagnostic);
                }

                if (draw.IsTransparentPreview)
                {
                    hiddenDraws.Add(draw.DrawIndex);
                    diagnostics.Add(
                        $"draw {draw.DrawIndex} material 0x{draw.MaterialName:X16} "
                        + "is a transparent overlay; omitted from the opaque preview.");
                    continue;
                }

                PaintedTexture? painted = draw.Texture.Kind switch
                {
                    ModelTextureKind.Resolved => Paint(
                        draw.Texture.Selected, draw.Texture.Hash, diagnostics),
                    ModelTextureKind.ConflictingBitmap => PreviewEquivalent(
                        draw.Texture, diagnostics),
                    _ => null,
                };
                if (painted is null)
                {
                    continue;
                }

                bool neutral = IsNeutralWhite(painted);
                if (neutral
                    && context.Skin is not null
                    && context.Surface.HasAuxiliaryControlPattern)
                {
                    hiddenDraws.Add(draw.DrawIndex);
                    auxiliaryDraws.Add(draw.DrawIndex);
                    diagnostics.Add(
                        $"draw {draw.DrawIndex} material 0x{draw.MaterialName:X16} "
                        + "uses the neutral white bitmap and a control-mask vertex "
                        + "attribute; auxiliary effect overlay omitted from the "
                        + "visible-model preview. Include auxiliary overlays for complete geometry.");
                    continue;
                }

                DecodedTexture? resident = Reserve(
                    BitmapBodyKey(painted.Source),
                    painted.Image,
                    draw.Texture.Hash ?? painted.Source.NameHash,
                    diagnostics);
                if (resident is null)
                {
                    continue;
                }

                textures[draw.DrawIndex] = resident;
                if (neutral)
                {
                    neutralDraws.Add(draw.DrawIndex);
                    diagnostics.Add(
                        $"draw {draw.DrawIndex} material 0x{draw.MaterialName:X16} "
                        + "uses the verified neutral white bitmap; no established "
                        + "tint is applied.");
                }
            }

            return new ModelSurfaceTextures(materials, textures)
            {
                Diagnostics = diagnostics.ToArray(),
                HiddenDraws = hiddenDraws.ToArray(),
                NeutralDraws = neutralDraws.ToArray(),
                AuxiliaryDraws = auxiliaryDraws.ToArray(),
                Evidence = evidence,
            };
        }

        private PaintedTexture? Paint(
            AssetEntry? entry,
            ulong? textureHash,
            HashSet<string> diagnostics)
        {
            if (entry is null)
            {
                diagnostics.Add(
                    $"texture 0x{textureHash ?? 0:X16} has no selected bitmap occurrence.");
                return null;
            }

            ulong hash = textureHash ?? entry.NameHash;
            return TryDecode(entry, hash, diagnostics, out DecodedTexture? image)
                ? new PaintedTexture(entry, image!)
                : null;
        }

        private PaintedTexture? PreviewEquivalent(
            ModelTextureEvidence texture,
            HashSet<string> diagnostics)
        {
            ulong hash = texture.Hash ?? 0;
            if (texture.Groups.Count == 0
                || texture.Groups.Any(
                    group => group.Kind != ModelBitmapGroupKind.Candidates
                        || group.Candidates.Count == 0))
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} has no complete candidate set for preview "
                    + "equivalence.");
                return null;
            }

            AssetEntry reference = texture.Groups[0].Candidates[0];
            if (!TryDecode(reference, hash, diagnostics, out DecodedTexture? referenceImage))
            {
                return null;
            }

            foreach (ModelBitmapCandidateGroup group in texture.Groups)
            {
                foreach (AssetEntry candidate in group.Candidates)
                {
                    _cancel.ThrowIfCancellationRequested();
                    if (ReferenceEquals(candidate, reference))
                    {
                        continue;
                    }

                    try
                    {
                        // Byte-identical stored bodies do not need a second decode.
                        if (BodyContent.RowsEquivalent(
                            reference, candidate, _cancel))
                        {
                            continue;
                        }
                    }
                    catch (Exception ex) when (IsDataError(ex))
                    {
                        diagnostics.Add(
                            $"texture 0x{hash:X16} candidates could not be compared: "
                            + ex.Message);
                        return null;
                    }

                    if (!TryDecode(candidate, hash, diagnostics, out DecodedTexture? image))
                    {
                        return null;
                    }

                    if (image!.Width != referenceImage!.Width
                        || image.Height != referenceImage.Height
                        || !image.Rgba.AsSpan().SequenceEqual(referenceImage.Rgba))
                    {
                        diagnostics.Add(
                            $"texture 0x{hash:X16} preview images differ at the selected "
                            + "mip; no body was painted.");
                        return null;
                    }
                }
            }

            return new PaintedTexture(reference, referenceImage!);
        }

        private bool TryDecode(
            AssetEntry entry,
            ulong hash,
            HashSet<string> diagnostics,
            out DecodedTexture? image)
        {
            image = null;
            if (entry.Bitmap is not { } head)
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} at {Describe(entry)} has no parsed bitmap header.");
                return false;
            }

            int mip = ChooseMip(head);
            if (mip < 0)
            {
                string reason = TextureDecoder.BaseColorLimitation(head)
                    ?? TextureDecoder.PreviewLimitation(head)
                    ?? "no mip fits the bounded 512 preview strategy";
                diagnostics.Add(
                    $"texture 0x{hash:X16} at {Describe(entry)} cannot be previewed: {reason}.");
                return false;
            }

            if (head.Storage == BitmapStorage.Lz4 && head.BodySize > DecodeBodyLimit)
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} at {Describe(entry)} body {head.BodySize} "
                    + "exceeds the 16 MiB decode budget.");
                return false;
            }

            if (!TextureSource.IsCurrent(entry.BodyArchivePath, entry.Revision))
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} at {Describe(entry)} changed since cataloging.");
                return false;
            }

            // This dictionary is a memo for the current ResolveAll operation,
            // not a published cache. Cross-call reuse is governed by
            // IsReusable and requires a verified revision.
            string key = BitmapBodyKey(entry);
            if (_resident.TryGetValue(key, out DecodedTexture? cached))
            {
                image = cached;
                return true;
            }

            try
            {
                using FileStream stream = OpenRead(entry.BodyArchivePath);
                TextureEntry texture = new(entry.BodyArchivePath, entry.Row, head)
                {
                    Revision = entry.Revision,
                };
                using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire(_cancel);
                TextureSource.RequireOpenedHeader(stream, texture);
                image = TextureDecoder.DecodeMipPreview(
                    stream, texture, mip, PreviewDimension);
                _cancel.ThrowIfCancellationRequested();
                if (!TextureSource.IsCurrent(entry.BodyArchivePath, entry.Revision))
                {
                    diagnostics.Add(
                        $"texture 0x{hash:X16} at {Describe(entry)} changed while decoding.");
                    image = null;
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} at {Describe(entry)} could not be decoded: "
                    + ex.Message);
                return false;
            }
        }

        private DecodedTexture? Reserve(
            string bodyKey,
            DecodedTexture image,
            ulong hash,
            HashSet<string> diagnostics)
        {
            if (_resident.TryGetValue(bodyKey, out DecodedTexture? cached))
            {
                return cached;
            }

            long bytes = image.Rgba.LongLength;
            if (_residentBytes + bytes > _owner._residentLimit)
            {
                diagnostics.Add(
                    $"texture 0x{hash:X16} exceeds the {_owner._residentLimit / (1024 * 1024)} MiB "
                    + "residency budget.");
                return null;
            }

            _resident.Add(bodyKey, image);
            _residentBytes += bytes;
            _decodedTextures++;
            return image;
        }

        private static bool IsNeutralWhite(PaintedTexture painted) =>
            painted.Source.Bitmap is { } head
            && TextureDecoder.IsNeutralBitmapCandidate(head)
            && IsOpaqueWhite(painted.Image.Rgba);

        private static bool IsOpaqueWhite(byte[] rgba)
        {
            for (int at = 0; at < rgba.Length; at += 4)
            {
                if (rgba[at] != 255 || rgba[at + 1] != 255
                    || rgba[at + 2] != 255 || rgba[at + 3] != 255)
                {
                    return false;
                }
            }

            return true;
        }

        private static string Describe(AssetEntry entry) =>
            $"{Path.GetFileName(entry.BodyArchivePath)}@0x{entry.Row.BodyOffset:X}";

        private static FileStream OpenRead(string path) =>
            new(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    private static bool IsDataError(Exception ex) =>
        ex is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException;
}
