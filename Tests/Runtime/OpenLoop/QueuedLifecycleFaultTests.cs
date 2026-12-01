namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Collections.Generic;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using NUnit.Framework;

    /// <summary>
    /// Lifecycle fault coverage for the #512 queued-dispatch protocol. A bounded queue holds real
    /// dispatch commands while the owning token is disposed, disabled, unregistered, or throws.
    /// These tests pin exact-once delivery for accepted work, explicit loss for overflow and
    /// inactive dispatch, and no retroactive replay after reactivation.
    /// </summary>
    public sealed class QueuedLifecycleFaultTests
    {
        private const int MessageCount = 6;

        [Test]
        public void DisposedTokenStopsQueuedDeliveryWithoutAffectingLiveHandlers()
        {
            MessageBus bus = new() { DiagnosticsMode = false };
            using LeakWatcher leaks = new(bus, label: "disposed-token-queue");
            MessageHandler disposedHandler = new(new InstanceId(0x5120_4100), bus) { active = true };
            MessageHandler liveHandler = new(new InstanceId(0x5120_4101), bus) { active = true };
            List<int> disposedSeen = new();
            List<int> liveSeen = new();

            void OnDisposed(in LifecycleFaultMessage message)
            {
                disposedSeen.Add(message.Id);
            }

            void OnLive(in LifecycleFaultMessage message)
            {
                liveSeen.Add(message.Id);
            }

            using MessageRegistrationToken disposedToken = MessageRegistrationToken.Create(disposedHandler, bus);
            disposedToken.DiagnosticMode = false;
            disposedToken.Enable();
            _ = disposedToken.RegisterUntargeted<LifecycleFaultMessage>(OnDisposed);
            using MessageRegistrationToken liveToken = MessageRegistrationToken.Create(liveHandler, bus);
            liveToken.DiagnosticMode = false;
            liveToken.Enable();
            _ = liveToken.RegisterUntargeted<LifecycleFaultMessage>(OnLive);

            using ReferenceCommandQueueControl queue = FillQueue(bus, MessageCount);
            Assert.That(queue.Drain(2), Is.EqualTo(2));
            Assert.That(disposedSeen, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(liveSeen, Is.EqualTo(new[] { 0, 1 }));

            disposedToken.Dispose();
            Assert.That(queue.Drain(MessageCount), Is.EqualTo(MessageCount - 2));
            Assert.That(disposedSeen, Is.EqualTo(new[] { 0, 1 }), "Disposed token must not receive queued or later work.");
            Assert.That(liveSeen, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5 }));

            Broadcast(bus, 99);
            Assert.That(disposedSeen, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(liveSeen, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5, 99 }));
            Assert.That(queue.Count, Is.Zero);
        }

        [Test]
        public void ThrowingHandlerConsumesItsMessageAndLeavesLaterWorkRetryable()
        {
            MessageBus bus = new() { DiagnosticsMode = false };
            using LeakWatcher leaks = new(bus, label: "throwing-handler-queue");
            MessageHandler throwingHandler = new(new InstanceId(0x5120_4200), bus) { active = true };
            MessageHandler retryHandler = new(new InstanceId(0x5120_4201), bus) { active = true };
            List<int> attempted = new();
            List<int> retried = new();

            void OnThrow(in LifecycleFaultMessage message)
            {
                attempted.Add(message.Id);
                if (message.Id == 3)
                {
                    throw new InvalidOperationException("expected queued handler failure");
                }
            }

            void OnRetry(in LifecycleFaultMessage message)
            {
                retried.Add(message.Id);
            }

            using MessageRegistrationToken throwingToken = MessageRegistrationToken.Create(throwingHandler, bus);
            throwingToken.DiagnosticMode = false;
            throwingToken.Enable();
            _ = throwingToken.RegisterUntargeted<LifecycleFaultMessage>(OnThrow);

            using ReferenceCommandQueueControl queue = FillQueue(bus, MessageCount);
            Assert.Throws<InvalidOperationException>(() => queue.Drain(MessageCount));
            Assert.That(attempted, Is.EqualTo(new[] { 0, 1, 2, 3 }));
            Assert.That(retried, Is.Empty);
            Assert.That(queue.Count, Is.EqualTo(2), "Only the failed message and later work remain consumed or queued.");

            throwingToken.Dispose();
            using MessageRegistrationToken retryToken = MessageRegistrationToken.Create(retryHandler, bus);
            retryToken.DiagnosticMode = false;
            retryToken.Enable();
            _ = retryToken.RegisterUntargeted<LifecycleFaultMessage>(OnRetry);
            Assert.That(queue.Drain(MessageCount), Is.EqualTo(2));
            Assert.That(retried, Is.EqualTo(new[] { 4, 5 }), "Work after the failure must be delivered once, in order.");
            Assert.That(attempted, Is.EqualTo(new[] { 0, 1, 2, 3 }), "Delivered and failed work must not replay.");
        }

        [Test]
        public void OverflowDropsExcessAndDisabledDrainDoesNotReplayAcceptedWork()
        {
            const int capacity = 4;
            const int arrivalCount = 10;
            MessageBus bus = new() { DiagnosticsMode = false };
            using LeakWatcher leaks = new(bus, label: "overflow-disabled-queue");
            MessageHandler handler = new(new InstanceId(0x5120_4300), bus) { active = true };
            List<int> seen = new();

            void OnMessage(in LifecycleFaultMessage message)
            {
                seen.Add(message.Id);
            }

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            _ = token.RegisterUntargeted<LifecycleFaultMessage>(OnMessage);

            using ReferenceCommandQueueControl queue = new(capacity);
            List<int> accepted = new();
            int dropped = 0;
            for (int id = 0; id < arrivalCount; ++id)
            {
                int captured = id;
                if (queue.TryEnqueue(() => Broadcast(bus, captured)))
                {
                    accepted.Add(captured);
                }
                else
                {
                    ++dropped;
                }
            }

            Assert.That(accepted, Is.EqualTo(new[] { 0, 1, 2, 3 }), "A full bounded queue accepts the oldest prefix.");
            Assert.That(dropped, Is.EqualTo(arrivalCount - capacity));
            Assert.That(accepted.Count + dropped, Is.EqualTo(arrivalCount));

            token.Disable();
            Assert.That(queue.Drain(arrivalCount), Is.EqualTo(capacity));
            Assert.That(seen, Is.Empty, "An inactive token must consume queued dispatches without delivery.");

            token.Enable();
            Assert.That(queue.Drain(arrivalCount), Is.Zero);
            Assert.That(seen, Is.Empty, "Messages dispatched while inactive must not replay after activation.");
            Broadcast(bus, arrivalCount);
            Assert.That(seen, Is.EqualTo(new[] { arrivalCount }), "Only new work after activation is delivered.");
            Assert.That(queue.Count, Is.Zero);
        }

        [Test]
        public void DisableThenEnablePreservesQueueOrderWithoutReplay()
        {
            MessageBus bus = new() { DiagnosticsMode = false };
            using LeakWatcher leaks = new(bus, label: "disable-enable-queue");
            MessageHandler handler = new(new InstanceId(0x5120_4400), bus) { active = true };
            List<int> seen = new();

            void OnMessage(in LifecycleFaultMessage message)
            {
                seen.Add(message.Id);
            }

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            _ = token.RegisterUntargeted<LifecycleFaultMessage>(OnMessage);

            using ReferenceCommandQueueControl queue = FillQueue(bus, MessageCount);
            Assert.That(queue.Drain(2), Is.EqualTo(2));
            token.Disable();
            Assert.That(queue.Drain(2), Is.EqualTo(2));
            token.Enable();
            Assert.That(queue.Drain(MessageCount), Is.EqualTo(2));

            Assert.That(seen, Is.EqualTo(new[] { 0, 1, 4, 5 }), "The re-enabled queue must not replay or reorder work.");
            Assert.That(queue.Count, Is.Zero);
        }

        [Test]
        public void UnregisterAllClearsQueuedLifecycleAndReuseReceivesOnlyNewWork()
        {
            MessageBus bus = new() { DiagnosticsMode = false };
            using LeakWatcher leaks = new(bus, label: "unregister-reuse-queue");
            MessageHandler handler = new(new InstanceId(0x5120_4500), bus) { active = true };
            List<int> seen = new();

            void OnMessage(in LifecycleFaultMessage message)
            {
                seen.Add(message.Id);
            }

            using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
            token.DiagnosticMode = false;
            token.Enable();
            _ = token.RegisterUntargeted<LifecycleFaultMessage>(OnMessage);

            using ReferenceCommandQueueControl queue = FillQueue(bus, 3);
            Assert.That(queue.Drain(1), Is.EqualTo(1));
            token.UnregisterAll();
            Assert.That(queue.Drain(3), Is.EqualTo(2));
            Broadcast(bus, 3);
            Assert.That(seen, Is.EqualTo(new[] { 0 }), "Cleared registrations must not receive queued or later work.");

            _ = token.RegisterUntargeted<LifecycleFaultMessage>(OnMessage);
            token.Enable();
            Broadcast(bus, 4);
            Assert.That(seen, Is.EqualTo(new[] { 0, 4 }), "Reused token state must receive only new work.");
            Assert.That(queue.Count, Is.Zero);
        }

        private static ReferenceCommandQueueControl FillQueue(MessageBus bus, int count)
        {
            ReferenceCommandQueueControl queue = new(count);
            for (int id = 0; id < count; ++id)
            {
                int captured = id;
                Assert.That(queue.TryEnqueue(() => Broadcast(bus, captured)), Is.True, $"enqueue {captured}");
            }
            return queue;
        }

        private static void Broadcast(MessageBus bus, int id)
        {
            LifecycleFaultMessage message = new(id);
            bus.UntargetedBroadcast(ref message);
        }

        private readonly struct LifecycleFaultMessage : IUntargetedMessage
        {
            public LifecycleFaultMessage(int id)
            {
                Id = id;
            }

            public int Id { get; }
        }
    }
}
