// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.IO;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class TextureExportCommand
{
    internal static int Export(
        CliContext context,
        string gameRoot,
        string hashText,
        string outputPath,
        bool overwrite)
    {
        if (!CliHash.TryParse(hashText, out ulong name))
        {
            throw new CliCommandException(1, $"invalid texture hash '{hashText}'");
        }

        GameProfile profile = context.RequireGame(gameRoot);
        OutputDestination destination = CliOutput.Require(gameRoot, outputPath, overwrite);

        // TextureCatalog omits external rows; export needs their mapping to COMMON bodies.
        AssetCatalog catalog;
        try
        {
            catalog = AssetCatalog.Load(profile);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            context.Error.WriteLine(ex.Message);
            return 2;
        }

        int catalogFailed = CliCatalogFailures.Report(context, catalog.Failures);
        List<AssetEntry> matches = catalog.Entries
            .Where(entry => entry.ClassHash == BitmapHead.ClassHash && entry.NameHash == name)
            .ToList();
        if (matches.Count == 0)
        {
            context.Error.WriteLine(catalogFailed == 0
                ? $"texture 0x{name:X16} not found"
                : $"texture 0x{name:X16} not found in an incomplete catalog; "
                    + $"{CliFormat.N(catalogFailed)} discovery or archive failure(s) were reported.");
            return catalogFailed == 0 ? 1 : 2;
        }

        BitmapBodyResolver bodies;
        try
        {
            bodies = new BitmapBodyResolver(matches);
        }
        catch (InvalidDataException ex)
        {
            context.Error.WriteLine(ex.Message);
            return 2;
        }

        BodyOccurrenceResolution resolution = bodies.Resolve(name);
        if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
        {
            context.Error.WriteLine(
                $"texture 0x{name:X16} is ambiguous. "
                + string.Join(" ", resolution.Diagnostics));
            return 2;
        }

        if (!resolution.IsResolved || resolution.RepresentativeRow is not { } representative)
        {
            foreach (string diagnostic in resolution.Diagnostics)
            {
                context.Error.WriteLine(diagnostic);
            }

            return 2;
        }

        AssetEntry? selected = null;
        foreach (AssetEntry candidate in resolution.AcceptedRows)
        {
            if (candidate.Bitmap is { } bitmap && TextureDecoder.CanDecodeMip0(bitmap))
            {
                selected = candidate;
                break;
            }
        }

        if (selected is null
            && representative.Bitmap is { } representativeBitmap
            && TextureDecoder.CanDecodeMip0(representativeBitmap))
        {
            selected = representative;
        }

        if (selected is null)
        {
            // A resolved body can still have an unsupported bitmap layout.
            ReportUndecodableTexture(context, representative);
            return 2;
        }

        foreach (string diagnostic in resolution.Diagnostics)
        {
            context.Error.WriteLine(diagnostic);
        }

        // A successful write can still come from an incomplete lookup.
        bool partial = catalogFailed > 0 || resolution.Diagnostics.Count > 0;

        TextureEntry chosen = CreateExportEntry(selected);
        if (resolution.Occurrences.Count > 1)
        {
            context.Output.WriteLine(
                $"note: {resolution.Occurrences.Count} physical bodies share 0x{name:X16}; "
                + $"exporting {Path.GetFileName(chosen.ArchivePath)} "
                + $"{chosen.Head.Format.DisplayName} {chosen.Head.Width}x{chosen.Head.Height}");
        }

        try
        {
            TextureExport.WritePng(chosen, destination);
            long bytes = new FileInfo(destination.FullPath).Length;
            context.Output.WriteLine(
                $"{Path.GetFileName(chosen.ArchivePath)} 0x{name:X16} {chosen.Head.Width}x{chosen.Head.Height} {chosen.Head.Format.DisplayName} {CliFormat.N(bytes)} B -> {outputPath}");
            return partial ? 2 : 0;
        }
        catch (AtomicFileCollisionException ex)
        {
            context.Error.WriteLine(
                $"{ex.TargetPath}: destination already exists. Use --overwrite to replace it.");
            return 2;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            context.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static void ReportUndecodableTexture(
        CliContext context,
        AssetEntry entry)
    {
        try
        {
            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            TextureEntry texture = CreateExportEntry(entry);
            TextureDecoder.DecodeMip0(stream, texture);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
            or IOException or UnauthorizedAccessException)
        {
            context.Error.WriteLine(ex.Message);
        }
    }

    internal static TextureEntry CreateExportEntry(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Bitmap is not { } head)
        {
            throw new InvalidDataException(
                $"texture 0x{entry.NameHash:X16} has no bitmap header.");
        }

        return new TextureEntry(entry.BodyArchivePath, entry.Row, head)
        {
            Revision = entry.Revision,
        };
    }
}
