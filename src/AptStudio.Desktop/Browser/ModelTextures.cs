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
    IReadOnlyList<ulong> Packets);

internal sealed record ModelSurfaceContext(
    string MeshOccurrenceArchivePath,
    string MeshBodyArchivePath,
    long MeshBodyOffset,
    DpcEntry MeshRow,
    MeshSurface Surface,
    int? PartIndex,
    ModelSkinContext? Skin);

internal sealed record ModelSurfaceTextures(
    IReadOnlyList<ulong?> Materials,
    IReadOnlyList<DecodedTexture?> Textures);

internal sealed record ModelTextureSet(
    IReadOnlyList<ModelSurfaceTextures> Surfaces,
    long ResidentBytes,
    int DecodedTextures);

internal sealed class ModelTextures
{
    private const int PreviewDimension = 512;
    private const int CopyBufferSize = 64 * 1024;
    private const long ResidentLimit = 16L * 1024 * 1024;

    // LZ4 decoding materializes the full decompressed body plus a stored block.
    // 16 MiB keeps transient decode memory in the same order as retained images.
    internal const long DecodeBodyLimit = 16L * 1024 * 1024;

    private static long _nextCatalogToken;
    private readonly Dictionary<ulong, List<AssetEntry>> _bitmaps;
    private readonly Dictionary<ulong, List<MaterialEntry>> _materials;
    private readonly long _catalogToken;
    private readonly object _gate = new();
    private string? _cachedKey;
    private ModelTextureSet? _cachedSet;

    public ModelTextures(AssetCatalog assets, MaterialCatalog materials)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(materials);
        _catalogToken = Interlocked.Increment(ref _nextCatalogToken);
        _bitmaps = new Dictionary<ulong, List<AssetEntry>>();
        foreach (AssetEntry entry in assets.Entries)
        {
            if (entry.ClassHash != AssetClass.Bitmap)
            {
                continue;
            }

            if (!_bitmaps.TryGetValue(entry.NameHash, out List<AssetEntry>? rows))
            {
                rows = new List<AssetEntry>();
                _bitmaps.Add(entry.NameHash, rows);
            }

            rows.Add(entry);
        }

        _materials = new Dictionary<ulong, List<MaterialEntry>>();
        foreach (MaterialEntry entry in materials.Entries)
        {
            if (!_materials.TryGetValue(entry.NameHash, out List<MaterialEntry>? rows))
            {
                rows = new List<MaterialEntry>();
                _materials.Add(entry.NameHash, rows);
            }

            rows.Add(entry);
        }
    }

    internal long CatalogToken => _catalogToken;

    public ModelTextureSet Resolve(
        ModelSurfaceContext context,
        CancellationToken cancellationToken = default) =>
        ResolveAll([context], cancellationToken);

    // Per-view entry: every surface shares one session and one 16 MiB budget.
    // Resolve() is the one-surface convenience and starts its own session.
    // Synchronous by contract: the preview worker owns every file read.
    public ModelTextureSet ResolveAll(
        IReadOnlyList<ModelSurfaceContext> contexts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        cancellationToken.ThrowIfCancellationRequested();
        string key = ScopeKey(contexts);
        lock (_gate)
        {
            if (_cachedKey == key && _cachedSet is not null)
            {
                return _cachedSet;
            }
        }

        Session session = new(this, cancellationToken);
        ModelSurfaceTextures[] surfaces = new ModelSurfaceTextures[contexts.Count];
        for (int index = 0; index < contexts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            surfaces[index] = session.Resolve(contexts[index]);
        }

        ModelTextureSet result =
            new(surfaces, session.ResidentBytes, session.DecodedTextures);

        lock (_gate)
        {
            _cachedKey = key;
            _cachedSet = result;
        }

        return result;
    }

    // A game reload constructs a new resolver, or calls Clear on this one.
    // The catalog token keeps cached images from crossing that boundary.
    public void Clear()
    {
        lock (_gate)
        {
            _cachedKey = null;
            _cachedSet = null;
        }
    }

    private string ScopeKey(IReadOnlyList<ModelSurfaceContext> contexts)
    {
        StringBuilder key = new();
        key.Append(_catalogToken).Append('|');
        foreach (ModelSurfaceContext context in contexts)
        {
            ArgumentNullException.ThrowIfNull(context);
            ModelSkinContext? skin = context.Skin;
            key.Append(Path.GetFullPath(context.MeshOccurrenceArchivePath)).Append('|')
                .Append(Path.GetFullPath(context.MeshBodyArchivePath)).Append('|')
                .Append(context.MeshBodyOffset).Append('|')
                .Append(context.PartIndex?.ToString() ?? "none").Append('|')
                .Append(context.MeshRow.ClassHash).Append('|')
                .Append(context.MeshRow.NameHash).Append('|')
                .Append(context.MeshRow.Offset).Append('|')
                .Append(context.MeshRow.CompressedSize).Append('|')
                .Append(context.Surface.Draws.Count).Append('|');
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
                key.Append("|skin|")
                    .Append(Path.GetFullPath(skin.ArchivePath)).Append('|')
                    .Append(skin.Row.NameHash).Append('|')
                    .Append(skin.Row.Offset).Append('|')
                    .Append(skin.Row.CompressedSize).Append('|')
                    .Append(skin.PartIndex).Append('|')
                    .Append(skin.MeshHash).Append('|')
                    .Append(Path.GetFullPath(skin.MeshOccurrenceArchivePath)).Append('|')
                    .Append(Path.GetFullPath(skin.MeshBodyArchivePath)).Append('|')
                    .Append(skin.MeshBodyOffset).Append('|');
                foreach (ulong packet in skin.Packets)
                {
                    key.Append(packet).Append(',');
                }
            }

            key.Append('\n');
        }

        return key.ToString();
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ContextArchives(ModelSurfaceContext context)
    {
        List<string> archives = new(3);
        if (context.Skin is { } skin)
        {
            AddArchive(archives, skin.ArchivePath);
        }

        AddArchive(archives, context.MeshOccurrenceArchivePath);
        return archives;
    }

    private static void AddArchive(List<string> archives, string path)
    {
        foreach (string existing in archives)
        {
            if (SamePath(existing, path))
            {
                return;
            }
        }

        archives.Add(path);
    }

    private static bool OwnerMatches(ModelSurfaceContext context)
    {
        if (context.MeshBodyOffset != context.MeshRow.BodyOffset)
        {
            return false;
        }

        if (context.Skin is not { } skin)
        {
            return true;
        }

        // An owner can order a direct mesh only when its packet table belongs
        // to the exact physical mesh occurrence and part being resolved.
        return context.PartIndex == skin.PartIndex
            && skin.MeshHash == context.MeshRow.NameHash
            && SamePath(skin.MeshOccurrenceArchivePath, context.MeshOccurrenceArchivePath)
            && SamePath(skin.MeshBodyArchivePath, context.MeshBodyArchivePath)
            && skin.MeshBodyOffset == context.MeshBodyOffset;
    }

    private static string BitmapBodyKey(AssetEntry entry) =>
        $"{Path.GetFullPath(entry.BodyArchivePath)}|{entry.Row.Offset}|{entry.Row.CompressedSize}";

    private static string MaterialBodyKey(MaterialEntry entry) =>
        $"{Path.GetFullPath(entry.ArchivePath)}|{entry.Offset}|{entry.TotalSize}";

    private static int ChooseMip(BitmapHead head)
    {
        if (!TextureDecoder.CanDecodeMip0(head))
        {
            return -1;
        }

        for (int mip = 0; mip < head.MipCount; mip++)
        {
            int width = Math.Max(1, head.Width >> mip);
            int height = Math.Max(1, head.Height >> mip);
            if (width <= PreviewDimension && height <= PreviewDimension)
            {
                return mip;
            }
        }

        return -1;
    }

    private sealed record TextureOutcome(string? BodyKey, DecodedTexture? Image);

    private sealed record MaterialEvidence(
        MaterialData Material,
        IReadOnlyList<string> Archives);

    private sealed class Session
    {
        private readonly ModelTextures _owner;
        private readonly CancellationToken _cancel;
        private readonly Dictionary<string, DecodedTexture> _resident = new(StringComparer.Ordinal);
        private long _residentBytes;

        public Session(ModelTextures owner, CancellationToken cancel)
        {
            _owner = owner;
            _cancel = cancel;
        }

        public long ResidentBytes => _residentBytes;

        public int DecodedTextures => _resident.Count;

        public ModelSurfaceTextures Resolve(ModelSurfaceContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            _cancel.ThrowIfCancellationRequested();
            int drawCount = context.Surface.Draws.Count;
            ulong?[] materials = new ulong?[drawCount];
            DecodedTexture?[] textures = new DecodedTexture?[drawCount];
            if (!OwnerMatches(context))
            {
                return new ModelSurfaceTextures(materials, textures);
            }

            Dictionary<ulong, MaterialEvidence?> evidence = new();
            IReadOnlyList<ulong>? ordered = OrderDraws(context, evidence);
            if (ordered is null)
            {
                return new ModelSurfaceTextures(materials, textures);
            }

            Dictionary<ulong, TextureOutcome?> chosen = new();
            for (int draw = 0; draw < drawCount; draw++)
            {
                _cancel.ThrowIfCancellationRequested();
                ulong name = ordered[draw];
                materials[draw] = name;
                if (!chosen.TryGetValue(name, out TextureOutcome? outcome))
                {
                    outcome = evidence.TryGetValue(name, out MaterialEvidence? material)
                        && material is not null
                        ? ResolveTexture(material, context)
                        : null;
                    chosen[name] = outcome;
                }

                if (outcome is { BodyKey: { } bodyKey, Image: { } image })
                {
                    textures[draw] = Reserve(bodyKey, image);
                }
            }

            return new ModelSurfaceTextures(materials, textures);
        }

        private IReadOnlyList<ulong>? OrderDraws(
            ModelSurfaceContext context,
            Dictionary<ulong, MaterialEvidence?> evidence)
        {
            IReadOnlyList<ulong> names = context.Surface.MaterialNames;
            Dictionary<ulong, ulong> signatures = new(names.Count);
            foreach (ulong name in names)
            {
                if (!evidence.TryGetValue(name, out MaterialEvidence? material))
                {
                    material = ResolveMaterial(name, context);
                    evidence[name] = material;
                }

                if (material is not null && material.Material.Signature != 0)
                {
                    signatures[name] = material.Material.Signature;
                }
            }

            IReadOnlyList<ulong> packets =
                context.Skin?.Packets ?? Array.Empty<ulong>();
            return MeshMaterialBinding.Order(
                names, signatures, packets, context.Surface.Draws.Count);
        }

        private MaterialEvidence? ResolveMaterial(ulong name, ModelSurfaceContext context)
        {
            _cancel.ThrowIfCancellationRequested();
            if (!_owner._materials.TryGetValue(name, out List<MaterialEntry>? occurrences))
            {
                return null;
            }

            foreach (string archive in ContextArchives(context))
            {
                List<MaterialEntry> selected = new();
                foreach (MaterialEntry entry in occurrences)
                {
                    if (SamePath(entry.ArchivePath, archive))
                    {
                        selected.Add(entry);
                    }
                }

                if (selected.Count > 0)
                {
                    return EvaluateMaterial(selected);
                }
            }

            return EvaluateMaterial(occurrences);
        }

        private MaterialEvidence? EvaluateMaterial(IReadOnlyList<MaterialEntry> entries)
        {
            List<MaterialEntry> distinct = DistinctMaterials(entries);
            if (distinct.Count == 0)
            {
                return null;
            }

            _cancel.ThrowIfCancellationRequested();
            MaterialData primary;
            try
            {
                primary = ReadMaterial(distinct[0]);
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                return null;
            }

            for (int index = 1; index < distinct.Count; index++)
            {
                _cancel.ThrowIfCancellationRequested();
                try
                {
                    if (StoredBytesEqual(
                        distinct[0].ArchivePath,
                        distinct[0].Offset,
                        distinct[0].TotalSize,
                        distinct[index].ArchivePath,
                        distinct[index].Offset,
                        distinct[index].TotalSize))
                    {
                        continue;
                    }

                    MaterialData other = ReadMaterial(distinct[index]);
                    if (!Equivalent(primary, other))
                    {
                        return null;
                    }
                }
                catch (Exception ex) when (IsDataError(ex))
                {
                    return null;
                }
            }

            List<string> archives = new();
            foreach (MaterialEntry entry in distinct)
            {
                AddArchive(archives, entry.ArchivePath);
            }

            return new MaterialEvidence(primary, archives);
        }

        private TextureOutcome? ResolveTexture(
            MaterialEvidence evidence,
            ModelSurfaceContext context)
        {
            MaterialSlot? slot = null;
            foreach (MaterialSlot candidate in evidence.Material.Slots)
            {
                if (candidate.Index == 0)
                {
                    slot = candidate;
                    break;
                }
            }

            if (slot is null)
            {
                return null;
            }

            TextureOutcome? accepted = null;
            foreach (string archive in evidence.Archives)
            {
                _cancel.ThrowIfCancellationRequested();
                TextureOutcome outcome = ResolveTexture(slot.TextureHash, archive, context);
                if (accepted is null)
                {
                    accepted = outcome;
                    continue;
                }

                if (!Equivalent(accepted, outcome))
                {
                    return null;
                }
            }

            return accepted;
        }

        private static bool Equivalent(MaterialData left, MaterialData right) =>
            left.Head.NameHash == right.Head.NameHash
            && left.Head.LinkHash == right.Head.LinkHash
            && left.Head.ClassHash == right.Head.ClassHash
            && left.Signature == right.Signature
            && left.Code == right.Code
            && left.Mask == right.Mask
            && left.Refs == right.Refs
            && SlotsEqual(left.Slots, right.Slots);

        private static bool SlotsEqual(
            IReadOnlyList<MaterialSlot> left,
            IReadOnlyList<MaterialSlot> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (int index = 0; index < left.Count; index++)
            {
                if (left[index].Index != right[index].Index
                    || left[index].TextureHash != right[index].TextureHash)
                {
                    return false;
                }
            }

            return true;
        }

        private TextureOutcome ResolveTexture(
            ulong hash,
            string materialArchive,
            ModelSurfaceContext context)
        {
            if (!_owner._bitmaps.TryGetValue(hash, out List<AssetEntry>? occurrences))
            {
                return new TextureOutcome(null, null);
            }

            List<string> archives = new(4) { materialArchive };
            if (context.Skin is { } skin)
            {
                AddArchive(archives, skin.ArchivePath);
            }

            AddArchive(archives, context.MeshOccurrenceArchivePath);
            foreach (string archive in archives)
            {
                _cancel.ThrowIfCancellationRequested();
                List<AssetEntry> selected = new();
                foreach (AssetEntry entry in occurrences)
                {
                    if (SamePath(entry.ArchivePath, archive))
                    {
                        selected.Add(entry);
                    }
                }

                if (selected.Count > 0)
                {
                    return EvaluateTexture(selected);
                }
            }

            return EvaluateTexture(occurrences);
        }

        private TextureOutcome EvaluateTexture(IReadOnlyList<AssetEntry> entries)
        {
            List<AssetEntry> distinct = DistinctBitmaps(entries);
            if (distinct.Count == 0)
            {
                return new TextureOutcome(null, null);
            }

            AssetEntry primary = distinct[0];
            if (primary.Bitmap is not { } head)
            {
                return new TextureOutcome(null, null);
            }

            int mip = ChooseMip(head);
            if (mip < 0 || head.BodySize > DecodeBodyLimit)
            {
                return new TextureOutcome(null, null);
            }

            string primaryKey = BitmapBodyKey(primary);
            DecodedTexture? image;
            try
            {
                image = Decode(primary, head, mip);
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                return new TextureOutcome(null, null);
            }

            if (image is null)
            {
                return new TextureOutcome(null, null);
            }

            for (int index = 1; index < distinct.Count; index++)
            {
                _cancel.ThrowIfCancellationRequested();
                AssetEntry other = distinct[index];
                if (other.Bitmap is not { } otherHead)
                {
                    return new TextureOutcome(null, null);
                }

                int otherMip = ChooseMip(otherHead);
                if (otherMip < 0 || otherHead.BodySize > DecodeBodyLimit)
                {
                    return new TextureOutcome(null, null);
                }

                try
                {
                    if (StoredLayoutEqual(head, otherHead) && StoredBytesEqual(primary, other))
                    {
                        continue;
                    }

                    DecodedTexture? otherImage = Decode(other, otherHead, otherMip);
                    if (otherImage is null || !Equivalent(image, otherImage))
                    {
                        return new TextureOutcome(null, null);
                    }
                }
                catch (Exception ex) when (IsDataError(ex))
                {
                    return new TextureOutcome(null, null);
                }
            }

            return new TextureOutcome(primaryKey, image);
        }

        private static bool Equivalent(TextureOutcome left, TextureOutcome right)
        {
            if (left.Image is null || right.Image is null)
            {
                return left.Image is null && right.Image is null;
            }

            if (left.BodyKey == right.BodyKey)
            {
                return true;
            }

            return Equivalent(left.Image, right.Image);
        }

        private static bool Equivalent(DecodedTexture left, DecodedTexture right) =>
            left.Width == right.Width
            && left.Height == right.Height
            && left.Rgba.AsSpan().SequenceEqual(right.Rgba);

        private DecodedTexture? Decode(AssetEntry entry, BitmapHead head, int mip)
        {
            string key = BitmapBodyKey(entry);
            if (_resident.TryGetValue(key, out DecodedTexture? cached))
            {
                return cached;
            }

            using FileStream stream = OpenRead(entry.BodyArchivePath);
            TextureEntry texture = new(entry.BodyArchivePath, entry.Row, head);
            using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire(_cancel);
            TextureSource.RequireOpenedHeader(stream, texture);
            DecodedTexture image = TextureDecoder.DecodeMip(stream, texture, mip);
            return image;
        }

        private DecodedTexture? Reserve(string bodyKey, DecodedTexture image)
        {
            if (_resident.TryGetValue(bodyKey, out DecodedTexture? cached))
            {
                return cached;
            }

            long bytes = image.Rgba.LongLength;
            if (_residentBytes + bytes > ResidentLimit)
            {
                return null;
            }

            _resident.Add(bodyKey, image);
            _residentBytes += bytes;
            return image;
        }

        private bool StoredBytesEqual(AssetEntry left, AssetEntry right)
        {
            BitmapHead leftHead = left.Bitmap!;
            BitmapHead rightHead = right.Bitmap!;
            long leftLength = StoredLength(leftHead);
            long rightLength = StoredLength(rightHead);
            return leftLength == rightLength
                && StoredBytesEqual(
                    left.BodyArchivePath,
                    left.Row.BodyOffset + leftHead.PayloadOffset,
                    leftLength,
                    right.BodyArchivePath,
                    right.Row.BodyOffset + rightHead.PayloadOffset,
                    rightLength);
        }

        private static long StoredLength(BitmapHead head) =>
            head.Storage == BitmapStorage.Raw ? head.StoredSize : head.CompressedSize;

        private static bool StoredLayoutEqual(BitmapHead left, BitmapHead right) =>
            left.Kind == right.Kind
            && left.Width == right.Width
            && left.Height == right.Height
            && left.Surfaces == right.Surfaces
            && left.MipCount == right.MipCount
            && left.FormatKeyRaw == right.FormatKeyRaw
            && left.Storage == right.Storage
            && left.StoredSize == right.StoredSize
            && left.CompressedSize == right.CompressedSize;

        private bool StoredBytesEqual(
            string leftPath,
            long leftOffset,
            long leftLength,
            string rightPath,
            long rightOffset,
            long rightLength)
        {
            if (leftLength != rightLength)
            {
                return false;
            }

            using FileStream left = OpenRead(leftPath);
            using FileStream right = OpenRead(rightPath);
            byte[] leftBuffer = new byte[CopyBufferSize];
            byte[] rightBuffer = new byte[CopyBufferSize];
            long position = 0;
            while (position < leftLength)
            {
                _cancel.ThrowIfCancellationRequested();
                int take = (int)Math.Min(CopyBufferSize, leftLength - position);
                ReadExactly(left, leftOffset + position, leftBuffer.AsSpan(0, take));
                ReadExactly(right, rightOffset + position, rightBuffer.AsSpan(0, take));
                if (!leftBuffer.AsSpan(0, take).SequenceEqual(rightBuffer.AsSpan(0, take)))
                {
                    return false;
                }

                position += take;
            }

            return true;
        }

        private MaterialData ReadMaterial(MaterialEntry entry)
        {
            using FileStream stream = OpenRead(entry.ArchivePath);
            return MaterialDecoder.Read(stream, entry.ArchivePath, entry.Hit);
        }

        // A material hash can have candidates in many archives. Retaining one
        // handle per archive for the whole session made peak handle ownership
        // depend on catalog width, so each operation borrows only the streams it
        // is reading. The OS page cache keeps the bytes warm; open/close overhead
        // is accepted until a representative preview measurement says otherwise.
        private static FileStream OpenRead(string path) =>
            new(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        private static void ReadExactly(FileStream stream, long offset, Span<byte> target)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            int read = 0;
            while (read < target.Length)
            {
                int count = stream.Read(target[read..]);
                if (count == 0)
                {
                    throw new InvalidDataException($"short read at {offset}.");
                }

                read += count;
            }
        }

        private static List<MaterialEntry> DistinctMaterials(IReadOnlyList<MaterialEntry> entries)
        {
            List<MaterialEntry> distinct = new();
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (MaterialEntry entry in entries)
            {
                if (seen.Add(MaterialBodyKey(entry)))
                {
                    distinct.Add(entry);
                }
            }

            distinct.Sort((left, right) =>
            {
                int path = string.Compare(
                    left.ArchivePath, right.ArchivePath, StringComparison.OrdinalIgnoreCase);
                return path != 0 ? path : left.Offset.CompareTo(right.Offset);
            });
            return distinct;
        }

        private static List<AssetEntry> DistinctBitmaps(IReadOnlyList<AssetEntry> entries)
        {
            List<AssetEntry> distinct = new();
            Dictionary<string, int> positions = new(StringComparer.Ordinal);
            foreach (AssetEntry entry in entries)
            {
                string key = BitmapBodyKey(entry);
                if (!positions.TryGetValue(key, out int at))
                {
                    positions.Add(key, distinct.Count);
                    distinct.Add(entry);
                    continue;
                }

                if (distinct[at].Bitmap is null && entry.Bitmap is not null)
                {
                    distinct[at] = entry;
                }
            }

            distinct.Sort((left, right) =>
            {
                int path = string.Compare(
                    left.BodyArchivePath, right.BodyArchivePath,
                    StringComparison.OrdinalIgnoreCase);
                if (path != 0)
                {
                    return path;
                }

                int offset = left.Row.Offset.CompareTo(right.Row.Offset);
                return offset != 0 ? offset : left.Row.CompressedSize.CompareTo(right.Row.CompressedSize);
            });
            return distinct;
        }
    }

    private static bool IsDataError(Exception ex) =>
        ex is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException;
}
