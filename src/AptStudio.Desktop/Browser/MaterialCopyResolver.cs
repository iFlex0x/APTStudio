// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Materials;

namespace AptStudio.Desktop.Browser;

internal enum MaterialCopyChoice
{
    None,
    OnlyCandidate,
    ProvenEquivalent,
    SoleDecodableFallback,
    RestoredSelection,
    UserSelection,
}

/// <summary>
/// Injection of the physical-occurrence authority into the copy chooser. The
/// chooser never performs body reads; the caller computes this off the UI thread.
/// <see cref="EquivalenceVerified"/> is true only for a clean equivalence set
/// whose accepted rows still match captured revisions.
/// </summary>
internal sealed record MaterialCopyEvidence(
    BodyOccurrenceResolution Resolution,
    bool EquivalenceVerified);

/// <summary>
/// One material slot's texture-hash candidates. The material body stores a hash reference, not an
/// archive-qualified body. <see cref="SelectedIndex"/> is therefore an explicitly chosen or
/// accepted occurrence, never proof that the material owns that physical body.
/// </summary>
internal sealed record MaterialSlotResolution(
    MaterialSlot Slot,
    IReadOnlyList<TextureOccurrence> Candidates,
    int DisplayIndex,
    int SelectedIndex,
    MaterialCopyChoice Choice,
    string Context)
{
    public TextureOccurrence? Displayed =>
        DisplayIndex >= 0 && DisplayIndex < Candidates.Count
            ? Candidates[DisplayIndex]
            : null;

    public TextureOccurrence? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Candidates.Count
            ? Candidates[SelectedIndex]
            : null;

    public bool CanOpenTexture => Selected is not null;

    public bool IsAmbiguous => Candidates.Count > 1 && SelectedIndex < 0;
}

internal static class MaterialCopyResolver
{
    public static MaterialSlotResolution Resolve(
        MaterialSlot slot,
        IReadOnlyList<TextureOccurrence> candidates,
        string? selectedKey,
        bool selectedByUser,
        MaterialCopyEvidence? evidence)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(candidates);

        TextureOccurrence[] ordered = candidates
            .OrderBy(copy => copy.ArchiveName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(copy => copy.ArchivePath, StringComparer.Ordinal)
            .ThenBy(copy => copy.BodyOffset)
            .ToArray();

        if (ordered.Length == 0)
        {
            return new MaterialSlotResolution(
                slot,
                ordered,
                -1,
                -1,
                MaterialCopyChoice.None,
                "No catalog texture occurrence matches this slot hash.");
        }

        int[] accepted = evidence is null
            ? Array.Empty<int>()
            : AcceptedIndexes(ordered, evidence.Resolution);
        HashSet<int> acceptedSet = new(accepted);
        int selected = selectedKey is null ? -1 : FindKey(ordered, selectedKey);
        if (selected >= 0)
        {
            if (selectedByUser)
            {
                return new MaterialSlotResolution(
                    slot,
                    ordered,
                    selected,
                    selected,
                    MaterialCopyChoice.UserSelection,
                    SelectedContext(ordered, selected));
            }

            if (evidence is null || acceptedSet.Contains(selected))
            {
                return new MaterialSlotResolution(
                    slot,
                    ordered,
                    selected,
                    selected,
                    MaterialCopyChoice.RestoredSelection,
                    SelectedContext(ordered, selected));
            }

            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                -1,
                MaterialCopyChoice.None,
                "The previously selected texture occurrence is not in the accepted " +
                "occurrence set. Select a copy; body association is not proven.");
        }

        if (selectedKey is not null)
        {
            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                -1,
                MaterialCopyChoice.None,
                "The selected texture occurrence is no longer in the catalog. " +
                "Select a copy; body association is not proven.");
        }

        if (ordered.Length == 1)
        {
            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                0,
                MaterialCopyChoice.OnlyCandidate,
                "Only catalog occurrence for this hash. The material stores a hash reference, " +
                "not a proven body association.");
        }

        if (evidence is null)
        {
            return Unresolved(
                slot,
                ordered,
                $"{ordered.Length:N0} texture candidates reference this hash. " +
                "Body equivalence was not established; select a copy before previewing.");
        }

        BodyOccurrenceResolution resolution = evidence.Resolution;
        int representative = RepresentativeIndex(ordered, accepted, resolution);
        if (resolution.Kind == BodyOccurrenceKind.Equivalent)
        {
            if (!evidence.EquivalenceVerified || resolution.HasRejectedCandidates)
            {
                return Unresolved(
                    slot,
                    ordered,
                    $"{ordered.Length:N0} texture candidates appear equivalent from " +
                    "unverified or rejected evidence. Select a copy explicitly; cached " +
                    "equivalence is not reused.");
            }

            if (representative < 0)
            {
                return Unresolved(
                    slot,
                    ordered,
                    "No accepted occurrence matches the catalog rows. Select a copy explicitly.");
            }

            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                representative,
                MaterialCopyChoice.ProvenEquivalent,
                $"{accepted.Length:N0} accepted catalog copies resolve to one stored-equivalence " +
                "set. The material stores a hash reference.");
        }

        if (resolution.Kind == BodyOccurrenceKind.Single && resolution.IsFallback)
        {
            if (representative < 0)
            {
                return Unresolved(
                    slot,
                    ordered,
                    "The fallback occurrence is not in the catalog copy list. Select a copy.");
            }

            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                representative,
                MaterialCopyChoice.SoleDecodableFallback,
                "Only one catalog copy was decodable; using it as a fallback, not as " +
                "proof that the other copies are equivalent.");
        }

        if (resolution.Kind == BodyOccurrenceKind.Single)
        {
            if (representative < 0)
            {
                return Unresolved(
                    slot,
                    ordered,
                    "The accepted occurrence is not in the catalog copy list. Select a copy.");
            }

            return new MaterialSlotResolution(
                slot,
                ordered,
                0,
                representative,
                MaterialCopyChoice.OnlyCandidate,
                "Only one physical bitmap occurrence is accepted for this hash. " +
                "The material stores a hash reference.");
        }

        return Unresolved(
            slot,
            ordered,
            resolution.Kind == BodyOccurrenceKind.Ambiguous
                ? $"{ordered.Length:N0} texture candidates reference this hash and their " +
                    "stored bodies differ. Select a copy before previewing."
                : "No catalog occurrence was accepted for this hash. See the texture " +
                    "diagnostics before selecting a copy.");
    }

    private static MaterialSlotResolution Unresolved(
        MaterialSlot slot,
        IReadOnlyList<TextureOccurrence> ordered,
        string context) =>
        new(
            slot,
            ordered,
            0,
            -1,
            MaterialCopyChoice.None,
            context);

    // Accepted rows can outnumber the copy list by an order of magnitude:
    // one logical material slot can resolve through hundreds of archive rows
    // to the same physical bodies. Normalize each path once and compare keys
    // instead of re-normalizing both sides for every pair.
    private static HashSet<BodyKey> AcceptedBodies(BodyOccurrenceResolution resolution)
    {
        HashSet<BodyKey> bodies = new(BodyKey.PhysicalComparer);
        foreach (AssetEntry row in resolution.AcceptedRows)
        {
            if (BodyKey.TryCreate(row.BodyArchivePath, row.Row.BodyOffset, out BodyKey key, out _))
            {
                bodies.Add(key);
            }
        }

        return bodies;
    }

    private static int[] AcceptedIndexes(
        IReadOnlyList<TextureOccurrence> ordered,
        BodyOccurrenceResolution resolution)
    {
        HashSet<BodyKey> acceptedBodies = AcceptedBodies(resolution);
        List<int> indexes = new();
        for (int index = 0; index < ordered.Count; index++)
        {
            TextureOccurrence occurrence = ordered[index];
            if (occurrence.Hash == resolution.NameHash
                && BodyKey.TryCreate(
                    occurrence.BodyArchivePath,
                    occurrence.BodyOffset,
                    out BodyKey key,
                    out _)
                && acceptedBodies.Contains(key))
            {
                indexes.Add(index);
            }
        }

        return indexes.ToArray();
    }

    private static int RepresentativeIndex(
        IReadOnlyList<TextureOccurrence> ordered,
        IReadOnlyList<int> accepted,
        BodyOccurrenceResolution resolution)
    {
        if (accepted.Count == 0
            || resolution.RepresentativeRow is not { } representative
            || !BodyKey.TryCreate(
                representative.BodyArchivePath,
                representative.Row.BodyOffset,
                out BodyKey representativeKey,
                out _))
        {
            return -1;
        }

        foreach (int index in accepted)
        {
            TextureOccurrence occurrence = ordered[index];
            if (occurrence.Hash == representative.NameHash
                && BodyKey.TryCreate(
                    occurrence.BodyArchivePath,
                    occurrence.BodyOffset,
                    out BodyKey key,
                    out _)
                && BodyKey.PhysicalComparer.Equals(key, representativeKey))
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindKey(IReadOnlyList<TextureOccurrence> candidates, string key)
    {
        for (int index = 0; index < candidates.Count; index++)
        {
            if (BrowserKeys.Texture(candidates[index]).Equals(key, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static string SelectedContext(
        IReadOnlyList<TextureOccurrence> candidates,
        int index)
    {
        TextureOccurrence copy = candidates[index];
        string label = MaterialCopyText.Label(copy, candidates);
        return $"Selected texture occurrence: {label} ({index + 1:N0} of " +
            $"{candidates.Count:N0}). Hash reference only; body association is not proven.";
    }
}

internal static class MaterialCopyText
{
    public static string Label(
        TextureOccurrence copy,
        IReadOnlyList<TextureOccurrence> candidates)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(candidates);
        int sameName = candidates.Count(item => item.ArchiveName.Equals(
            copy.ArchiveName, StringComparison.OrdinalIgnoreCase));
        int samePath = candidates.Count(item => item.ArchivePath.Equals(
            copy.ArchivePath, StringComparison.OrdinalIgnoreCase));
        string source = sameName > 1 || samePath > 1
            ? copy.ArchivePath
            : copy.ArchiveName;
        if (samePath > 1)
        {
            source += $" @0x{copy.BodyOffset:X}";
        }

        return copy.IsExternal
            ? $"{source} → {copy.BodyArchiveName}"
            : source;
    }
}
