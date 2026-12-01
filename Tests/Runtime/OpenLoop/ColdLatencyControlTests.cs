#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using NUnit.Framework;

    /// <summary>
    /// First-operation-only cold control for the #512 protocol. The cold sample carries a fixed
    /// busy-wait on a fresh state; the warm sample repeats the operation after prewarming. The
    /// repeat check proves the cold work does not run again.
    /// </summary>
    public sealed class ColdLatencyControlTests
    {
        private const int TrialCount = 16;
        private const int RepeatCount = 8;

        [Test]
        public void FirstOperationOnlyWorkMovesOnlyTheColdSample()
        {
            long frequency = Stopwatch.Frequency;
            Assert.That(frequency, Is.GreaterThanOrEqualTo(1_000));
            long workTicks = checked(frequency / 50);
            Assert.That(workTicks, Is.GreaterThan(0));

            long[] cold = new long[TrialCount];
            long[] warm = new long[TrialCount];
            long[] repeats = new long[TrialCount];
            for (int trial = 0; trial < TrialCount; ++trial)
            {
                ColdState coldState = new();
                long coldStart = Stopwatch.GetTimestamp();
                ColdOperation(coldState, workTicks);
                long coldEnd = Stopwatch.GetTimestamp();
                cold[trial] = coldEnd - coldStart;

                long repeatMinimum = long.MaxValue;
                for (int repeat = 0; repeat < RepeatCount; ++repeat)
                {
                    long repeatStart = Stopwatch.GetTimestamp();
                    ColdOperation(coldState, workTicks);
                    long repeatEnd = Stopwatch.GetTimestamp();
                    repeatMinimum = Math.Min(repeatMinimum, repeatEnd - repeatStart);
                }
                repeats[trial] = repeatMinimum;

                ColdState warmState = new();
                ColdOperation(warmState, workTicks);
                long warmStart = Stopwatch.GetTimestamp();
                WarmOperation(warmState);
                long warmEnd = Stopwatch.GetTimestamp();
                warm[trial] = warmEnd - warmStart;
            }

            long coldMedian = Median(cold);
            long warmMedian = Median(warm);
            long repeatMedian = Median(repeats);
            long effect = coldMedian - warmMedian;
            TestContext.Out.WriteLine(
                "DXM_OPEN_LOOP_COLD_EFFECT_V1 coldMedianTicks="
                    + coldMedian.ToString(CultureInfo.InvariantCulture)
                    + " warmMedianTicks="
                    + warmMedian.ToString(CultureInfo.InvariantCulture)
                    + " repeatMedianTicks="
                    + repeatMedian.ToString(CultureInfo.InvariantCulture)
                    + " workTicks="
                    + workTicks.ToString(CultureInfo.InvariantCulture)
                    + " trials="
                    + TrialCount.ToString(CultureInfo.InvariantCulture)
            );

            Assert.That(effect, Is.GreaterThan(workTicks / 4), "First-operation work must move only the cold sample.");
            Assert.That(repeatMedian, Is.LessThan(workTicks / 4), "The cold operation must not repeat its work.");
        }

        private static void ColdOperation(ColdState state, long workTicks)
        {
            if (state.Initialized)
            {
                return;
            }
            long end = checked(Stopwatch.GetTimestamp() + workTicks);
            while (Stopwatch.GetTimestamp() < end)
            {
                Thread.SpinWait(32);
            }
            state.Initialized = true;
        }

        private static void WarmOperation(ColdState state)
        {
            state.Touched = true;
        }

        private static long Median(long[] samples)
        {
            long[] sorted = (long[])samples.Clone();
            Array.Sort(sorted);
            int middle = sorted.Length / 2;
            if ((sorted.Length & 1) == 1)
            {
                return sorted[middle];
            }
            return checked((sorted[middle - 1] + sorted[middle]) / 2);
        }

        private sealed class ColdState
        {
            public bool Initialized;
            public bool Touched;
        }
    }
}
#endif
