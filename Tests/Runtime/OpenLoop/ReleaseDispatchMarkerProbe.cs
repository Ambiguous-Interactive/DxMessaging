#if UNITY_STANDALONE_WIN && ENABLE_IL2CPP && !UNITY_EDITOR
namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Tests.Runtime.Scripts.Messages;
    using global::Unity.Profiling;
    using global::Unity.Profiling.LowLevel;
    using global::Unity.Profiling.LowLevel.Unsafe;
    using NUnit.Framework;
    using UnityEngine;

    [Category("Fast")]
    public sealed class ReleaseDispatchMarkerProbe
    {
        private const string MarkerName = "DxMessaging.Research.OuterDispatch";
        private const int Repetitions = 9;
        private const int Arms = 3;
        private static readonly int[] Doses = { 25000, 250000 };

        private enum Arm
        {
            Unmarked,
            Marked,
            Recorded,
        }

        [Test]
        public void RecordsMatchedOuterDispatchRegions()
        {
            Assert.That(Application.platform, Is.EqualTo(RuntimePlatform.WindowsPlayer));
            Assert.That(RuntimeInformation.ProcessArchitecture, Is.EqualTo(Architecture.X64));
            Assert.That(UnityEngine.Debug.isDebugBuild, Is.False);
            UnityEngine.Debug.Log(
                $"DXM_DISPATCH_MARKER unity={Application.unityVersion} platform={Application.platform} architecture={RuntimeInformation.ProcessArchitecture} development={UnityEngine.Debug.isDebugBuild} frequency={Stopwatch.Frequency} repetitions={Repetitions}"
            );

            IntPtr marker = ProfilerUnsafeUtility.CreateMarker(MarkerName, ProfilerUnsafeUtility.CategoryScripts, MarkerFlags.AvailabilityNonDevelopment, 0);
            Assert.That(marker, Is.Not.EqualTo(IntPtr.Zero));

            ProfilerRecorderHandle handle = FindMarkerHandle();
            using ProfilerRecorder recorder = new(handle, 2, ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            Assert.That(recorder.Valid, Is.True);
            Assert.That(recorder.UnitType, Is.EqualTo(ProfilerMarkerDataUnit.TimeNanoseconds));

            WithRoutes((callbacks, routes) => MeasureRoutes(callbacks, routes, marker, recorder));
        }

        private static ProfilerRecorderHandle FindMarkerHandle()
        {
            List<ProfilerRecorderHandle> available = new();
            ProfilerRecorderHandle.GetAvailable(available);
            ProfilerRecorderHandle chosen = default;
            int matches = 0;
            foreach (ProfilerRecorderHandle handle in available)
            {
                ProfilerRecorderDescription description = ProfilerRecorderHandle.GetDescription(handle);
                if (description.Name == MarkerName && description.Category.Equals(ProfilerCategory.Scripts))
                {
                    Assert.That(description.Flags.HasFlag(MarkerFlags.AvailabilityNonDevelopment), Is.True);
                    chosen = handle;
                    matches++;
                }
            }

            Assert.That(matches, Is.EqualTo(1));
            return chosen;
        }

        private static void WithRoutes(Action<Callbacks, Route[]> work)
        {
            MessageBus emptyBus = new() { DiagnosticsMode = false };
            MessageBus directBus = new() { DiagnosticsMode = false };
            MessageBus tokenBus = new() { DiagnosticsMode = false };
            MessageHandler directHandler = new(new InstanceId(44001), directBus) { active = true };
            MessageHandler tokenHandler = new(new InstanceId(44002), tokenBus) { active = true };

            using LeakWatcher emptyWatch = new(emptyBus, label: "empty bus");
            using LeakWatcher directWatch = new(directBus, label: "direct handler");
            using LeakWatcher tokenWatch = new(tokenBus, label: "token handler");
            using MessageRegistrationToken token = MessageRegistrationToken.Create(tokenHandler, tokenBus);
            token.DiagnosticMode = false;
            token.Enable();

            Callbacks callbacks = new();
            MessageHandler.FastHandler<SimpleUntargetedMessage> callback = callbacks.Count;
            MessageHandler.TypedHandler<SimpleUntargetedMessage>.TypedHandlerDeregistrationState direct = directHandler.RegisterUntargetedMessageHandler(
                callback,
                callback,
                messageBus: directBus
            );
            try
            {
                _ = token.RegisterUntargeted(callback);
                Route[] routes =
                {
                    new("Delegate", callbacks.EmitDelegate, true),
                    new("Event", callbacks.EmitEvent, true),
                    new("EmptyBus", count => EmitBus(emptyBus, count), false),
                    new("DirectHandler", count => EmitBus(directBus, count), true),
                    new("TokenHandler", count => EmitBus(tokenBus, count), true),
                };
                work(callbacks, routes);
            }
            finally
            {
                direct.Deregister();
            }
        }

        private static void EmitBus(MessageBus bus, int count)
        {
            SimpleUntargetedMessage message = new();
            for (int index = 0; index < count; index++)
            {
                bus.UntargetedBroadcast(ref message);
            }
        }

        private static void MeasureRoutes(Callbacks callbacks, Route[] routes, IntPtr marker, ProfilerRecorder recorder)
        {
            foreach (Route route in routes)
            {
                _ = RunArm(callbacks, route, Doses[0], marker, Arm.Unmarked);
            }

            recorder.Start();
            _ = RunArm(callbacks, routes[0], Doses[0], marker, Arm.Recorded);
            recorder.Stop();
            Assert.That(recorder.Count, Is.EqualTo(1), "The marked warm-up must record one sample.");

            recorder.Reset();
            recorder.Start();
            _ = RunArm(callbacks, routes[0], Doses[0], marker, Arm.Unmarked);
            recorder.Stop();
            Assert.That(recorder.Count, Is.Zero, "Unmarked work must produce no sample.");
            UnityEngine.Debug.Log($"DXM_DISPATCH_MARKER unmarkedCount={recorder.Count} unit={recorder.UnitType}");

            int cells = routes.Length * Doses.Length;
            long[,] samples = new long[cells, Repetitions];
            (long Ticks, int Delivered)[] observations = new (long, int)[Arms];
            for (int repetition = 0; repetition < Repetitions; repetition++)
            {
                for (int position = 0; position < cells; position++)
                {
                    int cell = (position + 3 * repetition) % cells;
                    Route route = routes[cell / Doses.Length];
                    int dose = Doses[cell % Doses.Length];
                    int firstArm = (cell + repetition) % Arms;
                    recorder.Reset();
                    for (int order = 0; order < Arms; order++)
                    {
                        Arm arm = (Arm)((firstArm + order) % Arms);
                        int countBefore = recorder.Count;
                        if (arm == Arm.Recorded)
                        {
                            recorder.Start();
                        }
                        observations[(int)arm] = RunArm(callbacks, route, dose, marker, arm);
                        if (arm == Arm.Recorded)
                        {
                            recorder.Stop();
                        }
                        Assert.That(recorder.Count, Is.EqualTo(countBefore + (arm == Arm.Recorded ? 1 : 0)));
                    }

                    ProfilerRecorderSample sample = recorder.GetSample(0);
                    Assert.That(sample.Count, Is.EqualTo(1));
                    Assert.That(sample.Value, Is.GreaterThan(0));
                    samples[cell, repetition] = sample.Value;
                    UnityEngine.Debug.Log(
                        $"DXM_DISPATCH_MARKER route={route.Name} dose={dose} repetition={repetition} position={position} firstArm={(Arm)firstArm} count={sample.Count} ns={sample.Value} unmarkedTicks={observations[0].Ticks} markedTicks={observations[1].Ticks} recordedTicks={observations[2].Ticks} unmarkedDelivered={observations[0].Delivered} markedDelivered={observations[1].Delivered} recordedDelivered={observations[2].Delivered}"
                    );
                }
            }

            for (int route = 0; route < routes.Length; route++)
            {
                long small = Median(samples, route * Doses.Length);
                long large = Median(samples, route * Doses.Length + 1);
                Assert.That(large, Is.GreaterThan(small), routes[route].Name);
            }
        }

        private static long Median(long[,] samples, int cell)
        {
            long[] sorted = new long[Repetitions];
            for (int index = 0; index < Repetitions; index++)
            {
                sorted[index] = samples[cell, index];
            }
            Array.Sort(sorted);
            return sorted[Repetitions / 2];
        }

        private static (long Ticks, int Delivered) RunArm(Callbacks callbacks, Route route, int dose, IntPtr marker, Arm arm)
        {
            int before = callbacks.Deliveries;
            bool marked = arm != Arm.Unmarked;
            long start = Stopwatch.GetTimestamp();
            if (marked)
            {
                ProfilerUnsafeUtility.BeginSample(marker);
            }
            try
            {
                route.Emit(dose);
            }
            finally
            {
                if (marked)
                {
                    ProfilerUnsafeUtility.EndSample(marker);
                }
            }
            long elapsed = Stopwatch.GetTimestamp() - start;
            int delivered = callbacks.Deliveries - before;
            Assert.That(delivered, Is.EqualTo(route.ExpectedDeliveries(dose)), route.Name);
            return (elapsed, delivered);
        }

        private sealed class Callbacks
        {
            private readonly MessageHandler.FastHandler<SimpleUntargetedMessage> _callback;
            private event MessageHandler.FastHandler<SimpleUntargetedMessage> OnMessage;

            public Callbacks()
            {
                _callback = Count;
                OnMessage += _callback;
            }

            public int Deliveries { get; private set; }

            public void Count(in SimpleUntargetedMessage message) => Deliveries++;

            public void EmitDelegate(int count)
            {
                SimpleUntargetedMessage message = new();
                for (int index = 0; index < count; index++)
                {
                    _callback(in message);
                }
            }

            public void EmitEvent(int count)
            {
                SimpleUntargetedMessage message = new();
                for (int index = 0; index < count; index++)
                {
                    OnMessage?.Invoke(in message);
                }
            }
        }

        private readonly struct Route
        {
            public Route(string name, Action<int> emit, bool delivers)
            {
                Name = name;
                Emit = emit;
                Delivers = delivers;
            }

            public string Name { get; }
            public Action<int> Emit { get; }
            private bool Delivers { get; }

            public int ExpectedDeliveries(int count) => Delivers ? count : 0;
        }
    }
}
#endif
