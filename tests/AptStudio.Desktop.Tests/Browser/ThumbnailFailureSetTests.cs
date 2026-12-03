// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailFailureSetTests
{
    [Fact]
    public void ThumbnailFailureSetSuppressesOnlyAfterConsecutiveFailures()
    {
        ThumbnailFailureSet<string> failures = new(3, 2);

        failures.RecordFailure("a");

        Assert.False(failures.IsSuppressed("a"));
        Assert.Equal(1, failures.ConsecutiveFailures("a"));

        failures.RecordFailure("a");

        Assert.True(failures.IsSuppressed("a"));

        failures.RecordSuccess("a");

        Assert.False(failures.IsSuppressed("a"));
        Assert.Equal(0, failures.ConsecutiveFailures("a"));

        failures.RecordFailure("a");

        Assert.False(failures.IsSuppressed("a"));
        Assert.Equal(1, failures.ConsecutiveFailures("a"));
    }

    [Fact]
    public void ThumbnailFailureSetEvictsTheOldestAndItsCount()
    {
        ThumbnailFailureSet<string> failures = new(3, 2);

        failures.RecordFailure("a");
        failures.RecordFailure("b");
        failures.RecordFailure("c");
        failures.RecordFailure("d");

        Assert.Equal(3, failures.Count);
        Assert.Equal(0, failures.ConsecutiveFailures("a"));
        Assert.False(failures.IsSuppressed("a"));

        // Re-recording an existing key does not refresh its FIFO position.
        failures.RecordFailure("c");
        failures.RecordFailure("c");
        Assert.True(failures.IsSuppressed("c"));

        failures.RecordFailure("e");

        Assert.Equal(3, failures.Count);
        Assert.Equal(0, failures.ConsecutiveFailures("b"));
        Assert.False(failures.IsSuppressed("b"));
        Assert.True(failures.IsSuppressed("c"));
        Assert.Equal(1, failures.ConsecutiveFailures("e"));

        // An evicted key restarts at one failure, not at its previous count.
        failures.RecordFailure("a");
        Assert.Equal(1, failures.ConsecutiveFailures("a"));
        Assert.False(failures.IsSuppressed("a"));

        failures.Clear();

        Assert.Equal(0, failures.Count);
        Assert.False(failures.IsSuppressed("a"));
    }
}
