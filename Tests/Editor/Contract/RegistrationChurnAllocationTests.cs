#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Editor.Contract
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using DxMessaging.Tests.Runtime;
    using DxMessaging.Tests.Runtime.Benchmarks;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>
    /// Editor allocation-call evidence for the #502 registration-churn matrix. One complete
    /// token lifecycle operation is measured at 1/16/256/1,000 live registrations, and each row
    /// is emitted for the CI log and retained evidence. This is a descriptive probe, not an
    /// acceptance threshold; native retention and confirmatory churn cost remain open.
    /// </summary>
    [TestFixture]
    [Category("RegistrationChurn")]
    public sealed class RegistrationChurnAllocationTests
    {
        private const int MeasurementAttempts = 5;

        private enum ChurnOperation
        {
            Stage,
            Enable,
            Remove,
            Disable,
        }

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void StageAllocations(int cardinality) => Run(ChurnOperation.Stage, cardinality);

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void EnableAllocations(int cardinality) => Run(ChurnOperation.Enable, cardinality);

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void RemoveAllocations(int cardinality) => Run(ChurnOperation.Remove, cardinality);

        [TestCase(1)]
        [TestCase(16)]
        [TestCase(256)]
        [TestCase(1000)]
        public void DisableAllocations(int cardinality) => Run(ChurnOperation.Disable, cardinality);

        private static void Run(ChurnOperation operation, int cardinality)
        {
            ChurnState state = null;
            try
            {
                AllocationProbe.MinimumMeasurement<int> measurement = AllocationProbe.MeasureMinWithDiagnostics(
                    MeasurementAttempts,
                    prepare: () =>
                    {
                        if (state != null)
                        {
                            Verify(state, operation, cardinality);
                            state.Dispose();
                        }
                        state = new ChurnState(cardinality, operation);
                    },
                    operation: () =>
                    {
                        state.Execute(operation);
                        return state.Bus.RegisteredUntargeted;
                    }
                );

                Verify(state, operation, cardinality);
                string allocations = measurement.GcAllocations == AllocationProbe.Unmeasured ? "unmeasured" : measurement.GcAllocations.ToString(CultureInfo.InvariantCulture);
                string bytes = measurement.GcAllocatedBytes == AllocationProbe.Unmeasured ? "unmeasured" : measurement.GcAllocatedBytes.ToString(CultureInfo.InvariantCulture);
                string row =
                    "DXM_REGISTRATION_CHURN_ALLOC_V1 owner=Token lifecycle="
                    + operation
                    + " cardinality="
                    + cardinality.ToString(CultureInfo.InvariantCulture)
                    + " gcAllocations="
                    + allocations
                    + " gcAllocatedBytes="
                    + bytes
                    + " attempts="
                    + MeasurementAttempts.ToString(CultureInfo.InvariantCulture)
                    + " functional="
                    + (AllocationProbe.IsFunctional ? "true" : "false");
                TestContext.Out.WriteLine(row);
                Debug.Log(row);
            }
            finally
            {
                state?.Dispose();
            }
        }

        private static void Verify(ChurnState state, ChurnOperation operation, int cardinality)
        {
            int expectedBusRegistrations = 0;
            int expectedCalls = 0;
            switch (operation)
            {
                case ChurnOperation.Stage:
                    state.Enable();
                    expectedCalls = cardinality;
                    expectedBusRegistrations = 1;
                    break;
                case ChurnOperation.Enable:
                    expectedCalls = cardinality;
                    expectedBusRegistrations = 1;
                    break;
                case ChurnOperation.Remove:
                case ChurnOperation.Disable:
                    break;
            }

            Assert.That(state.Bus.RegisteredUntargeted, Is.EqualTo(expectedBusRegistrations), $"{operation}: bus registration count drifted.");
            Assert.That(state.Dispatch(), Is.EqualTo(expectedCalls), $"{operation}: delivered callback count drifted.");
        }

        private sealed class ChurnState : IDisposable
        {
            private readonly IDisposable _registryScope;
            private readonly MessageHandler.FastHandler<ChurnMessage>[] _callbacks;
            private readonly ChurnCounter[] _counters;
            private readonly MessageRegistrationHandle[] _handles;
            private bool _disposed;

            internal ChurnState(int cardinality, ChurnOperation operation)
            {
                Cardinality = cardinality;
                _registryScope = MessageBusInspection.IsolateIdleSweepRegistryForBenchmark();
                Bus = new MessageBus { DiagnosticsMode = false };
                MessageHandler handler = new(new InstanceId(0x5020_6001), Bus) { active = true };
                Token = MessageRegistrationToken.Create(handler, Bus);
                Token.DiagnosticMode = false;
                _callbacks = new MessageHandler.FastHandler<ChurnMessage>[cardinality];
                _counters = new ChurnCounter[cardinality];
                _handles = new MessageRegistrationHandle[cardinality];
                for (int index = 0; index < cardinality; ++index)
                {
                    _counters[index] = new ChurnCounter();
                    _callbacks[index] = _counters[index].OnMessage;
                }

                if (operation != ChurnOperation.Stage)
                {
                    Stage();
                }
                if (operation == ChurnOperation.Remove || operation == ChurnOperation.Disable)
                {
                    Token.Enable();
                }
            }

            internal int Cardinality { get; }

            internal MessageBus Bus { get; }

            internal MessageRegistrationToken Token { get; }

            internal void Enable()
            {
                Token.Enable();
            }

            internal void Execute(ChurnOperation operation)
            {
                switch (operation)
                {
                    case ChurnOperation.Stage:
                        Stage();
                        return;
                    case ChurnOperation.Enable:
                        Token.Enable();
                        return;
                    case ChurnOperation.Remove:
                        for (int index = 0; index < Cardinality; ++index)
                        {
                            Token.RemoveRegistration(_handles[index]);
                        }
                        return;
                    case ChurnOperation.Disable:
                        Token.Disable();
                        return;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
                }
            }

            internal int Dispatch()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _counters[index].Reset();
                }
                ChurnMessage message = default;
                Bus.UntargetedBroadcast(ref message);
                int calls = 0;
                for (int index = 0; index < Cardinality; ++index)
                {
                    calls += _counters[index].Calls;
                }
                return calls;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                try
                {
                    Token.Dispose();
                }
                finally
                {
                    _registryScope.Dispose();
                }
            }

            private void Stage()
            {
                for (int index = 0; index < Cardinality; ++index)
                {
                    _handles[index] = Token.RegisterUntargeted<ChurnMessage>(_callbacks[index]);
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
#endif
