// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

internal static class AnimationText
{
    public const string PackedRotationUnsupported =
        "Packed rotation playback is unsupported for the shipped encoding.";

    public const string PackedRotationModelRejected =
        "Packed rotation values are outside the current unit-sphere model. " +
        PackedRotationUnsupported;

    public const string PackedRotationNoReadableBlock =
        "No rotation block in this clip is readable under the current packed layout. " +
        PackedRotationUnsupported;

    public const string PackedRotationBudgetExceeded =
        "The packed clip exceeds the preview rotation budget.";

    public const string FrameClipPreviewUnsupported =
        "Frame-table clip preview is not implemented.";

    public const string FrameBoneNamesNotEvaluated =
        "Bone names: not evaluated for frame-table clips.";

    /// <summary>
    /// Playback samples the declared duration on a monotonic clock. The 30 Hz
    /// key grid is measured, not a verified format invariant, and the per-frame
    /// key mapping for multi-group clips is unverified.
    /// </summary>
    public const string NominalPlayback = "nominal playback";

    public static string SourceLabel(AssetEntry animation)
    {
        string source = Path.GetFileName(animation.ArchivePath);
        return animation.BodyArchivePath.Equals(
            animation.ArchivePath, StringComparison.OrdinalIgnoreCase)
            ? source
            : $"{source} · data {Path.GetFileName(animation.BodyArchivePath)}";
    }

    public static string DiscoveryStatus(AnimationData data)
    {
        AnimationTableDiscovery table = data.Encoding == AnimationEncoding.Packed
            ? data.BoneTable
            : data.FrameTable;
        string kind = data.Encoding == AnimationEncoding.Packed
            ? "bone table"
            : "frame table";
        if (!table.Found)
        {
            return table.ScanExhausted ? $"{kind} scan exhausted" : "";
        }

        string state = table.Ambiguous ? "inferred, ambiguous" : "inferred";
        if (table.ScanExhausted)
        {
            state += ", scan exhausted";
        }

        return $"{kind} {state} at 0x{table.SelectedOffset.GetValueOrDefault():X}" +
            $" ({table.CandidateCount} candidates)";
    }

    public static string WithDiagnostics(
        string text,
        IReadOnlyList<AnimationCandidateDiagnostic> diagnostics) =>
        WithDiagnostics(
            text,
            diagnostics.Select(diagnostic => diagnostic.Message).ToArray());

    public static string WithDiagnostics(
        string text,
        IReadOnlyList<string> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            return text;
        }

        string detail = diagnostics.Count == 1
            ? diagnostics[0]
            : $"{diagnostics[0]} (+{diagnostics.Count - 1} more)";
        return string.IsNullOrEmpty(text) ? detail : $"{text} · {detail}";
    }
}
