// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Desktop.ArchiveExplorer;

namespace AptStudio.Desktop;

// Startup contract: no diagnostic argument opens the archive explorer; retired capture
// switches return 2 before any WinForms initialization; --poseshot is an
// explicitly supported diagnostic mode returning 0 only after a committed PNG,
// 1 for invalid input, a preflight refusal or an unfit requested pose, and 2 for
// an operational failure.
internal static class Program
{
    // 2 is the documented unsupported/retired-switch code, not a generic failure.
    private const int RetiredSwitchExitCode = 2;

    [STAThread]
    private static int Main(string[] args)
    {
        // Retired switches must fail before the normal WinForms startup. The
        // headless path returns without UI initialization; the dialog path below
        // initializes only when it has no other way to show the message.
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

        // A WinExe is not attached to a console by default. .NET maps an invalid
        // or unwritable standard error handle to TextWriter.Null; redirected
        // stderr and a real console keep a writer. Show the dialog only when
        // neither exists and a human can see it. IsErrorRedirected is true for an
        // invalid handle too, so it cannot make this distinction.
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
