// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Games;

namespace AptStudio.Core.Tests.Assets;

internal sealed class CatalogEnumerationTestGame : IDisposable
{
    public CatalogEnumerationTestGame()
    {
        Root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        DataRoot = Path.Combine(Root, "DATAS");
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(Path.Combine(Root, "FONT"));
        Directory.CreateDirectory(Path.Combine(Root, "LEVELS"));
        File.WriteAllBytes(Path.Combine(Root, "Resonance.exe"), []);

        Assert.True(
            GameProfile.TryDetect(Root, out GameProfile? profile, out string? error), error);
        Profile = Assert.IsType<GameProfile>(profile);
    }

    public string Root { get; }

    public string DataRoot { get; }

    public GameProfile Profile { get; }

    public void Dispose()
    {
        RemoveJunctions(Root);
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    public string WriteArchive(string relativePath, byte[] bytes)
    {
        string path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? Root);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public string CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("NTFS junctions require Windows.");
        }

        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c mklink /J \"{linkPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            },
        };

        process.Start();
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(
            process.ExitCode == 0 && Directory.Exists(linkPath),
            $"mklink /J could not create '{linkPath}' -> '{targetPath}' " +
            $"(exit {process.ExitCode}): {output}");
        Assert.True(
            (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0,
            $"mklink /J did not create a reparse point at '{linkPath}'.");
        return linkPath;
    }

    private static void RemoveJunctions(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string subdirectory in Directory.EnumerateDirectories(
            directory, "*", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(subdirectory);
            }
            else
            {
                RemoveJunctions(subdirectory);
            }
        }
    }
}
