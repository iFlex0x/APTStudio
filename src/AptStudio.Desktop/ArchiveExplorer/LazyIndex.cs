// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class LazyIndex<T>
    where T : class
{
    private readonly CancellationToken _lifetime;
    private Task<T?>? _task;

    internal LazyIndex(CancellationToken lifetime)
    {
        _lifetime = lifetime;
    }

    internal T? Value { get; private set; }

    internal string? Error { get; private set; }

    internal Task<T?> EnsureAsync(Func<Task<T?>> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        return _task ??= RunAsync(load);
    }

    private async Task<T?> RunAsync(Func<Task<T?>> load)
    {
        try
        {
            T? value = await load();
            Value = value;
            return value;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (ExplorerAssets.ReadFault(error))
        {
            Error = error.Message;
            return null;
        }
    }
}
