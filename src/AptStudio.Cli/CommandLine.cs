// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

internal static class CommandLine
{
    internal static bool TryParse(string[] args, out CommandInvocation? invocation)
    {
        invocation = null;
        if (args.Length == 0)
        {
            return false;
        }

        switch (args[0].ToLowerInvariant())
        {
            case "scan" when args.Length == 2:
                invocation = new(CliCommand.Scan, args[1]);
                return true;
            case "list" when args.Length is 2 or 3:
                if (args.Length == 3 && !IsRebuild(args[2]))
                {
                    return false;
                }

                invocation = new(CliCommand.List, args[1], Rebuild: args.Length == 3);
                return true;
            case "assets" when args.Length == 2:
                invocation = new(CliCommand.Assets, args[1]);
                return true;
            case "mesh" when args.Length == 3:
                invocation = new(CliCommand.Mesh, args[1], args[2]);
                return true;
            case "materials" when args.Length is 2 or 3:
                if (args.Length == 3 && !IsRebuild(args[2]))
                {
                    return false;
                }

                invocation = new(CliCommand.Materials, args[1], Rebuild: args.Length == 3);
                return true;
            case "material" when args.Length == 3:
                invocation = new(CliCommand.Material, args[1], args[2]);
                return true;
            case "skins" when args.Length == 2:
                invocation = new(CliCommand.Skins, args[1]);
                return true;
            case "skin" when args.Length == 3:
                invocation = new(CliCommand.Skin, args[1], args[2]);
                return true;
            case "animation" when args.Length == 3:
                invocation = new(CliCommand.Animation, args[1], args[2]);
                return true;
            case "animclip" when args.Length is 3 or 4:
                invocation = new(
                    CliCommand.AnimationClip,
                    args[1],
                    args[2],
                    args.Length == 4 ? args[3] : null);
                return true;
            case "skeletons" when args.Length is 2 or 3:
                if (args.Length == 3 && !IsRebuild(args[2]))
                {
                    return false;
                }

                invocation = new(CliCommand.Skeletons, args[1], Rebuild: args.Length == 3);
                return true;
            case "skeleton" when args.Length == 3:
                invocation = new(CliCommand.Skeleton, args[1], args[2]);
                return true;
            case "audio" when args.Length == 2:
                invocation = new(CliCommand.Audio, args[1]);
                return true;
            case "links" when args.Length == 2:
                invocation = new(CliCommand.Links, args[1]);
                return true;
            case "skelbind" when args.Length == 2:
                invocation = new(CliCommand.SkeletonBindings, args[1]);
                return true;
            case "pose" when args.Length is 5 or 6:
                invocation = new(
                    CliCommand.Pose,
                    args[1],
                    args[2],
                    args[3],
                    args[4],
                    args.Length == 6 ? args[5] : "z");
                return true;
            case "audioconvert" when args.Length is 5 or 6:
                if (IsKnownFlag(args[4])
                    || (args.Length == 6 && !IsOverwrite(args[5])))
                {
                    return false;
                }

                invocation = new(
                    CliCommand.AudioConvert,
                    args[1],
                    args[2],
                    args[3],
                    args[4],
                    Overwrite: args.Length == 6);
                return true;
            case "export" when args.Length is 4 or 5:
                if (IsKnownFlag(args[3])
                    || (args.Length == 5 && !IsOverwrite(args[4])))
                {
                    return false;
                }

                invocation = new(
                    CliCommand.Export,
                    args[1],
                    args[2],
                    args[3],
                    Overwrite: args.Length == 5);
                return true;
            case "exportmodel" when args.Length >= 6:
                if (IsKnownFlag(args[5]))
                {
                    return false;
                }

                bool overwrite = false;
                bool includeAuxiliary = false;
                bool exportTextures = false;
                for (int flagIndex = 6; flagIndex < args.Length; flagIndex++)
                {
                    if (IsOverwrite(args[flagIndex]))
                    {
                        overwrite = true;
                    }
                    else if (IsIncludeAuxiliary(args[flagIndex]))
                    {
                        includeAuxiliary = true;
                    }
                    else if (IsExportTextures(args[flagIndex]))
                    {
                        exportTextures = true;
                    }
                    else
                    {
                        return false;
                    }
                }

                invocation = new(
                    CliCommand.ExportModel,
                    args[1],
                    args[2],
                    args[3],
                    args[4],
                    args[5],
                    Overwrite: overwrite,
                    IncludeAuxiliary: includeAuxiliary,
                    ExportTextures: exportTextures);
                return true;
            default:
                return false;
        }
    }

    internal static void WriteUsage(TextWriter error)
    {
        error.WriteLine("usage:");
        error.WriteLine("  aptstudio scan <gameRoot>");
        error.WriteLine("  aptstudio list <gameRoot> [--rebuild]");
        error.WriteLine("  aptstudio assets <gameRoot>");
        error.WriteLine("  aptstudio mesh <gameRoot> <nameHash>");
        error.WriteLine("  aptstudio materials <gameRoot> [--rebuild]");
        error.WriteLine("  aptstudio material <gameRoot> <nameHash>");
        error.WriteLine("  aptstudio skins <gameRoot>");
        error.WriteLine("  aptstudio skin <gameRoot> <nameHash>");
        error.WriteLine("  aptstudio animation <gameRoot> <nameHash>");
        error.WriteLine("  aptstudio animclip <gameRoot> <nameHash> [frame]");
        error.WriteLine("  aptstudio skeletons <gameRoot> [--rebuild]");
        error.WriteLine("  aptstudio skeleton <gameRoot> <nameHash>");
        error.WriteLine("  aptstudio audio <gameRoot>");
        error.WriteLine("  aptstudio links <gameRoot>");
        error.WriteLine("  aptstudio skelbind <gameRoot>");
        error.WriteLine("  aptstudio pose <gameRoot> <skinHash> <boneHash> <degrees> [x|y|z]");
        error.WriteLine("  aptstudio audioconvert <gameRoot> <pack> <mediaId> <output.ogg> [--overwrite]");
        error.WriteLine("  aptstudio export <gameRoot> <nameHash> <outputPath> [--overwrite]");
        error.WriteLine("  aptstudio exportmodel <gameRoot> <mesh|skin> <nameHash> <geometry|textured|rigged|rigged-textured> <output.glb> [--overwrite] [--include-auxiliary] [--textures]");
    }

    private static bool IsRebuild(string argument) =>
        string.Equals(argument, "--rebuild", StringComparison.OrdinalIgnoreCase);

    private static bool IsOverwrite(string argument) =>
        string.Equals(argument, "--overwrite", StringComparison.OrdinalIgnoreCase);

    private static bool IsIncludeAuxiliary(string argument) =>
        string.Equals(argument, "--include-auxiliary", StringComparison.OrdinalIgnoreCase);

    private static bool IsExportTextures(string argument) =>
        string.Equals(argument, "--textures", StringComparison.OrdinalIgnoreCase);

    private static bool IsKnownFlag(string argument) =>
        IsRebuild(argument) || IsOverwrite(argument)
        || IsIncludeAuxiliary(argument) || IsExportTextures(argument);
}
