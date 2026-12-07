// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AptStudio.Core.IO;

namespace AptStudio.Desktop;

// Settings are optional preferences shared by every running instance. Updates
// take a per-file named mutex across the read-modify-write, so two instances
// changing different fields do not silently drop one update. If the lock cannot
// be taken within the short UI budget, the update is refused with a diagnostic
// and the file is left unchanged; it never falls back to an unlocked write.
// Reads use the same mutex and never mutate, so they cannot block publication
// or quarantine with an open file handle. An update preserves a malformed file
// under a bounded quarantine name and refuses to overwrite it if that fails.
internal static class Settings
{
    private const string LastGameRootKey = "lastGameRoot";
    private const string SidebarWidthKey = "browserSidebarWidth";
    private const string InspectorWidthKey = "browserInspectorWidth";
    private const string DiagnosticPrefix = "APTStudio settings: ";
    private const int MaxQuarantineSnapshots = 4;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMilliseconds(500);

    internal static string? LastDiagnostic { get; private set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "APTStudio",
        "settings.json");

    public static string? LoadLastGameRoot()
    {
        Dictionary<string, string> values = LoadValues(FilePath);
        return values.TryGetValue(LastGameRootKey, out string? root)
            && !string.IsNullOrWhiteSpace(root)
                ? root
                : null;
    }

    public static void SaveLastGameRoot(string root) =>
        SaveValue(FilePath, LastGameRootKey, root);

    public static (int Sidebar, int Inspector) LoadBrowserLayout()
    {
        Dictionary<string, string> values = LoadValues(FilePath);
        return (ReadInt(values, SidebarWidthKey, 216), ReadInt(values, InspectorWidthKey, 420));
    }

    public static void SaveBrowserLayout(int sidebar, int inspector) =>
        UpdateValues(FilePath, values =>
        {
            values[SidebarWidthKey] = sidebar.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            values[InspectorWidthKey] = inspector.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        });

    internal static void SaveValue(
        string path,
        string key,
        string value,
        TimeSpan? lockTimeout = null) =>
        UpdateValues(path, values => values[key] = value, lockTimeout);

    internal static Dictionary<string, string> LoadValues(
        string path,
        TimeSpan? lockTimeout = null)
    {
        try
        {
            Dictionary<string, string>? values = null;
            WithLock(path, () => values = ReadValuesCore(path), "read", lockTimeout);
            return values ?? new Dictionary<string, string>();
        }
        catch (JsonException ex)
        {
            SetDiagnostic(
                $"Settings file '{path}' is malformed; returning defaults without "
                + $"modifying it: {ex.Message}");
            return new Dictionary<string, string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetDiagnostic($"Cannot read settings '{path}': {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    internal static void SaveValues(string path, Dictionary<string, string> values) =>
        WithLock(
            path,
            () =>
            {
                _ = LoadForUpdate(path, out bool canOverwrite);
                if (canOverwrite)
                {
                    WriteValues(path, values);
                }
            });

    internal static void ResetDiagnostic() => LastDiagnostic = null;

    private static int ReadInt(Dictionary<string, string> values, string key, int fallback) =>
        values.TryGetValue(key, out string? text)
            && int.TryParse(
                text,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out int value)
                ? value
                : fallback;

    private static void UpdateValues(
        string path,
        Action<Dictionary<string, string>> update,
        TimeSpan? lockTimeout = null)
    {
        void Apply()
        {
            Dictionary<string, string> values = LoadForUpdate(path, out bool canOverwrite);
            update(values);
            if (canOverwrite)
            {
                WriteValues(path, values);
            }
        }

        WithLock(path, Apply, "update", lockTimeout);
    }

    private static void WithLock(
        string path,
        Action action,
        string operation = "update",
        TimeSpan? lockTimeout = null)
    {
        TimeSpan timeout = lockTimeout ?? LockTimeout;
        Mutex? mutex = null;
        bool held = false;
        try
        {
            try
            {
                mutex = new Mutex(initiallyOwned: false, MutexName(path));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException
                or WaitHandleCannotBeOpenedException or NotSupportedException)
            {
                SetDiagnostic($"Cannot open the settings mutex; {operation} refused: {ex.Message}");
                return;
            }

            try
            {
                held = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                // The previous owner exited while holding the lock. The file
                // itself is still the last complete write, so proceed.
                held = true;
            }

            if (!held)
            {
                SetDiagnostic(
                    "Timed out waiting for another instance to update settings; "
                    + $"{operation} refused and the file is unchanged.");
                return;
            }

            action();
        }
        finally
        {
            if (held)
            {
                mutex!.ReleaseMutex();
            }

            mutex?.Dispose();
        }
    }

    internal static string MutexName(string path)
    {
        // Windows file names are case-insensitive by default. Normalizing the
        // full path makes differently-cased references to the same settings
        // file share this session's lock. This is not a general file identity:
        // 8.3 names, junctions, substitutions and hard links can still alias.
        string normalized = Path.GetFullPath(path).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Local\APTStudio.Settings."
            + Convert.ToHexString(hash.AsSpan(0, 16));
    }

    // The caller must hold the settings mutex. LoadForUpdate is the only place
    // that may quarantine a malformed settings file.
    private static Dictionary<string, string> LoadForUpdate(
        string path,
        out bool canOverwrite)
    {
        canOverwrite = true;
        try
        {
            return ReadValuesCore(path);
        }
        catch (JsonException ex)
        {
            string? quarantine = TryQuarantine(path);
            if (quarantine is null)
            {
                canOverwrite = false;
                SetDiagnostic(
                    "Settings file is malformed and could not be quarantined; "
                    + $"refusing to overwrite it: {ex.Message}");
            }
            else
            {
                SetDiagnostic(
                    $"Settings file is malformed; preserved as '{quarantine}': {ex.Message}");
            }

            return new Dictionary<string, string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Do not replace a file that could not be read; the next successful
            // read or an explicit repair can still recover its contents.
            canOverwrite = false;
            SetDiagnostic($"Cannot read settings; refusing to overwrite: {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    private static Dictionary<string, string> ReadValuesCore(string path)
    {
        if (!File.Exists(path))
        {
            return new Dictionary<string, string>();
        }

        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
            ?? new Dictionary<string, string>();
    }

    private static void WriteValues(string path, Dictionary<string, string> values)
    {
        try
        {
            AtomicFile.WriteAllBytes(
                path,
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(values)),
                overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetDiagnostic($"Cannot save settings: {ex.Message}");
        }
    }

    private static string? TryQuarantine(string path)
    {
        try
        {
            string stem = path + ".invalid";
            string destination = stem;
            int index = 0;
            while (File.Exists(destination))
            {
                index++;
                if (index >= MaxQuarantineSnapshots)
                {
                    // Refuse to overwrite an older malformed snapshot or the
                    // original file. The caller will skip the settings write.
                    return null;
                }

                destination = stem + "-" + index;
            }

            File.Move(path, destination);
            return destination;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetDiagnostic($"Cannot quarantine malformed settings: {ex.Message}");
            return null;
        }
    }

    private static void SetDiagnostic(string message)
    {
        LastDiagnostic = message;
        TryTraceError(DiagnosticPrefix + message);
    }

    private static void TryTraceError(string message)
    {
        try
        {
            Trace.TraceError(message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A custom listener is a diagnostic sink. It must not fault the
            // settings read or update that reports to it.
        }
    }
}
