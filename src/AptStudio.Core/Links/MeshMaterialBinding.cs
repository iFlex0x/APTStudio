// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Links;

public static class MeshMaterialBinding
{
    // A packet signature is a material family, not an identity. The declared
    // mesh link names are the identity; packets only supply per-draw order.
    internal static IReadOnlyList<ulong>? Order(
        IReadOnlyList<ulong> names,
        IReadOnlyDictionary<ulong, ulong> signatures,
        IReadOnlyList<ulong> packets,
        int drawCount) =>
        Order(names, signatures, packets, drawCount, splitSurface: false);

    internal static IReadOnlyList<ulong>? Order(
        IReadOnlyList<ulong> names,
        IReadOnlyDictionary<ulong, ulong> signatures,
        IReadOnlyList<ulong> packets,
        int drawCount,
        bool splitSurface)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(signatures);
        ArgumentNullException.ThrowIfNull(packets);

        if (drawCount <= 0 || names.Count == 0)
        {
            return null;
        }

        if (drawCount == 1)
        {
            return OrderSingleDraw(names, signatures, packets);
        }

        if (packets.Count != drawCount || (!splitSurface && names.Count != drawCount))
        {
            return null;
        }

        Dictionary<ulong, ulong> bySignature = new(packets.Count);
        foreach (ulong name in names)
        {
            if (!signatures.TryGetValue(name, out ulong signature) || signature == 0)
            {
                return null;
            }

            if (!bySignature.TryAdd(signature, name))
            {
                return null;
            }
        }

        ulong[] ordered = new ulong[drawCount];
        HashSet<ulong> used = new(drawCount);
        for (int draw = 0; draw < drawCount; draw++)
        {
            if (!bySignature.TryGetValue(packets[draw], out ulong name))
            {
                return null;
            }

            ordered[draw] = name;
            used.Add(name);
        }

        // Split meshes have measured repeated names (AD76 resolves F588 twice).
        // Non-split repeats are not established by the corpus, so the count
        // check above keeps them unresolved.
        return used.Count == names.Count ? ordered : null;
    }

    private static IReadOnlyList<ulong>? OrderSingleDraw(
        IReadOnlyList<ulong> names,
        IReadOnlyDictionary<ulong, ulong> signatures,
        IReadOnlyList<ulong> packets)
    {
        if (names.Count != 1)
        {
            return null;
        }

        ulong name = names[0];
        if (packets.Count == 0)
        {
            return [name];
        }

        if (packets.Count != 1
            || !signatures.TryGetValue(name, out ulong signature)
            || signature == 0)
        {
            return null;
        }

        return signature == packets[0] ? [name] : null;
    }
}
