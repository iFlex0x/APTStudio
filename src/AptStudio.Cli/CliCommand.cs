// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

internal enum CliCommand
{
    Scan,
    List,
    Assets,
    Mesh,
    Materials,
    Material,
    Skins,
    Skin,
    Animation,
    AnimationClip,
    Skeletons,
    Skeleton,
    Audio,
    Links,
    SkeletonBindings,
    Pose,
    AudioConvert,
    Export
}

// The parser checks arity and flags. Handlers validate values in command-specific order.
internal sealed record CommandInvocation(
    CliCommand Command,
    string GameRoot,
    string? First = null,
    string? Second = null,
    string? Third = null,
    string? Fourth = null,
    bool Rebuild = false,
    bool Overwrite = false);
