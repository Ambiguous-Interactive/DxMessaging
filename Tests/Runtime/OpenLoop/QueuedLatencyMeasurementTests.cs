namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using DxMessaging.Tests;
    using NUnit.Framework;

    /// <summary>
    /// Actual first-dispatch and bounded-queue latency observations for the #512 protocol. The
    /// first-dispatch row is type/bus-cold, not process-cold: the test runs inside the ordinary
    /// test player. The queue row uses a real producer thread, a bounded queue and the real
    /// synchronous bus dispatch; it is not a virtual tick simulation.
    /// </summary>
    public sealed class QueuedLatencyMeasurementTests
    {
        private const int ColdTrialCount = 32;
        private const int QueuedMessageCount = 200;
        private const int QueueCapacity = 256;
        private const int DrainBudget = 8;

        [Test]
        public void FreshBusFirstDispatchRecordsRawTypeColdTicks()
        {
            long frequency = Stopwatch.Frequency;
            Assert.That(frequency, Is.GreaterThanOrEqualTo(1_000));
            using IDisposable registry = IsolateIdleSweepRegistry();
            long[] dispatchTicks = new long[ColdTrialCount];
            int[] callbackCounts = new int[ColdTrialCount];

            for (int trial = 0; trial < ColdTrialCount; ++trial)
            {
                MessageBus bus = new() { DiagnosticsMode = false };
                MessageHandler handler = new(new InstanceId(0x5120_1000 + trial), bus) { active = true };
                int callbackCount = 0;

                void OnMessage(in ColdDispatchMessage message)
                {
                    if (message.Trial != trial)
                    {
                        throw new InvalidOperationException("Cold dispatch received the wrong trial.");
                    }
                    ++callbackCount;
                }

                using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
                token.DiagnosticMode = false;
                token.Enable();
                _ = token.RegisterUntargeted<ColdDispatchMessage>(OnMessage);

                ColdDispatchMessage cold = new(trial);
                long start = Stopwatch.GetTimestamp();
                bus.UntargetedBroadcast(ref cold);
                long end = Stopwatch.GetTimestamp();

                callbackCounts[trial] = callbackCount;
                dispatchTicks[trial] = end - start;
            }

            for (int trial = 0; trial < ColdTrialCount; ++trial)
            {
                Assert.That(callbackCounts[trial], Is.EqualTo(1), $"trial {trial} callback");
                Assert.That(dispatchTicks[trial], Is.GreaterThanOrEqualTo(0), $"trial {trial} ticks");
            }

            long firstTicks = dispatchTicks[0];
            long freshBusMedian = Median(dispatchTicks, 1, ColdTrialCount);
            TestContext.Out.WriteLine(
                "DXM_COLD_FIRST_DISPATCH_V1 firstTicks="
                    + firstTicks.ToString(CultureInfo.InvariantCulture)
                    + " freshBusMedianTicks="
                    + freshBusMedian.ToString(CultureInfo.InvariantCulture)
                    + " trials="
                    + ColdTrialCount.ToString(CultureInfo.InvariantCulture)
                    + " frequency="
                    + frequency.ToString(CultureInfo.InvariantCulture)
            );

            Assert.That(firstTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(freshBusMedian, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void BoundedQueueMeasuresProducerWaitAndDrainAgainstRealDispatch()
        {
            long frequency = Stopwatch.Frequency;
            Assert.That(frequency, Is.GreaterThanOrEqualTo(1_000));
            using IDisposable registry = IsolateIdleSweepRegistry();
            MessageBus bus = new() { DiagnosticsMode = false };
            MessageHandler handler = new(new InstanceId(0x5120_2000), bus) { active = true };
            int callbackCount = 0;
            int[] callbackOrder = new int[QueuedMessageCount];

            void OnMessage(in QueuedMessage message)
            {
                if (message.Id < 0 || QueuedMessageCount <= message.Id || QueuedMessageCount <= callbackCount)
                {
                    throw new InvalidOperationException("Queued callback ID or count is invalid.");
                }
                callbackOrder[callbackCount++] = message.Id;
            }

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            _ = token.RegisterUntargeted<QueuedMessage>(OnMessage);

            QueuedMessage warmup = new(0);
            bus.UntargetedBroadcast(ref warmup);
            Assert.That(callbackCount, Is.EqualTo(1));
            callbackCount = 0;
            Array.Clear(callbackOrder, 0, callbackOrder.Length);

            long spacing = frequency / 1_000;
            long frame = frequency / 500;
            Assert.That(spacing, Is.GreaterThan(0));
            Assert.That(frame, Is.GreaterThan(spacing));
            long[] arrivals = new long[QueuedMessageCount];
            long[] enqueued = new long[QueuedMessageCount];
            long[] dequeued = new long[QueuedMessageCount];
            long[] completed = new long[QueuedMessageCount];
            bool[] observed = new bool[QueuedMessageCount];
            int[] ready = new int[QueuedMessageCount];
            ConcurrentQueue<QueuedMessage> queue = new();
            int queuedCount = 0;
            int dropped = 0;
            Exception producerError = null;
            long firstArrival = checked(Stopwatch.GetTimestamp() + frequency / 10);
            for (int id = 0; id < QueuedMessageCount; ++id)
            {
                arrivals[id] = checked(firstArrival + id * spacing);
            }

            using ManualResetEventSlim producerReady = new(false);
            Thread producer = new(() =>
            {
                try
                {
                    producerReady.Set();
                    for (int id = 0; id < QueuedMessageCount; ++id)
                    {
                        while (Stopwatch.GetTimestamp() < arrivals[id])
                        {
                            Thread.SpinWait(32);
                        }
                        int count = Interlocked.Increment(ref queuedCount);
                        if (QueueCapacity < count)
                        {
                            Interlocked.Decrement(ref queuedCount);
                            ++dropped;
                            continue;
                        }
                        queue.Enqueue(new QueuedMessage(id));
                        enqueued[id] = Stopwatch.GetTimestamp();
                        /*
                            Publish readiness after the enqueue timestamp. The consumer waits for
                            this flag before recording its dequeue tick, so producer time ends at
                            the enqueue boundary and queue wait starts after it.
                        */
                        Volatile.Write(ref ready[id], 1);
                    }
                }
                catch (Exception exception)
                {
                    producerError = exception;
                }
            })
            {
                IsBackground = true,
                Name = "dxm-512-queue-producer",
            };
            producer.Start();
            producerReady.Wait();

            long nextFrame = firstArrival;
            long deadline = checked(firstArrival + frequency * 30);
            try
            {
                while (callbackCount < QueuedMessageCount)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (nextFrame <= now)
                    {
                        int drained = 0;
                        while (drained < DrainBudget && queue.TryPeek(out QueuedMessage peeked))
                        {
                            while (Volatile.Read(ref ready[peeked.Id]) == 0)
                            {
                                Thread.SpinWait(32);
                            }
                            if (!queue.TryDequeue(out QueuedMessage message))
                            {
                                continue;
                            }
                            Interlocked.Decrement(ref queuedCount);
                            long dequeue = Stopwatch.GetTimestamp();
                            bus.UntargetedBroadcast(ref message);
                            long completion = Stopwatch.GetTimestamp();
                            dequeued[message.Id] = dequeue;
                            completed[message.Id] = completion;
                            observed[message.Id] = true;
                            ++drained;
                        }
                        nextFrame += frame;
                        if (nextFrame < now)
                        {
                            nextFrame = now + frame;
                        }
                    }
                    else
                    {
                        Thread.SpinWait(64);
                    }

                    if (deadline < Stopwatch.GetTimestamp())
                    {
                        Assert.Fail(
                            "Queue measurement did not complete: callbacks="
                                + callbackCount.ToString(CultureInfo.InvariantCulture)
                                + " dropped="
                                + dropped.ToString(CultureInfo.InvariantCulture)
                        );
                    }
                }
            }
            finally
            {
                producer.Join();
            }
            if (producerError != null)
            {
                throw new InvalidOperationException("Queue producer failed.", producerError);
            }

            Assert.That(dropped, Is.Zero, "The fixed workload must fit the bounded queue.");
            Assert.That(callbackCount, Is.EqualTo(QueuedMessageCount));
            for (int id = 0; id < QueuedMessageCount; ++id)
            {
                Assert.That(observed[id], Is.True, $"message {id} observed");
                Assert.That(callbackOrder[id], Is.EqualTo(id), $"message {id} FIFO order");
            }

            long[] producerTicks = new long[QueuedMessageCount];
            long[] waitTicks = new long[QueuedMessageCount];
            long[] drainTicks = new long[QueuedMessageCount];
            long[] totalTicks = new long[QueuedMessageCount];
            for (int id = 0; id < QueuedMessageCount; ++id)
            {
                producerTicks[id] = enqueued[id] - arrivals[id];
                waitTicks[id] = dequeued[id] - enqueued[id];
                drainTicks[id] = completed[id] - dequeued[id];
                totalTicks[id] = completed[id] - arrivals[id];
                Assert.That(producerTicks[id], Is.GreaterThanOrEqualTo(0), $"message {id} producer");
                Assert.That(waitTicks[id], Is.GreaterThanOrEqualTo(0), $"message {id} wait");
                Assert.That(drainTicks[id], Is.GreaterThanOrEqualTo(0), $"message {id} drain");
                Assert.That(totalTicks[id], Is.EqualTo(producerTicks[id] + waitTicks[id] + drainTicks[id]), $"message {id} split");
            }

            long p50 = Quantile(totalTicks, 50);
            long p95 = Quantile(totalTicks, 95);
            long p99 = Quantile(totalTicks, 99);
            TestContext.Out.WriteLine(
                "DXM_QUEUED_LATENCY_MEASUREMENT_V1 p50Ticks="
                    + p50.ToString(CultureInfo.InvariantCulture)
                    + " p95Ticks="
                    + p95.ToString(CultureInfo.InvariantCulture)
                    + " p99Ticks="
                    + p99.ToString(CultureInfo.InvariantCulture)
                    + " p99ProducerTicks="
                    + Quantile(producerTicks, 99).ToString(CultureInfo.InvariantCulture)
                    + " p99WaitTicks="
                    + Quantile(waitTicks, 99).ToString(CultureInfo.InvariantCulture)
                    + " p99DrainTicks="
                    + Quantile(drainTicks, 99).ToString(CultureInfo.InvariantCulture)
                    + " messages="
                    + QueuedMessageCount.ToString(CultureInfo.InvariantCulture)
                    + " capacity="
                    + QueueCapacity.ToString(CultureInfo.InvariantCulture)
                    + " drainBudget="
                    + DrainBudget.ToString(CultureInfo.InvariantCulture)
                    + " spacingTicks="
                    + spacing.ToString(CultureInfo.InvariantCulture)
                    + " frameTicks="
                    + frame.ToString(CultureInfo.InvariantCulture)
                    + " dropped="
                    + dropped.ToString(CultureInfo.InvariantCulture)
                    + " frequency="
                    + frequency.ToString(CultureInfo.InvariantCulture)
            );

            Assert.That(p50, Is.GreaterThanOrEqualTo(0));
            Assert.That(p95, Is.GreaterThanOrEqualTo(p50));
            Assert.That(p99, Is.GreaterThanOrEqualTo(p95));
            Assert.That(p99, Is.LessThan(checked(frequency * 30)), "A valid run must not stall for thirty seconds.");
        }

        private static IDisposable IsolateIdleSweepRegistry()
        {
#if UNITY_2021_3_OR_NEWER
            return MessageBusInspection.IsolateIdleSweepRegistryForBenchmark();
#else
            return null;
#endif
        }

        private static long Median(long[] values, int start, int end)
        {
            long[] sorted = new long[end - start];
            Array.Copy(values, start, sorted, 0, sorted.Length);
            Array.Sort(sorted);
            int middle = sorted.Length / 2;
            if ((sorted.Length & 1) == 1)
            {
                return sorted[middle];
            }
            return checked((sorted[middle - 1] + sorted[middle]) / 2);
        }

        private static long Quantile(long[] values, int percentile)
        {
            long[] sorted = (long[])values.Clone();
            Array.Sort(sorted);
            int rank = checked((percentile * sorted.Length + 99) / 100 - 1);
            if (rank < 0)
            {
                rank = 0;
            }
            if (sorted.Length <= rank)
            {
                rank = sorted.Length - 1;
            }
            return sorted[rank];
        }

        private readonly struct ColdDispatchMessage : IUntargetedMessage
        {
            public ColdDispatchMessage(int trial)
            {
                Trial = trial;
            }

            public int Trial { get; }
        }

        private readonly struct QueuedMessage : IUntargetedMessage
        {
            public QueuedMessage(int id)
            {
                Id = id;
            }

            public int Id { get; }
        }
    }
}
