#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>
    /// Captures the first bus dispatch at standalone player startup, before the ordinary test
    /// suite. The hook is editor-inert; the assertion is a fresh-player observation only.
    /// </summary>
    internal static class ProcessColdLatencyStartupHook
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Capture()
        {
            if (Application.isEditor)
            {
                return;
            }
            int launchIndex = 1;
            int launchCount = 1;
            string[] arguments = Environment.GetCommandLineArgs();
            for (int index = 0; index + 1 < arguments.Length; ++index)
            {
                if (arguments[index] == "-dxmPlayerRunIndex")
                {
                    int.TryParse(arguments[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out launchIndex);
                }
                else if (arguments[index] == "-dxmPlayerRunCount")
                {
                    int.TryParse(arguments[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out launchCount);
                }
            }
            ProcessColdLatencyProbe.Capture(launchIndex, launchCount);
        }
    }

    /// <summary>Reports the #512 process-cold first-dispatch observation.</summary>
    [Category("ProcessCold")]
    public sealed class ProcessColdLatencyMeasurementTests
    {
        [Test]
        public void PlayerStartupFirstDispatchWasCaptured()
        {
            if (Application.isEditor)
            {
                Assert.Ignore("Process-cold first dispatch is a standalone player observation.");
            }

            Assert.That(
                ProcessColdLatencyProbe.TryGet(out long firstDispatchTicks, out long frequency, out int launchIndex, out int launchCount, out string error),
                Is.True,
                "The standalone startup hook did not capture a first dispatch."
            );
            Assert.That(error, Is.Null);
            Assert.That(launchIndex, Is.GreaterThanOrEqualTo(1));
            Assert.That(launchCount, Is.GreaterThanOrEqualTo(launchIndex));
            Assert.That(firstDispatchTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(frequency, Is.GreaterThanOrEqualTo(1_000));
            TestContext.Out.WriteLine(
                "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks="
                    + firstDispatchTicks.ToString(CultureInfo.InvariantCulture)
                    + " frequency="
                    + frequency.ToString(CultureInfo.InvariantCulture)
                    + " launchIndex="
                    + launchIndex.ToString(CultureInfo.InvariantCulture)
                    + " launchCount="
                    + launchCount.ToString(CultureInfo.InvariantCulture)
            );
        }
    }
}
#endif
