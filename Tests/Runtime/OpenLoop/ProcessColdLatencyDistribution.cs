namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>One launch-identified process-cold observation.</summary>
    internal readonly struct ProcessColdLatencySample
    {
        internal ProcessColdLatencySample(int launchIndex, int launchCount, long firstDispatchTicks, long frequency)
        {
            LaunchIndex = launchIndex;
            LaunchCount = launchCount;
            FirstDispatchTicks = firstDispatchTicks;
            Frequency = frequency;
        }

        internal int LaunchIndex { get; }
        internal int LaunchCount { get; }
        internal long FirstDispatchTicks { get; }
        internal long Frequency { get; }
    }

    /// <summary>Aggregated independent-launch process-cold observations.</summary>
    internal sealed class ProcessColdLatencySummary
    {
        internal ProcessColdLatencySummary(int count, int launchCount, long frequency, long medianTicks, long p95Ticks, IReadOnlyList<int> launchIndices)
        {
            Count = count;
            LaunchCount = launchCount;
            Frequency = frequency;
            MedianTicks = medianTicks;
            P95Ticks = p95Ticks;
            LaunchIndices = launchIndices;
        }

        internal int Count { get; }
        internal int LaunchCount { get; }
        internal long Frequency { get; }
        internal long MedianTicks { get; }
        internal long P95Ticks { get; }
        internal IReadOnlyList<int> LaunchIndices { get; }
    }

    /// <summary>
    /// Parses and aggregates the launch-identified process-cold output lines. The parser is
    /// independent of Unity so the distribution rule can be verified in the managed lane.
    /// </summary>
    internal static class ProcessColdLatencyDistribution
    {
        internal const string Prefix = "DXM_PROCESS_COLD_FIRST_DISPATCH_V1";

        internal static bool TryParseLine(string line, out ProcessColdLatencySample sample)
        {
            sample = default;
            if (!HasPrefix(line))
            {
                return false;
            }

            int launchIndex = -1;
            int launchCount = -1;
            long firstDispatchTicks = -1;
            long frequency = -1;
            bool hasLaunchIndex = false;
            bool hasLaunchCount = false;
            bool hasFirstDispatchTicks = false;
            bool hasFrequency = false;
            string[] tokens = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int index = 1; index < tokens.Length; ++index)
            {
                string[] pair = tokens[index].Split(new[] { '=' }, 2);
                if (pair.Length != 2)
                {
                    return false;
                }

                switch (pair[0])
                {
                    case "launchIndex":
                        if (hasLaunchIndex || !int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out launchIndex))
                        {
                            return false;
                        }
                        hasLaunchIndex = true;
                        break;
                    case "launchCount":
                        if (hasLaunchCount || !int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out launchCount))
                        {
                            return false;
                        }
                        hasLaunchCount = true;
                        break;
                    case "firstDispatchTicks":
                        if (hasFirstDispatchTicks || !long.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out firstDispatchTicks))
                        {
                            return false;
                        }
                        hasFirstDispatchTicks = true;
                        break;
                    case "frequency":
                        if (hasFrequency || !long.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out frequency))
                        {
                            return false;
                        }
                        hasFrequency = true;
                        break;
                    default:
                        return false;
                }
            }

            if (!hasLaunchIndex || !hasLaunchCount || !hasFirstDispatchTicks || !hasFrequency)
            {
                return false;
            }

            if (launchIndex < 1 || launchCount < 1 || launchCount < launchIndex || firstDispatchTicks < 0 || frequency < 1_000)
            {
                return false;
            }

            sample = new ProcessColdLatencySample(launchIndex, launchCount, firstDispatchTicks, frequency);
            return true;
        }

        internal static ProcessColdLatencySummary Summarize(IEnumerable<string> lines)
        {
            List<ProcessColdLatencySample> samples = new();
            foreach (string line in lines)
            {
                if (TryParseLine(line, out ProcessColdLatencySample sample))
                {
                    samples.Add(sample);
                }
                else if (HasPrefix(line))
                {
                    throw new FormatException("Malformed process-cold observation: " + line);
                }
            }

            if (samples.Count == 0)
            {
                throw new InvalidOperationException("No process-cold observations were supplied.");
            }

            int launchCount = samples[0].LaunchCount;
            long frequency = samples[0].Frequency;
            HashSet<int> indices = new();
            long[] ticks = new long[samples.Count];
            for (int index = 0; index < samples.Count; ++index)
            {
                ProcessColdLatencySample sample = samples[index];
                if (sample.LaunchCount != launchCount)
                {
                    throw new InvalidOperationException("Process-cold observations disagree on launchCount.");
                }
                if (sample.Frequency != frequency)
                {
                    throw new InvalidOperationException("Process-cold observations disagree on clock frequency.");
                }
                if (!indices.Add(sample.LaunchIndex))
                {
                    throw new InvalidOperationException("Duplicate process-cold launchIndex " + sample.LaunchIndex.ToString(CultureInfo.InvariantCulture) + ".");
                }
                ticks[index] = sample.FirstDispatchTicks;
            }

            Array.Sort(ticks);
            int[] orderedIndices = new int[indices.Count];
            indices.CopyTo(orderedIndices);
            Array.Sort(orderedIndices);
            return new ProcessColdLatencySummary(ticks.Length, launchCount, frequency, Median(ticks), Quantile(ticks, 95), orderedIndices);
        }

        private static bool HasPrefix(string line)
        {
            return line == Prefix
                || (!string.IsNullOrEmpty(line) && Prefix.Length < line.Length && line.StartsWith(Prefix, StringComparison.Ordinal) && char.IsWhiteSpace(line[Prefix.Length]));
        }

        private static long Median(long[] sorted)
        {
            int middle = sorted.Length / 2;
            if ((sorted.Length & 1) == 1)
            {
                return sorted[middle];
            }
            return sorted[middle - 1] + (sorted[middle] - sorted[middle - 1]) / 2;
        }

        private static long Quantile(long[] sorted, int percentile)
        {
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
    }
}
