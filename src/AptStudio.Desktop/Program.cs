// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Desktop.ArchiveExplorer;

namespace AptStudio.Desktop;

internal static class Program
{
    private const int RetiredSwitchExitCode = 2;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && IsRetiredScreenshotSwitch(args[0]))
        {
            return RejectRetiredScreenshotSwitch(args[0]);
        }

        bool dark = !args.Contains("--light", StringComparer.OrdinalIgnoreCase);
        InitializeWinForms(dark);

        if (args.Length > 0
            && string.Equals(args[0], "--poseshot", StringComparison.OrdinalIgnoreCase))
        {
            return PoseScreenshotMode.Run(args);
        }

        int index = Array.FindIndex(args, argument =>
            argument.Equals("--game", StringComparison.OrdinalIgnoreCase));
        string? root = index >= 0 && index + 1 < args.Length
            ? args[index + 1]
            : Settings.LoadLastGameRoot();
        if (root is not null
            && !GameProfile.TryDetect(root, out _, out string? error))
        {
            MessageBox.Show(error, "APTStudio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Application.Run(new ArchiveExplorerForm(new ExplorerAppearance(dark), root));
        return 0;
    }

    private static void InitializeWinForms(bool dark)
    {
        Theme.Use(dark);
        ApplicationConfiguration.Initialize();
        if (!dark)
        {
            return;
        }

        try
        {
            Application.SetColorMode(SystemColorMode.Dark);
        }
        catch (PlatformNotSupportedException)
        {
        }
    }

    private static bool IsRetiredScreenshotSwitch(string argument) =>
        string.Equals(argument, "--shot", StringComparison.OrdinalIgnoreCase)
        || string.Equals(argument, "--skeletonshot", StringComparison.OrdinalIgnoreCase)
        || string.Equals(argument, "--animskinshot", StringComparison.OrdinalIgnoreCase);

    private static int RejectRetiredScreenshotSwitch(string argument)
    {
        string message =
            $"{argument} was retired. Use --poseshot [output.png] " +
            "--game \"<game-folder>\" --skin <hash> to capture a skin pose, " +
            "or open APTStudio and capture the window.";

        // IsErrorRedirected is also true for an invalid WinExe handle.
        // .NET exposes an unwritable handle as TextWriter.Null.
        bool hasStandardErrorDestination = !ReferenceEquals(Console.Error, TextWriter.Null);
        Console.Error.WriteLine(message);
        if (!hasStandardErrorDestination && Environment.UserInteractive)
        {
            InitializeWinForms(dark: true);
            MessageBox.Show(
                message,
                "APTStudio",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        return RetiredSwitchExitCode;
    }
}
