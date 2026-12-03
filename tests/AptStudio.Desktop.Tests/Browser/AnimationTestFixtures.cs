// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;

namespace AptStudio.Desktop.Tests.Browser;

internal sealed class TemporaryGame : IDisposable
{
    public TemporaryGame()
    {
        Root = Directory.CreateTempSubdirectory("aptstudio-animation-").FullName;
        File.WriteAllBytes(Path.Combine(Root, "Resonance.exe"), []);
        foreach (string folder in new[] { "DATAS", "FONT", "LEVELS" })
        {
            Directory.CreateDirectory(Path.Combine(Root, folder));
        }

        if (!GameProfile.TryDetect(Root, out GameProfile? profile, out string? error))
        {
            throw new InvalidOperationException(error ?? "profile not detected");
        }

        Profile = profile!;
    }

    public string Root { get; }

    public GameProfile Profile { get; }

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
}

internal sealed class AnimationFixture
{
    public const ulong DefaultNameHash = 0x123456789ABCDEF0;
    private const ulong BoneHash = 0xAAAA111122223333;
    private const int PackedStreamOffset = 16;

    private AnimationFixture(ulong nameHash, byte[] body, byte[] linkBlock)
    {
        NameHash = nameHash;
        Body = body;
        LinkBlock = linkBlock;
    }

    public ulong NameHash { get; }

    public byte[] Body { get; }

    public byte[] LinkBlock { get; }

    public static AnimationFixture PackedValid(
        float duration = 1f,
        ulong nameHash = DefaultNameHash) =>
        new(
            nameHash,
            PackedBody(AnimationData.BaseBlockBits, 32768, 32768, 32768, duration),
            []);

    public static AnimationFixture PackedRotated(
        ushort x,
        ushort y,
        ushort z,
        ulong boneHash,
        ulong nameHash = DefaultNameHash,
        float duration = 1f) =>
        new(
            nameHash,
            PackedBody(AnimationData.BaseBlockBits, x, y, z, duration, boneHash),
            []);

    public static AnimationFixture PackedSphere(ulong nameHash = DefaultNameHash) =>
        new(
            nameHash,
            PackedBody(AnimationData.BaseBlockBits, 0, 0, 0, 1f),
            []);

    public static AnimationFixture PackedNoReadableBlock(
        ulong nameHash = DefaultNameHash) =>
        new(
            nameHash,
            PackedBody(150, 32768, 32768, 32768, 1f),
            []);

    public static AnimationFixture PackedExtentMismatch(
        uint packedBits,
        ulong nameHash = DefaultNameHash) =>
        new(nameHash, PackedBody(packedBits, 32768, 32768, 32768, 1f), []);

    public static AnimationFixture Frames(
        float duration = 0.5f,
        ulong nameHash = DefaultNameHash) =>
        new(nameHash, FrameBody(), CreateLinkBlock(duration));

    public AnimationBody CreateBody()
    {
        AnimationHead head = new(
            AnimationHead.AnimationClass,
            NameHash,
            0,
            (uint)LinkBlock.Length,
            (uint)Body.Length,
            (uint)Body.Length,
            0,
            AnimationStorage.Raw);
        AnimationData data = AnimationData.Parse(head, Body, LinkBlock, "fixture");
        return new AnimationBody(data, Body);
    }

    private static byte[] PackedBody(
        uint packedBits,
        ushort x,
        ushort y,
        ushort z,
        float duration,
        ulong boneHash = BoneHash)
    {
        // One bone table entry; 142-bit fixtures place the packed stream at byte 16.
        byte[] body = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(4), boneHash);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(PackedStreamOffset), x);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(PackedStreamOffset + 2), y);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(PackedStreamOffset + 4), z);
        WriteFooter(body, packedBits, duration, 30);
        return body;
    }

    private static byte[] FrameBody()
    {
        // Four entries; two tracks terminate at frame 30 for a 0.5 s clip.
        byte[] body = new byte[26];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), 15);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), 30);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(10), 30);
        WriteFooter(body, 0, -1f, uint.MaxValue);
        return body;
    }

    private static byte[] CreateLinkBlock(float duration)
    {
        byte[] link = new byte[20];
        BinaryPrimitives.WriteSingleLittleEndian(link.AsSpan(12), duration);
        return link;
    }

    private static void WriteFooter(byte[] body, uint packedBits, float duration, uint keyCount)
    {
        int at = body.Length - AnimationData.FooterSize;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), packedBits);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 4), duration);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 8), keyCount);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at + 12), 0);
    }
}

internal sealed class TemporaryAnimation : IDisposable
{
    private const ulong LinkHash = 0x1122334455667788;
    private const int RowOffset = 32;
    private readonly string _directory;

    public TemporaryAnimation(AnimationFixture? fixture = null)
    {
        fixture ??= AnimationFixture.PackedSphere();
        _directory = Path.Combine(
            Path.GetTempPath(),
            "aptstudio-animation",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        FilePath = Path.Combine(_directory, "animation.dpc");
        byte[] header = BuildHeader(fixture);
        byte[] file = new byte[
            RowOffset + header.Length + fixture.LinkBlock.Length + fixture.Body.Length];
        header.CopyTo(file.AsSpan(RowOffset));
        fixture.LinkBlock.CopyTo(file.AsSpan(RowOffset + header.Length));
        fixture.Body.CopyTo(
            file.AsSpan(RowOffset + header.Length + fixture.LinkBlock.Length));
        File.WriteAllBytes(FilePath, file);
        Entry = new AssetEntry(
            FilePath,
            FilePath,
            false,
            new DpcEntry(
                fixture.NameHash,
                AnimationHead.AnimationClass,
                LinkHash,
                1,
                (uint)(header.Length + fixture.LinkBlock.Length + fixture.Body.Length),
                0,
                0,
                0,
                0),
            null,
            null);
    }

    public string FilePath { get; }

    public AssetEntry Entry { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static byte[] BuildHeader(AnimationFixture fixture)
    {
        byte[] header = new byte[AnimationHead.HeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(header, AnimationHead.AnimationClass);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), fixture.NameHash);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x10), LinkHash);
        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(0x24), (uint)fixture.LinkBlock.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(0x28), (uint)fixture.Body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2C), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x30), 0);
        header[0x32] = (byte)AnimationStorage.Raw;
        return header;
    }
}

internal sealed class BlockingAnimationCall
{
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BlockingAnimationCall(CancellationToken token) => Token = token;

    public CancellationToken Token { get; }

    public Task Started => _started.Task;

    public void Release() => _release.TrySetResult();

    internal void MarkStarted() => _started.TrySetResult();

    internal void WaitForRelease()
    {
        // A failure bound only; the test synchronization is the release call itself.
        if (!_release.Task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("blocking animation body read was not released");
        }
    }
}

internal sealed class BlockingAnimationReader
{
    private readonly object _gate = new();
    private readonly List<BlockingAnimationCall> _calls = new();
    private readonly Func<int, AnimationBody> _bodyAt;
    private readonly bool _throwOnCancellation;

    public BlockingAnimationReader(
        Func<int, AnimationBody> bodyAt, bool throwOnCancellation = true)
    {
        _bodyAt = bodyAt;
        _throwOnCancellation = throwOnCancellation;
    }

    public int Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.Count;
            }
        }
    }

    public BlockingAnimationCall Call(int index)
    {
        lock (_gate)
        {
            return _calls[index];
        }
    }

    public bool WaitForCalls(int count) =>
        SpinWait.SpinUntil(() => Calls >= count, TimeSpan.FromSeconds(10));

    public AnimationBody Read(AssetEntry entry, CancellationToken cancellationToken)
    {
        BlockingAnimationCall call;
        int index;
        lock (_gate)
        {
            index = _calls.Count;
            call = new BlockingAnimationCall(cancellationToken);
            _calls.Add(call);
        }

        call.MarkStarted();
        call.WaitForRelease();
        if (_throwOnCancellation)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return _bodyAt(index);
    }
}
