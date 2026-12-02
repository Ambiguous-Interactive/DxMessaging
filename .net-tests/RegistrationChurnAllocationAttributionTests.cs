namespace DxMessaging.Tests.Runtime.Core
{
    using System;
    using System.Globalization;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using NUnit.Framework;

    /// <summary>
    /// Portable managed allocation attribution for #502. The licensed/editor lanes report
    /// GC.Alloc call counts; this lane runs in the ordinary managed CI job and records the
    /// allocated bytes per registration lifecycle operation at 1/16/256/1,000 live
    /// registrations. Rows are descriptive evidence, not an acceptance threshold.
    /// </summary>
    [TestFixture]
    public sealed class RegistrationChurnAllocationAttributionTests
    {
        private const int Attempts = 5;

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void TokenLifecycleAllocationRows(int cardinality)
        {
            Measure(
                "Token",
                "Stage",
                cardinality,
                () => new ChurnState(cardinality, token: true),
                state => { },
                state => state.Stage(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Stage must not register on the bus yet.")
            );
            Measure(
                "Token",
                "Enable",
                cardinality,
                () => new ChurnState(cardinality, token: true),
                state => state.Stage(),
                state => state.Enable(),
                state =>
                {
                    Assert.That(state.Bus.RegisteredUntargeted, Is.EqualTo(1), "Enable must publish one priority bucket.");
                    Assert.That(state.Dispatch(), Is.EqualTo(cardinality), "Enable must deliver every registration.");
                }
            );
            Measure(
                "Token",
                "Remove",
                cardinality,
                () => new ChurnState(cardinality, token: true),
                state => state.StageAndEnable(),
                state => state.Remove(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Remove must clear every registration.")
            );
            Measure(
                "Token",
                "Disable",
                cardinality,
                () => new ChurnState(cardinality, token: true),
                state => state.StageAndEnable(),
                state => state.Disable(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Disable must clear every registration.")
            );
        }

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void PriorityContainerAllocationRows(int cardinality)
        {
            Measure(
                "Priority",
                "Stage",
                cardinality,
                () => new ChurnState(cardinality, token: true, distinctPriorities: true),
                state => { },
                state => state.Stage(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Priority Stage must not register on the bus yet.")
            );
            Measure(
                "Priority",
                "Enable",
                cardinality,
                () => new ChurnState(cardinality, token: true, distinctPriorities: true),
                state => state.Stage(),
                state => state.Enable(),
                state =>
                {
                    Assert.That(state.Bus.RegisteredUntargeted, Is.EqualTo(cardinality), "Each distinct priority must publish its own bucket.");
                    Assert.That(state.Dispatch(), Is.EqualTo(cardinality), "Priority Enable must deliver every registration.");
                }
            );
            Measure(
                "Priority",
                "Remove",
                cardinality,
                () => new ChurnState(cardinality, token: true, distinctPriorities: true),
                state => state.StageAndEnable(),
                state => state.Remove(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Priority Remove must clear every bucket.")
            );
            int delivered = 0;
            Action<ChurnState> dispatch = state => delivered = state.Dispatch();
            Action<ChurnState> verifyDelivery = _ => Assert.That(delivered, Is.EqualTo(cardinality), "The measured priority dispatch must deliver every registration.");
            Measure(
                "Priority",
                "FirstDispatch",
                cardinality,
                () => new ChurnState(cardinality, token: true, distinctPriorities: true),
                state => state.StageAndEnable(),
                dispatch,
                verifyDelivery
            );
            Measure(
                "Priority",
                "Dispatch",
                cardinality,
                () => new ChurnState(cardinality, token: true, distinctPriorities: true),
                state =>
                {
                    state.StageAndEnable();
                    _ = state.Dispatch();
                },
                dispatch,
                verifyDelivery
            );
        }

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void DirectBusAllocationRows(int cardinality)
        {
            Measure(
                "DirectBus",
                "Register",
                cardinality,
                () => new ChurnState(cardinality, token: false),
                state => { },
                state => state.RegisterDirect(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.EqualTo(1), "Direct registrations share one priority bucket.")
            );
            Measure(
                "DirectBus",
                "Deregister",
                cardinality,
                () => new ChurnState(cardinality, token: false),
                state => state.RegisterDirect(),
                state => state.DeregisterDirect(),
                state => Assert.That(state.Bus.RegisteredUntargeted, Is.Zero, "Deregistration must clear the bucket.")
            );
        }

        private static void Measure(
            string owner,
            string operation,
            int cardinality,
            Func<ChurnState> create,
            Action<ChurnState> prepare,
            Action<ChurnState> action,
            Action<ChurnState> verify
        )
        {
            ChurnState warmup = create();
            try
            {
                prepare(warmup);
                action(warmup);
                verify(warmup);
            }
            finally
            {
                warmup.Dispose();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long minimumBytes = long.MaxValue;
            for (int attempt = 0; attempt < Attempts; ++attempt)
            {
                ChurnState state = create();
                try
                {
                    prepare(state);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    action(state);
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    verify(state);
                    minimumBytes = Math.Min(minimumBytes, after - before);
                }
                finally
                {
                    state.Dispose();
                }
            }

            string row =
                "DXM_REGISTRATION_CHURN_MANAGED_ALLOC_V1 owner="
                + owner
                + " operation="
                + operation
                + " cardinality="
                + cardinality.ToString(CultureInfo.InvariantCulture)
                + " allocatedBytes="
                + minimumBytes.ToString(CultureInfo.InvariantCulture)
                + " attempts="
                + Attempts.ToString(CultureInfo.InvariantCulture);
            TestContext.Out.WriteLine(row);
        }

        private sealed class ChurnState : IDisposable
        {
            private readonly MessageBus _bus;
            private readonly MessageHandler[] _directHandlers;
            private readonly MessageBusRegistration[] _directRegistrations;
            private readonly MessageRegistrationToken _token;
            private readonly MessageHandler.FastHandler<ChurnMessage>[] _callbacks;
            private readonly ChurnCounter[] _counters;
            private readonly MessageRegistrationHandle[] _handles;
            private readonly bool _tokenMode;
            private readonly bool _distinctPriorities;

            internal ChurnState(int cardinality, bool token, bool distinctPriorities = false)
            {
                Cardinality = cardinality;
                _tokenMode = token;
                _distinctPriorities = distinctPriorities;
                _bus = new MessageBus { DiagnosticsMode = false };
                _counters = new ChurnCounter[cardinality];
                _callbacks = new MessageHandler.FastHandler<ChurnMessage>[cardinality];
                _handles = new MessageRegistrationHandle[cardinality];
                for (int index = 0; index < cardinality; ++index)
                {
                    _counters[index] = new ChurnCounter();
                    _callbacks[index] = _counters[index].OnMessage;
                }

                if (token)
                {
                    MessageHandler handler = new(new InstanceId(0x5020_7001), _bus) { active = true };
                    _token = MessageRegistrationToken.Create(handler, _bus);
                    _token.DiagnosticMode = false;
                }
                else
                {
                    _directHandlers = new MessageHandler[cardinality];
                    _directRegistrations = new MessageBusRegistration[cardinality];
                    for (int index = 0; index < cardinality; ++index)
                    {
                        _directHandlers[index] = new MessageHandler(new InstanceId(0x5020_8000 + index), _bus) { active = true };
                    }
                }
            }

            internal int Cardinality { get; }

            internal MessageBus Bus => _bus;

            internal void Stage()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _handles[index] = _token.RegisterUntargeted<ChurnMessage>(_callbacks[index], priority: _distinctPriorities ? index : 0);
                }
            }

            internal void Enable()
            {
                _token.Enable();
            }

            internal void StageAndEnable()
            {
                Stage();
                Enable();
            }

            internal void Remove()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _token.RemoveRegistration(_handles[index]);
                }
            }

            internal void Disable()
            {
                _token.Disable();
            }

            internal void RegisterDirect()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _directRegistrations[index] = _bus.RegisterUntargeted<ChurnMessage>(_directHandlers[index], priority: _distinctPriorities ? index : 0);
                }
            }

            internal void DeregisterDirect()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _bus.Deregister<ChurnMessage>(in _directRegistrations[index]);
                }
            }

            internal int Dispatch()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _counters[index].Reset();
                }
                ChurnMessage message = default;
                _bus.UntargetedBroadcast(ref message);
                int calls = 0;
                for (int index = 0; index < Cardinality; ++index)
                {
                    calls += _counters[index].Calls;
                }
                return calls;
            }

            public void Dispose()
            {
                if (_tokenMode)
                {
                    _token.Dispose();
                    return;
                }
                for (int index = 0; index < Cardinality; ++index)
                {
                    _bus.Deregister<ChurnMessage>(in _directRegistrations[index]);
                }
            }

            private sealed class ChurnCounter
            {
                internal int Calls { get; private set; }

                internal void OnMessage(in ChurnMessage message)
                {
                    ++Calls;
                }

                internal void Reset()
                {
                    Calls = 0;
                }
            }
        }

        private readonly struct ChurnMessage : IUntargetedMessage { }
    }
}
