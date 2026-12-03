// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Materials;
using AptStudio.Core.Skins;

namespace AptStudio.Core.Tests;

public sealed class PublicShapeTests
{
    [Fact]
    public void KeepsOriginalPublicShapes()
    {
        ConstructorInfo materialConstructor =
            Assert.Single(typeof(MaterialData).GetConstructors());
        Assert.Equal(6, materialConstructor.GetParameters().Length);
        MethodInfo parse = Assert.Single(
            typeof(MaterialData).GetMethods(BindingFlags.Public | BindingFlags.Static),
            method => method.Name == nameof(MaterialData.Parse));
        Assert.Equal(3, parse.GetParameters().Length);
        Assert.Equal(
            6,
            typeof(MaterialData).GetMethod(nameof(MaterialData.Deconstruct))!
                .GetParameters().Length);
        PropertyInfo signature = typeof(MaterialData).GetProperty(nameof(MaterialData.Signature))!;
        Assert.True(signature.SetMethod!.IsPublic);

        ConstructorInfo partConstructor = Assert.Single(typeof(SkinPart).GetConstructors());
        Assert.Equal(9, partConstructor.GetParameters().Length);
        Assert.Equal(
            9,
            typeof(SkinPart).GetMethod(nameof(SkinPart.Deconstruct))!
                .GetParameters().Length);
        PropertyInfo packetOffset = typeof(SkinPart).GetProperty(
            "PacketOffset",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.False(packetOffset.GetMethod!.IsPublic);
        Assert.True(packetOffset.SetMethod!.IsAssembly);
    }
}
