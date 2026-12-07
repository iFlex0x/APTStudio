// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Observes detached background tasks so an unexpected exception is recorded instead of surfacing
/// as an unobserved task exception. Expected operational failures stay handled at their call site;
/// the continuation only writes diagnostics and never touches a control.
/// </summary>
internal static class AsyncFaults
{
    public static Task Observe(Task task, string operation)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ContinueWith(
            faulted => Record(faulted.Exception, operation),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted
                | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public static void Report(Exception exception, string operation)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Record(new AggregateException(exception), operation);
    }

    private static void Record(AggregateException? exception, string operation)
    {
        string message = $"{operation} failed: {exception?.GetBaseException()}";
        try
        {
            Trace.TraceError(message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A custom trace listener is a diagnostic sink; it must not fault the
            // continuation that observes the source task. Out-of-memory stays fatal.
        }
    }
}
