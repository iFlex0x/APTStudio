// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AptStudio.Desktop.Tests;

// Runs the built products through the dotnet host instead of assuming an
// apphost was copied beside the tests. The bounded wait turns a hung diagnostic
// path into a clear failure instead of leaving the test run blocked.
internal static class ProcessTestRunner
{
    private const int TimeoutMilliseconds = 30_000;

    internal static string CliDll =>
        Path.Combine(AppContext.BaseDirectory, "aptstudio.dll");

    internal static string DesktopDll =>
        Path.Combine(AppContext.BaseDirectory, "AptStudio.Desktop.dll");

    internal static (int Code, string Output, string Error) RunCli(
        string workingDirectory,
        params string[] args) =>
        Run(CliDll, workingDirectory, args);

    internal static (int Code, string Output, string Error) RunDesktop(
        string workingDirectory,
        params string[] args) =>
        Run(DesktopDll, workingDirectory, args);

    private static (int Code, string Output, string Error) Run(
        string dllPath,
        string workingDirectory,
        params string[] args)
    {
        Assert.True(File.Exists(dllPath), $"{dllPath} was not built.");
        string runtimeConfig = Path.ChangeExtension(dllPath, ".runtimeconfig.json");
        Assert.True(File.Exists(runtimeConfig), $"{runtimeConfig} was not built.");

        ProcessStartInfo start = new(ResolveDotnetHost())
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(dllPath);
        foreach (string argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"The process for {dllPath} did not start.");
        Task<string> error = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeoutMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException(
                $"The process for {dllPath} did not exit within {TimeoutMilliseconds} ms.");
        }

        Task.WaitAll(error, output);
        return (
            process.ExitCode,
            output.GetAwaiter().GetResult(),
            error.GetAwaiter().GetResult());
    }

    private static string ResolveDotnetHost()
    {
        string? configured = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        string leaf = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        string sibling = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", leaf));
        if (File.Exists(sibling))
        {
            return sibling;
        }

        return leaf;
    }
}
