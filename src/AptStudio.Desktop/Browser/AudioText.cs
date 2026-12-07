// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;

namespace AptStudio.Desktop.Browser;

internal static class AudioText
{
    public static string ShortLanguage(string language)
    {
        int parenthesis = language.IndexOf('(');
        return parenthesis > 0 ? language[..parenthesis] : language;
    }

    public static string Pack(string name)
    {
        foreach (string suffix in new[] { ".PC.PCK", ".PCK", ".PC" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^suffix.Length];
            }
        }

        return name;
    }

    public static string ExportName(AudioEntry media)
    {
        string stem = Pack(media.PackName);
        string name = media.Name
            ?? $"{stem}_{media.Id:X8}_{ShortLanguage(media.Language)}";
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name + ".ogg";
    }
}
