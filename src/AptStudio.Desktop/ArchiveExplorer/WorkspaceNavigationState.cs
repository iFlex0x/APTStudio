// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed record WorkspaceNavigationState(
    int MaterialSlot = -1,
    TextureOccurrence? MaterialCopy = null,
    int SkinPart = -1,
    MeshCamera? MeshCamera = null,
    bool MeshWireframe = false,
    string? InspectorTab = null);
