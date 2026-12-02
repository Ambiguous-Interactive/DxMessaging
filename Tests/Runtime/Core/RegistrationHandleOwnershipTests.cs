namespace DxMessaging.Tests.Runtime.Core
{
    using System;
    using System.Reflection;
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

        private static void Broadcast(BusType bus)
        {
            SimpleUntargetedMessage message = new();
            bus.UntargetedBroadcast(ref message);
        }
    }
}
