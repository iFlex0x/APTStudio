// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailWorkerTests
{
    [Fact]
    public void CompletedQueueStaysBoundedAndKeepsTheCurrentViewport()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        DisposalLedger ledger = new();
        int produced = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ =>
            {
                Interlocked.Increment(ref produced);
                return new Bitmap(8, 8);
            },
            visibleLimit: 256,
            completedLimit: 256,
            storeCapacity: 512);
        worker.ImageDisposedForTest = ledger.Observe;

        for (int generation = 0; generation < 6; generation++)
        {
            worker.SetVisible(Generation(generation));
            int expected = (generation + 1) * 256;
            Assert.True(
                SpinWait.SpinUntil(
                    () => Volatile.Read(ref produced) == expected
                        && worker.PendingCountForTest == 0
                        && worker.VisibleCountForTest == 0
                        && worker.CompletedCountForTest == 256,
                    TimeSpan.FromSeconds(20)),
                $"generation {generation} did not complete its 256 jobs");
            Assert.InRange(worker.WakeCreditCountForTest, 0, 1);

            for (int index = 0; index < 256; index++)
            {
                Assert.True(
                    worker.HasCompletedForTest(Key(generation, index)),
                    $"generation {generation} key {index} was not retained");
                if (generation > 0)
                {
                    Assert.False(
                        worker.HasCompletedForTest(Key(generation - 1, index)),
                        $"generation {generation - 1} key {index} was not evicted");
                }
            }
        }

        Assert.Equal(256, worker.CompletedCountForTest);
        Assert.Equal(0, worker.VisibleCountForTest);
        Assert.Equal(0, worker.PendingCountForTest);

        worker.Dispose();

        // Five generations of older completions were evicted while the sixth is released by
        // Dispose. Every produced image must be disposed exactly once and nothing else.
        Assert.Equal(6 * 256, ledger.Total);
        Assert.Equal(0, ledger.Duplicates);
    }

    [Fact]
    public void DistinctKeysProduceOncePerVisiblePass()
    {
        using OwnerSynchronizationContext owner = new();
        Dictionary<string, int> calls = new(StringComparer.Ordinal);
        using ThumbnailWorker<string, Source> worker = NewWorker(
            source =>
            {
                lock (calls)
                {
                    calls[source.Key] = calls.GetValueOrDefault(source.Key) + 1;
                }

                return new Bitmap(8, 8);
            });
        worker.SetVisible([Src("a"), Src("a"), Src("b")]);

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.IsIdle,
            "worker did not drain the distinct visible set");
        lock (calls)
        {
            Assert.Equal(1, calls["a"]);
            Assert.Equal(1, calls["b"]);
            Assert.Equal(2, calls.Count);
        }
    }

    [Fact]
    public void CompletionOutsideTheViewportIsDroppedWhenTheQueueIsFull()
    {
        using OwnerSynchronizationContext owner = new();
        DisposalLedger ledger = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? dropped = null;
        using ThumbnailWorker<string, Source> worker = NewWorker(
            source =>
            {
                if (source.Key == "a")
                {
                    started.TrySetResult();
                    release.Task.GetAwaiter().GetResult();
                    Bitmap image = new(8, 8);
                    Volatile.Write(ref dropped, image);
                    return image;
                }

                return new Bitmap(8, 8);
            },
            visibleLimit: 2,
            completedLimit: 2,
            storeCapacity: 8);
        worker.ImageDisposedForTest = ledger.Observe;
        owner.Context.RejectPosts();

        worker.SetVisible([Src("x"), Src("y")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.CompletedCountForTest == 2, TimeSpan.FromSeconds(10)),
            "initial completions did not fill the queue");
        worker.SetVisible([Src("a"), Src("b")]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "out-of-viewport producer did not start");
        worker.SetVisible([Src("c"), Src("d")]);
        release.TrySetResult();

        Assert.True(
            SpinWait.SpinUntil(
                () => Volatile.Read(ref dropped) is not null,
                TimeSpan.FromSeconds(10)),
            "out-of-viewport image was not produced");
        Bitmap droppedImage = ThumbnailTestSupport.RequireBitmap(
            Volatile.Read(ref dropped), "out-of-viewport image was not produced");
        Assert.True(
            SpinWait.SpinUntil(() => ledger.Count(droppedImage) == 1, TimeSpan.FromSeconds(10)),
            "out-of-viewport image was not disposed exactly once");

        Assert.True(
            SpinWait.SpinUntil(
                () => worker.PendingCountForTest == 0
                    && worker.VisibleCountForTest == 0
                    && worker.HasCompletedForTest("c")
                    && worker.HasCompletedForTest("d"),
                TimeSpan.FromSeconds(10)),
            "viewport completions did not replace the older queue");
        Assert.Equal(2, worker.CompletedCountForTest);
        Assert.False(worker.HasCompletedForTest("a"));
        Assert.False(worker.HasCompletedForTest("x"));
        Assert.False(worker.HasCompletedForTest("y"));
        Assert.Equal(1, ledger.Count(droppedImage));
        Assert.Equal(0, ledger.Duplicates);
    }

    [Fact]
    public void ViewportSlotsCoverCachedPendingCompletedAndSuppressedKeys()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<string, int> calls = new(StringComparer.Ordinal);
        using ThumbnailWorker<string, Source> worker = NewWorker(
            source =>
            {
                lock (calls)
                {
                    calls[source.Key] = calls.GetValueOrDefault(source.Key) + 1;
                }

                if (source.Key == "pending")
                {
                    started.TrySetResult();
                    release.Task.GetAwaiter().GetResult();
                    return new Bitmap(8, 8);
                }

                if (source.Key == "failed")
                {
                    throw new InvalidDataException("failed thumbnail");
                }

                return new Bitmap(8, 8);
            },
            visibleLimit: 4,
            completedLimit: 4,
            storeCapacity: 8);

        worker.SetVisible([Src("cached")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("cached", out _),
            "cached thumbnail was not published");

        owner.Context.RejectPosts();
        worker.SetVisible([Src("completed")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.CompletedCountForTest == 1, TimeSpan.FromSeconds(10)),
            "completed thumbnail was not queued");

        worker.SetVisible([Src("failed")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.PendingCountForTest == 0 && worker.VisibleCountForTest == 0,
                TimeSpan.FromSeconds(10)),
            "first failure did not settle");
        worker.SetVisible([Src("failed")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.PendingCountForTest == 0 && worker.VisibleCountForTest == 0,
                TimeSpan.FromSeconds(10)),
            "second failure did not settle");
        Assert.Equal(1, worker.FailureCountForTest);
        int failedCalls;
        lock (calls)
        {
            failedCalls = calls["failed"];
        }

        worker.SetVisible([Src("pending")]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "pending producer did not start");
        Assert.Equal(1, worker.PendingCountForTest);

        worker.SetVisible(
        [
            Src("cached"),
            Src("completed"),
            Src("failed"),
            Src("pending"),
            Src("new"),
        ]);
        Assert.Equal(0, worker.VisibleCountForTest);
        Assert.Equal(1, worker.PendingCountForTest);
        lock (calls)
        {
            Assert.Equal(failedCalls, calls["failed"]);
            Assert.False(calls.ContainsKey("new"));
        }

        owner.Context.AcceptPosts();
        release.TrySetResult();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.IsIdle,
            "pending and completed work did not settle");
        lock (calls)
        {
            Assert.False(calls.ContainsKey("new"));
        }

        worker.SetVisible([Src("new")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("new", out _),
            "the single new viewport entry was not processed");
        lock (calls)
        {
            Assert.Equal(1, calls["new"]);
        }
    }

    [Fact]
    public void WakeCoalescingKeepsOneCreditAndProcessesTheFinalViewport()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? finalImage = null;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "block")
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                return new Bitmap(8, 8);
            }

            Bitmap image = new(8, 8);
            if (source.Key == "final")
            {
                Volatile.Write(ref finalImage, image);
            }

            return image;
        });

        worker.SetVisible([Src("block")]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "blocking producer did not start");
        for (int index = 0; index < 1000; index++)
        {
            worker.SetVisible([Src($"viewport-{index}")]);
        }

        worker.SetVisible([Src("final")]);
        Assert.Equal(1, worker.WakeCreditCountForTest);

        release.TrySetResult();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("final", out _),
            "final viewport entry was not published");
        Assert.Same(Volatile.Read(ref finalImage), Published(worker, "final"));
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsIdle && worker.WakeCreditCountForTest == 0,
                TimeSpan.FromSeconds(10)),
            "worker did not settle with an empty wake credit");
    }

    [Fact]
    public void ResetDisposesAnInFlightProducerImageExactlyOnce()
    {
        using OwnerSynchronizationContext owner = new();
        DisposalLedger ledger = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? inFlight = null;
        int producerRejected = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "in-flight")
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                Bitmap image = new(8, 8);
                Volatile.Write(ref inFlight, image);
                return image;
            }

            return new Bitmap(8, 8);
        });
        worker.ImageDisposedForTest = ledger.Observe;
        worker.ProducerImageDisposedForTest = _ => Interlocked.Increment(ref producerRejected);

        worker.SetVisible([Src("in-flight")]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "in-flight producer did not start");
        worker.Reset();
        release.TrySetResult();

        Assert.True(
            SpinWait.SpinUntil(
                () => Volatile.Read(ref inFlight) is not null,
                TimeSpan.FromSeconds(10)),
            "in-flight image was not produced");
        Bitmap image = ThumbnailTestSupport.RequireBitmap(
            Volatile.Read(ref inFlight), "in-flight image was not produced");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsIdle
                    && ledger.Count(image) == 1
                    && Volatile.Read(ref producerRejected) == 1,
                TimeSpan.FromSeconds(10)),
            "worker did not settle after rejecting the in-flight image");
        Assert.Equal(1, ledger.Count(image));
        Assert.Equal(0, ledger.Duplicates);
        Assert.Equal(1, Volatile.Read(ref producerRejected));
        ThumbnailTestSupport.AssertDisposed(image);
    }

    [Fact]
    public void UnexpectedFaultRaisesOneOwnerEventWithSafeContext()
    {
        using OwnerSynchronizationContext owner = new();
        int ownerThread = Environment.CurrentManagedThreadId;
        int faultThread = 0;
        int produced = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(_ =>
        {
            Interlocked.Increment(ref produced);
            throw new InvalidOperationException("decode exploded for C:\\secret\\texture.dpc");
        });
        List<ThumbnailFault> faults = new();
        worker.Faulted += (_, fault) =>
        {
            faultThread = Environment.CurrentManagedThreadId;
            faults.Add(fault);
        };

        worker.SetVisible([Src("bad")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => faults.Count == 1,
            "owner-thread fault event was not raised");

        Assert.Equal(ownerThread, faultThread);
        ThumbnailFault fault = Assert.Single(faults);
        Assert.Equal("Test", fault.Operation);
        Assert.Contains("unexpected", fault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exploded", fault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", fault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("texture.dpc", fault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.IsType<InvalidOperationException>(fault.BaseException);
        Assert.Contains("decode exploded", fault.BaseException.Message);
        Assert.Equal(0, fault.Generation);
        Assert.NotNull(worker.Fault);
        Assert.True(worker.IsFaulted);
        Assert.True(worker.IsIdle);

        Assert.Equal(0, worker.SetVisible([Src("after")]));
        Assert.Equal(1, Volatile.Read(ref produced));
        Assert.Equal(0, worker.WakeCreditCountForTest);
        owner.Context.PumpAll();
        Assert.Single(faults);
    }

    [Fact]
    public void TryRecoverReconcilesPendingFaultBeforeRecovery()
    {
        using OwnerSynchronizationContext owner = new();
        int ownerThread = Environment.CurrentManagedThreadId;
        int recoveryThread = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("terminal fault"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) =>
        {
            recoveryThread = Environment.CurrentManagedThreadId;
            recoveries++;
        };

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.Fault is not null, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not exit");
        Assert.Empty(faults);
        ThumbnailFault recorded = worker.Fault
            ?? throw new InvalidOperationException("fault was not stored");

        Assert.True(worker.TryRecover());
        ThumbnailFault reconciled = Assert.Single(faults);
        Assert.Same(recorded, reconciled);
        Assert.Equal(recorded.Message, reconciled.Message);
        owner.Context.PumpAll();

        Assert.Single(faults);
        Assert.Equal(1, recoveries);
        Assert.Equal(ownerThread, recoveryThread);
        Assert.Null(worker.Fault);
        Assert.False(worker.IsFaulted);
    }

    [Fact]
    public void RejectedFaultPostIsReconciledBySetVisible()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault with a rejected post"));
        List<ThumbnailFault> faults = new();
        worker.Faulted += (_, fault) => faults.Add(fault);

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.IsFaulted, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not exit");
        Assert.Empty(faults);
        ThumbnailFault recorded = worker.Fault
            ?? throw new InvalidOperationException("fault was not stored");

        owner.Context.AcceptPosts();
        worker.SetVisible(Array.Empty<Source>());

        ThumbnailFault reconciled = Assert.Single(faults);
        Assert.Same(recorded, reconciled);
        Assert.Equal(recorded.Message, reconciled.Message);
        owner.Context.PumpAll();
        Assert.Single(faults);
    }

    [Fact]
    public void RejectedRecoveryPostIsReconciledBySetVisible()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault before rejected recovery"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) => recoveries++;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.True(worker.TryRecover());
        Assert.Single(faults);
        Assert.Null(worker.Fault);
        Assert.Equal(0, recoveries);

        owner.Context.AcceptPosts();
        worker.SetVisible(Array.Empty<Source>());

        Assert.Equal(1, recoveries);
        owner.Context.PumpAll();
        Assert.Equal(1, recoveries);
        Assert.Single(faults);
    }

    [Fact]
    public void AcceptedFaultCallbackAndReconciliationRaiseOnce()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault before drain pump"));
        List<ThumbnailFault> faults = new();
        worker.Faulted += (_, fault) => faults.Add(fault);

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.Empty(faults);

        worker.SetVisible(Array.Empty<Source>());
        Assert.Single(faults);
        owner.Context.PumpAll();
        Assert.Single(faults);
    }

    [Fact]
    public void StaleRecoveryDoesNotClearANewerFault()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("repeated fault"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) => recoveries++;

        worker.SetVisible([Src("first")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "first fault did not stop the worker");
        ThumbnailFault firstFault = worker.Fault
            ?? throw new InvalidOperationException("first fault was not stored");

        Assert.True(worker.TryRecover());
        Assert.Same(firstFault, Assert.Single(faults));
        Assert.Null(worker.Fault);
        Assert.Equal(0, recoveries);
        faults.Clear();

        // TryRecover posted an accepted recovery callback that has not run yet. Starting the next
        // visible pass must not preempt it with a direct Recovered event; the newer fault instead
        // invalidates it. A rejected recovery cannot reach this state because the SetVisible that
        // starts the next work reconciles it first, which its own test covers.
        worker.SetVisible([Src("second")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "second fault did not stop the worker");
        ThumbnailFault secondFault = worker.Fault
            ?? throw new InvalidOperationException("second fault was not stored");
        Assert.NotSame(firstFault, secondFault);
        Assert.Equal(0, recoveries);
        Assert.Empty(faults);

        worker.SetVisible(Array.Empty<Source>());

        Assert.Same(secondFault, Assert.Single(faults));
        Assert.Equal(0, recoveries);
        Assert.Same(secondFault, worker.Fault);
        owner.Context.PumpAll();
        Assert.Same(secondFault, Assert.Single(faults));
        Assert.Equal(0, recoveries);
        Assert.Same(secondFault, worker.Fault);
    }

    [Fact]
    public void RejectedFaultPostIsReconciledByClearVisible()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault with a rejected post"));
        List<ThumbnailFault> faults = new();
        worker.Faulted += (_, fault) => faults.Add(fault);

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.Empty(faults);
        ThumbnailFault recorded = worker.Fault
            ?? throw new InvalidOperationException("fault was not stored");

        owner.Context.AcceptPosts();
        worker.ClearVisible();

        Assert.Same(recorded, Assert.Single(faults));
        owner.Context.PumpAll();
        Assert.Single(faults);
    }

    [Fact]
    public void RejectedRecoveryPostIsReconciledByReset()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault before rejected recovery"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) => recoveries++;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.True(worker.TryRecover());
        Assert.Single(faults);
        Assert.Null(worker.Fault);
        Assert.Equal(0, recoveries);

        owner.Context.AcceptPosts();
        worker.Reset();

        Assert.Equal(1, recoveries);
        owner.Context.PumpAll();
        Assert.Equal(1, recoveries);
        Assert.Single(faults);
    }

    [Fact]
    public void AcceptedRecoveryCallbackAndReconciliationRaiseOnce()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault before accepted recovery"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) => recoveries++;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.True(worker.TryRecover());
        Assert.Single(faults);
        Assert.Null(worker.Fault);
        Assert.Equal(0, recoveries);

        // The accepted recovery callback owns delivery; an owner-thread reconciliation pass must
        // not preempt it or duplicate it.
        worker.SetVisible(Array.Empty<Source>());
        Assert.Equal(0, recoveries);
        owner.Context.PumpAll();
        Assert.Equal(1, recoveries);
        owner.Context.PumpAll();
        Assert.Equal(1, recoveries);
    }

    [Fact]
    public void RejectedFaultThenRecoveryPublishesAgain()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "bad")
            {
                throw new InvalidOperationException("fault before recovery publication");
            }

            return new Bitmap(8, 8);
        });
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        worker.Faulted += (_, fault) => faults.Add(fault);
        worker.Recovered += (_, _) => recoveries++;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not stop");
        Assert.Empty(faults);

        owner.Context.AcceptPosts();
        Assert.True(worker.TryRecover());
        Assert.Single(faults);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => recoveries == 1,
            "recovery event was not delivered");

        worker.SetVisible([Src("good")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("good", out _),
            "recovered worker did not publish work");

        Assert.Single(faults);
        Assert.Equal(1, recoveries);
    }

    [Fact]
    public void RecoveryPreservesPublishedImages()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? kept = null;
        Bitmap? next = null;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "bad")
            {
                throw new InvalidOperationException("fault after a published image");
            }

            Bitmap image = new(8, 8);
            if (source.Key == "keep")
            {
                Volatile.Write(ref kept, image);
            }
            else
            {
                Volatile.Write(ref next, image);
            }

            return image;
        });

        worker.SetVisible([Src("keep")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("keep", out _),
            "published image was not stored");
        Bitmap published = Published(worker, "keep");
        Assert.Same(Volatile.Read(ref kept), published);
        ThumbnailTestSupport.AssertUsable(published);

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.Fault is not null, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not exit");

        Assert.True(worker.TryRecover());
        Assert.False(worker.IsFaulted);
        Assert.Same(published, Published(worker, "keep"));
        ThumbnailTestSupport.AssertUsable(published);

        worker.SetVisible([Src("next")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("next", out _),
            "recovered worker did not publish new work");
        Assert.Same(Volatile.Read(ref next), Published(worker, "next"));
    }

    [Fact]
    public void RecoveryPreservesAQueuedCompletion()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? kept = null;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "bad")
            {
                throw new InvalidOperationException("fault after a queued completion");
            }

            Bitmap image = new(8, 8);
            Volatile.Write(ref kept, image);
            return image;
        });
        owner.Context.FailNextPost();

        worker.SetVisible([Src("keep"), Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.Fault is not null, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not exit");
        Assert.Equal(1, worker.CompletedCountForTest);

        Assert.True(worker.TryRecover());
        Assert.Equal(1, worker.CompletedCountForTest);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("keep", out _),
            "preserved completion was not published after recovery");
        Assert.Same(Volatile.Read(ref kept), Published(worker, "keep"));
        ThumbnailTestSupport.AssertUsable(Published(worker, "keep"));
    }

    [Fact]
    public void TryRecoverReturnsFalseWhileFaultedWorkerHasNotExited()
    {
        using OwnerSynchronizationContext owner = new();
        using ManualResetEventSlim gate = new(false);
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("gated fault"));
        worker.FaultExitGateForTest = gate;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.Fault is not null, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.False(worker.TryRecover());

        gate.Set();
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "gated worker did not exit");
        Assert.True(worker.TryRecover());
    }

    [Fact]
    public void TryRecoverAfterDisposeReturnsFalse()
    {
        using OwnerSynchronizationContext owner = new();
        ThumbnailWorker<string, Source> worker = NewWorker(_ => new Bitmap(8, 8));
        worker.Dispose();

        Assert.False(worker.TryRecover());
        Assert.False(worker.TryRecover());
        Assert.Throws<ObjectDisposedException>(() => worker.SetVisible([Src("after")]));
        worker.Dispose();
    }

    [Fact]
    public void ResetWhileFaultedAndExitingRecoversOnceAfterExit()
    {
        using OwnerSynchronizationContext owner = new();
        int ownerThread = Environment.CurrentManagedThreadId;
        using ManualResetEventSlim gate = new(false);
        int recoveries = 0;
        int recoveryThread = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (source.Key == "first")
            {
                throw new InvalidOperationException("fault before Reset");
            }

            return new Bitmap(8, 8);
        });
        worker.FaultExitGateForTest = gate;
        worker.Recovered += (_, _) =>
        {
            recoveries++;
            recoveryThread = Environment.CurrentManagedThreadId;
        };

        worker.SetVisible([Src("first")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.IsFaulted, TimeSpan.FromSeconds(10)),
            "fault was not recorded");

        worker.Reset();

        Assert.True(worker.IsFaulted);
        Assert.False(worker.TryRecover());
        gate.Set();
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "gated worker did not exit");
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !worker.IsFaulted,
            "Reset recovery request was not retried after worker exit");

        Assert.Equal(1, recoveries);
        Assert.Equal(ownerThread, recoveryThread);
        worker.SetVisible([Src("second")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("second", out _),
            "worker did not publish after the requested recovery");
    }

    [Fact]
    public void StaleRecoveryRequestDoesNotRecoverANewerFault()
    {
        using OwnerSynchronizationContext owner = new();
        using ManualResetEventSlim gate = new(false);
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("repeated fault"));
        worker.FaultExitGateForTest = gate;

        worker.SetVisible([Src("first")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.IsFaulted, TimeSpan.FromSeconds(10)),
            "first fault was not recorded");
        ThumbnailFault firstFault = worker.Fault
            ?? throw new InvalidOperationException("first fault was not stored");

        worker.Reset();
        Assert.False(worker.TryRecover());
        gate.Set();
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "gated worker did not exit");
        Assert.True(worker.TryRecover());

        worker.SetVisible([Src("second")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "second fault was not recorded");
        ThumbnailFault secondFault = worker.Fault
            ?? throw new InvalidOperationException("second fault was not stored");
        Assert.NotSame(firstFault, secondFault);

        owner.Context.PumpAll();

        Assert.True(worker.IsFaulted);
        Assert.Same(secondFault, worker.Fault);
        Assert.True(worker.TryRecover());
        owner.Context.PumpAll();
    }

    [Fact]
    public void SecondRecoverySuppressesTheOlderRecoveredPost()
    {
        using OwnerSynchronizationContext owner = new();
        int ownerThread = Environment.CurrentManagedThreadId;
        int recoveries = 0;
        int recoveryThread = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("repeated fault"));
        worker.Recovered += (_, _) =>
        {
            recoveries++;
            recoveryThread = Environment.CurrentManagedThreadId;
        };

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "first fault did not stop the worker");
        Assert.True(worker.TryRecover());

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.IsFaulted && worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "second fault did not stop the worker");
        Assert.True(worker.TryRecover());

        owner.Context.PumpAll();

        Assert.Equal(1, recoveries);
        Assert.Equal(ownerThread, recoveryThread);
        Assert.Null(worker.Fault);
    }

    [Fact]
    public void ResetInvalidatesQueuedDrainTicket()
    {
        using OwnerSynchronizationContext owner = new();
        DisposalLedger ledger = new();
        List<(string Key, int Count)> batches = new();
        Dictionary<string, Bitmap> images = new(StringComparer.Ordinal);
        int secondProductions = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            Bitmap image = new(8, 8);
            lock (images)
            {
                images[source.Key] = image;
            }

            if (source.Key == "b")
            {
                Interlocked.Increment(ref secondProductions);
            }

            return image;
        });
        worker.ImageDisposedForTest = ledger.Observe;
        worker.BatchPublished += (source, count) =>
        {
            lock (batches)
            {
                batches.Add((source.Key, count));
            }
        };

        worker.SetVisible([Src("a")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.CompletedCountForTest == 1 && worker.DrainPostedForTest,
                TimeSpan.FromSeconds(10)),
            "the first completion did not queue its drain callback");
        Bitmap firstImage;
        lock (images)
        {
            firstImage = images["a"];
        }

        worker.Reset();
        Assert.False(worker.DrainPostedForTest);
        Assert.Equal(1, ledger.Count(firstImage));

        bool sentinelSawPendingTicket = false;
        bool sentinelSawPublishedB = false;
        owner.Context.Post(
            state =>
            {
                sentinelSawPendingTicket = worker.DrainPostedForTest;
                sentinelSawPublishedB = worker.TryGetPublished("b", out _);
            },
            null);

        worker.SetVisible([Src("b")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.DrainPostedForTest && worker.CompletedCountForTest == 1,
                TimeSpan.FromSeconds(10)),
            "the new completion did not queue its own drain callback");
        Bitmap secondImage;
        lock (images)
        {
            secondImage = images["b"];
        }

        owner.Context.PumpAll();

        Assert.True(sentinelSawPendingTicket, "the stale callback cleared the new drain ticket");
        Assert.False(sentinelSawPublishedB, "the stale callback drained the new generation");
        Assert.True(worker.TryGetPublished("b", out Bitmap? published));
        Assert.Same(secondImage, published);
        lock (batches)
        {
            (string Key, int Count) batch = Assert.Single(batches);
            Assert.Equal("b", batch.Key);
            Assert.Equal(1, batch.Count);
        }

        Assert.Equal(0, worker.PendingCountForTest);
        Assert.Equal(0, worker.VisibleCountForTest);
        Assert.Equal(0, worker.CompletedCountForTest);
        Assert.False(worker.DrainPostedForTest);
        Assert.Equal(1, ledger.Count(firstImage));
        Assert.Equal(0, ledger.Count(secondImage));
        Assert.Equal(0, ledger.Duplicates);
        Assert.Equal(1, Volatile.Read(ref secondProductions));
        ThumbnailTestSupport.AssertUsable(secondImage);
    }

    [Fact]
    public void ExpectedPerItemFailuresDoNotFaultTheWorker()
    {
        using OwnerSynchronizationContext owner = new();
        int faults = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            switch (source.Key)
            {
                case "unsupported":
                    throw new NotSupportedException("unsupported thumbnail");
                case "io":
                    throw new IOException("thumbnail read failed");
                case "unauthorized":
                    throw new UnauthorizedAccessException("thumbnail access denied");
                default:
                    return new Bitmap(8, 8);
            }
        });
        worker.Faulted += (_, _) => faults++;

        worker.SetVisible([Src("unsupported"), Src("io"), Src("unauthorized")]);
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.PendingCountForTest == 0 && worker.VisibleCountForTest == 0,
                TimeSpan.FromSeconds(10)),
            "expected per-item failures did not settle");
        Assert.False(worker.IsFaulted);
        Assert.Null(worker.Fault);
        Assert.Equal(0, faults);
        Assert.Equal(3, worker.FailureCountForTest);
        Assert.False(worker.WorkerCompletion.IsCompleted);

        worker.SetVisible([Src("ok")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("ok", out _),
            "worker did not continue after expected per-item failures");
    }

    [Fact]
    public void DisposeWhileFaultedIsIdempotentAndSuppressesTheEvent()
    {
        using OwnerSynchronizationContext owner = new();
        using ManualResetEventSlim gate = new(false);
        int faults = 0;
        ThumbnailWorker<string, Source> worker = NewWorker(
            _ => throw new InvalidOperationException("fault before dispose"));
        worker.FaultExitGateForTest = gate;
        worker.Faulted += (_, _) => faults++;

        worker.SetVisible([Src("bad")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.IsFaulted, TimeSpan.FromSeconds(10)),
            "fault was not recorded");

        worker.Dispose();
        worker.Dispose();
        gate.Set();

        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "disposed faulted worker did not exit");
        Assert.Equal(TaskStatus.RanToCompletion, worker.WorkerCompletion.Status);
        Assert.Null(worker.WorkerCompletion.Exception);
        owner.Context.PumpAll();
        Assert.Equal(0, faults);
        Assert.False(worker.TryRecover());
        Assert.Throws<ObjectDisposedException>(() => worker.SetVisible([Src("after")]));
        ThumbnailTestSupport.AssertDisposed(worker.Placeholder);
    }

    [Fact]
    public void ResetRecoversAFaultedWorkerForTheNextVisiblePass()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        using ThumbnailWorker<string, Source> worker = NewWorker(source =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("first pass fault");
            }

            return new Bitmap(8, 8);
        });

        worker.SetVisible([Src("first")]);
        Assert.True(
            SpinWait.SpinUntil(() => worker.Fault is not null, TimeSpan.FromSeconds(10)),
            "fault was not recorded");
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted worker did not exit");

        worker.Reset();

        Assert.Null(worker.Fault);
        Assert.Equal(0, worker.CompletedCountForTest);
        worker.SetVisible([Src("second")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("second", out _),
            "reset did not recover the worker");
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public void FaultDuringShutdownRaisesNoEventAndNoUnobservedException()
    {
        using OwnerSynchronizationContext owner = new();
        using ManualResetEventSlim started = new(false);
        using ManualResetEventSlim release = new(false);
        ThumbnailWorker<string, Source> worker = NewWorker(_ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("late fault during shutdown");
        });
        int faults = 0;
        worker.Faulted += (_, _) => faults++;

        worker.SetVisible([Src("late")]);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "producer did not start");
        worker.Dispose();
        release.Set();

        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "disposed worker did not exit after a late producer fault");
        Assert.Equal(TaskStatus.RanToCompletion, worker.WorkerCompletion.Status);
        Assert.Null(worker.WorkerCompletion.Exception);
        Assert.False(worker.IsFaulted);
        Assert.Null(worker.Fault);
        Assert.Equal(0, faults);
        owner.Context.PumpAll();
        Assert.Equal(0, faults);
        Assert.Equal(0, worker.WakeCreditCountForTest);
    }

    [Fact]
    public void DisposeIsIdempotentAndDoesNotReleaseAWakeCredit()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ThumbnailWorker<string, Source> worker = NewWorker(_ =>
        {
            started.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            return new Bitmap(8, 8);
        });
        worker.SetVisible([Src("first")]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "producer did not start");
        worker.SetVisible([Src("second")]);
        Assert.Equal(1, worker.WakeCreditCountForTest);

        worker.Dispose();

        Assert.Equal(0, worker.WakeCreditCountForTest);
        Assert.Throws<ObjectDisposedException>(() => worker.SetVisible([Src("third")]));
        Assert.Throws<ObjectDisposedException>(() => worker.TryGetPublished("first", out _));
        release.TrySetResult();
        Assert.True(
            SpinWait.SpinUntil(
                () => worker.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "worker did not exit after dispose");
        Assert.Null(worker.Fault);
        worker.Dispose();
    }

    [Fact]
    public void OffOwnerAccessThrowsWithoutMutation()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? image = null;
        using ThumbnailWorker<string, Source> worker = NewWorker(_ =>
        {
            Bitmap created = new(8, 8);
            Volatile.Write(ref image, created);
            return created;
        });
        worker.SetVisible([Src("owned")]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => worker.TryGetPublished("owned", out _),
            "thumbnail was not published");
        Bitmap published = Published(worker, "owned");
        Exception?[] observed = new Exception?[5];
        Thread thread = new(() =>
        {
            try
            {
                worker.SetVisible([Src("off-owner")]);
            }
            catch (Exception ex)
            {
                observed[0] = ex;
            }

            try
            {
                worker.TryGetPublished("owned", out _);
            }
            catch (Exception ex)
            {
                observed[1] = ex;
            }

            try
            {
                worker.Reset();
            }
            catch (Exception ex)
            {
                observed[2] = ex;
            }

            try
            {
                worker.TryRecover();
            }
            catch (Exception ex)
            {
                observed[3] = ex;
            }

            try
            {
                worker.Dispose();
            }
            catch (Exception ex)
            {
                observed[4] = ex;
            }
        });
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner probe did not finish");
        for (int index = 0; index < observed.Length; index++)
        {
            Assert.IsType<InvalidOperationException>(observed[index]);
        }

        Assert.Same(published, Published(worker, "owned"));
        ThumbnailTestSupport.AssertUsable(published);
        ThumbnailTestSupport.AssertUsable(worker.Placeholder);
        Assert.Null(worker.Fault);
    }

    private static Source[] Generation(int generation)
    {
        Source[] sources = new Source[256];
        for (int index = 0; index < sources.Length; index++)
        {
            sources[index] = Src(Key(generation, index));
        }

        return sources;
    }

    private static string Key(int generation, int index) => $"g{generation}-{index}";

    private static Source Src(string key) => new(key);

    private static Bitmap Published(ThumbnailWorker<string, Source> worker, string key)
    {
        Assert.True(worker.TryGetPublished(key, out Bitmap? image), $"{key} was not published");
        return image;
    }

    private static ThumbnailWorker<string, Source> NewWorker(
        Func<Source, Bitmap?> produce,
        int visibleLimit = 8,
        int completedLimit = 8,
        int storeCapacity = 32) =>
        new(
            new ThumbnailWorkerLimits(
                storeCapacity,
                visibleLimit,
                completedLimit,
                FailureLimit: 8,
                FailureSuppressionThreshold: 2),
            source => source.Key,
            produce,
            () => new Bitmap(8, 8),
            "Test");

    private sealed record Source(string Key);

    private sealed class DisposalLedger
    {
        private readonly object _gate = new();
        private readonly Dictionary<Bitmap, int> _counts =
            new(ReferenceEqualityComparer.Instance);

        public int Total
        {
            get
            {
                lock (_gate)
                {
                    return _counts.Values.Sum();
                }
            }
        }

        public int Duplicates
        {
            get
            {
                lock (_gate)
                {
                    return _counts.Values.Count(count => count > 1);
                }
            }
        }

        public void Observe(Bitmap image)
        {
            lock (_gate)
            {
                _counts[image] = _counts.GetValueOrDefault(image) + 1;
            }
        }

        public int Count(Bitmap image)
        {
            lock (_gate)
            {
                return _counts.GetValueOrDefault(image);
            }
        }
    }
}
