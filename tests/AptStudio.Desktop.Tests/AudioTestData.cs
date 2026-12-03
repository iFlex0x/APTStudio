// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Tests;

internal static class AudioTestData
{
    public static byte[] ToneOgg { get; } = File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "tone-22050-mono.ogg"));
}
