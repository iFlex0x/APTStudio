// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Materials;

public static class MaterialPreviewSemantics
{
    // CODE_CORNEA is a transparent eye cover. CODE_EMISSIVE_RANDOM_BLEND_EROSION
    // is a mask-driven effect layer without base color. Both are previewed and
    // exported as transparent overlays.
    public static bool IsTransparentOverlay(string code) =>
        string.Equals(code, "CODE_CORNEA", StringComparison.Ordinal)
        || IsAuxiliaryEffect(code);

    public static bool IsAuxiliaryEffect(string? code) =>
        string.Equals(
            code, "CODE_EMISSIVE_RANDOM_BLEND_EROSION", StringComparison.Ordinal);
}
