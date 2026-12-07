// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Skins;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop;

// Diagnostic capture contract: 0 only after the PNG commits, 1 for invalid
// arguments, a preflight refusal or a requested bone/animation that cannot drive
// the loaded pose, and 2 for an operational load or save failure. The image and
// its .log sidecar share OutputDestination; a successful image never owns or
// rewrites an unrelated pre-existing sidecar.
internal static class PoseScreenshotMode
{
    private const string DefaultOutput = "pose.png";

    internal static string AnimatedPoseWarning(ulong clip) =>
        $"animation 0x{clip:X16}: pose application is unverified; the captured pose is diagnostic.";

    public static int Run(string[] args)
    {
        int exitCode = 1;
        int firstOption = 1;
        string outputArgument = DefaultOutput;
        if (args.Length > 1
            && !string.IsNullOrWhiteSpace(args[1])
            && !args[1].StartsWith("--", StringComparison.Ordinal))
        {
            outputArgument = args[1];
            firstOption = 2;
        }

        string output;
        try
        {
            output = Path.GetFullPath(outputArgument);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            Console.Error.WriteLine($"Pose shot: {outputArgument} is not a valid output path.");
            return 1;
        }

        string? game = null;
        ulong? skin = null;
        ulong? bone = null;
        ulong? animation = null;
        int frame = 0;
        float x = 0f;
        float y = 0f;
        float z = 0f;
        float scale = 1f;
        bool load = false;
        string? argumentError = null;
        for (int index = firstOption; index < args.Length; index++)
        {
            string option = args[index];
            switch (option)
            {
                case "--game":
                    if (TryTakeValue(args, ref index, out string gameValue))
                    {
                        game = gameValue;
                    }
                    else
                    {
                        argumentError ??= $"{option} needs a value.";
                    }

                    break;
                case "--skin":
                    if (!TryTakeValue(args, ref index, out string skinValue))
                    {
                        argumentError ??= $"{option} needs a value.";
                    }
                    else if (!TryHash(skinValue, out ulong parsedSkin))
                    {
                        argumentError ??= $"'{skinValue}' is not a 64-bit skin hash.";
                    }
                    else
                    {
                        skin = parsedSkin;
                    }

                    break;
                case "--bone":
                    if (!TryTakeValue(args, ref index, out string boneValue))
                    {
                        argumentError ??= $"{option} needs a value.";
                    }
                    else if (!TryHash(boneValue, out ulong parsedBone))
                    {
                        argumentError ??= $"'{boneValue}' is not a 64-bit bone hash.";
                    }
                    else
                    {
                        bone = parsedBone;
                    }

                    break;
                case "--anim":
                    if (!TryTakeValue(args, ref index, out string animationValue))
                    {
                        argumentError ??= $"{option} needs a value.";
                    }
                    else if (!TryHash(animationValue, out ulong parsedAnimation))
                    {
                        argumentError ??= $"'{animationValue}' is not a 64-bit animation hash.";
                    }
                    else
                    {
                        animation = parsedAnimation;
                    }

                    break;
                case "--frame":
                    if (!TryTakeValue(args, ref index, out string frameValue))
                    {
                        argumentError ??= $"{option} needs a value.";
                    }
                    else if (!int.TryParse(
                        frameValue,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int parsedFrame))
                    {
                        argumentError ??= $"'{frameValue}' is not a frame number.";
                    }
                    else
                    {
                        frame = parsedFrame;
                    }

                    break;
                case "--load":
                    load = true;
                    break;
                case "--x":
                    if (!TryFloatArgument(
                        args, ref index, option, out float parsedX, ref argumentError))
                    {
                        break;
                    }

                    x = parsedX;
                    break;
                case "--y":
                    if (!TryFloatArgument(
                        args, ref index, option, out float parsedY, ref argumentError))
                    {
                        break;
                    }

                    y = parsedY;
                    break;
                case "--z":
                    if (!TryFloatArgument(
                        args, ref index, option, out float parsedZ, ref argumentError))
                    {
                        break;
                    }

                    z = parsedZ;
                    break;
                case "--scale":
                    if (!TryFloatArgument(
                        args, ref index, option, out float parsedScale, ref argumentError))
                    {
                        break;
                    }

                    scale = parsedScale;
                    break;
                default:
                    argumentError ??= $"unknown option '{option}'.";
                    break;
            }
        }

        // These bounds are the same ones PoseView exposes for a manual pose. Rejecting
        // them here keeps an invalid diagnostic request at exit 1 instead of letting a
        // decimal cast or NumericUpDown assignment fail later as an operational error.
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
        {
            argumentError ??= "Angles must be finite.";
        }
        else if (MathF.Abs(x) > 180f || MathF.Abs(y) > 180f || MathF.Abs(z) > 180f)
        {
            argumentError ??= "Angles must be between -180 and 180 degrees.";
        }
        else if (!float.IsFinite(scale) || scale <= 0f)
        {
            argumentError ??= "Scale must be a positive number.";
        }

        game ??= Settings.LoadLastGameRoot();
        if (!GameProfile.TryDetect(game, out GameProfile? profile, out string? error)
            || profile is null)
        {
            Console.Error.WriteLine($"Pose shot: {argumentError ?? error ?? "No game folder."}");
            return 1;
        }

        // The log lives beside the output, so nothing may be written before this check.
        string? outputDirectory = Path.GetDirectoryName(output);
        if (outputDirectory is null)
        {
            Console.Error.WriteLine(
                $"Pose shot: {output} has no output folder. Nothing was written.");
            return 1;
        }

        // Create is the single image/log gate; it touches no disk. A final image
        // link into the game is refused here instead of being replaced. The log
        // destination is optional: a refused sidecar falls back to stderr and
        // does not block an otherwise valid image.
        OutputDestination image;
        try
        {
            image = OutputDestination.Create(profile.Root, output, overwrite: true);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or UnauthorizedAccessException or IOException)
        {
            Console.Error.WriteLine($"Pose shot: {ex.Message}");
            return 1;
        }

        OutputDestination? log = null;
        try
        {
            log = image.CreateSibling(".log", overwrite: true);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or UnauthorizedAccessException or IOException)
        {
            // Diagnostics fall back to stderr; the image destination is still valid.
        }

        if (argumentError is not null)
        {
            Report(log, argumentError);
            return 1;
        }

        if (skin is null)
        {
            Report(log, "Pass --skin <hash>.");
            return 1;
        }

        AssetCatalog assets;
        AssetEntry? entry;
        ulong root;
        try
        {
            assets = AssetCatalog.Load(profile);
            List<AssetEntry> skinMatches = assets.Entries
                .Where(row => row.ClassHash == AssetClass.Skin && row.NameHash == skin)
                .ToList();
            if (skinMatches.Count == 0)
            {
                Report(log, $"skin 0x{skin:X16} was not found.");
                return 1;
            }

            SkinBodyResolver bodies = new(skinMatches);
            BodyOccurrenceResolution resolution = bodies.Resolve(skin.Value);
            if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
            {
                Report(
                    log,
                    $"skin 0x{skin:X16} is ambiguous. "
                    + string.Join(" ", resolution.Diagnostics));
                return 2;
            }

            entry = resolution.RepresentativeRow;
            IReadOnlyList<string> bodyErrors = DistinctBodyErrors(skinMatches);
            if (entry is null)
            {
                Report(
                    log,
                    resolution.Diagnostics.Count == 0
                        ? $"skin 0x{skin:X16} has no readable body."
                        : string.Join(Environment.NewLine, resolution.Diagnostics));
                return 2;
            }

            // An available occurrence is usable, but unavailable duplicate
            // occurrences are still reported on stderr without writing an error log.
            foreach (string bodyError in bodyErrors)
            {
                Console.Error.WriteLine(bodyError);
            }

            foreach (string diagnostic in resolution.Diagnostics)
            {
                Console.Error.WriteLine(diagnostic);
            }

            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            root = SkinBinding.Read(stream, entry.BodyArchivePath, entry.Row).SkeletonRoot;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or AmbiguousBodyException)
        {
            Report(log, ex.Message);
            return 2;
        }

        if (root == 0)
        {
            Report(log, "Skin has no skeleton.");
            return 1;
        }

        using Form form = new()
        {
            Text = $"Pose 0x{entry.NameHash:X16}",
            Icon = Theme.AppIcon,
            BackColor = Theme.Background,
            ForeColor = Theme.Text,
            StartPosition = FormStartPosition.CenterParent,
            MinimumSize = new Size(900, 560),
            Size = new Size(1120, 720),
            ShowInTaskbar = false,
            AutoScaleDimensions = new SizeF(7F, 15F),
            AutoScaleMode = AutoScaleMode.Font,
        };
        PoseView view = new(
            profile,
            assets.Entries,
            entry,
            root,
            showAnimation: true,
            load ? animation ?? 0 : 0);
        view.Dock = DockStyle.Fill;
        form.Controls.Add(view);
        if (Math.Abs(scale - 1f) > 0.001f)
        {
            form.Scale(new SizeF(scale, scale));
            view.SetDpiScale(scale);
        }

        form.Shown += async (_, _) =>
        {
            try
            {
                await view.LoadAsync();
                if (!view.LoadSucceeded)
                {
                    Report(log, view.LoadError ?? "Pose load failed.");
                    exitCode = 2;
                    return;
                }

                if (bone is ulong selected)
                {
                    if (!view.PoseForShot(selected, x, y, z))
                    {
                        Report(log, $"bone 0x{selected:X16} is not in this skin.");
                        exitCode = 1;
                        return;
                    }
                }

                // Apply the requested clip through the screenshot-authoritative
                // synchronous path even with --load. LoadAsync's asynchronous
                // auto-use can fail while still reporting a successful skin load,
                // which previously produced a bind-pose PNG and exit 0.
                // The successful image owns only its own path. A warning is a diagnostic for
                // this invocation, so it goes to stderr instead of rewriting an unrelated
                // pre-existing .log sidecar. Failure diagnostics still use Report/log.
                if (animation is ulong clip)
                {
                    if (!view.AnimationForShot(clip, frame))
                    {
                        Report(log, $"animation 0x{clip:X16} could not drive this skin.");
                        exitCode = 1;
                        return;
                    }

                    Console.Error.WriteLine(AnimatedPoseWarning(clip));
                }

                await Task.Delay(load ? 600 : 300);
                SaveScreenshot(form, image);
                exitCode = 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or InvalidOperationException or InvalidDataException
                or NotSupportedException or ExternalException)
            {
                Report(log, ex.ToString());
                exitCode = 2;
            }
            finally
            {
                if (!form.IsDisposed)
                {
                    form.Close();
                }
            }
        };
        Application.Run(form);
        return exitCode;
    }

    private static void SaveScreenshot(
        Form form,
        OutputDestination image)
    {
        using Bitmap bitmap = new(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        using MemoryStream stream = new();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        PublishScreenshot(stream.ToArray(), image);
    }

    // A successful image never owns the sidecar path: a pre-existing log was
    // not written by this invocation and must survive. Failed diagnostics are
    // written through OutputDestination by Report/TryWriteLog on their own paths.
    // The synthetic GUI success path is process-tested; retail rendering and DPI
    // scaling remain manual.
    internal static void PublishScreenshot(
        byte[] png,
        OutputDestination image)
    {
        image.WriteAllBytes(png);
    }

    internal static List<string> DistinctBodyErrors(IEnumerable<AssetEntry> entries) =>
        entries
            .Where(entry => !entry.BodyAvailable)
            .Select(entry => entry.BodyError)
            .OfType<string>()
            .Where(error => !string.IsNullOrWhiteSpace(error))
            .Distinct(StringComparer.Ordinal)
            .ToList();



    private static void Report(OutputDestination? log, string message)
    {
        if (!TryWriteLog(log, message))
        {
            Console.Error.WriteLine($"Pose shot: {message}");
        }
    }

    private static bool TryWriteLog(OutputDestination? log, string message)
    {
        if (log is null)
        {
            return false;
        }

        try
        {
            log.WriteAllBytes(Encoding.UTF8.GetBytes(message + Environment.NewLine));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryTakeValue(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length
            || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }

    private static bool TryFloatArgument(
        string[] args,
        ref int index,
        string option,
        out float value,
        ref string? error)
    {
        if (!TryTakeValue(args, ref index, out string text))
        {
            error ??= $"{option} needs a value.";
            value = 0f;
            return false;
        }

        if (!float.TryParse(
            text,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out value))
        {
            error ??= $"'{text}' is not a number.";
            return false;
        }

        return true;
    }

    private static bool TryHash(string text, out ulong hash) =>
        ulong.TryParse(
            text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text,
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out hash);
}
