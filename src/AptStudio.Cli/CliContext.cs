// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Cli;

internal sealed class CliContext(TextWriter output, TextWriter error)
{
    internal TextWriter Output { get; } = output;

    internal TextWriter Error { get; } = error;

    internal GameProfile RequireGame(string? gameRoot)
    {
        if (!GameProfile.TryDetect(gameRoot, out GameProfile? profile, out string? error)
            || profile is null)
        {
            throw new CliCommandException(1, error ?? "Game folder was not recognized.");
        }

        return profile;
    }
}
