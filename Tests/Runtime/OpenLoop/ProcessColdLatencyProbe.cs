namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Diagnostics;
    using DxMessaging.Core;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using DxMessaging.Tests;

    /// <summary>
    /// One-shot first-dispatch probe for the #512 process-cold protocol. The Unity startup hook
    /// calls this before tests run in a standalone player; the managed test calls it directly.
    /// Setup and teardown stay outside the measured dispatch.
    /// </summary>
    internal static class ProcessColdLatencyProbe
    {
        private static readonly object Gate = new();
        private static bool _captured;
        private static long _firstDispatchTicks = -1;
        private static long _frequency;
        private static int _launchIndex = 1;
        private static int _launchCount = 1;
        private static string _error;

        internal static void Capture(int launchIndex = 1, int launchCount = 1)
        {
            if (launchIndex < 1 || launchCount < 1 || launchCount < launchIndex)
            {
                throw new ArgumentOutOfRangeException(nameof(launchIndex), "Launch identity must satisfy 1 <= index <= count.");
            }
            lock (Gate)
            {
                if (_captured)
                {
                    return;
                }
                _captured = true;
                _launchIndex = launchIndex;
                _launchCount = launchCount;
                try
                {
                    using IDisposable registry = IsolateIdleSweepRegistry();
                    MessageBus bus = new() { DiagnosticsMode = false };
                    MessageHandler handler = new(new InstanceId(0x5120_3000), bus) { active = true };
                    int calls = 0;

                    void OnMessage(in ProcessColdMessage message)
                    {
                        ++calls;
                    }

                    using MessageRegistrationToken token = MessageRegistrationToken.Create(handler, bus);
                    token.DiagnosticMode = false;
                    token.Enable();
                    _ = token.RegisterUntargeted<ProcessColdMessage>(OnMessage);

                    ProcessColdMessage message = new();
                    long start = Stopwatch.GetTimestamp();
                    bus.UntargetedBroadcast(ref message);
                    long end = Stopwatch.GetTimestamp();
                    if (calls != 1)
                    {
                        throw new InvalidOperationException("The process-cold probe dispatched " + calls.ToString() + " times instead of once.");
                    }
                    _frequency = Stopwatch.Frequency;
                    _firstDispatchTicks = end - start;
                }
                catch (Exception exception)
                {
                    _error = exception.ToString();
                }
            }
        }

        internal static bool TryGet(out long firstDispatchTicks, out long frequency, out int launchIndex, out int launchCount, out string error)
        {
            lock (Gate)
            {
                firstDispatchTicks = _firstDispatchTicks;
                frequency = _frequency;
                launchIndex = _launchIndex;
                launchCount = _launchCount;
                error = _error;
                return _captured;
            }
        }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _captured = false;
                _firstDispatchTicks = -1;
                _frequency = 0;
                _launchIndex = 1;
                _launchCount = 1;
                _error = null;
            }
        }

        private static IDisposable IsolateIdleSweepRegistry()
        {
#if UNITY_2021_3_OR_NEWER
            return MessageBusInspection.IsolateIdleSweepRegistryForBenchmark();
#else
            return null;
#endif
        }

        private readonly struct ProcessColdMessage : IUntargetedMessage { }
    }
}
