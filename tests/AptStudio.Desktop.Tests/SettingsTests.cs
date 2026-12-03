// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Text.Json;

namespace AptStudio.Desktop.Tests;

[CollectionDefinition("Settings", DisableParallelization = true)]
public sealed class SettingsCollection
{
}

// The mutex and file-race cases deliberately create contention. Keep them out
// of the parallel UI-test collections so they cannot perturb hover/timer tests.
[Collection("Settings")]
public sealed class SettingsTests
{
    [Fact]
    public void SuccessfulSaveReplacesTheFileAndLeavesNoTemp()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            Settings.SaveValues(
                path, new Dictionary<string, string> { ["lastGameRoot"] = @"G:\one" });
            Settings.SaveValues(
                path, new Dictionary<string, string> { ["lastGameRoot"] = @"G:\two" });

            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            Dictionary<string, string>? values =
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            Assert.NotNull(values);
            Assert.Equal(@"G:\two", values["lastGameRoot"]);
        });
    }

    [Fact]
    public void FailedSaveDeletesTheTempAndKeepsTheTarget()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            Directory.CreateDirectory(path);
            Settings.ResetDiagnostic();

            Settings.SaveValues(
                path, new Dictionary<string, string> { ["lastGameRoot"] = @"G:\one" });

            Assert.True(Directory.Exists(path));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            Assert.NotNull(Settings.LastDiagnostic);
        });
    }

    [Fact]
    public void MalformedReadReturnsDefaultsWithoutModifyingTheFile()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            Settings.ResetDiagnostic();

            Dictionary<string, string> values = Settings.LoadValues(path);

            Assert.Empty(values);
            Assert.Equal("{not json", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(folder, "settings.json.invalid*"));
            Assert.Contains("malformed", Settings.LastDiagnostic, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void LockTimeoutRefusesUpdateAndLeavesMalformedFileUntouched()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            Settings.ResetDiagnostic();

            using ManualResetEventSlim acquired = new(false);
            using ManualResetEventSlim release = new(false);
            Exception? ownerError = null;
            Thread owner = new(() =>
            {
                try
                {
                    using Mutex mutex = new(false, Settings.MutexName(path));
                    mutex.WaitOne();
                    acquired.Set();
                    release.Wait();
                    mutex.ReleaseMutex();
                }
                catch (Exception ex)
                {
                    ownerError = ex;
                    acquired.Set();
                }
            });
            owner.Start();
            Assert.True(acquired.Wait(TimeSpan.FromSeconds(10)), "owner did not take the mutex");
            try
            {
                Assert.Null(ownerError);
                Settings.SaveValue(path, "lastGameRoot", @"G:\two");

                Assert.Equal("{not json", File.ReadAllText(path));
                Assert.Empty(Directory.GetFiles(folder, "settings.json.invalid*"));
                Assert.Contains("refused", Settings.LastDiagnostic, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                release.Set();
                Assert.True(owner.Join(TimeSpan.FromSeconds(10)), "owner did not release the mutex");
            }

            Assert.Null(ownerError);
        });
    }

    [Fact]
    public void ReadTimesOutWhenAnotherThreadHoldsSettingsMutex()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"seed\":\"value\"}");
            using ManualResetEventSlim acquired = new(false);
            using ManualResetEventSlim release = new(false);
            Thread owner = new(() =>
            {
                using Mutex mutex = new(false, Settings.MutexName(path));
                mutex.WaitOne();
                acquired.Set();
                release.Wait();
                mutex.ReleaseMutex();
            });
            owner.Start();
            try
            {
                Assert.True(acquired.Wait(TimeSpan.FromSeconds(10)));
                Settings.ResetDiagnostic();
                Assert.Empty(Settings.LoadValues(path));
                Assert.Contains("Timed out", Settings.LastDiagnostic, StringComparison.Ordinal);
            }
            finally
            {
                release.Set();
                Assert.True(owner.Join(TimeSpan.FromSeconds(10)));
            }

            Assert.Equal("value", Settings.LoadValues(path)["seed"]);
        });
    }

    [Fact]
    public void CaseInsensitivePathAliasSharesTheSettingsLock()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            Settings.ResetDiagnostic();
            string alias = path.ToUpperInvariant();

            using ManualResetEventSlim acquired = new(false);
            using ManualResetEventSlim release = new(false);
            Exception? ownerError = null;
            Thread owner = new(() =>
            {
                try
                {
                    using Mutex mutex = new(false, Settings.MutexName(alias));
                    mutex.WaitOne();
                    acquired.Set();
                    release.Wait();
                    mutex.ReleaseMutex();
                }
                catch (Exception ex)
                {
                    ownerError = ex;
                    acquired.Set();
                }
            });
            owner.Start();
            Assert.True(acquired.Wait(TimeSpan.FromSeconds(10)), "owner did not take the mutex");
            try
            {
                Assert.Null(ownerError);
                Settings.SaveValue(path, "lastGameRoot", @"G:\two");

                Assert.Equal("{not json", File.ReadAllText(path));
                Assert.Empty(Directory.GetFiles(folder, "settings.json.invalid*"));
            }
            finally
            {
                release.Set();
                Assert.True(owner.Join(TimeSpan.FromSeconds(10)), "owner did not release the mutex");
            }

            Assert.Null(ownerError);
        });
    }

    [Fact]
    public void AbandonedMutexStillAllowsACompleteUpdate()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"seed\":\"0\"}");
            using ManualResetEventSlim acquired = new(false);
            Thread owner = new(() =>
            {
                Mutex mutex = new(false, Settings.MutexName(path));
                mutex.WaitOne();
                acquired.Set();
                // Exit while owning the mutex; the next waiter sees abandonment.
            });
            owner.Start();
            Assert.True(acquired.Wait(TimeSpan.FromSeconds(10)), "owner did not take the mutex");
            owner.Join();

            Settings.SaveValue(path, "lastGameRoot", @"G:\two");

            Dictionary<string, string> values = Settings.LoadValues(path);
            Assert.Equal("0", values["seed"]);
            Assert.Equal(@"G:\two", values["lastGameRoot"]);
        });
    }

    [Fact]
    public void MalformedSettingsAreQuarantinedBeforeAnUpdate()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            Settings.ResetDiagnostic();

            Settings.SaveValue(path, "lastGameRoot", @"G:\two");

            string quarantine = Assert.Single(
                Directory.GetFiles(folder, "settings.json.invalid*"));
            Assert.Equal("{not json", File.ReadAllText(quarantine));
            Assert.Equal(
                @"G:\two", Settings.LoadValues(path)["lastGameRoot"]);
            Assert.Contains("malformed", Settings.LastDiagnostic, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task ConcurrentMalformedReadDoesNotMoveTheUpdatedFile()
    {
        await WithFolderAsync(async folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            TaskCompletionSource start =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task[] readers = Enumerable.Range(0, 8)
                .Select(index => Task.Run(async () =>
                {
                    await start.Task;
                    _ = Settings.LoadValues(path);
                }))
                .ToArray();
            Task update = Task.Run(async () =>
            {
                await start.Task;
                Settings.SaveValue(path, "lastGameRoot", @"G:\two");
            });
            start.SetResult();
            await Task.WhenAll(readers.Append(update));

            Assert.True(File.Exists(path));
            Assert.Equal(@"G:\two", Settings.LoadValues(path)["lastGameRoot"]);
            string quarantine = Assert.Single(Directory.GetFiles(folder, "settings.json.invalid*"));
            Assert.Equal("{not json", File.ReadAllText(quarantine));
        });
    }

    [Fact]
    public async Task ConcurrentReadersDoNotPreventSettingsPublication()
    {
        await WithFolderAsync(async folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            Settings.SaveValue(path, "seed", "initial");
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                await start.Task;
                for (int index = 0; index < 100; index++)
                {
                    Assert.Contains("seed", Settings.LoadValues(path));
                }
            })).ToArray();
            Task writer = Task.Run(async () =>
            {
                await start.Task;
                for (int index = 0; index < 100; index++)
                {
                    string value = index.ToString();
                    Settings.SaveValue(path, "seed", value);
                    string actual = Settings.LoadValues(path)["seed"];
                    Assert.True(value == actual,
                        $"Expected {value}, got {actual}; latest diagnostic: {Settings.LastDiagnostic}");
                }
            });

            start.SetResult();
            await Task.WhenAll(readers.Append(writer));
        });
    }

    [Fact]
    public void UpdateRefusesToReplaceSettingsHeldOpenByAnExternalReader()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            const string original = "{\"seed\":\"initial\"}";
            File.WriteAllText(path, original);
            Settings.ResetDiagnostic();
            using FileStream externalReader = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            Settings.SaveValue(path, "seed", "replacement");

            Assert.Equal(original, File.ReadAllText(path));
            Assert.Contains("Cannot save settings", Settings.LastDiagnostic, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        });
    }

    [Fact]
    public void ThrowingTraceListenerDoesNotEscapeMalformedLoad()
    {
        WithFolder(folder =>
        {
            string marker = "settings-listener-" + Guid.NewGuid().ToString("N");
            string path = Path.Combine(folder, marker + ".json");
            File.WriteAllText(path, "{not json");
            ThrowingTraceListener listener = new(marker);
            Trace.Listeners.Add(listener);
            try
            {
                Settings.ResetDiagnostic();
                Dictionary<string, string> values = Settings.LoadValues(path);

                Assert.Empty(values);
                Assert.NotNull(Settings.LastDiagnostic);
            }
            finally
            {
                Trace.Listeners.Remove(listener);
                listener.Dispose();
            }

            Assert.True(listener.Invocations > 0, "the throwing listener was not invoked");
        });
    }

    [Fact]
    public void FailedQuarantineDoesNotOverwriteMalformedSettings()
    {
        WithFolder(folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{not json");
            Directory.CreateDirectory(path + ".invalid");
            Settings.ResetDiagnostic();

            Settings.SaveValue(path, "lastGameRoot", @"G:\two");

            Assert.Equal("{not json", File.ReadAllText(path));
            Assert.NotNull(Settings.LastDiagnostic);
        });
    }

    [Fact]
    public async Task ConcurrentUpdatesFromSeparateTasksKeepEveryField()
    {
        await WithFolderAsync(async folder =>
        {
            string path = Path.Combine(folder, "settings.json");
            Settings.SaveValues(path, new Dictionary<string, string> { ["seed"] = "0" });
            TaskCompletionSource start =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            Task[] updates = Enumerable.Range(0, 32)
                .Select(index => Task.Run(async () =>
                {
                    await start.Task;
                    Settings.SaveValue(path, $"field{index}", index.ToString());
                }))
                .ToArray();
            start.SetResult();
            await Task.WhenAll(updates);

            Dictionary<string, string> values = Settings.LoadValues(path);
            Assert.Equal("0", values["seed"]);
            for (int index = 0; index < updates.Length; index++)
            {
                Assert.Equal(index.ToString(), values[$"field{index}"]);
            }
        });
    }

    private static void WithFolder(Action<string> action)
    {
        string folder = NewFolder();
        try
        {
            action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static async Task WithFolderAsync(Func<string, Task> action)
    {
        string folder = NewFolder();
        try
        {
            await action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string NewFolder()
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "aptstudio-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private sealed class ThrowingTraceListener : TraceListener
    {
        private readonly string _marker;
        private int _invocations;

        public ThrowingTraceListener(string marker) => _marker = marker;

        public int Invocations => Volatile.Read(ref _invocations);

        public override void Write(string? message)
        {
            if (message is not null && message.Contains(_marker, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _invocations);
                throw new InvalidOperationException("trace listener exploded");
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
