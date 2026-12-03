// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace AptStudio.Core.Materials;

public sealed record MaterialSlot(int Index, ulong TextureHash)
{
    public MaterialSlotRole Role => MaterialSlotRoles.Role(Index);
}

public sealed record MaterialData
{
    public const int MinBodySize = 0x36C;

    private const int VersionOffset = 0x130;
    private const int CodeLengthOffset = 0x18C;
    private const int CodeOffset = 0x190;
    private const int TableSize = 12 + MaterialSlotRoles.Count * 8;

    private IReadOnlyList<MaterialSlot> _slots;

    public MaterialData(
        MaterialHead Head,
        uint Version,
        string Code,
        ulong Mask,
        uint Refs,
        IReadOnlyList<MaterialSlot> Slots)
        : this(Head, Version, Code, Mask, Refs, Slots, owned: false)
    {
    }

    private MaterialData(
        MaterialHead head,
        uint version,
        string code,
        ulong mask,
        uint refs,
        IReadOnlyList<MaterialSlot> slots,
        bool owned)
    {
        Head = head;
        Version = version;
        Code = code;
        Mask = mask;
        Refs = refs;
        _slots = owned ? OwnedSlots(slots) : SnapshotSlots(slots);
    }

    public MaterialHead Head { get; init; }

    public uint Version { get; init; }

    public string Code { get; init; }

    public ulong Mask { get; init; }

    public uint Refs { get; init; }

    /// <summary>
    /// Slots are an owned read-only snapshot. A <c>with</c> expression that
    /// replaces this property snapshots the replacement too.
    /// </summary>
    public IReadOnlyList<MaterialSlot> Slots
    {
        get => _slots;
        init => _slots = SnapshotSlots(value);
    }

    public ulong Signature { get; init; }

    // Exact bytes before the required terminating NUL. Code is the ASCII
    // projection used for display/search; high bytes appear there as '?'.
    // Parse populates this; directly constructed records leave it empty. The
    // property participates in record equality, and `with` can change Code
    // without changing it; no current consumer relies on MaterialData equality.
    public ReadOnlyMemory<byte> CodeBytes { get; init; } = ReadOnlyMemory<byte>.Empty;

    public bool IsAnimation => Head.IsAnimation;

    public void Deconstruct(
        out MaterialHead Head,
        out uint Version,
        out string Code,
        out ulong Mask,
        out uint Refs,
        out IReadOnlyList<MaterialSlot> Slots)
    {
        Head = this.Head;
        Version = this.Version;
        Code = this.Code;
        Mask = this.Mask;
        Refs = this.Refs;
        Slots = this.Slots;
    }

    internal static MaterialData FromOwned(
        MaterialHead head,
        uint version,
        string code,
        ulong mask,
        uint refs,
        IReadOnlyList<MaterialSlot> slots,
        ulong signature = 0,
        ReadOnlyMemory<byte> codeBytes = default) =>
        new(head, version, code, mask, refs, slots, owned: true)
        {
            Signature = signature,
            CodeBytes = codeBytes,
        };

    private static IReadOnlyList<MaterialSlot> SnapshotSlots(IReadOnlyList<MaterialSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        MaterialSlot[] copy = new MaterialSlot[slots.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = slots[index];
        }

        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<MaterialSlot> OwnedSlots(IReadOnlyList<MaterialSlot> slots) =>
        slots switch
        {
            List<MaterialSlot> list => list.AsReadOnly(),
            MaterialSlot[] array => Array.AsReadOnly(array),
            _ => SnapshotSlots(slots),
        };

    public static MaterialData Parse(MaterialHead head, byte[] body, string source)
    {
        return Parse(head, body, source, 0);
    }

    internal static MaterialData Parse(
        MaterialHead head, byte[] body, string source, ulong signature)
    {
        if (body.Length < MinBodySize)
        {
            throw new InvalidDataException(
                $"{source}: material body is {body.Length} bytes, need {MinBodySize}.");
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(VersionOffset));
        if (version != 5)
        {
            throw new InvalidDataException($"{source}: material version {version} is not measured.");
        }

        int codeLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(CodeLengthOffset));
        if (codeLength is < 1 or > 256 || CodeOffset + codeLength > body.Length)
        {
            throw new InvalidDataException($"{source}: code length {codeLength} is invalid.");
        }

        // codeLength selects a terminated byte string; it is not a C-string
        // scan. The final byte must be NUL, but interior NUL and high bytes are
        // preserved rather than treated as a terminator or corruption.
        if (body[CodeOffset + codeLength - 1] != 0)
        {
            throw new InvalidDataException($"{source}: code string is not NUL-terminated.");
        }

        int tableAt = CodeOffset + codeLength;
        if (tableAt + TableSize > body.Length)
        {
            throw new InvalidDataException(
                $"{source}: bitmap table at {tableAt} overruns {body.Length} bytes.");
        }

        ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(tableAt));
        uint refs = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(tableAt + 8));
        // Only bits 0..57 name slots. Higher bits and set bits with a zero hash
        // are preserved in Mask; no retained evidence establishes a stricter
        // reserved-bit or mask/slot bijection policy.
        ulong bitset = 0;
        List<MaterialSlot> slots = new();
        for (int index = 0; index < MaterialSlotRoles.Count; index++)
        {
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(
                body.AsSpan(tableAt + 12 + index * 8));
            if (hash == 0)
            {
                continue;
            }

            bitset |= 1UL << index;
            slots.Add(new MaterialSlot(index, hash));
        }

        if ((mask & bitset) != bitset)
        {
            throw new InvalidDataException(
                $"{source}: bitmap mask 0x{mask:X16} is missing bits 0x{bitset & ~mask:X16}.");
        }

        byte[] codeBytes = body.AsSpan(CodeOffset, codeLength - 1).ToArray();
        string code = Encoding.ASCII.GetString(codeBytes);
        return FromOwned(head, version, code, mask, refs, slots, signature, codeBytes);
    }
}
