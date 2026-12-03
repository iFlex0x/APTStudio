// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailReloadTests
{
    [Fact]
    public void ApplySessionWithTheSameArchiveDropsPublishedThumbnails()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        string directory = Directory.CreateTempSubdirectory(
            "aptstudio-thumbnail-reload-").FullName;
        try
        {
            string path = Path.Combine(directory, "A.DPC");
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            AssetEntry before = GameSessionTestData.Entry(
                path, 0x5151, 32, AssetClass.Bitmap);
            TextureEntry texture = before.Texture
                ?? throw new InvalidOperationException("the fixture produced no texture");
            using Bitmap decoded = new(32, 32);
            using ThumbnailCache cache = new(_ => decoded);
            ThumbnailCache previous = Field<ThumbnailCache>(form, "_thumbnailCache");
            previous.Dispose();
            SetField(form, "_thumbnailCache", cache);
            cache.SetVisible([texture]);
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => ReferenceEquals(cache.GetCached(texture), decoded),
                "the fixture thumbnail was not published");

            File.WriteAllBytes(path, [5, 6, 7, 8]);
            AssetEntry after = before with
            {
                Revision = new SourceRevision(
                    4, new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc)),
            };
            GameSession reload = GameSessionTestData.CreateSession(
                game.Profile, GameSessionTestData.Catalog([after]), revision: 2);
            GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
            SetField(loader, "_current", reload);

            ApplySession(form, reload);

            Assert.Same(cache.Placeholder, cache.GetCached(texture));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void ApplySession(BrowserForm form, GameSession session)
    {
        MethodInfo apply = typeof(BrowserForm).GetMethod(
            "ApplySession",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(GameSession)],
            modifiers: null)
            ?? throw new InvalidOperationException("ApplySession not found.");
        apply.Invoke(form, [session]);
    }

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }
}
