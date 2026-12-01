#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using NUnit.Framework;

    /// <summary>
    /// Deterministic same-frame queued control for the #512 protocol. A fixed virtual arrival
    /// trace enters a bounded queue; a fixed virtual frame budget drains it. The control keeps
    /// producer, wait, drain and completion timestamps separate and checks FIFO order and
    /// bounded-queue overflow. It is a protocol control, not a real player latency measurement.
    /// </summary>
    public sealed class QueuedLatencyControlTests
    {
        private const int ArrivalCount = 100;
        private const int Capacity = 128;
        private const int DrainBudget = 8;
        private const int TailIndex = 50;

        [Test]
        public void SameFrameQueueRetainsOrderAndSeparatesWaitFromDrain()
        {
            long frequency = 10_000_000;
            QueueRun baseline = Run(false, frequency);
            QueueRun stalled = Run(true, frequency);
            Assert.That(baseline.Dropped, Is.Zero);
            Assert.That(stalled.Dropped, Is.Zero);
            Assert.That(baseline.Ordered, Is.True);
            Assert.That(stalled.Ordered, Is.True);
            for (int index = 0; index < ArrivalCount; ++index)
            {
                Assert.That(baseline.Observed[index], Is.True, $"baseline observed {index}");
                Assert.That(stalled.Observed[index], Is.True, $"stalled observed {index}");
                Assert.That(baseline.Enqueued[index], Is.GreaterThanOrEqualTo(baseline.Arrivals[index]), $"baseline enqueue {index}");
                Assert.That(baseline.Dequeued[index], Is.GreaterThanOrEqualTo(baseline.Enqueued[index]), $"baseline dequeue {index}");
                Assert.That(baseline.Completed[index], Is.GreaterThanOrEqualTo(baseline.Dequeued[index]), $"baseline completion {index}");
                Assert.That(baseline.Total[index], Is.EqualTo(baseline.Producer[index] + baseline.Wait[index] + baseline.Drain[index]), $"baseline split {index}");
                Assert.That(stalled.Total[index], Is.EqualTo(stalled.Producer[index] + stalled.Wait[index] + stalled.Drain[index]), $"stalled split {index}");
            }

            long p99Shift = stalled.P99 - baseline.P99;
            long totalShift = stalled.TotalSum - baseline.TotalSum;
            long drainShift = stalled.Drain[TailIndex] - baseline.Drain[TailIndex];
            TestContext.Out.WriteLine(
                "DXM_OPEN_LOOP_QUEUE_V1 baselineP99Ticks="
                    + baseline.P99.ToString(CultureInfo.InvariantCulture)
                    + " stalledP99Ticks="
                    + stalled.P99.ToString(CultureInfo.InvariantCulture)
                    + " p99ShiftTicks="
                    + p99Shift.ToString(CultureInfo.InvariantCulture)
                    + " totalShiftTicks="
                    + totalShift.ToString(CultureInfo.InvariantCulture)
                    + " drainShiftTicks="
                    + drainShift.ToString(CultureInfo.InvariantCulture)
                    + " dropped="
                    + baseline.Dropped.ToString(CultureInfo.InvariantCulture)
                    + "/"
                    + stalled.Dropped.ToString(CultureInfo.InvariantCulture)
                    + " arrivals="
                    + ArrivalCount.ToString(CultureInfo.InvariantCulture)
            );

            Assert.That(p99Shift, Is.GreaterThan(frequency / 100), "The deterministic tail stall must move the strict-upper p99.");
            Assert.That(totalShift, Is.GreaterThan(0));
            Assert.That(drainShift, Is.GreaterThan(frequency / 100));
        }

        [Test]
        public void SimulationReportsOverflowAtBoundedCapacity()
        {
            QueueRun run = Run(false, 10_000_000, arrivalCount: 20, capacity: 4, drainBudget: 1, drainStart: 1_200_000);
            int observedCount = 0;
            for (int index = 0; index < run.Observed.Length; ++index)
            {
                if (run.Observed[index])
                {
                    ++observedCount;
                }
            }
            Assert.That(run.Dropped, Is.EqualTo(16));
            Assert.That(observedCount, Is.EqualTo(4));
            Assert.That(run.Ordered, Is.True);
        }

        private static QueueRun Run(bool stall, long frequency, int arrivalCount = ArrivalCount, int capacity = Capacity, int drainBudget = DrainBudget, long? drainStart = null)
        {
            long spacing = frequency / 1_000;
            long frame = frequency / 500;
            long service = frequency / 10_000;
            long tail = frequency / 50;
            long firstArrival = frequency / 10;
            long[] arrivals = new long[arrivalCount];
            for (int index = 0; index < arrivalCount; ++index)
            {
                arrivals[index] = checked(firstArrival + index * spacing);
            }

            long[] enqueued = new long[arrivalCount];
            long[] dequeued = new long[arrivalCount];
            long[] completed = new long[arrivalCount];
            bool[] observed = new bool[arrivalCount];
            int[] order = new int[arrivalCount];
            int orderedCount = 0;
            int dropped = 0;
            int nextArrival = 0;
            long now = firstArrival;
            long nextFrame = drainStart ?? firstArrival;
            Queue<int> queue = new();

            void EnqueueDue(long tick)
            {
                while (nextArrival < arrivalCount && arrivals[nextArrival] <= tick)
                {
                    if (capacity <= queue.Count)
                    {
                        ++dropped;
                    }
                    else
                    {
                        queue.Enqueue(nextArrival);
                        enqueued[nextArrival] = arrivals[nextArrival];
                    }
                    ++nextArrival;
                }
            }

            while (nextArrival < arrivalCount || 0 < queue.Count)
            {
                EnqueueDue(now);

                if (0 == queue.Count && nextArrival < arrivalCount)
                {
                    now = arrivals[nextArrival];
                    continue;
                }

                if (nextFrame <= now)
                {
                    int drained = 0;
                    while (0 < queue.Count && drained < drainBudget)
                    {
                        int id = queue.Dequeue();
                        long dequeue = now;
                        long serviceTicks = stall && id == TailIndex ? tail : service;
                        long completion = checked(dequeue + serviceTicks);
                        order[orderedCount++] = id;
                        dequeued[id] = dequeue;
                        completed[id] = completion;
                        observed[id] = true;
                        now = completion;
                        EnqueueDue(now);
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
                    long nextEvent = nextFrame;
                    if (nextArrival < arrivalCount && arrivals[nextArrival] < nextEvent)
                    {
                        nextEvent = arrivals[nextArrival];
                    }
                    now = nextEvent;
                }
            }

            bool ordered = true;
            for (int index = 1; index < orderedCount; ++index)
            {
                ordered &= order[index - 1] < order[index];
            }

            long[] total = new long[arrivalCount];
            long[] producer = new long[arrivalCount];
            long[] wait = new long[arrivalCount];
            long[] drain = new long[arrivalCount];
            long totalSum = 0;
            for (int index = 0; index < arrivalCount; ++index)
            {
                if (!observed[index])
                {
                    continue;
                }
                total[index] = completed[index] - arrivals[index];
                producer[index] = enqueued[index] - arrivals[index];
                wait[index] = dequeued[index] - enqueued[index];
                drain[index] = completed[index] - dequeued[index];
                totalSum = checked(totalSum + total[index]);
            }

            return new QueueRun(arrivals, enqueued, dequeued, completed, observed, total, producer, wait, drain, totalSum, P99(total), dropped, ordered);
        }

        private static long P99(long[] values)
        {
            long[] sorted = (long[])values.Clone();
            Array.Sort(sorted);
            int rank = checked(99 * sorted.Length / 100);
            return sorted[rank];
        }

        private sealed class QueueRun
        {
            public QueueRun(
                long[] arrivals,
                long[] enqueued,
                long[] dequeued,
                long[] completed,
                bool[] observed,
                long[] total,
                long[] producer,
                long[] wait,
                long[] drain,
                long totalSum,
                long p99,
                int dropped,
                bool ordered
            )
            {
                Arrivals = arrivals;
                Enqueued = enqueued;
                Dequeued = dequeued;
                Completed = completed;
                Observed = observed;
                Total = total;
                Producer = producer;
                Wait = wait;
                Drain = drain;
                TotalSum = totalSum;
                P99 = p99;
                Dropped = dropped;
                Ordered = ordered;
            }

            public long[] Arrivals { get; }
            public long[] Enqueued { get; }
            public long[] Dequeued { get; }
            public long[] Completed { get; }
            public bool[] Observed { get; }
            public long[] Total { get; }
            public long[] Producer { get; }
            public long[] Wait { get; }
            public long[] Drain { get; }
            public long TotalSum { get; }
            public long P99 { get; }
            public int Dropped { get; }
            public bool Ordered { get; }
        }
    }
}
#endif
