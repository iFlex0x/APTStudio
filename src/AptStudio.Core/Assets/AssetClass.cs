// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

public static class AssetClass
{
    public const ulong Bitmap = BitmapHead.ClassHash;
    public const ulong Mesh = MeshHead.ClassHash;
    public const ulong Skin = SkinHead.SkinClass;
    public const ulong Animation = AnimationHead.AnimationClass;
    public const ulong Material = MaterialHead.MaterialClass;

    public static string Name(ulong classHash) => classHash switch
    {
        Bitmap => "Bitmap_Z",
        Mesh => "Mesh_Z",
        Skin => "Skin_Z",
        Animation => "Animation_Z",
        Material => "Material_Z",
        MaterialHead.AnimClass => "MaterialAnim_Z",
        SkeletonHead.SkeletonClass => "Skel_Z",
        _ => $"0x{classHash:X16}",
    };
}
