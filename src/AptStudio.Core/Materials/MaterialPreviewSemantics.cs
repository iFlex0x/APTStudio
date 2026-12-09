// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Materials;

/// <summary>
/// Confirmed material-code behavior that affects the inspection preview.
/// This is not a shader model: it only records cases where painting the stored
/// slot-0 RGB as an opaque surface is known to be wrong.
/// </summary>
public static class MaterialPreviewSemantics
{
    // CODE_CORNEA is the thin eye-cover draw. Its measured slot 0 is the
    // neutral white bitmap, and the game shader is transparent; painting it
    // opaque hides the CODE_EYE draw underneath.
    //
    // CODE_EMISSIVE_RANDOM_BLEND_EROSION is a mask-driven effect layer. All 20
    // measured occurrences declare the same slot pattern: neutral white slot 0
    // plus emissive/custom maps and no base-color texture. On Sophia part 5 the
    // mesh duplicates the body coverage and an opaque paint adds long white
    // sleeves over the real underdress and skin. Both codes are therefore
    // omitted from the opaque preview and exported as invisible overlays.
    public static bool IsTransparentOverlay(string code) =>
        string.Equals(code, "CODE_CORNEA", StringComparison.Ordinal)
        || IsAuxiliaryEffect(code);

    /// <summary>
    /// Measured mask-driven effect geometry, not a character surface. The
    /// preview and visible-model export omit it by default; complete geometry
    /// still requires the explicit include option.
    /// </summary>
    public static bool IsAuxiliaryEffect(string? code) =>
        string.Equals(
            code, "CODE_EMISSIVE_RANDOM_BLEND_EROSION", StringComparison.Ordinal);
}
