namespace DxMessaging.Tests.Editor.Contract
{
    using System;
    using System.Reflection;
    using DxMessaging.Core;
    using DxMessaging.Core.Internal;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.MessageBus.Internal;
    using DxMessaging.Core.Messages;
    using DxMessaging.Core.Pooling;
    using NUnit.Framework;
#if !UNITY_2021_3_OR_NEWER
    using Assert = NUnit.Framework.Legacy.ClassicAssert;
#endif
#if UNITY_2021_3_OR_NEWER
    using DxMessaging.Core.Configuration;
    using DxMessaging.Tests.Runtime;
    using UnityEngine;
    using UnityEngine.LowLevel;
    using UnityEngine.PlayerLoop;
#endif

    [TestFixture]
    [Category("Contract")]
    public sealed class EvictionSweepContractTests
    {
        private static readonly InstanceId HandlerOwner = new InstanceId(0x5044_4201);

        private readonly struct ProbeMessage : IUntargetedMessage<ProbeMessage> { }

        private readonly struct OtherProbeMessage : IUntargetedMessage<OtherProbeMessage> { }

        private readonly struct TargetedProbeMessage : ITargetedMessage<TargetedProbeMessage> { }

        private readonly struct BroadcastProbeMessage : IBroadcastMessage<BroadcastProbeMessage> { }

        /// <remarks>
        /// 2026-09-04: A live slot must return each retired context's priority dictionary.
        /// Warmed churn must increase pool hits without new misses when retention is enabled.
        /// Cap zero deliberately allocates a fresh dictionary per context; neither case proves
        /// zero total registration allocations. No trim runs inside the measured window.
        /// </remarks>
        [TestCase(false, 0)]
        [TestCase(false, 1)]
        [TestCase(true, 0)]
        [TestCase(true, 1)]
        public void LiveHandlerReclaimsTransientContexts(bool force, int retentionCapacity)
        {
            const int warmupContexts = 8;
            const int measuredContexts = 32;
            int previousCapacity = DxPools.TypedHandlerPriorityDicts.MaxRetained;
            bool previousUseLru = DxPools.TypedHandlerPriorityDicts.UseLru;
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 1);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
#if UNITY_2021_3_OR_NEWER
            using LeakWatcher watcher = LeakWatcher.WatchWithSlots(bus, label: $"force={force}, retentionCapacity={retentionCapacity}", handler: handler);
#endif
            Action<TargetedProbeMessage> callback = _ => { };
            Action keep = null;
            try
            {
                DxPools.TypedHandlerPriorityDicts.MaxRetained = 0;
                DxPools.TypedHandlerPriorityDicts.UseLru = true;
                DxPools.TypedHandlerPriorityDicts.MaxRetained = retentionCapacity;
                keep = (handler.RegisterTargetedMessageHandler(new InstanceId(1), callback, callback, messageBus: bus)).AsAction();
                MessageHandler.TypedHandler<TargetedProbeMessage> typed = (MessageHandler.TypedHandler<TargetedProbeMessage>)ReadTypedHandler<TargetedProbeMessage>(handler, bus);
                TypedSlot<TargetedProbeMessage> slot = typed._slots[TypedSlotIndex.TargetedHandleDefault];
                Churn(2, warmupContexts, "warmup");
                CollectionPoolDiagnostics afterWarmup = DxPools.TypedHandlerPriorityDicts.Snapshot();
                Churn(2 + warmupContexts, measuredContexts, "measured");
                CollectionPoolDiagnostics afterChurn = DxPools.TypedHandlerPriorityDicts.Snapshot();
                long expectedMisses = retentionCapacity == 0 ? measuredContexts : 0;
                long expectedHits = retentionCapacity == 0 ? 0 : measuredContexts;
                Assert.That(
                    afterChurn.Misses - afterWarmup.Misses,
                    Is.EqualTo(expectedMisses),
                    $"force={force}, retentionCapacity={retentionCapacity}: {measuredContexts} distinct contexts must add {expectedMisses} priority-pool misses after warmup."
                );
                Assert.That(
                    afterChurn.Hits - afterWarmup.Hits,
                    Is.EqualTo(expectedHits),
                    $"force={force}, retentionCapacity={retentionCapacity}: {measuredContexts} distinct contexts must add {expectedHits} actual priority-dictionary reuse hits."
                );
                Assert.That(
                    afterChurn.Cached,
                    Is.EqualTo(afterWarmup.Cached),
                    $"force={force}, retentionCapacity={retentionCapacity}: churn must leave the warmed retained-dictionary count unchanged."
                );
                Assert.That(
                    afterWarmup.Cached,
                    Is.EqualTo(retentionCapacity),
                    $"force={force}, retentionCapacity={retentionCapacity}: warmup must retain exactly the configured zero-or-one spare."
                );
                OtherProbeMessage tick = new OtherProbeMessage();
                bus.UntargetedBroadcast(ref tick);
                bus.UntargetedBroadcast(ref tick);
                bus.Trim(force);
                Assert.That(
                    slot.byContext.Count,
                    Is.EqualTo(1),
                    $"force={force}, retentionCapacity={retentionCapacity}: a live listener must retain only its live context after churn and trim."
                );

                void Churn(int firstContext, int count, string phase)
                {
                    for (int i = 0; i < count; ++i)
                    {
                        InstanceId context = new InstanceId(firstContext + i);
                        string diagnostic = $"force={force}, retentionCapacity={retentionCapacity}, phase={phase}, context={context.Id}";
                        Action remove = (handler.RegisterTargetedMessageHandler(context, callback, callback, messageBus: bus)).AsAction();
                        try
                        {
                            Assert.That(slot.byContext.Count, Is.EqualTo(2), $"{diagnostic}: registration must retain only the anchor and current transient context.");
                            Assert.That(slot.byContext[context].Count, Is.EqualTo(1), $"{diagnostic}: the transient context must own exactly one priority leaf.");
                        }
                        finally
                        {
                            remove();
                        }
                        Assert.That(slot.byContext.Count, Is.EqualTo(1), $"{diagnostic}: deregistration must immediately remove the retired context from the live slot.");
                    }
                }
            }
            finally
            {
                try
                {
                    keep?.Invoke();
                    bus.Trim(force: true);
                }
                finally
                {
                    handler.active = false;
                    DxPools.TypedHandlerPriorityDicts.MaxRetained = previousCapacity;
                    DxPools.TypedHandlerPriorityDicts.UseLru = previousUseLru;
                }
            }
        }

        /// <remarks>
        /// 2026-09-04: Non-forced trim requires touch age greater than the zero idle budget.
        /// Repeating trim at the deregistration tick must retain deferred contexts; an unrelated
        /// emission ages them without touching or rescheduling this handler.
        /// </remarks>
        [TestCase(false)]
        [TestCase(true)]
        public void ContextPruningPreservesFrozenCallbacksAndStaleDeregistration(bool force)
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            InstanceId live = new InstanceId(1);
            InstanceId transient = new InstanceId(2);
            int calls = 0;
            Action<TargetedProbeMessage> later = _ => calls++;
            Action keep = (handler.RegisterTargetedMessageHandler(live, later, later, messageBus: bus)).AsAction();
            Action removeFirst = null;
            Action removeLater = null;
            Action<TargetedProbeMessage> first = _ =>
            {
                removeFirst();
                removeLater();
                bus.Trim(force);
            };
            try
            {
                removeFirst = (handler.RegisterTargetedMessageHandler(transient, first, first, priority: -1, messageBus: bus)).AsAction();
                removeLater = (handler.RegisterTargetedMessageHandler(transient, later, later, messageBus: bus)).AsAction();
                MessageHandler.TypedHandler<TargetedProbeMessage> typed = (MessageHandler.TypedHandler<TargetedProbeMessage>)ReadTypedHandler<TargetedProbeMessage>(handler, bus);
                TypedSlot<TargetedProbeMessage> slot = typed._slots[TypedSlotIndex.TargetedHandleDefault];
                TargetedProbeMessage message = new TargetedProbeMessage();
                bus.TargetedBroadcast(ref transient, ref message);
                Assert.That(calls, Is.EqualTo(1), $"force={force}: a frozen callback must survive removal and in-flight trim.");
                Assert.That(slot.byContext.Count, Is.EqualTo(2), $"force={force}: in-flight cleanup must defer context removal.");
                long deregistrationTick = (long)MessageBusInspection.ReadField(bus, "_tickCounter");
                bus.Trim(force);
                Assert.That(
                    (long)MessageBusInspection.ReadField(bus, "_tickCounter"),
                    Is.EqualTo(deregistrationTick),
                    $"force={force}: trim must not advance the idle-age counter."
                );
                if (!force)
                {
                    Assert.That(slot.byContext.Count, Is.EqualTo(2), "A non-forced trim at touch age zero must retain the deferred context.");
                    Assert.That(slot.pendingContextCleanup, Does.Contain(transient), "The fresh context must remain scheduled after a same-tick idle trim.");
                    OtherProbeMessage tick = new OtherProbeMessage();
                    bus.UntargetedBroadcast(ref tick);
                    Assert.That(
                        (long)MessageBusInspection.ReadField(bus, "_tickCounter"),
                        Is.EqualTo(unchecked(deregistrationTick + 1)),
                        "An unrelated emission must advance the touch age without re-registering the handler."
                    );
                    bus.Trim(force: false);
                }
                Assert.That(slot.byContext.Count, Is.EqualTo(1), $"force={force}: deferred cleanup must remain scheduled after in-flight trim.");
                Action replacement = (handler.RegisterTargetedMessageHandler(transient, later, later, messageBus: bus)).AsAction();
                try
                {
                    removeLater();
                    bus.TargetedBroadcast(ref transient, ref message);
                    Assert.That(calls, Is.EqualTo(2), $"force={force}: a stale deregistration must not remove a replacement context leaf.");
                }
                finally
                {
                    replacement();
                }
            }
            finally
            {
                removeFirst?.Invoke();
                removeLater?.Invoke();
                keep();
                bus.Trim(force: true);
                handler.active = false;
            }
        }

        private sealed class ThrowingIntComparer : System.Collections.Generic.IEqualityComparer<int>
        {
            public bool Equals(int x, int y)
            {
                return x == y;
            }

            public int GetHashCode(int obj)
            {
                throw new InvalidOperationException("Injected owner insertion failure.");
            }
        }

        [Test]
        public void ForceSweepResetsDirtyEmptyTypedSlotsAndTrimsPools()
        {
            ManualClock clock = new ManualClock(10d);
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                object typedHandler = ReadTypedHandler<ProbeMessage>(handler, bus);
                Array slots = ReadArrayField(typedHandler, "_slots");
                int slotIndex = TypedSlotIndex.UntargetedHandleDefault;
                Assert.IsInstanceOf<TypedSlot<ProbeMessage>>(slots.GetValue(slotIndex));

                System.Collections.Generic.List<object> pooledList = DxPools.ObjectLists.Rent();
                DxPools.ObjectLists.Return(pooledList);
                Assert.Greater(DxPools.DescribeAll().ObjectLists.Cached, 0);

                clock.SetTo(12d);
                IMessageBus.TrimResult result = bus.Trim(force: true);

                Assert.IsNull(slots.GetValue(slotIndex));
                Assert.GreaterOrEqual(result.TypeSlotsEvicted, 1);
                Assert.Greater(result.PooledCollectionsEvicted, 0);
                Assert.AreEqual(0, DxPools.DescribeAll().ObjectLists.Cached);
                Assert.AreEqual(12d, ReadDoubleField(bus, "_lastSweepSeconds"));
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyTypes"));
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyTargets"));
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyHandlers"));
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void NonForceSweepRetainsFreshDirtyTypedSlotsUntilIdle()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 1);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                object typedHandler = ReadTypedHandler<ProbeMessage>(handler, bus);
                Array slots = ReadArrayField(typedHandler, "_slots");
                int slotIndex = TypedSlotIndex.UntargetedHandleDefault;

                IMessageBus.TrimResult freshResult = bus.Trim(force: false);

                Assert.IsInstanceOf<TypedSlot<ProbeMessage>>(slots.GetValue(slotIndex));
                Assert.AreEqual(0, freshResult.TypeSlotsEvicted);
                Assert.AreEqual(1, ReadCollectionCount(bus, "_dirtyTypes"));
                Assert.AreEqual(1, ReadCollectionCount(bus, "_dirtyHandlers"));

                OtherProbeMessage other = new OtherProbeMessage();
                bus.UntargetedBroadcast(ref other);
                bus.UntargetedBroadcast(ref other);
                IMessageBus.TrimResult idleResult = bus.Trim(force: false);

                Assert.IsNull(slots.GetValue(slotIndex));
                Assert.GreaterOrEqual(idleResult.TypeSlotsEvicted, 1);
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyTypes"));
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyHandlers"));
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void NoOpSweepKeepsDispatchPlansAndCachedRoutesValid()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 30, idleEvictionEnabled: false, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                int calls = 0;
                Action<ProbeMessage> callback = _ => calls++;
                _ = handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus);
                ProbeMessage message = new ProbeMessage();
                bus.UntargetedBroadcast(ref message);
                Assert.AreEqual(1, calls, "The warm emission must reach the registered handler.");

                object plan = ReadFirstPlan(bus, "_untargetedDispatchPlans");
                FieldInfo entriesField = plan.GetType().GetField("handleEntries", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Assert.IsNotNull(entriesField, "The untargeted plan must expose its borrowed entry-array field.");
                object cachedRoute = entriesField.GetValue(plan);
                Assert.IsNotNull(cachedRoute, "The warm emission must publish the borrowed route.");

                long versionBefore = ReadLongField(bus, "_dispatchPlanVersion");
                IMessageBus.TrimResult result = bus.Trim(force: false);

                Assert.AreEqual(0, result.TypeSlotsEvicted, "A sweep with no idle empty slot must evict no type slot.");
                Assert.AreEqual(0, result.TargetSlotsEvicted, "A sweep with no idle empty target must evict no target slot.");
                Assert.Greater(bus.OccupiedTypeSlots, 0, "The live registration must keep its type slot.");
                Assert.AreEqual(
                    versionBefore,
                    ReadLongField(bus, "_dispatchPlanVersion"),
                    "A sweep that evicts nothing must not invalidate dispatch plans: every type would otherwise re-plan after each idle tick."
                );
                Assert.AreSame(cachedRoute, entriesField.GetValue(plan), "A no-op sweep must keep the untargeted plan's cached route borrowed.");

                bus.UntargetedBroadcast(ref message);

                Assert.AreEqual(2, calls, "The plan must still dispatch after a no-op sweep.");
                Assert.AreSame(cachedRoute, entriesField.GetValue(plan), "The post-sweep emission must reuse the still-valid cached route.");
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void SweepThatEvictsStillInvalidatesDispatchPlans()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                ProbeMessage message = new ProbeMessage();
                bus.UntargetedBroadcast(ref message);

                object plan = ReadFirstPlan(bus, "_untargetedDispatchPlans");
                FieldInfo entriesField = plan.GetType().GetField("handleEntries", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Assert.IsNotNull(entriesField, "The untargeted plan must expose its borrowed entry-array field.");
                Assert.IsNotNull(entriesField.GetValue(plan), "The warm emission must publish the borrowed route.");

                deregistration();
                OtherProbeMessage other = new OtherProbeMessage();
                bus.UntargetedBroadcast(ref other);
                long versionImmediatelyBeforeSweep = ReadLongField(bus, "_dispatchPlanVersion");
                IMessageBus.TrimResult result = bus.Trim(force: false);

                Assert.GreaterOrEqual(result.TypeSlotsEvicted, 1, "The idle empty type slot must be reclaimed.");
                Assert.Greater(
                    ReadLongField(bus, "_dispatchPlanVersion"),
                    versionImmediatelyBeforeSweep,
                    "A sweep that evicted a type slot must invalidate dispatch plans so no plan retains the evicted sink."
                );
                Assert.IsNull(entriesField.GetValue(plan), "The evicting sweep must drop the stale borrowed route.");
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void TargetOnlyEvictionStillInvalidatesDispatchPlans()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                InstanceId liveTarget = new InstanceId(0x8601);
                InstanceId transientTarget = new InstanceId(0x8602);
                Action<TargetedProbeMessage> callback = _ => { };
                _ = handler.RegisterTargetedMessageHandler(liveTarget, callback, callback, priority: 17, messageBus: bus);
                Action removeTransient = (handler.RegisterTargetedMessageHandler(transientTarget, callback, callback, priority: 17, messageBus: bus)).AsAction();
                TargetedProbeMessage message = new TargetedProbeMessage();
                bus.TargetedBroadcast(ref liveTarget, ref message);
                bus.TargetedBroadcast(ref transientTarget, ref message);
                object plan = ReadFirstPlan(bus, "_targetedDispatchPlans");

                removeTransient();
                OtherProbeMessage other = new OtherProbeMessage();
                bus.UntargetedBroadcast(ref other);
                long versionImmediatelyBeforeSweep = ReadLongField(bus, "_dispatchPlanVersion");
                IMessageBus.TrimResult result = bus.Trim(force: false);

                Assert.GreaterOrEqual(result.TargetSlotsEvicted, 1, "The idle transient target must be reclaimed while the live target remains.");
                Assert.AreEqual(0, result.TypeSlotsEvicted, "The live target must keep the context map and type slot alive.");
                Assert.Greater(
                    ReadLongField(bus, "_dispatchPlanVersion"),
                    versionImmediatelyBeforeSweep,
                    "A target-only eviction must invalidate dispatch plans so no plan can keep the evicted target reachable."
                );

                bus.TargetedBroadcast(ref liveTarget, ref message);
                Assert.IsNotNull(plan, "The targeted plan must still exist for the live target.");
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void ForceSweepPreservesActiveTypedRegistration()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                int calls = 0;
                Action<ProbeMessage> callback = _ =>
                {
                    calls++;
                };
                _ = handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus);

                _ = bus.Trim(force: true);
                ProbeMessage message = new ProbeMessage();
                bus.UntargetedBroadcast(ref message);

                Assert.AreEqual(1, calls);
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void StaleDeregisterAfterEmptySweepDoesNotRemoveReRegisteredHandler()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                int staleCalls = 0;
                int currentCalls = 0;
                Action<ProbeMessage> original = _ => { };
                Action<ProbeMessage> stale = _ =>
                {
                    staleCalls++;
                };
                Action<ProbeMessage> current = _ =>
                {
                    currentCalls++;
                };

                Action staleDeregistration = (handler.RegisterUntargetedMessageHandler(original, stale, priority: 17, messageBus: bus)).AsAction();
                staleDeregistration();
                _ = bus.Trim(force: true);

                _ = handler.RegisterUntargetedMessageHandler(current, current, priority: 17, messageBus: bus);
                staleDeregistration();

                ProbeMessage message = new ProbeMessage();
                bus.UntargetedBroadcast(ref message);

                Assert.AreEqual(0, staleCalls);
                Assert.AreEqual(1, currentCalls);
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void TrimReclaimsBusSlotAfterDispatchThenDeregister()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                ProbeMessage message = new ProbeMessage();
                bus.UntargetedBroadcast(ref message);

                deregistration();

                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1, "Final deregistration must leave empty bus-side slots reachable for Trim.");

                IMessageBus.TrimResult result = bus.Trim(force: true);

                Assert.GreaterOrEqual(result.TypeSlotsEvicted, 1);
                Assert.AreEqual(0, bus.OccupiedTypeSlots);
                Assert.AreEqual(0, result.LiveTypeSlotsRemaining);
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void ForceTrimOnFreshBusDoesNotReportGlobalSlotEviction()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);

            IMessageBus.TrimResult result = bus.Trim(force: true);

            Assert.AreEqual(0, result.TypeSlotsEvicted);
            Assert.AreEqual(0, result.TargetSlotsEvicted);
            Assert.AreEqual(0, bus.OccupiedTypeSlots);
            Assert.AreEqual(0, bus.OccupiedTargetSlots);
        }

        [Test]
        public void StaleScalarDeregisterAfterSweepDoesNotLogOverDeregistration()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            Action<LogLevel, string> previousLog = MessagingDebug.LogFunction;
            bool previousEnabled = MessagingDebug.enabled;
            System.Collections.Generic.List<string> logs = new System.Collections.Generic.List<string>();
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                _ = bus.Trim(force: true);

                MessagingDebug.enabled = true;
                MessagingDebug.LogFunction = (_, message) => logs.Add(message);
                deregistration();

                Assert.AreEqual(0, logs.Count);
            }
            finally
            {
                MessagingDebug.enabled = previousEnabled;
                MessagingDebug.LogFunction = previousLog;
                handler.active = false;
            }
        }

        [Test]
        public void StaleContextDeregisterAfterSweepDoesNotLogOverDeregistration()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock(), idleEvictionTicks: 0);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            Action<LogLevel, string> previousLog = MessagingDebug.LogFunction;
            bool previousEnabled = MessagingDebug.enabled;
            System.Collections.Generic.List<string> logs = new System.Collections.Generic.List<string>();
            try
            {
                InstanceId context = new InstanceId(0x5044_4203);
                Action<TargetedProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterTargetedMessageHandler(context, callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                _ = bus.Trim(force: true);

                MessagingDebug.enabled = true;
                MessagingDebug.LogFunction = (_, message) => logs.Add(message);
                deregistration();

                Assert.AreEqual(0, logs.Count);
            }
            finally
            {
                MessagingDebug.enabled = previousEnabled;
                MessagingDebug.LogFunction = previousLog;
                handler.active = false;
            }
        }

        [Test]
        public void EmitTimeSweepReclaimsIdleDirtySlotsAndDropsBorrowedRoute()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 0, evictionTickIntervalSeconds: 0d, idleEvictionEnabled: true, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                ProbeMessage probe = new ProbeMessage();
                bus.UntargetedBroadcast(ref probe);

                FieldInfo plansField = typeof(MessageBus).GetField("_untargetedDispatchPlans", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(plansField, "MessageBus must retain its untargeted plan cache.");
                object plan = null;
                foreach (object candidate in (System.Collections.IEnumerable)plansField.GetValue(bus))
                {
                    plan = candidate;
                    break;
                }
                Assert.IsNotNull(plan, "The first untargeted emit must create a dispatch plan.");
                FieldInfo entriesField = plan.GetType().GetField("handleEntries", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Assert.IsNotNull(entriesField, "The untargeted plan must expose its borrowed entry-array field.");
                Assert.IsNotNull(entriesField.GetValue(plan), "The first untargeted emit must publish the borrowed route.");

                deregistration();
                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);

                OtherProbeMessage other = new OtherProbeMessage();
                EmitUntargetedSweepSampleWindow(bus, ref other);

                Assert.AreEqual(0, bus.OccupiedTypeSlots);
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyTypes"));
                Assert.AreEqual(0, ReadCollectionCount(bus, "_dirtyHandlers"));
                Assert.IsNull(entriesField.GetValue(plan), "The automatic emit-time sweep must drop the stale borrowed route.");
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void EmitTimeSweepWaitsForCadenceInterval()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 0, evictionTickIntervalSeconds: 10d, idleEvictionEnabled: true, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                OtherProbeMessage other = new OtherProbeMessage();

                clock.SetTo(9d);
                EmitUntargetedSweepSampleWindow(bus, ref other);

                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);

                clock.SetTo(10d);
                EmitUntargetedSweepSampleWindow(bus, ref other);

                Assert.AreEqual(0, bus.OccupiedTypeSlots);
                Assert.AreEqual(10d, ReadDoubleField(bus, "_lastSweepSeconds"));
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void EmitTimeSweepPreservesActiveRegistration()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(
                new ManualClock(),
                idleEvictionTicks: 0,
                evictionTickIntervalSeconds: 0d,
                idleEvictionEnabled: true,
                trimApiEnabled: true
            );
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                int calls = 0;
                Action<ProbeMessage> callback = _ =>
                {
                    calls++;
                };
                _ = handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus);

                ProbeMessage message = new ProbeMessage();
                EmitUntargetedSweepSampleWindow(bus, ref message);

                Assert.AreEqual(SweepSampleWindowEmits, calls);
                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void DisabledIdleEvictionPreventsEmitTimeSweep()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(
                new ManualClock(),
                idleEvictionTicks: 0,
                evictionTickIntervalSeconds: 0d,
                idleEvictionEnabled: false,
                trimApiEnabled: true
            );
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();

                OtherProbeMessage other = new OtherProbeMessage();
                EmitUntargetedSweepSampleWindow(bus, ref other);

                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);
                Assert.AreEqual(1, ReadCollectionCount(bus, "_dirtyTypes"));
                Assert.AreEqual(1, ReadCollectionCount(bus, "_dirtyHandlers"));
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void TrimReturnsDefaultAndLeavesStateWhenTrimApiIsDisabled()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(
                new ManualClock(),
                idleEvictionTicks: 0,
                evictionTickIntervalSeconds: 0d,
                idleEvictionEnabled: true,
                trimApiEnabled: false
            );
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();
                System.Collections.Generic.List<object> pooledList = DxPools.ObjectLists.Rent();
                DxPools.ObjectLists.Return(pooledList);
                int cachedBefore = DxPools.DescribeAll().ObjectLists.Cached;

                IMessageBus.TrimResult result = bus.Trim(force: true);

                Assert.AreEqual(0, result.TypeSlotsEvicted);
                Assert.AreEqual(0, result.TargetSlotsEvicted);
                Assert.AreEqual(0, result.PooledCollectionsEvicted);
                Assert.AreEqual(0, result.LiveTypeSlotsRemaining);
                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);
                Assert.AreEqual(cachedBefore, DxPools.DescribeAll().ObjectLists.Cached);
            }
            finally
            {
                handler.active = false;
            }
        }

        [Test]
        public void LifoCollectionPoolIgnoresDuplicateReturns()
        {
            CollectionPool<System.Collections.Generic.List<object>> pool = new CollectionPool<System.Collections.Generic.List<object>>(
                maxRetained: 2,
                useLru: false,
                factory: () => new System.Collections.Generic.List<object>(),
                onRecycled: list => list.Clear()
            );
            System.Collections.Generic.List<object> item = new System.Collections.Generic.List<object>();

            pool.Return(item);
            pool.Return(item);

            Assert.AreEqual(1, pool.Count);
            Assert.AreSame(item, pool.Rent());
            Assert.AreNotSame(item, pool.Rent());
        }

        [Test]
        public void RentAndAddReturnsValueWhenOwnerInsertionThrows()
        {
            CollectionPool<System.Collections.Generic.List<object>> pool = new CollectionPool<System.Collections.Generic.List<object>>(
                maxRetained: 1,
                useLru: true,
                factory: () => new System.Collections.Generic.List<object>(),
                onRecycled: list => list.Clear()
            );
            System.Collections.Generic.List<object> expected = new System.Collections.Generic.List<object>();
            pool.Return(expected);
            System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<object>> owner = new System.Collections.Generic.Dictionary<
                int,
                System.Collections.Generic.List<object>
            >(new ThrowingIntComparer());

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => pool.RentAndAdd(owner, 17));

            Assert.AreEqual("Injected owner insertion failure.", exception.Message);
            Assert.AreEqual(0, owner.Count);
            Assert.AreEqual(1, pool.Count);
            Assert.AreSame(expected, pool.Rent());
        }

        [Test]
        public void EmitTimeSweepRunsForTargetedAndBroadcastTypedEntryPoints()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 0, evictionTickIntervalSeconds: 0d, idleEvictionEnabled: true, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                InstanceId context = new InstanceId(0x5044_4202);
                Action<TargetedProbeMessage> targetedCallback = _ => { };
                Action<BroadcastProbeMessage> broadcastCallback = _ => { };
                Action deregisterTargeted = (handler.RegisterTargetedMessageHandler(context, targetedCallback, targetedCallback, priority: 17, messageBus: bus)).AsAction();
                Action deregisterBroadcast = (
                    handler.RegisterSourcedBroadcastMessageHandler(context, broadcastCallback, broadcastCallback, priority: 17, messageBus: bus)
                ).AsAction();
                deregisterTargeted();
                deregisterBroadcast();
                Assert.GreaterOrEqual(bus.OccupiedTargetSlots, 2);

                TargetedProbeMessage targeted = new TargetedProbeMessage();
                EmitTargetedSweepSampleWindow(bus, ref context, ref targeted);

                Assert.LessOrEqual(bus.OccupiedTargetSlots, 1);

                BroadcastProbeMessage broadcast = new BroadcastProbeMessage();
                EmitSourcedSweepSampleWindow(bus, ref context, ref broadcast);

                Assert.AreEqual(0, bus.OccupiedTargetSlots);
            }
            finally
            {
                handler.active = false;
            }
        }

#if UNITY_2021_3_OR_NEWER
        [Test]
        public void RuntimeSettingsHotReloadUpdatesSweepGatesAndPoolCaps()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock);
            DxMessagingRuntimeSettings settings = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            try
            {
                System.Collections.Generic.List<object> pooledList = DxPools.ObjectLists.Rent();
                DxPools.ObjectLists.Return(pooledList);
                Assert.Greater(DxPools.DescribeAll().ObjectLists.Cached, 0);

                settings._idleEvictionSeconds = 7f;
                settings._evictionTickIntervalSeconds = 3f;
                settings._evictionEnabled = false;
                settings._enableTrimApi = false;
                settings._bufferMaxDistinctEntries = 0;
                settings._bufferUseLruEviction = false;

                DxMessagingRuntimeSettings.RaiseSettingsChanged(settings);

                Assert.AreEqual(7L, ReadLongField(bus, "_idleEvictionTicks"));
                Assert.AreEqual(3d, ReadDoubleField(bus, "_evictionTickIntervalSeconds"));
                Assert.IsFalse(ReadBoolField(bus, "_idleEvictionEnabled"));
                Assert.IsFalse(ReadBoolField(bus, "_trimApiEnabled"));
                Assert.AreEqual(0, DxPools.ObjectLists.MaxRetained);
                Assert.IsFalse(DxPools.ObjectLists.UseLru);
                Assert.AreEqual(0, DxPools.DescribeAll().ObjectLists.Cached);

                RuntimeSettingsFixture.Reset();
                using (RuntimeSettingsFixture.Override(settings))
                {
                    // Entering and disposing the scope is the behavior under test.
                }

                Assert.AreEqual(30L, ReadLongField(bus, "_idleEvictionTicks"));
                Assert.AreEqual(5d, ReadDoubleField(bus, "_evictionTickIntervalSeconds"));
                Assert.IsTrue(ReadBoolField(bus, "_idleEvictionEnabled"));
                Assert.IsTrue(ReadBoolField(bus, "_trimApiEnabled"));
                Assert.AreEqual(DxMessagingRuntimeSettings.DefaultBufferMaxDistinctEntries, DxPools.ObjectLists.MaxRetained);
                Assert.IsTrue(DxPools.ObjectLists.UseLru);
            }
            finally
            {
                RuntimeSettingsFixture.Reset();
                DxMessagingRuntimeSettings.RaiseSettingsChanged(DxMessagingRuntimeSettingsProvider.Current);
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        // Domain-reload-off play transitions must not detach the live bus registry.
        [Test]
        public void DomainReloadResetKeepsLiveBusesRegisteredForSettingsAndIdleSweeps()
        {
            MessageBus bus = MessageBus.CreateForInternalUse(new ManualClock());
            DxMessagingRuntimeSettings settings = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            FieldInfo settingsChanged = typeof(DxMessagingRuntimeSettings).GetField("SettingsChanged", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(settingsChanged, "DxMessagingRuntimeSettings must retain its public settings event.");
            object savedPublicSubscribers = settingsChanged.GetValue(null);
            try
            {
                settings._idleEvictionSeconds = 11f;
                settings._evictionTickIntervalSeconds = 2.5f;
                settings._evictionEnabled = false;
                settings._bufferMaxDistinctEntries = 128;
                settings._bufferUseLruEviction = false;

                MethodInfo reset = typeof(MessageBus).GetMethod("ResetIdleSweepRegistry", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.IsNotNull(reset, "MessageBus must retain the subsystem-registration reset hook.");
                reset.Invoke(null, null);
                MethodInfo clearSubscribers = typeof(DxMessagingRuntimeSettings).GetMethod("ClearSubscribersOnLoad", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.IsNotNull(clearSubscribers, "DxMessagingRuntimeSettings must retain its subsystem-registration subscriber reset.");
                clearSubscribers.Invoke(null, null);

                bool busRegistered = false;
                foreach (object entry in (System.Collections.IEnumerable)MessageBusInspection.ReadField(typeof(MessageBus), "IdleSweepBuses"))
                {
                    if (((WeakReference<MessageBus>)entry).TryGetTarget(out MessageBus liveBus) && ReferenceEquals(liveBus, bus))
                    {
                        busRegistered = true;
                        break;
                    }
                }
                Assert.IsTrue(busRegistered, "The bus created before the domain-reload-off play transition must stay registered for PlayerLoop sweeps.");

                DxMessagingRuntimeSettings.RaiseSettingsChanged(settings);

                Assert.AreEqual(11L, ReadLongField(bus, "_idleEvictionTicks"), "The pre-existing bus must receive settings changes after the subsystem reset.");
                Assert.AreEqual(2.5d, ReadDoubleField(bus, "_evictionTickIntervalSeconds"));
                Assert.IsFalse(ReadBoolField(bus, "_idleEvictionEnabled"));
                Assert.AreEqual(128, DxPools.ObjectLists.MaxRetained);
                Assert.IsFalse(DxPools.ObjectLists.UseLru);
            }
            finally
            {
                try
                {
                    RuntimeSettingsFixture.Reset();
                    DxMessagingRuntimeSettings.RaiseSettingsChanged(DxMessagingRuntimeSettingsProvider.Current);
                }
                finally
                {
                    settingsChanged.SetValue(null, savedPublicSubscribers);
                    UnityEngine.Object.DestroyImmediate(settings);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FixtureSettingsScopesRestoreNearestActiveSettings(bool disposeOuterFirst)
        {
            DxMessagingRuntimeSettings original = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings outer = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings inner = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            IDisposable outerToken = null;
            IDisposable innerToken = null;
            try
            {
                originalToken = RuntimeSettingsFixture.Override(original);
                outerToken = RuntimeSettingsFixture.Override(outer);
                innerToken = RuntimeSettingsFixture.Override(inner);

                IDisposable first = disposeOuterFirst ? outerToken : innerToken;
                IDisposable second = disposeOuterFirst ? innerToken : outerToken;
                DxMessagingRuntimeSettings expectedAfterFirst = disposeOuterFirst ? inner : outer;

                first.Dispose();
                Assert.AreSame(
                    expectedAfterFirst,
                    DxMessagingRuntimeSettingsProvider.Current,
                    "Disposing either nested override first must leave the nearest active override current."
                );

                second.Dispose();
                Assert.AreSame(original, DxMessagingRuntimeSettingsProvider.Current, "Ending every nested override must restore the original settings.");
            }
            finally
            {
                innerToken?.Dispose();
                outerToken?.Dispose();
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                DxMessagingRuntimeSettings.RaiseSettingsChanged(DxMessagingRuntimeSettingsProvider.Current);
                UnityEngine.Object.DestroyImmediate(inner);
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(original);
            }
        }

        [Test]
        public void NestedFixtureSettingsScopesUseTokenIdentityForSameSettingsInstance()
        {
            DxMessagingRuntimeSettings original = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings shared = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            IDisposable outerToken = null;
            IDisposable innerToken = null;
            try
            {
                originalToken = RuntimeSettingsFixture.Override(original);
                outerToken = RuntimeSettingsFixture.Override(shared);
                innerToken = RuntimeSettingsFixture.Override(shared);

                outerToken.Dispose();
                Assert.AreSame(
                    shared,
                    DxMessagingRuntimeSettingsProvider.Current,
                    "Disposing the outer token must not end an inner override that installed the same settings reference."
                );

                innerToken.Dispose();
                Assert.AreSame(original, DxMessagingRuntimeSettingsProvider.Current, "Ending both same-reference overrides must restore the original settings.");
            }
            finally
            {
                innerToken?.Dispose();
                outerToken?.Dispose();
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                UnityEngine.Object.DestroyImmediate(shared);
                UnityEngine.Object.DestroyImmediate(original);
            }
        }

        [Test]
        public void DisposedMiddleFixtureSettingsScopeIsSkippedDuringUnwind()
        {
            DxMessagingRuntimeSettings original = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings outer = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings middle = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings inner = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            IDisposable outerToken = null;
            IDisposable middleToken = null;
            IDisposable innerToken = null;
            try
            {
                originalToken = RuntimeSettingsFixture.Override(original);
                outerToken = RuntimeSettingsFixture.Override(outer);
                middleToken = RuntimeSettingsFixture.Override(middle);
                innerToken = RuntimeSettingsFixture.Override(inner);

                middleToken.Dispose();
                Assert.AreSame(inner, DxMessagingRuntimeSettingsProvider.Current, "Disposing a middle override must leave the newest override current.");

                innerToken.Dispose();
                Assert.AreSame(outer, DxMessagingRuntimeSettingsProvider.Current, "The newest override must restore the nearest active ancestor.");

                outerToken.Dispose();
                Assert.AreSame(original, DxMessagingRuntimeSettingsProvider.Current, "Unwinding the remaining override must restore the original settings.");
            }
            finally
            {
                innerToken?.Dispose();
                middleToken?.Dispose();
                outerToken?.Dispose();
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                UnityEngine.Object.DestroyImmediate(inner);
                UnityEngine.Object.DestroyImmediate(middle);
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(original);
            }
        }

        [Test]
        public void StaticResetDetachesOlderFixtureSettingsScopes()
        {
            DxMessagingRuntimeSettings staleOuter = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings staleInner = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings replacementBase = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings replacement = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable staleOuterToken = null;
            IDisposable staleInnerToken = null;
            IDisposable replacementBaseToken = null;
            IDisposable replacementToken = null;
            try
            {
                staleOuterToken = RuntimeSettingsFixture.Override(staleOuter);
                staleInnerToken = RuntimeSettingsFixture.Override(staleInner);

                DxMessagingStaticState.Reset();
                replacementBaseToken = RuntimeSettingsFixture.Override(replacementBase);
                replacementToken = RuntimeSettingsFixture.Override(replacement);

                staleInnerToken.Dispose();
                staleOuterToken.Dispose();
                Assert.AreSame(replacement, DxMessagingRuntimeSettingsProvider.Current, "Tokens invalidated by a static reset must not overwrite a newer override.");

                replacementToken.Dispose();
                Assert.AreSame(replacementBase, DxMessagingRuntimeSettingsProvider.Current, "A post-reset override must restore only its post-reset baseline.");
            }
            finally
            {
                replacementToken?.Dispose();
                replacementBaseToken?.Dispose();
                staleInnerToken?.Dispose();
                staleOuterToken?.Dispose();
                DxMessagingStaticState.Reset();
                UnityEngine.Object.DestroyImmediate(replacement);
                UnityEngine.Object.DestroyImmediate(replacementBase);
                UnityEngine.Object.DestroyImmediate(staleInner);
                UnityEngine.Object.DestroyImmediate(staleOuter);
            }
        }

        [Test]
        public void FixtureSettingsDisposalRaisesOnlyFinalRestoreEvent()
        {
            DxMessagingRuntimeSettings original = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings outer = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings inner = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            IDisposable outerToken = null;
            IDisposable innerToken = null;
            int restoreEvents = 0;
            DxMessagingRuntimeSettings restored = null;
            Action<DxMessagingRuntimeSettings> captureRestore = settings =>
            {
                restoreEvents++;
                restored = settings;
            };
            try
            {
                originalToken = RuntimeSettingsFixture.Override(original);
                outerToken = RuntimeSettingsFixture.Override(outer);
                innerToken = RuntimeSettingsFixture.Override(inner);
                DxMessagingRuntimeSettings.SettingsChanged += captureRestore;

                outerToken.Dispose();
                Assert.AreEqual(0, restoreEvents, "Ending a covered override must not publish a transient settings restore.");

                innerToken.Dispose();
                Assert.AreEqual(1, restoreEvents, "Ending the newest override must publish exactly one restore event.");
                Assert.AreSame(original, restored, "The restore event must publish the nearest active settings.");

                innerToken.Dispose();
                outerToken.Dispose();
                Assert.AreEqual(1, restoreEvents, "Repeated disposal must not publish additional settings events.");
            }
            finally
            {
                DxMessagingRuntimeSettings.SettingsChanged -= captureRestore;
                innerToken?.Dispose();
                outerToken?.Dispose();
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                UnityEngine.Object.DestroyImmediate(inner);
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(original);
            }
        }

        [Test]
        public void FixtureSettingsDisposalCarriesGlobalBufferSnapshotForward()
        {
            int entryBufferSize = IMessageBus.GlobalMessageBufferSize;
            DxMessagingRuntimeSettings originalFallback = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings outer = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            DxMessagingRuntimeSettings inner = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            IDisposable outerToken = null;
            IDisposable innerToken = null;
            try
            {
                originalFallback.MarkAsFallbackInstance();
                originalToken = RuntimeSettingsFixture.Override(originalFallback);
                IMessageBus.GlobalMessageBufferSize = 23;
                outerToken = RuntimeSettingsFixture.Override(outer);
                innerToken = RuntimeSettingsFixture.Override(inner);

                outerToken.Dispose();
                innerToken.Dispose();

                Assert.AreSame(originalFallback, DxMessagingRuntimeSettingsProvider.Current, "Out-of-order unwind must restore the original fallback settings.");
                Assert.AreEqual(23, IMessageBus.GlobalMessageBufferSize, "Out-of-order unwind must preserve the fallback's global buffer snapshot.");
            }
            finally
            {
                innerToken?.Dispose();
                outerToken?.Dispose();
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                IMessageBus.GlobalMessageBufferSize = entryBufferSize;
                UnityEngine.Object.DestroyImmediate(inner);
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(originalFallback);
            }
        }

        [Test]
        public void NullFixtureSettingsLeavesCurrentSettingsUnchanged()
        {
            DxMessagingRuntimeSettings original = ScriptableObject.CreateInstance<DxMessagingRuntimeSettings>();
            IDisposable originalToken = null;
            try
            {
                originalToken = RuntimeSettingsFixture.Override(original);

                Assert.Throws<ArgumentNullException>(() => RuntimeSettingsFixture.Override(null), "A null override must be rejected.");
                Assert.AreSame(original, DxMessagingRuntimeSettingsProvider.Current, "Rejecting a null override must leave the current settings unchanged.");
            }
            finally
            {
                originalToken?.Dispose();
                RuntimeSettingsFixture.Reset();
                UnityEngine.Object.DestroyImmediate(original);
            }
        }

        [Test]
        public void PlayerLoopHookInstallsOnceUnderUpdate()
        {
            PlayerLoopSystem root = new PlayerLoopSystem { type = typeof(EvictionSweepContractTests), subSystemList = new[] { new PlayerLoopSystem { type = typeof(Update) } } };

            bool firstInstall = EvictionPlayerLoopHook.InstallInto(ref root);
            bool secondInstall = EvictionPlayerLoopHook.InstallInto(ref root);

            Assert.IsTrue(firstInstall);
            Assert.IsFalse(secondInstall);
            Assert.IsTrue(EvictionPlayerLoopHook.ContainsHook(root));
            Assert.AreEqual(1, CountPlayerLoopHook(root));
        }

        [Test]
        public void PlayerLoopSweepAgesIdleCandidatesWithoutEmit()
        {
            ManualClock clock = new ManualClock();
            MessageBus bus = MessageBus.CreateForInternalUse(clock, idleEvictionTicks: 0, evictionTickIntervalSeconds: 0d, idleEvictionEnabled: true, trimApiEnabled: true);
            MessageHandler handler = new MessageHandler(HandlerOwner, bus) { active = true };
            try
            {
                Action<ProbeMessage> callback = _ => { };
                Action deregistration = (handler.RegisterUntargetedMessageHandler(callback, callback, priority: 17, messageBus: bus)).AsAction();
                deregistration();

                Assert.GreaterOrEqual(bus.OccupiedTypeSlots, 1);

                MessageBus.SweepIdleBusesFromPlayerLoop();

                Assert.AreEqual(0, bus.OccupiedTypeSlots);
            }
            finally
            {
                handler.active = false;
            }
        }
#endif

        private static object ReadTypedHandler<TMessage>(MessageHandler handler, IMessageBus bus)
            where TMessage : IMessage
        {
            Assert.IsTrue(handler._handlersByTypeByMessageBus.ContainsKey(bus.RegisteredGlobalSequentialIndex), "The handler must retain a cache for the registered bus.");
            bool exists = handler._handlersByTypeByMessageBus[bus.RegisteredGlobalSequentialIndex].TryGetValue<TMessage>(out object typedHandler);
            Assert.IsTrue(exists, "Typed handler for " + typeof(TMessage).Name + " must exist.");
            Assert.IsNotNull(typedHandler);
            return typedHandler;
        }

        private static void EmitUntargetedSweepSampleWindow<TMessage>(MessageBus bus, ref TMessage message)
            where TMessage : IUntargetedMessage
        {
            for (int i = 0; i < SweepSampleWindowEmits; i++)
            {
                bus.UntargetedBroadcast(ref message);
            }
        }

        private static void EmitTargetedSweepSampleWindow<TMessage>(MessageBus bus, ref InstanceId target, ref TMessage message)
            where TMessage : ITargetedMessage
        {
            for (int i = 0; i < SweepSampleWindowEmits; i++)
            {
                bus.TargetedBroadcast(ref target, ref message);
            }
        }

        private static void EmitSourcedSweepSampleWindow<TMessage>(MessageBus bus, ref InstanceId source, ref TMessage message)
            where TMessage : IBroadcastMessage
        {
            for (int i = 0; i < SweepSampleWindowEmits; i++)
            {
                bus.SourcedBroadcast(ref source, ref message);
            }
        }

        private const int SweepSampleWindowEmits = MessageBus.SweepGateSampleSize + 1;

        private static Array ReadArrayField(object owner, string name)
        {
            FieldInfo field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(field, owner.GetType().Name + " must declare field '" + name + "'.");
            object value = field.GetValue(owner);
            Assert.IsNotNull(value, owner.GetType().Name + "." + name + " must be non-null.");
            return (Array)value;
        }

        private static object ReadFirstPlan(MessageBus bus, string fieldName)
        {
            FieldInfo plansField = typeof(MessageBus).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(plansField, "MessageBus must declare plan cache '" + fieldName + "'.");
            object plans = plansField.GetValue(bus);
            Assert.IsNotNull(plans, "MessageBus." + fieldName + " must be non-null.");
            foreach (object plan in (System.Collections.IEnumerable)plans)
            {
                Assert.IsNotNull(plan, "The plan cache must not contain null entries.");
                return plan;
            }

            Assert.Fail("The warm emission must create at least one plan in " + fieldName + ".");
            return null;
        }

        private static double ReadDoubleField(MessageBus bus, string name)
        {
            FieldInfo field = typeof(MessageBus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "MessageBus must declare field '" + name + "'.");
            return (double)field.GetValue(bus);
        }

        private static long ReadLongField(MessageBus bus, string name)
        {
            FieldInfo field = typeof(MessageBus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "MessageBus must declare field '" + name + "'.");
            return (long)field.GetValue(bus);
        }

        private static bool ReadBoolField(MessageBus bus, string name)
        {
            FieldInfo field = typeof(MessageBus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "MessageBus must declare field '" + name + "'.");
            return (bool)field.GetValue(bus);
        }

        private static int ReadCollectionCount(MessageBus bus, string name)
        {
            FieldInfo field = typeof(MessageBus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "MessageBus must declare field '" + name + "'.");
            object value = field.GetValue(bus);
            PropertyInfo count = value.GetType().GetProperty("Count");
            Assert.IsNotNull(count, name + " must expose Count.");
            return (int)count.GetValue(value);
        }

#if UNITY_2021_3_OR_NEWER
        private static int CountPlayerLoopHook(PlayerLoopSystem system)
        {
            int count = system.type == typeof(EvictionPlayerLoopHook) ? 1 : 0;
            PlayerLoopSystem[] subsystems = system.subSystemList;
            if (subsystems == null)
            {
                return count;
            }

            for (int i = 0; i < subsystems.Length; ++i)
            {
                count += CountPlayerLoopHook(subsystems[i]);
            }

            return count;
        }
#endif

        private sealed class ManualClock : IDxMessagingClock
        {
            private double _now;

            public ManualClock(double nowSeconds = 0d)
            {
                _now = nowSeconds;
            }

            public double NowSeconds => _now;

            public void SetTo(double nowSeconds)
            {
                _now = nowSeconds;
            }
        }
    }
}
