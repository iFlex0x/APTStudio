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
        "No rotation block in this clip is readable under the packed layout. " +
        PackedRotationUnsupported;

    public const string PackedRotationBudgetExceeded =
        "The packed clip exceeds the preview rotation budget.";

    public const string ExperimentalPackedRotation =
        "experimental packed rotation (unverified)";

    public const string VerifiedPackedRotation =
        "packed rotation (decode verified; pose unverified)";

    public const string PartialPackedRotation =
        "packed rotation (partial decode; pose unverified)";

    public const string ExperimentalPackedRotationWarning =
        "Decoded rotations are diagnostic only: file-to-runtime input, key correspondence and normalization are unverified. Not supported playback.";

    public const string VerifiedPackedRotationWarning =
        "Sampled rotations, 32-key group resets and the counted layout match the runtime sampler in six measured 30 Hz controls. The 60 Hz flag path and individual clips are not independently compared. Skeleton rest/application and skinned playback are not verified.";

    public const string PartialPackedRotationWarning =
        "The counted layout and key grid were decoded, but one or more nodes were unreadable. Present transforms use the validated decode rule; this clip was not individually compared with the runtime sampler. The bone set is incomplete and skinned playback is not verified.";

    public const string AnimatedDeformationDisabled =
        "animated deformation disabled: pose application is unverified; metadata and bind pose only";

    public const string BindPoseOnly =
        "Bind pose only; animated deformation unverified.";

    public const string FrameClipPreviewUnsupported =
        "Frame-table clip preview is not implemented.";

    public const string FrameBoneNamesNotEvaluated =
        "Bone names: not evaluated for frame-table clips.";

    /// <summary>
    /// Playback samples the declared key grid on a monotonic clock. Counted
    /// clips use the verified 30/60 Hz grid; the discrete preview holds the final
    /// key for one interval before looping. Translation and root motion are not applied.
    /// </summary>
    public const string NominalPlayback = "nominal playback";

    public static string PlaybackStatus(AnimationClip clip) =>
        clip.IsVerified
            ? VerifiedPackedRotation
            : clip.IsPartial
                ? PartialPackedRotation
                : PlaybackStatus(clip.IsExperimental);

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

    public static string WithPackedWarning(string text, AnimationClip clip)
    {
        if (clip.IsVerified || clip.IsPartial)
        {
            string warning = clip.IsVerified
                ? VerifiedPackedRotationWarning
                : PartialPackedRotationWarning;
            return string.IsNullOrEmpty(text) ? warning : $"{warning} · {text}";
        }

        return WithExperimentalWarning(text, clip.IsExperimental);
    }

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

    /// <summary>
    /// Shared failure wording for a clip read. Frame-table clips use a distinct unsupported
    /// message because their metadata can be inspected but their frames cannot be evaluated.
    /// </summary>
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
