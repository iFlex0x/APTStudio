// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationSkinCandidatesRecoveryTests
{
    private const ulong SkeletonRoot = 0x1111222233334444;
    private const ulong BoneHash = 0xAAAABBBBCCCCDDDD;
    private const ulong SkinHash = 0x5555666677778888;

    [Fact]
    public void InvalidSkeletonBeforeValidIsIsolated()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        string invalid = game.WriteSkeleton("a-invalid.DPC", SkeletonRoot, BoneHash, valid: false);
        string valid = game.WriteSkeleton("b-valid.DPC", SkeletonRoot, BoneHash, valid: true);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        AnimationSkinCandidate candidate = Assert.Single(result.Candidates);
        Assert.Equal(SkeletonRoot, candidate.SkeletonRoot);
        Assert.Equal(valid, candidate.SkeletonOccurrence?.ArchivePath);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonReadFailure
                && diagnostic.ArchivePath == invalid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonAmbiguous);
    }

    [Fact]
    public void ValidSkeletonBeforeInvalidIsIsolated()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        string valid = game.WriteSkeleton("a-valid.DPC", SkeletonRoot, BoneHash, valid: true);
        string invalid = game.WriteSkeleton("b-invalid.DPC", SkeletonRoot, BoneHash, valid: false);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        AnimationSkinCandidate candidate = Assert.Single(result.Candidates);
        Assert.Equal(valid, candidate.SkeletonOccurrence?.ArchivePath);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonReadFailure
                && diagnostic.ArchivePath == invalid);
    }

    [Fact]
    public void TwoDistinctDecodableSkeletonsAreAmbiguousAndProduceNoCandidate()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        string first = game.WriteSkeleton("a-skeleton.DPC", SkeletonRoot, BoneHash, valid: true);
        string second = game.WriteSkeleton("b-skeleton.DPC", SkeletonRoot, BoneHash, valid: true);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Empty(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.True(result.IsAmbiguous);
        AnimationCandidateDiagnostic diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Kind == AnimationCandidateDiagnosticKind.SkeletonAmbiguous);
        Assert.Contains(first, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(second, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinScanFailureKeepsValidCandidateAndMarksPartial()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        game.WriteSkeleton("skeleton.DPC", SkeletonRoot, BoneHash, valid: true);
        game.WriteCorruptSkin(0x9999888877776666);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Single(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkinIndexFailure);
    }

    [Fact]
    public void SkeletonCatalogFailureKeepsValidCandidateAndMarksPartial()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        game.WriteSkeleton("skeleton.DPC", SkeletonRoot, BoneHash, valid: true);
        string lockedPath = Path.Combine(game.Data, "locked.DPC");
        File.WriteAllBytes(lockedPath, new byte[0x101]);
        using FileStream hold = new(
            lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Single(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonCatalogFailure
                && diagnostic.ArchivePath == lockedPath);
    }

    [Fact]
    public void UnavailableMatchingSkinIsPartialNoMatch()
    {
        using RecoveryGame game = new();
        game.WriteUnavailableSkin(SkinHash, SkeletonRoot);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Empty(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkinIndexUnavailable);
    }

    [Fact]
    public void ExhaustedBoneTableWithNoBonesIsPartial()
    {
        using RecoveryGame game = new();
        AnimationData exhausted = PackedData(BoneHash) with
        {
            Bones = Array.Empty<AnimationBone>(),
            BoneTable = new AnimationTableDiscovery(
                Found: false,
                ScanExhausted: true,
                CandidateCount: 0,
                Ambiguous: false,
                SelectedOffset: null,
                SelectedCount: null),
        };

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, Array.Empty<AssetEntry>(), exhausted);

        Assert.Empty(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic =>
                diagnostic.Kind == AnimationCandidateDiagnosticKind.AnimationTableUnavailable);
    }

    [Fact]
    public void SkinScanFailureMakesNoMatchPartial()
    {
        using RecoveryGame game = new();
        game.WriteCorruptSkin(SkinHash);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Empty(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkinIndexFailure);
    }

    [Fact]
    public void MissingReferencedSkeletonRootIsPartial()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Empty(result.Candidates);
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonMissing);
    }

    [Fact]
    public void CompleteScanWithNoMatchingSkeletonIsAnExplicitNoMatch()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        game.WriteSkeleton("skeleton.DPC", SkeletonRoot, 0x9999999999999999, valid: true);

        AnimationSkinCandidateResult result =
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile, game.Assets, PackedData(BoneHash));

        Assert.Empty(result.Candidates);
        Assert.True(result.IsComplete);
        Assert.False(result.IsAmbiguous);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CancellationIsPropagated()
    {
        using RecoveryGame game = new();
        game.WriteSkin(SkinHash, SkeletonRoot);
        game.WriteSkeleton("skeleton.DPC", SkeletonRoot, BoneHash, valid: true);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            AnimationSkinCandidates.LoadWithDiagnostics(
                game.Profile,
                game.Assets,
                PackedData(BoneHash),
                cancellationToken: cancel.Token));
    }

    private static AnimationData PackedData(ulong boneHash) => new(
        new AnimationHead(
            AnimationHead.AnimationClass,
            0x1234,
            0,
            0,
            0,
            0,
            0,
            AnimationStorage.Raw),
        AnimationEncoding.Packed,
        1f,
        1,
        64,
        0,
        0,
        [new AnimationBone(boneHash, 0, AnimationData.BaseBlockBits)],
        0,
        0,
        0);

    private sealed class RecoveryGame : IDisposable
    {
        private readonly List<AssetEntry> _assets = [];

        public RecoveryGame()
        {
            Root = Directory.CreateTempSubdirectory("aptstudio-candidates-").FullName;
            File.WriteAllBytes(Path.Combine(Root, "Resonance.exe"), []);
            Data = Path.Combine(Root, "DATAS");
            Directory.CreateDirectory(Data);
            Directory.CreateDirectory(Path.Combine(Root, "FONT"));
            Directory.CreateDirectory(Path.Combine(Root, "LEVELS"));
            if (!GameProfile.TryDetect(Root, out GameProfile? profile, out string? error)
                || profile is null)
            {
                throw new InvalidOperationException(error ?? "profile not detected");
            }

            Profile = profile;
        }

        public string Root { get; }

        public string Data { get; }

        public GameProfile Profile { get; }

        public IReadOnlyList<AssetEntry> Assets => _assets;

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        public string WriteSkin(ulong skinHash, ulong skeletonRoot)
        {
            string path = Path.Combine(Data, "skin.DPC");
            byte[] file = SkinObject(skinHash, skeletonRoot);
            File.WriteAllBytes(path, file);
            _assets.Add(new AssetEntry(
                path,
                path,
                false,
                new DpcEntry(
                    skinHash,
                    SkinHead.SkinClass,
                    0,
                    0,
                    (uint)file.Length,
                    0,
                    0,
                    0,
                    0),
                null,
                null));
            return path;
        }

        public void WriteUnavailableSkin(ulong skinHash, ulong skeletonRoot)
        {
            string path = Path.Combine(Data, "unavailable-skin.DPC");
            byte[] file = SkinObject(skinHash, skeletonRoot);
            File.WriteAllBytes(path, file);
            _assets.Add(new AssetEntry(
                path,
                path,
                true,
                new DpcEntry(
                    skinHash,
                    SkinHead.SkinClass,
                    0,
                    0,
                    (uint)file.Length,
                    0,
                    0,
                    0,
                    0),
                null,
                "COMMON.DPC is missing."));
        }

        public void WriteCorruptSkin(ulong skinHash)
        {
            string path = Path.Combine(Data, "corrupt-skin.DPC");
            File.WriteAllBytes(path, new byte[0x80]);
            _assets.Add(new AssetEntry(
                path,
                path,
                false,
                new DpcEntry(
                    skinHash,
                    SkinHead.SkinClass,
                    0,
                    0,
                    0x80,
                    0,
                    0,
                    0,
                    0),
                null,
                null));
        }

        public string WriteSkeleton(
            string fileName,
            ulong root,
            ulong boneHash,
            bool valid)
        {
            string path = Path.Combine(Data, fileName);
            byte[] file = SkeletonObject(root, boneHash, valid);
            File.WriteAllBytes(path, file);
            return path;
        }

        private static byte[] SkinObject(ulong skinHash, ulong skeletonRoot)
        {
            const int linkSize = 0x20;
            byte[] file = new byte[SkinHead.HeaderSize + linkSize];
            BinaryPrimitives.WriteUInt64LittleEndian(file, SkinHead.SkinClass);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(8), skinHash);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x24), linkSize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x30), 3);
            file[0x32] = (byte)SkinStorage.Lz4;
            int link = SkinHead.HeaderSize;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(link + 8), 6);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(link + 12), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(link + 16), skeletonRoot);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(link + 24), skeletonRoot);
            return file;
        }

        private static byte[] SkeletonObject(ulong root, ulong boneHash, bool valid)
        {
            byte[] body = new byte[4 + SkeletonData.BoneRecordSize];
            BinaryPrimitives.WriteInt32LittleEndian(body, 1);
            const int bone = 4;
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(bone + 0xC4), boneHash);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(bone + 0xCC), root);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(bone + 0x120), -1);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(bone + 0x124), -1);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(bone + 0xD4), 1f);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(bone + 0xE8), 1f);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(bone + 0xFC), 1f);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(bone + 0x110), 1f);

            byte[] frame = Lz4Frame(body, out uint stored);
            if (!valid)
            {
                frame[8] ^= 0xFF;
            }

            const int payloadOffset = SkeletonHead.HeaderSize + SkeletonHead.ExtraSize;
            byte[] file = new byte[Math.Max(0x101, payloadOffset + frame.Length)];
            BinaryPrimitives.WriteUInt64LittleEndian(file, SkeletonHead.SkeletonClass);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(8), root);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x24), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(
                file.AsSpan(0x28), (uint)body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x2C), stored);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x30), 1);
            file[0x32] = 2;
            frame.CopyTo(file, payloadOffset);
            return file;
        }

        private static byte[] Lz4Frame(byte[] body, out uint storedSize)
        {
            byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
            int written = LZ4Codec.Encode(body, block);
            storedSize = (uint)(written + 8);
            byte[] frame = new byte[storedSize];
            BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), storedSize);
            block.AsSpan(0, written).CopyTo(frame.AsSpan(8));
            return frame;
        }
    }
}
