#if UNITY_STANDALONE_WIN && ENABLE_IL2CPP && !UNITY_EDITOR
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Runtime.CompilerServices;
    using global::Unity.Profiling;
    using global::Unity.Profiling.LowLevel;
    using global::Unity.Profiling.LowLevel.Unsafe;
    using NUnit.Framework;
    using UnityEngine;

    [Category("Fast")]
    public sealed class ReleaseProfilerMarkerProbe
    {
        private const string MarkerName = "DxMessaging.Research.OuterWork";
        private const string MissingMarkerName = "DxMessaging.Research.OuterWork.NeverRegistered";
        private const int Pairs = 9;
        private static readonly int[] Doses = { 25000, 250000 };
        private static readonly uint[] Expected = { 3135680633u, 3575595297u };

        [Test]
        public void RecordsOneNanosecondSamplePerOuterRegion()
        {
            Assert.That(Application.platform, Is.EqualTo(RuntimePlatform.WindowsPlayer));
            Assert.That(UnityEngine.Debug.isDebugBuild, Is.False);
            UnityEngine.Debug.Log(
                $"DXM_USER_MODE_MARKER unity={Application.unityVersion} platform={Application.platform} development={UnityEngine.Debug.isDebugBuild} frequency={Stopwatch.Frequency} pairsPerDose={Pairs}"
            );

            IntPtr marker = ProfilerUnsafeUtility.CreateMarker(MarkerName, ProfilerUnsafeUtility.CategoryScripts, MarkerFlags.AvailabilityNonDevelopment, 0);
            Assert.That(marker, Is.Not.EqualTo(IntPtr.Zero));
            var available = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(available);
            ProfilerRecorderHandle matched = default;
            int matchedCount = 0;
            foreach (ProfilerRecorderHandle handle in available)
            {
                ProfilerRecorderDescription description = ProfilerRecorderHandle.GetDescription(handle);
                string name = description.Name;
                Assert.That(name, Is.Not.EqualTo(MissingMarkerName));
                if (name == MarkerName && description.Category.Equals(ProfilerCategory.Scripts))
                {
                    matched = handle;
                    matchedCount++;
                    Assert.That(description.Flags.HasFlag(MarkerFlags.AvailabilityNonDevelopment), Is.True);
                }
            }

            UnityEngine.Debug.Log($"DXM_USER_MODE_MARKER matchedHandles={matchedCount}");
            Assert.That(matchedCount, Is.EqualTo(1));
            using var recorder = new ProfilerRecorder(matched, 2, ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            Assert.That(recorder.Valid, Is.True);
            UnityEngine.Debug.Log($"DXM_USER_MODE_MARKER recorderUnit={recorder.UnitType}");
            Assert.That(recorder.UnitType, Is.EqualTo(ProfilerMarkerDataUnit.TimeNanoseconds));

            for (int dose = 0; dose < Doses.Length; dose++)
            {
                RecordPair(marker, recorder, -1, dose, true);
            }

            recorder.Reset();
            recorder.Start();
            uint outside = Work(Doses[0]);
            recorder.Stop();
            Assert.That(outside, Is.EqualTo(Expected[0]));
            Assert.That(recorder.Count, Is.Zero, "Work outside the marker must produce no sample");
            UnityEngine.Debug.Log($"DXM_USER_MODE_MARKER outsideCount={recorder.Count}");

            var samples = new[] { new long[Pairs], new long[Pairs] };
            for (int pair = 0; pair < Pairs; pair++)
            {
                int first = pair % Doses.Length;
                int second = 1 - first;
                samples[first][pair] = RecordPair(marker, recorder, pair, first, true);
                samples[second][pair] = RecordPair(marker, recorder, pair, second, false);
            }

            foreach (long[] doseSamples in samples)
            {
                Array.Sort(doseSamples);
            }

            UnityEngine.Debug.Log($"DXM_USER_MODE_MARKER lowMedian={samples[0][Pairs / 2]} highMedian={samples[1][Pairs / 2]}");
            Assert.That(samples[1][Pairs / 2], Is.GreaterThan(samples[0][Pairs / 2]));
        }

        private static long RecordPair(IntPtr marker, ProfilerRecorder recorder, int pair, int dose, bool offFirst)
        {
            recorder.Reset();
            long offTicks = 0;
            if (offFirst)
            {
                offTicks = RunBlock(marker, dose);
                Assert.That(recorder.Count, Is.Zero, "A stopped recorder must produce no sample");
            }

            recorder.Start();
            long onTicks = RunBlock(marker, dose);
            recorder.Stop();
            Assert.That(recorder.Count, Is.EqualTo(1));
            ProfilerRecorderSample sample = recorder.GetSample(0);
            Assert.That(sample.Count, Is.EqualTo(1));
            Assert.That(sample.Value, Is.GreaterThan(0));

            if (!offFirst)
            {
                offTicks = RunBlock(marker, dose);
                Assert.That(recorder.Count, Is.EqualTo(1), "Stopping must prevent further samples");
            }

            UnityEngine.Debug.Log(
                $"DXM_USER_MODE_MARKER pair={pair} dose={Doses[dose]} checksum={Expected[dose]} offFirst={offFirst} count={sample.Count} ns={sample.Value} offTicks={offTicks} onTicks={onTicks}"
            );
            return sample.Value;
        }

        private static long RunBlock(IntPtr marker, int dose)
        {
            long start = Stopwatch.GetTimestamp();
            uint result;
            ProfilerUnsafeUtility.BeginSample(marker);
            try
            {
                result = Work(Doses[dose]);
            }
            finally
            {
                ProfilerUnsafeUtility.EndSample(marker);
            }

            long elapsed = Stopwatch.GetTimestamp() - start;
            Assert.That(result, Is.EqualTo(Expected[dose]));
            return elapsed;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint Work(int iterations)
        {
            uint state = 17;
            for (int index = 0; index < iterations; index++)
            {
                state = unchecked(state * 1664525u + 1013904223u);
            }

            return state;
        }
    }
}
#endif
