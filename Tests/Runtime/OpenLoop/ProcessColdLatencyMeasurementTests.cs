#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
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
            string outputPath = null;
            bool child = false;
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
                else if (arguments[index] == "-dxmProcessColdChild")
                {
                    child = true;
                }
                else if (arguments[index] == "-dxmProcessColdOutput")
                {
                    outputPath = arguments[index + 1];
                }
            }

            ProcessColdLatencyProbe.Capture(launchIndex, launchCount);
            if (!child)
            {
                return;
            }

            string line = FormatLine();
            if (!string.IsNullOrEmpty(outputPath))
            {
                File.WriteAllText(outputPath, line + Environment.NewLine);
            }
            Environment.Exit(0);
        }

        internal static string FormatLine()
        {
            if (!ProcessColdLatencyProbe.TryGet(out long firstDispatchTicks, out long frequency, out int launchIndex, out int launchCount, out string error))
            {
                throw new InvalidOperationException("The standalone startup hook did not capture a first dispatch.");
            }
            if (error != null)
            {
                throw new InvalidOperationException("Process-cold capture failed: " + error);
            }
            return ProcessColdLatencyDistribution.Prefix
                + " firstDispatchTicks="
                + firstDispatchTicks.ToString(CultureInfo.InvariantCulture)
                + " frequency="
                + frequency.ToString(CultureInfo.InvariantCulture)
                + " launchIndex="
                + launchIndex.ToString(CultureInfo.InvariantCulture)
                + " launchCount="
                + launchCount.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Reports the #512 process-cold first-dispatch observations.</summary>
    public sealed class ProcessColdLatencyMeasurementTests
    {
        private const int ChildLaunchCount = 3;
        private const int ChildTimeoutMilliseconds = 60_000;

        [Test]
        public void PlayerStartupFirstDispatchWasCaptured()
        {
            if (Application.isEditor)
            {
                Assert.Ignore("Process-cold first dispatch is a standalone player observation.");
            }

            string line = ProcessColdLatencyStartupHook.FormatLine();
            ProcessColdLatencySummary summary = ProcessColdLatencyDistribution.Summarize(new[] { line });
            TestContext.Out.WriteLine(line);
            Assert.That(summary.Count, Is.EqualTo(1));
            Assert.That(summary.MedianTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(summary.P95Ticks, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void FreshPlayerLaunchesProduceLaunchIdentifiedDistribution()
        {
            if (Application.isEditor)
            {
                Assert.Ignore("Fresh player launches are a standalone observation.");
            }

            string executable = Environment.GetCommandLineArgs()[0];
            Assert.That(File.Exists(executable), Is.True, "The standalone player executable is unavailable.");
            List<string> lines = new();
            for (int launchIndex = 1; launchIndex <= ChildLaunchCount; ++launchIndex)
            {
                string outputPath = Path.Combine(
                    Path.GetTempPath(),
                    "dxm-process-cold-" + Guid.NewGuid().ToString("N") + "-" + launchIndex.ToString(CultureInfo.InvariantCulture) + ".txt"
                );
                string logPath = outputPath + ".log";
                try
                {
                    ProcessStartInfo start = new(executable)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = Path.GetDirectoryName(executable),
                        Arguments =
                            "-batchmode -nographics -logFile \""
                            + logPath
                            + "\" -dxmProcessColdChild -dxmProcessColdOutput \""
                            + outputPath
                            + "\" -dxmPlayerRunIndex "
                            + launchIndex.ToString(CultureInfo.InvariantCulture)
                            + " -dxmPlayerRunCount "
                            + ChildLaunchCount.ToString(CultureInfo.InvariantCulture),
                    };
                    using Process child = Process.Start(start);
                    Assert.That(child, Is.Not.Null, "Could not start a fresh player launch.");
                    if (!child.WaitForExit(ChildTimeoutMilliseconds))
                    {
                        try
                        {
                            child.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                            // The child exited between the timeout and the kill request.
                        }
                        child.WaitForExit(5_000);
                        Assert.Fail("A fresh player launch timed out.");
                    }
                    Assert.That(child.ExitCode, Is.Zero, "A fresh player launch failed.");
                    Assert.That(File.Exists(outputPath), Is.True, "A fresh player launch wrote no process-cold observation.");
                    lines.Add(File.ReadAllText(outputPath).Trim());
                }
                finally
                {
                    foreach (string path in new[] { outputPath, logPath })
                    {
                        if (File.Exists(path))
                        {
                            File.Delete(path);
                        }
                    }
                }
            }

            ProcessColdLatencySummary summary = ProcessColdLatencyDistribution.Summarize(lines);
            TestContext.Out.WriteLine(
                "DXM_PROCESS_COLD_DISTRIBUTION_V1 count="
                    + summary.Count.ToString(CultureInfo.InvariantCulture)
                    + " launchCount="
                    + summary.LaunchCount.ToString(CultureInfo.InvariantCulture)
                    + " medianTicks="
                    + summary.MedianTicks.ToString(CultureInfo.InvariantCulture)
                    + " p95Ticks="
                    + summary.P95Ticks.ToString(CultureInfo.InvariantCulture)
                    + " frequency="
                    + summary.Frequency.ToString(CultureInfo.InvariantCulture)
            );
            Assert.That(summary.Count, Is.EqualTo(ChildLaunchCount));
            Assert.That(summary.LaunchCount, Is.EqualTo(ChildLaunchCount));
            Assert.That(summary.LaunchIndices, Is.EqualTo(new[] { 1, 2, 3 }));
        }
    }
}
#endif
