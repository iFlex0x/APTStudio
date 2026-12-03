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

// Raw command-line fields after arity and flag validation. Value syntax (hashes,
// frames, angles) stays with the handler so validation order and messages are
// unchanged from the original controller.
internal sealed record CommandInvocation(
    CliCommand Command,
    string GameRoot,
    string? First = null,
    string? Second = null,
    string? Third = null,
    string? Fourth = null,
    bool Rebuild = false);
