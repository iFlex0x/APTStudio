// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

internal static class CliApplication
{
    internal static int Run(TextWriter output, TextWriter error, string[] args)
    {
        if (!CommandLine.TryParse(args, out CommandInvocation? invocation)
            || invocation is null)
        {
            CommandLine.WriteUsage(error);
            return 1;
        }

        CliContext context = new(output, error);
        try
        {
            return Dispatch(invocation, context);
        }
        catch (CliCommandException ex)
        {
            error.WriteLine(ex.Message);
            return ex.ExitCode;
        }
    }

    private static int Dispatch(CommandInvocation request, CliContext context) =>
        request.Command switch
        {
            CliCommand.Scan => ArchiveCommands.Scan(context, request.GameRoot),
            CliCommand.List => ArchiveCommands.List(
                context, request.GameRoot, request.Rebuild),
            CliCommand.Assets => CatalogCommands.Assets(context, request.GameRoot),
            CliCommand.Mesh => GeometryCommands.Mesh(
                context, request.GameRoot, request.First ?? string.Empty),
            CliCommand.Materials => MaterialCommands.Materials(
                context, request.GameRoot, request.Rebuild),
            CliCommand.Material => MaterialCommands.Material(
                context, request.GameRoot, request.First ?? string.Empty),
            CliCommand.Skins => GeometryCommands.Skins(context, request.GameRoot),
            CliCommand.Skin => GeometryCommands.Skin(
                context, request.GameRoot, request.First ?? string.Empty),
            CliCommand.Animation => AnimationCommands.Animation(
                context, request.GameRoot, request.First ?? string.Empty),
            CliCommand.AnimationClip => AnimationCommands.AnimationClipCommand(
                context,
                request.GameRoot,
                request.First ?? string.Empty,
                request.Second),
            CliCommand.Skeletons => AnimationCommands.Skeletons(
                context, request.GameRoot, request.Rebuild),
            CliCommand.Skeleton => AnimationCommands.Skeleton(
                context, request.GameRoot, request.First ?? string.Empty),
            CliCommand.Audio => AudioCommands.Audio(context, request.GameRoot),
            CliCommand.Links => CatalogCommands.Links(context, request.GameRoot),
            CliCommand.SkeletonBindings => CatalogCommands.SkeletonBindings(
                context, request.GameRoot),
            CliCommand.Pose => GeometryCommands.Pose(
                context,
                request.GameRoot,
                request.First ?? string.Empty,
                request.Second ?? string.Empty,
                request.Third ?? string.Empty,
                request.Fourth ?? "z"),
            CliCommand.AudioConvert => AudioCommands.AudioConvert(
                context,
                request.GameRoot,
                request.First ?? string.Empty,
                request.Second ?? string.Empty,
                request.Third ?? string.Empty,
                request.Overwrite),
            CliCommand.Export => TextureExportCommand.Export(
                context,
                request.GameRoot,
                request.First ?? string.Empty,
                request.Second ?? string.Empty,
                request.Overwrite),
            CliCommand.ExportModel => ModelExportCommand.Export(
                context,
                request.GameRoot,
                request.First ?? string.Empty,
                request.Second ?? string.Empty,
                request.Third ?? string.Empty,
                request.Fourth ?? string.Empty,
                request.Overwrite,
                request.IncludeAuxiliary,
                request.ExportTextures),
            _ => throw new InvalidOperationException(
                $"Unhandled CLI command {request.Command}."),
        };
}
