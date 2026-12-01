namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>Managed verification of launch-identified process-cold aggregation.</summary>
    public sealed class ProcessColdLatencyDistributionTests
    {
        [Test]
        public void SummarizeUsesLaunchIdentityAndNearestRankQuantiles()
        {
            ProcessColdLatencySummary summary = ProcessColdLatencyDistribution.Summarize(new[] { Line(1, 3, 100, 1_000), Line(2, 3, 200, 1_000), Line(3, 3, 300, 1_000) });

            Assert.That(summary.Count, Is.EqualTo(3));
            Assert.That(summary.LaunchCount, Is.EqualTo(3));
            Assert.That(summary.Frequency, Is.EqualTo(1_000));
            Assert.That(summary.MedianTicks, Is.EqualTo(200));
            Assert.That(summary.P95Ticks, Is.EqualTo(300));
            Assert.That(summary.LaunchIndices, Is.EqualTo(new[] { 1, 2, 3 }));
        }

        [Test]
        public void SummarizeRejectsDuplicateLaunchesAndMismatchedCounts()
        {
            Assert.Throws<InvalidOperationException>(() => ProcessColdLatencyDistribution.Summarize(new[] { Line(1, 2, 100, 1_000), Line(1, 2, 200, 1_000) }));
            Assert.Throws<InvalidOperationException>(() => ProcessColdLatencyDistribution.Summarize(new[] { Line(1, 2, 100, 1_000), Line(2, 3, 200, 1_000) }));
        }

        [Test]
        public void MalformedPrefixedLinesFailClosedButUnrelatedLinesAreIgnored()
        {
            Assert.That(ProcessColdLatencyDistribution.TryParseLine("unrelated log line", out _), Is.False);
            Assert.That(
                ProcessColdLatencyDistribution.TryParseLine(
                    ProcessColdLatencyDistribution.Prefix + "garbage launchIndex=1 launchCount=1 firstDispatchTicks=5 frequency=1000",
                    out _
                ),
                Is.False
            );
            Assert.That(ProcessColdLatencyDistribution.TryParseLine(ProcessColdLatencyDistribution.Prefix + " launchIndex=1 launchCount=1 firstDispatchTicks=5", out _), Is.False);
            Assert.Throws<FormatException>(() => ProcessColdLatencyDistribution.Summarize(new[] { ProcessColdLatencyDistribution.Prefix + " launchIndex=0" }));
        }

        [Test]
        public void WhitespaceSeparatorsAndLongMedianAreHandled()
        {
            Assert.That(
                ProcessColdLatencyDistribution.TryParseLine(ProcessColdLatencyDistribution.Prefix + "\tlaunchIndex=1 launchCount=1 firstDispatchTicks=5 frequency=1000", out _),
                Is.False
            );
            ProcessColdLatencySummary summary = ProcessColdLatencyDistribution.Summarize(new[] { Line(1, 2, long.MaxValue, 1_000), Line(2, 2, long.MaxValue, 1_000) });
            Assert.That(summary.MedianTicks, Is.EqualTo(long.MaxValue));
        }

        private static string Line(int launchIndex, int launchCount, long ticks, long frequency)
        {
            return ProcessColdLatencyDistribution.Prefix
                + " firstDispatchTicks="
                + ticks.ToString()
                + " frequency="
                + frequency.ToString()
                + " launchIndex="
                + launchIndex.ToString()
                + " launchCount="
                + launchCount.ToString();
        }
    }
}
