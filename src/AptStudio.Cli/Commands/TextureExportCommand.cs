// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class TextureExportCommand
{
    internal static int Export(
        CliContext context,
        string gameRoot,
        string hashText,
        string outputPath)
    {
        string text = hashText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? hashText[2..]
            : hashText;
        if (!ulong.TryParse(
            text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong name))
        {
            throw new CliCommandException(1, $"invalid texture hash '{hashText}'");
        }

        GameProfile profile = context.RequireGame(gameRoot);
        string[] files = CliGameFiles.FindDpcs(profile);
        OutputDestination destination = CliOutput.Require(gameRoot, outputPath);

        List<TextureEntry> matches = new();
        int failedArchives = 0;
        string? externalMatch = null;
        foreach (string file in files)
        {
            string archiveName = Path.GetFileName(file);
            try
            {
                DpcArchive archive = DpcArchive.Open(file);
                if (archive.BodyLocation != BodyLocation.Local)
                {
                    if (archive.Entries.Concat(archive.SecondaryEntries).Any(entry =>
                        entry.ClassHash == BitmapHead.ClassHash && entry.NameHash == name))
                    {
                        externalMatch ??= archiveName;
                    }

                    continue;
                }

                matches.AddRange(TextureCache.LoadOrScan(archive, false, out _)
                    .Where(texture => texture.Head.NameHash == name));
            }
            catch (InvalidDataException ex)
            {
                failedArchives++;
                context.Error.WriteLine(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failedArchives++;
                context.Error.WriteLine($"{archiveName}: {ex.Message}");
            }
        }

        if (matches.Count == 0)
        {
            if (externalMatch is not null)
            {
                context.Error.WriteLine(
                    $"{externalMatch}: texture 0x{name:X16} resolves into another archive; external bodies are not decoded.");
                return 2;
            }

            context.Error.WriteLine($"texture 0x{name:X16} not found");
            return failedArchives == 0 ? 1 : 2;
        }

        List<TextureEntry> decodable = matches
            .Where(TextureDecoder.CanDecodeMip0)
            .ToList();
        if (decodable.Count == 0)
        {
            try
            {
                TextureEntry first = matches[0];
                using FileStream stream = new(
                    first.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                TextureDecoder.DecodeMip0(stream, first);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
                or IOException or UnauthorizedAccessException)
            {
                context.Error.WriteLine(ex.Message);
            }

            return 2;
        }

        TextureEntry chosen = decodable[0];
        if (matches.Count > 1)
        {
            context.Output.WriteLine(
                $"note: {matches.Count} rows share 0x{name:X16}; exporting {Path.GetFileName(chosen.ArchivePath)} {chosen.Head.Format.DisplayName} {chosen.Head.Width}x{chosen.Head.Height}");
        }

        try
        {
            TextureExport.WritePng(chosen, destination);
            long bytes = new FileInfo(destination.FullPath).Length;
            context.Output.WriteLine(
                $"{Path.GetFileName(chosen.ArchivePath)} 0x{name:X16} {chosen.Head.Width}x{chosen.Head.Height} {chosen.Head.Format.DisplayName} {CliFormat.N(bytes)} B -> {outputPath}");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            context.Error.WriteLine(ex.Message);
            return 2;
        }
    }
}
