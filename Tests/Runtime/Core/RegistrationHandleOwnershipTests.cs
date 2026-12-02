namespace DxMessaging.Tests.Runtime.Core
{
    using System;
    using System.Reflection;
    using System.Runtime.InteropServices;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Tests.Runtime.Scripts.Messages;
    using NUnit.Framework;
    using BusType = DxMessaging.Core.MessageBus.MessageBus;
#if !UNITY_2021_3_OR_NEWER
    using Assert = NUnit.Framework.Legacy.ClassicAssert;
#endif

    /// <summary>
    /// Handle-ownership coverage for the #502 RED set. Registration handles are opaque values
    /// that can be copied, passed to another token, retained after their slot is recycled, and
    /// created across the signed identity wrap. These tests pin that only the owning token and
    /// the still-live identity can remove a registration, and that a failed or stale attempt
    /// leaves the live registration dispatching.
    /// </summary>
    [TestFixture]
#if !UNITY_2021_3_OR_NEWER
    /*
        Unity's precompiled NUnit does not expose NonParallelizableAttribute. Unity runs
        EditMode and PlayMode tests sequentially, so the forced-wrap fixture is safe there;
        the portable lane uses the attribute to keep the static-counter window exclusive.
    */
    [NonParallelizable]
#endif
    public sealed class RegistrationHandleOwnershipTests
    {
        private const int OwnerOne = 0x5020_4001;
        private const int OwnerTwo = 0x5020_4002;

        [Test]
        public void ForeignTokenHandleCannotRemoveAnotherTokensRegistration()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(ForeignTokenHandleCannotRemoveAnotherTokensRegistration));
            MessageHandler firstHandler = new(new InstanceId(OwnerOne), bus) { active = true };
            MessageHandler secondHandler = new(new InstanceId(OwnerTwo), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;

            using MessageRegistrationToken firstToken = MessageRegistrationToken.Create(firstHandler, bus);
            firstToken.DiagnosticMode = false;
            firstToken.Enable();
            MessageRegistrationHandle firstHandle = firstToken.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls);
            using MessageRegistrationToken secondToken = MessageRegistrationToken.Create(secondHandler, bus);
            secondToken.DiagnosticMode = false;
            secondToken.Enable();
            _ = secondToken.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls);

            secondToken.RemoveRegistration(firstHandle);
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls, "A foreign token must not remove the owning token's registration.");
            Assert.AreEqual(1, secondCalls);

            firstToken.RemoveRegistration(firstHandle);
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls, "The owner removes its own registration.");
            Assert.AreEqual(2, secondCalls);
        }

        [Test]
        public void DoubleRemoveIsIdempotentAndLeavesLaterRegistrationsLive()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(DoubleRemoveIsIdempotentAndLeavesLaterRegistrationsLive));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle first = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls, priority: 1);
            MessageRegistrationHandle second = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls, priority: 2);

            token.RemoveRegistration(first);
            token.RemoveRegistration(first);
            Broadcast(bus);
            Assert.AreEqual(0, firstCalls, "The removed registration stays removed after a repeated handle.");
            Assert.AreEqual(1, secondCalls, "A repeated removal must not consume the later registration.");
            Assert.AreEqual(1, bus.RegisteredUntargeted);

            token.RemoveRegistration(second);
            Broadcast(bus);
            Assert.AreEqual(0, firstCalls);
            Assert.AreEqual(1, secondCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void StaleHandleAfterUnregisterAllDoesNotRemoveReusedSlot()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(StaleHandleAfterUnregisterAllDoesNotRemoveReusedSlot));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int oldCalls = 0;
            int newCalls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle oldHandle = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++oldCalls);
            token.UnregisterAll();
            MessageRegistrationHandle newHandle = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++newCalls);
            token.Enable();

            Assert.AreEqual(oldHandle.Slot, newHandle.Slot, "The regression requires the recycled arena slot.");
            Assert.AreNotEqual(oldHandle, newHandle, "A recycled slot must receive a new opaque identity.");
            token.RemoveRegistration(oldHandle);
            Broadcast(bus);
            Assert.AreEqual(0, oldCalls);
            Assert.AreEqual(1, newCalls, "A stale handle must not remove the live replacement in its old slot.");
            Assert.AreEqual(1, bus.RegisteredUntargeted);

            token.RemoveRegistration(newHandle);
            Broadcast(bus);
            Assert.AreEqual(0, oldCalls);
            Assert.AreEqual(1, newCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void CopiedHandleValueRemovesTheRegistrationExactlyOnce()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(CopiedHandleValueRemovesTheRegistrationExactlyOnce));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int calls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle handle = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++calls);
            MessageRegistrationHandle copy = handle;

            Assert.AreEqual(handle, copy);
            token.RemoveRegistration(copy);
            token.RemoveRegistration(handle);
            Broadcast(bus);
            Assert.AreEqual(0, calls);
            Assert.AreEqual(0, bus.RegisteredUntargeted, "Copies share one identity and remove one registration.");
        }

        [Test]
        public void RegistrationGroupRejectsForeignHandleWithoutRemovingIt()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(RegistrationGroupRejectsForeignHandleWithoutRemovingIt));
            MessageHandler firstHandler = new(new InstanceId(OwnerOne), bus) { active = true };
            MessageHandler secondHandler = new(new InstanceId(OwnerTwo), bus) { active = true };
            int foreignCalls = 0;

            using MessageRegistrationToken firstToken = MessageRegistrationToken.Create(firstHandler, bus);
            firstToken.DiagnosticMode = false;
            firstToken.Enable();
            using MessageRegistrationToken secondToken = MessageRegistrationToken.Create(secondHandler, bus);
            secondToken.DiagnosticMode = false;
            secondToken.Enable();
            MessageRegistrationHandle foreign = secondToken.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++foreignCalls);
            using MessageRegistrationGroup group = firstToken.CreateGroup();

            Assert.Throws<ArgumentException>(() => group.Add(foreign), "A group only enrolls handles from its own token.");
            Assert.AreEqual(0, group.Count);
            Broadcast(bus);
            Assert.AreEqual(1, foreignCalls, "Rejected foreign enrollment must leave the registration live.");

            group.Dispose();
            Broadcast(bus);
            Assert.AreEqual(2, foreignCalls, "Disposing a group with no members must not touch a foreign registration.");
        }

        [Test]
        public void ForcedIdentityWrapKeepsHandlesDistinctAndRemovable()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(ForcedIdentityWrapKeepsHandlesDistinctAndRemovable));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int lastCalls = 0;
            int wrappedCalls = 0;
            FieldInfo counter = typeof(MessageRegistrationHandle).GetField("StaticIdCount", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(counter);
            long original = (long)counter.GetValue(null);
            try
            {
                counter.SetValue(null, long.MaxValue - 1);
                using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
                token.DiagnosticMode = false;
                token.Enable();
                MessageRegistrationHandle last = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++lastCalls, priority: 1);
                MessageRegistrationHandle wrapped = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++wrappedCalls, priority: 2);

                Assert.AreEqual(long.MaxValue, last.Id, "The first handle must reach the signed identity boundary.");
                Assert.Less(wrapped.Id, 0, "The second handle must cross into the negative identity half.");
                Assert.AreNotEqual(last, wrapped, "The signed identity wrap must still allocate distinct handles.");
                token.RemoveRegistration(wrapped);
                Broadcast(bus);
                Assert.AreEqual(1, lastCalls, "The pre-wrap registration remains live after removing the wrapped identity.");
                Assert.AreEqual(0, wrappedCalls, "The wrapped handle removes its own registration.");
                token.RemoveRegistration(last);
                Broadcast(bus);
                Assert.AreEqual(1, lastCalls);
                Assert.AreEqual(0, wrappedCalls);
                Assert.AreEqual(0, bus.RegisteredUntargeted);
            }
            finally
            {
                counter.SetValue(null, original);
            }
        }

        [Test]
        public void OutOfOrderStagedRemovalsReplayOnlyTheRemainingRegistrations()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(OutOfOrderStagedRemovalsReplayOnlyTheRemainingRegistrations));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;
            int thirdCalls = 0;
            int fourthCalls = 0;
            int replacementCalls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            MessageRegistrationHandle first = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls, priority: 1);
            MessageRegistrationHandle second = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls, priority: 2);
            MessageRegistrationHandle third = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++thirdCalls, priority: 3);
            MessageRegistrationHandle fourth = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++fourthCalls, priority: 4);
            Assert.AreEqual(0, bus.RegisteredUntargeted, "Staged registrations must not reach the bus before Enable.");

            token.RemoveRegistration(third);
            token.RemoveRegistration(first);
            token.RemoveRegistration(fourth);
            MessageRegistrationHandle replacement = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++replacementCalls, priority: 5);
            Assert.AreNotEqual(first, replacement);
            Assert.AreNotEqual(third, replacement);
            Assert.AreNotEqual(fourth, replacement);

            token.Enable();
            Assert.AreEqual(2, bus.RegisteredUntargeted, "Only the middle registration and its replacement remain staged.");
            Broadcast(bus);
            Assert.AreEqual(0, firstCalls);
            Assert.AreEqual(1, secondCalls, "The untouched middle registration replays.");
            Assert.AreEqual(0, thirdCalls);
            Assert.AreEqual(0, fourthCalls);
            Assert.AreEqual(1, replacementCalls, "A registration added after out-of-order removals replays.");

            token.RemoveRegistration(second);
            Broadcast(bus);
            Assert.AreEqual(1, secondCalls, "A removed middle registration stops dispatching.");
            Assert.AreEqual(2, replacementCalls, "Removing the remaining middle registration leaves the replacement live.");

            token.RemoveRegistration(replacement);
            Broadcast(bus);
            Assert.AreEqual(2, replacementCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void OutOfOrderActiveRemovalsRejectStaleReplayOfReusedSlots()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(OutOfOrderActiveRemovalsRejectStaleReplayOfReusedSlots));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;
            int thirdCalls = 0;
            int fourthCalls = 0;
            int replacementCalls = 0;
            int middleReplacementCalls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle first = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls, priority: 1);
            MessageRegistrationHandle second = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls, priority: 2);
            MessageRegistrationHandle third = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++thirdCalls, priority: 3);
            MessageRegistrationHandle fourth = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++fourthCalls, priority: 4);

            token.RemoveRegistration(second);
            token.RemoveRegistration(fourth);
            MessageRegistrationHandle replacement = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++replacementCalls, priority: 5);
            MessageRegistrationHandle middleReplacement = token.RegisterUntargeted<SimpleUntargetedMessage>(
                (in SimpleUntargetedMessage _) => ++middleReplacementCalls,
                priority: 6
            );
            Assert.AreEqual(fourth.Slot, replacement.Slot, "The regression requires the freed tail slot to be reused.");
            Assert.AreEqual(second.Slot, middleReplacement.Slot, "The regression requires the freed middle slot to be reused.");
            Assert.AreNotEqual(fourth, replacement);
            Assert.AreNotEqual(second, middleReplacement);

            token.RemoveRegistration(second);
            token.RemoveRegistration(fourth);
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls);
            Assert.AreEqual(0, secondCalls, "Replaying a removed middle handle must stay inert.");
            Assert.AreEqual(1, thirdCalls);
            Assert.AreEqual(0, fourthCalls, "Replaying a stale tail handle must not remove the reused slot.");
            Assert.AreEqual(1, replacementCalls, "The replacement occupies the reused tail slot and dispatches.");
            Assert.AreEqual(1, middleReplacementCalls, "The replacement occupies the reused middle slot and dispatches.");
            Assert.AreEqual(4, bus.RegisteredUntargeted);

            token.RemoveRegistration(first);
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls, "Removing the head leaves the rest of the replayed order live.");
            Assert.AreEqual(2, thirdCalls);
            Assert.AreEqual(2, replacementCalls);
            Assert.AreEqual(2, middleReplacementCalls);
            Assert.AreEqual(3, bus.RegisteredUntargeted);

            token.RemoveRegistration(third);
            token.RemoveRegistration(replacement);
            token.RemoveRegistration(middleReplacement);
            Broadcast(bus);
            Assert.AreEqual(2, replacementCalls);
            Assert.AreEqual(2, middleReplacementCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void RegistrationHandleStaysWithinTheSixteenByteBudget()
        {
            int size = Marshal.SizeOf(typeof(MessageRegistrationHandle));
            Assert.LessOrEqual(size, 16, "The #502 opaque handle must stay at or below the current 16-byte budget.");
        }

        [Test]
        public void BatchRemovalRejectsForeignHandleWithoutMutating()
        {
            BusType firstBus = new() { DiagnosticsMode = false };
            BusType secondBus = new() { DiagnosticsMode = false };
            using LeakWatcher firstWatcher = new(firstBus, label: nameof(BatchRemovalRejectsForeignHandleWithoutMutating));
            using LeakWatcher secondWatcher = new(secondBus, label: nameof(BatchRemovalRejectsForeignHandleWithoutMutating));
            MessageHandler firstHandler = new(new InstanceId(OwnerOne), firstBus) { active = true };
            MessageHandler secondHandler = new(new InstanceId(OwnerTwo), secondBus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;

            using MessageRegistrationToken firstToken = MessageRegistrationToken.Create(firstHandler, firstBus);
            firstToken.DiagnosticMode = false;
            firstToken.Enable();
            using MessageRegistrationToken secondToken = MessageRegistrationToken.Create(secondHandler, secondBus);
            secondToken.DiagnosticMode = false;
            secondToken.Enable();
            MessageRegistrationHandle first = firstToken.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls);
            MessageRegistrationHandle foreign = secondToken.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls);

            Assert.IsFalse(firstToken.TryRemoveRegistrations(new[] { first, foreign }), "A foreign handle must invalidate the batch before any removal.");
            Broadcast(firstBus);
            Broadcast(secondBus);
            Assert.AreEqual(1, firstCalls, "The rejected batch must leave the local registration live.");
            Assert.AreEqual(1, secondCalls, "The rejected batch must not touch the foreign registration.");
            Assert.AreEqual(1, firstBus.RegisteredUntargeted);
            Assert.AreEqual(1, secondBus.RegisteredUntargeted);

            Assert.IsTrue(firstToken.TryRemoveRegistrations(new[] { first }));
            Broadcast(firstBus);
            Broadcast(secondBus);
            Assert.AreEqual(1, firstCalls);
            Assert.AreEqual(2, secondCalls);
            Assert.AreEqual(0, firstBus.RegisteredUntargeted);
            Assert.AreEqual(1, secondBus.RegisteredUntargeted);
        }

        [Test]
        public void BatchRemovalRejectsStaleHandleWithoutMutatingLiveReplacement()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(BatchRemovalRejectsStaleHandleWithoutMutatingLiveReplacement));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int calls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle stale = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++calls);
            token.RemoveRegistration(stale);
            MessageRegistrationHandle fresh = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++calls);
            Assert.AreEqual(stale.Slot, fresh.Slot, "The regression requires the recycled slot.");

            Assert.IsFalse(token.TryRemoveRegistrations(new[] { fresh, stale }), "A stale handle must invalidate the batch before the live replacement is removed.");
            Broadcast(bus);
            Assert.AreEqual(1, calls, "The rejected batch must leave the live replacement dispatching.");
            Assert.AreEqual(1, bus.RegisteredUntargeted);

            Assert.IsTrue(token.TryRemoveRegistrations(new[] { fresh }));
            Broadcast(bus);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void BatchRemovalRemovesLiveHandlesAndRejectsReplay()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(BatchRemovalRemovesLiveHandlesAndRejectsReplay));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;
            int thirdCalls = 0;

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            MessageRegistrationHandle first = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++firstCalls, priority: 1);
            MessageRegistrationHandle second = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++secondCalls, priority: 2);
            MessageRegistrationHandle third = token.RegisterUntargeted<SimpleUntargetedMessage>((in SimpleUntargetedMessage _) => ++thirdCalls, priority: 3);

            Assert.IsTrue(token.TryRemoveRegistrations(new[] { second, first, third }));
            Broadcast(bus);
            Assert.AreEqual(0, firstCalls);
            Assert.AreEqual(0, secondCalls);
            Assert.AreEqual(0, thirdCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);

            Assert.IsFalse(token.TryRemoveRegistrations(new[] { second, first, third }), "A replay of a fulfilled batch must be rejected as stale.");
            Broadcast(bus);
            Assert.AreEqual(0, secondCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void BatchRegistrationStagesAndEnablesEveryHandler()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(BatchRegistrationStagesAndEnablesEveryHandler));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int firstCalls = 0;
            int secondCalls = 0;
            int thirdCalls = 0;
            MessageHandler.FastHandler<SimpleUntargetedMessage> first = (in SimpleUntargetedMessage _) => ++firstCalls;
            MessageHandler.FastHandler<SimpleUntargetedMessage> second = (in SimpleUntargetedMessage _) => ++secondCalls;
            MessageHandler.FastHandler<SimpleUntargetedMessage> third = (in SimpleUntargetedMessage _) => ++thirdCalls;
            MessageRegistrationHandle[] handles = new MessageRegistrationHandle[3];

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            int registered = token.RegisterUntargetedBatch<SimpleUntargetedMessage>(new[] { first, second, third }, 0, handles);
            Assert.AreEqual(3, registered);
            Assert.AreEqual(0, bus.RegisteredUntargeted, "A disabled token stages the batch without reaching the bus.");

            token.Enable();
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls);
            Assert.AreEqual(1, secondCalls);
            Assert.AreEqual(1, thirdCalls);

            Assert.IsTrue(token.TryRemoveRegistrations(handles));
            Broadcast(bus);
            Assert.AreEqual(1, firstCalls);
            Assert.AreEqual(1, secondCalls);
            Assert.AreEqual(1, thirdCalls);
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void BatchRegistrationValidatesEveryHandlerBeforeRegistering()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(BatchRegistrationValidatesEveryHandlerBeforeRegistering));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            int calls = 0;
            MessageHandler.FastHandler<SimpleUntargetedMessage> valid = (in SimpleUntargetedMessage _) => ++calls;
            MessageHandler.FastHandler<SimpleUntargetedMessage> invalid = null;
            MessageRegistrationHandle[] handles = new MessageRegistrationHandle[2];

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            Assert.Throws<ArgumentNullException>(
                () => token.RegisterUntargetedBatch<SimpleUntargetedMessage>(new[] { valid, invalid }, 0, handles),
                "An enabled batch must reject a null handler before registering the valid one."
            );
            Broadcast(bus);
            Assert.AreEqual(0, calls, "The rejected batch must not leave the valid handler registered.");
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        [Test]
        public void BatchRegistrationRejectsMismatchedDestinationLength()
        {
            BusType bus = new() { DiagnosticsMode = false };
            using LeakWatcher watcher = new(bus, label: nameof(BatchRegistrationRejectsMismatchedDestinationLength));
            MessageHandler handler = new(new InstanceId(OwnerOne), bus) { active = true };
            MessageHandler.FastHandler<SimpleUntargetedMessage> first = (in SimpleUntargetedMessage _) => { };
            MessageHandler.FastHandler<SimpleUntargetedMessage> second = (in SimpleUntargetedMessage _) => { };
            MessageRegistrationHandle[] handles = new MessageRegistrationHandle[1];

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            Assert.Throws<ArgumentException>(() => token.RegisterUntargetedBatch<SimpleUntargetedMessage>(new[] { first, second }, 0, handles));
            Assert.AreEqual(0, bus.RegisteredUntargeted);
        }

        private static void Broadcast(BusType bus)
        {
            SimpleUntargetedMessage message = new();
            bus.UntargetedBroadcast(ref message);
        }
    }
}
