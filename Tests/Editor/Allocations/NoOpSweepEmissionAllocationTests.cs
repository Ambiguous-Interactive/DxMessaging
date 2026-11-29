#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Editor.Allocations
{
    using System;
    using DxMessaging.Core;
    using DxMessaging.Core.Diagnostics;
    using DxMessaging.Core.Extensions;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Pooling;
    using DxMessaging.Tests.Runtime;
    using DxMessaging.Tests.Runtime.Benchmarks;
    using DxMessaging.Tests.Runtime.Scripts.Messages;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// Guards the sweep/emit handoff reported in issue #860: a default-settings
    /// idle sweep that evicts nothing must not make the next frame allocate.
    /// The window contains the real per-frame shape for a game that emits every
    /// dispatch kind: one no-op <see cref="IMessageBus.Trim"/> followed by
    /// untargeted, targeted, broadcast, targeted-without-targeting,
    /// broadcast-without-source and GameObject-broadcast emissions. A plan
    /// invalidation caused by the no-op sweep would force every type through
    /// its re-plan path inside this window, so this also protects the
    /// allocation claim while the separate deterministic contract test pins
    /// the plan-version invariant.
    /// </summary>
    [Category("Allocation")]
    public sealed class NoOpSweepEmissionAllocationTests
    {
        private static readonly InstanceId Target = new InstanceId(0x6600_0001);
        private static readonly InstanceId Source = new InstanceId(0x6600_0002);
        private static readonly InstanceId HandlerOwner = new InstanceId(0x6600_0003);

        private DiagnosticsScope _diagnosticsScope;
        private Action<LogLevel, string> _savedLogFunction;

        [SetUp]
        public void ForceDiagnosticsOff()
        {
            _diagnosticsScope = new DiagnosticsScope(diagnosticsTargets: DiagnosticsTarget.Off);
            _savedLogFunction = MessagingDebug.LogFunction;
            MessagingDebug.LogFunction = null;
        }

        [TearDown]
        public void RestoreDiagnosticsState()
        {
            _diagnosticsScope?.Dispose();
            _diagnosticsScope = null;
            MessagingDebug.LogFunction = _savedLogFunction;
        }

        [Test]
        public void NoOpSweepKeepsEveryDispatchKindAllocationFree()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(
                StopwatchClock.Instance,
                idleEvictionTicks: 30,
                evictionTickIntervalSeconds: double.PositiveInfinity,
                idleEvictionEnabled: false,
                trimApiEnabled: true
            );
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            GameObject gameObjectSource = EditorUtility.CreateGameObjectWithHideFlags("NoOpSweepSource", HideFlags.HideAndDontSave);
            try
            {
                int untargetedCalls = 0;
                int targetedCalls = 0;
                int broadcastCalls = 0;
                int gameObjectBroadcastCalls = 0;
                int targetedWithoutTargetingCalls = 0;
                int broadcastWithoutSourceCalls = 0;
                Action<SimpleUntargetedMessage> untargetedHandler = _ => untargetedCalls++;
                Action<SimpleTargetedMessage> targetedHandler = _ => targetedCalls++;
                Action<SimpleBroadcastMessage> broadcastHandler = _ => broadcastCalls++;
                Action<SimpleBroadcastMessage> gameObjectBroadcastHandler = _ => gameObjectBroadcastCalls++;
                Action<InstanceId, SimpleTargetedMessage> targetedWithoutTargetingHandler = (_, __) => targetedWithoutTargetingCalls++;
                Action<InstanceId, SimpleBroadcastMessage> broadcastWithoutSourceHandler = (_, __) => broadcastWithoutSourceCalls++;
                token.Enable();
                _ = token.RegisterUntargeted<SimpleUntargetedMessage>(untargetedHandler);
                _ = token.RegisterTargeted<SimpleTargetedMessage>(Target, targetedHandler);
                _ = token.RegisterBroadcast<SimpleBroadcastMessage>(Source, broadcastHandler);
                _ = token.RegisterTargetedWithoutTargeting<SimpleTargetedMessage>(targetedWithoutTargetingHandler);
                _ = token.RegisterBroadcastWithoutSource<SimpleBroadcastMessage>(broadcastWithoutSourceHandler);
                _ = token.RegisterGameObjectBroadcast<SimpleBroadcastMessage>(gameObjectSource, gameObjectBroadcastHandler);

                SimpleUntargetedMessage untargeted = new SimpleUntargetedMessage();
                SimpleTargetedMessage targeted = new SimpleTargetedMessage();
                SimpleBroadcastMessage broadcast = new SimpleBroadcastMessage();
                InstanceId target = Target;
                InstanceId source = Source;

                /*
                    Warm every dispatch kind and the trim path before measuring
                    so first-use JIT, generic-static initialization and pool
                    population are outside the assertion window.
                */
                for (int i = 0; i < AllocationAssertions.DefaultWarmupIterations; i++)
                {
                    _ = bus.Trim(force: false);
                    EmitAll(bus, untargeted, targeted, broadcast, target, source, gameObjectSource);
                }

                /*
                    The delivery assertions must describe the measured window,
                    not warm-up. Reset outside the allocation window.
                */
                untargetedCalls = 0;
                targetedCalls = 0;
                broadcastCalls = 0;
                gameObjectBroadcastCalls = 0;
                targetedWithoutTargetingCalls = 0;
                broadcastWithoutSourceCalls = 0;

                /*
                    The no-op trim is the per-attempt precondition, not part of
                    the measured region: issue #860 measured the allocation on
                    the emissions AFTER the trim, and this isolates that path.
                */
                long allocations = AllocationProbe.MeasureMin(
                    attempts: 8,
                    prepare: () =>
                    {
                        IMessageBus.TrimResult result = bus.Trim(force: false);
                        Assert.AreEqual(0, result.TypeSlotsEvicted, "The fixture must exercise a sweep that evicts no type slot.");
                        Assert.AreEqual(0, result.TargetSlotsEvicted, "The fixture must exercise a sweep that evicts no target slot.");
                    },
                    operation: () => EmitAll(bus, untargeted, targeted, broadcast, target, source, gameObjectSource)
                );

                Assert.AreEqual(0, allocations, "A no-op sweep must not make the next frame allocate across any dispatch kind. Unmeasured={0}.", AllocationProbe.Unmeasured);
                Assert.Greater(untargetedCalls, 0, "The untargeted handler must receive a post-sweep emission.");
                Assert.Greater(targetedCalls, 0, "The targeted handler must receive a post-sweep emission.");
                Assert.Greater(broadcastCalls, 0, "The broadcast handler must receive a post-sweep emission.");
                Assert.Greater(gameObjectBroadcastCalls, 0, "The GameObject broadcast handler must receive a post-sweep emission.");
                Assert.Greater(targetedWithoutTargetingCalls, 0, "The targeted-without-targeting handler must receive a targeted emission.");
                Assert.Greater(broadcastWithoutSourceCalls, 0, "The broadcast-without-source handler must receive a broadcast emission.");
            }
            finally
            {
                token.UnregisterAll();
                token.Dispose();
                handler.active = false;
                UnityEngine.Object.DestroyImmediate(gameObjectSource);
            }
        }

        private static void EmitAll(
            MessageBus bus,
            SimpleUntargetedMessage untargeted,
            SimpleTargetedMessage targeted,
            SimpleBroadcastMessage broadcast,
            InstanceId target,
            InstanceId source,
            GameObject gameObjectSource
        )
        {
            untargeted.EmitUntargeted(bus);
            targeted.EmitTargeted(target, bus);
            broadcast.EmitBroadcast(source, bus);
            broadcast.EmitGameObjectBroadcast(gameObjectSource, bus);
        }
    }
}
#endif
