// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

internal static class AnimationText
{
    public const string PackedRotationUnsupported =
        "Packed rotation playback is unavailable for this body.";

    public const string PackedRotationNoReadableBlock =
        "No readable packed rotation data in this clip. " +
        PackedRotationUnsupported;

    public const string PackedRotationBudgetExceeded =
        "The packed clip exceeds the preview rotation budget.";

    public const string ExperimentalPackedRotation =
        "experimental packed rotation";

    public const string VerifiedPackedRotation =
        "packed rotation (decoded; pose not applied)";

    public const string PartialPackedRotation =
        "packed rotation (partial decode; pose not applied)";

    public const string ExperimentalPackedRotationWarning =
        "Packed rotation inspection is experimental; playback is not supported.";

    public const string VerifiedPackedRotationWarning =
        "Packed rotation inspection is experimental and shown for inspection only; skeleton application and skinned playback are not supported.";

    public const string PartialPackedRotationWarning =
        "Packed rotation inspection is experimental. One or more rotation nodes could not be decoded, so the bone set is incomplete; playback is not supported.";

    public const string AnimatedDeformationDisabled =
        "animated deformation not supported; metadata and bind pose only";

    public const string BindPoseOnly =
        "Bind pose only; animated deformation is not supported.";

    public const string FrameClipPreviewUnsupported =
        "Frame-table clip preview is not supported.";

    public const string FrameBoneNamesNotEvaluated =
        "Bone names are not evaluated for frame-table clips.";

    public const string NominalPlayback = "playback (nominal timing)";

    public static string PlaybackStatus(AnimationClip clip) =>
        PlaybackStatus(clip.IsExperimental, clip.IsVerified, clip.IsPartial);

    public static string PlaybackStatus(bool experimental) =>
        experimental ? ExperimentalPackedRotation : NominalPlayback;

    public static string PlaybackStatus(bool experimental, bool verified, bool partial = false) =>
        verified ? VerifiedPackedRotation
            : partial ? PartialPackedRotation
            : PlaybackStatus(experimental);

    public static string WithExperimentalWarning(string text, bool experimental)
    {
        if (!experimental)
        {
            return text;
        }

        return string.IsNullOrEmpty(text)
            ? ExperimentalPackedRotationWarning
            : $"{ExperimentalPackedRotationWarning} · {text}";
    }

    public static string WithPackedWarning(string text, AnimationClip clip) =>
        WithPackedWarning(text, clip.IsExperimental, clip.IsVerified, clip.IsPartial);

    public static string WithPackedWarning(
        string text,
        bool experimental,
        bool verified,
        bool partial)
    {
        if (verified || partial)
        {
            string warning = verified
                ? VerifiedPackedRotationWarning
                : PartialPackedRotationWarning;
            return string.IsNullOrEmpty(text) ? warning : $"{warning} · {text}";
        }

        return WithExperimentalWarning(text, experimental);
    }

    public static string ClipFailureText(
        AnimationClipReadKind kind,
        string message,
        bool frameClip) =>
        kind switch
        {
            AnimationClipReadKind.NoReadableRotationBlock =>
                PackedRotationNoReadableBlock,
            AnimationClipReadKind.UnrecognizedEncoding when frameClip =>
                FrameClipPreviewUnsupported,
            AnimationClipReadKind.DecodedBudgetExceeded =>
                $"{PackedRotationBudgetExceeded} {message}",
            _ => message,
        };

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
            $" ({table.CandidateCount} matches)";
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
