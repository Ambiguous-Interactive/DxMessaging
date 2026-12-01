namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using NUnit.Framework;

    /// <summary>Managed verification of the #512 process-cold probe capture logic.</summary>
    public sealed class ProcessColdLatencyProbeTests
    {
        [Test]
        public void CaptureMeasuresOneFirstDispatchAndIsIdempotent()
        {
            ProcessColdLatencyProbe.ResetForTests();
            Assert.That(ProcessColdLatencyProbe.TryGet(out _, out _, out _, out _, out _), Is.False);

            ProcessColdLatencyProbe.Capture(2, 3);
            Assert.That(ProcessColdLatencyProbe.TryGet(out long firstTicks, out long frequency, out int launchIndex, out int launchCount, out string error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(firstTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(frequency, Is.GreaterThanOrEqualTo(1_000));
            Assert.That(launchIndex, Is.EqualTo(2));
            Assert.That(launchCount, Is.EqualTo(3));
            TestContext.Out.WriteLine(
                "DXM_PROCESS_COLD_PROBE_MANAGED_V1 firstDispatchTicks="
                    + firstTicks.ToString()
                    + " frequency="
                    + frequency.ToString()
                    + " launchIndex="
                    + launchIndex.ToString()
                    + " launchCount="
                    + launchCount.ToString()
            );

            ProcessColdLatencyProbe.Capture(1, 9);
            Assert.That(
                ProcessColdLatencyProbe.TryGet(out long secondTicks, out long secondFrequency, out int secondLaunchIndex, out int secondLaunchCount, out string secondError),
                Is.True
            );
            Assert.That(secondError, Is.Null);
            Assert.That(secondTicks, Is.EqualTo(firstTicks));
            Assert.That(secondFrequency, Is.EqualTo(frequency));
            Assert.That(secondLaunchIndex, Is.EqualTo(2));
            Assert.That(secondLaunchCount, Is.EqualTo(3));
        }
    }
}
