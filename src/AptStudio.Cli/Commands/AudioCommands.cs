// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using AptStudio.Core.Audio;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class AudioCommands
{
    internal static int Audio(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AudioCatalog catalog = AudioCatalog.Load(profile);
            watch.Stop();
            Dictionary<string, int> channels = new();
            Dictionary<string, int> codecs = new();
            Dictionary<string, int> languages = new();
            int named = 0;
            double seconds = 0;
            foreach (AudioEntry entry in catalog.Entries)
            {
                string key = $"{entry.Info.Channels}ch {entry.Info.SampleRate} Hz";
                channels[key] = channels.GetValueOrDefault(key) + 1;
                codecs[entry.Info.Codec] = codecs.GetValueOrDefault(entry.Info.Codec) + 1;
                languages[entry.Language] = languages.GetValueOrDefault(entry.Language) + 1;
                named += entry.Name is null ? 0 : 1;
                seconds += entry.DurationSeconds;
            }

            context.Output.WriteLine(
                $"audio: {CliFormat.N(catalog.Entries.Count)} media, {CliFormat.N(catalog.Archives.Count)} packs with media, {CliFormat.N(catalog.Packs)} packs, {CliFormat.N(catalog.Previews)} previews skipped, {CliFormat.N(catalog.Plugins)} plugin skipped, {catalog.Failures.Count} failed, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            context.Output.WriteLine($"  duration {TimeSpan.FromSeconds(seconds):c}, named {CliFormat.N(named)}");
            context.Output.WriteLine($"  codecs {FormatCounts(codecs)}");
            context.Output.WriteLine($"  channels {FormatCounts(channels)}");
            context.Output.WriteLine($"  languages {FormatCounts(languages)}");
            foreach (AudioArchive archive in catalog.Archives)
            {
                context.Output.WriteLine($"  {Path.GetFileName(archive.Path),-30} {CliFormat.N(archive.Media)}");
            }

            foreach (CatalogFailure failure in catalog.Failures)
            {
                context.Error.WriteLine($"{Path.GetFileName(failure.Path)}: {failure.Message}");
            }

            return catalog.Failures.Count == 0 ? 0 : 2;
        });
    }

    internal static int AudioConvert(
        CliContext context,
        string gameRoot,
        string packText,
        string idText,
        string outputPath)
    {
        if (!CliHash.TryParse(idText, out ulong id) || id > uint.MaxValue)
        {
            throw new CliCommandException(1, $"'{idText}' is not a 32-bit media id.");
        }

        GameProfile profile = context.RequireGame(gameRoot);
        OutputDestination destination = CliOutput.Require(profile.Root, outputPath);
        return CliErrors.Expected(1, () =>
        {
            AudioCatalog catalog = AudioCatalog.Load(profile);
            string pack = NormalizePack(packText);
            List<AudioEntry> matches = catalog.Entries
                .Where(entry => entry.Id == id
                    && string.Equals(NormalizePack(entry.PackName), pack, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.Size)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    1, $"no audio 0x{id:X8} in pack {packText}.");
            }

            AudioEntry media = matches[0];
            string source = $"{media.PackName} 0x{media.Id:X8}";
            using CancellationTokenSource conversion = new();
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                conversion.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;
            try
            {
                byte[] ogg;
                using (FileStream stream = new(
                    media.PackPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    ogg = WemConverter.ToOgg(
                        stream,
                        media.Offset,
                        media.Size,
                        source,
                        conversion.Token);
                }

                conversion.Token.ThrowIfCancellationRequested();
                destination.WriteAllBytes(ogg);

                context.Output.WriteLine(
                    $"converted {media.PackName} 0x{media.Id:X8} -> {destination.FullPath} ({CliFormat.N(ogg.Length)} bytes, {media.DurationSeconds:F2}s, {media.Info.Channels}ch {media.Info.SampleRate} Hz, {media.Info.Codec})");
                if (matches.Count > 1)
                {
                    context.Output.WriteLine(
                        $"  {CliFormat.N(matches.Count)} copies in the pack, wrote the largest.");
                }

                return 0;
            }
            catch (OperationCanceledException)
            {
                throw new CliCommandException(
                    2, $"audio conversion of {source} was canceled.");
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        });
    }

    private static string NormalizePack(string text)
    {
        string name = Path.GetFileName(text.Trim());
        foreach (string suffix in new[] { ".PC.PCK", ".PCK", ".PC" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^suffix.Length];
            }
        }

        return name;
    }

    private static string FormatCounts(Dictionary<string, int> counts) =>
        string.Join(", ", counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={CliFormat.N(pair.Value)}"));
}
