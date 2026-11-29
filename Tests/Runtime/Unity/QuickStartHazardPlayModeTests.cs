#if UNITY_2021_3_OR_NEWER
namespace DxMessaging.Tests.Runtime.Unity
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Reflection;
    using DxMessaging.Core;
    using DxMessaging.Core.Attributes;
    using DxMessaging.Core.Extensions;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Core.Messages;
    using DxMessaging.Unity;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using Object = UnityEngine.Object;

    /// <summary>
    /// Runs the published quick-start hazard walkthrough in a real PlayMode physics
    /// scene. The documentation harness proves the exact guide snippets compile and
    /// route after trigger delivery; this fixture supplies the Unity physics and
    /// lifecycle half of that contract.
    /// </summary>
    [Category("UnityRuntime")]
    public sealed class QuickStartHazardPlayModeTests
    {
        private const float PhysicsStep = 0.02f;

        private Scene _ownedScene;
        private IMessageBus _bus;
        private int _initialRegistrations;

        [Test]
        public void HazardOverlapDamagesOnlyTheTarget()
        {
            Assert.That(Application.isPlaying, Is.True, "The walkthrough must run in Play Mode.");
            PropertyInfo health = typeof(QuickStartDamageReceiver).GetProperty(nameof(QuickStartDamageReceiver.Health));
            Assert.That(health, Is.Not.Null, "DamageReceiver must expose its Health property.");
            Assert.That(
                typeof(ITargetedMessage).IsAssignableFrom(typeof(QuickStartDamageRequested)),
                Is.True,
                "The shipped generator must make DamageRequested a targeted message."
            );

            _bus = MessageHandler.MessageBus;
            _initialRegistrations = _bus.RegisteredTargeted;
            _ownedScene = SceneManager.CreateScene("DxMessaging Quick Start PlayMode", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            PhysicsScene physics = _ownedScene.GetPhysicsScene();
            Assert.That(physics.IsValid(), Is.True, "The walkthrough needs its own 3D physics scene.");

            GameObject hazard = CreateBox("Hazard", 0);
            hazard.GetComponent<BoxCollider>().isTrigger = true;
            Rigidbody body = hazard.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            hazard.AddComponent<QuickStartHazard>();
            GameObject target = CreateBox("Target", 3);
            QuickStartDamageReceiver targetReceiver = target.AddComponent<QuickStartDamageReceiver>();
            QuickStartDamageReceiver otherReceiver = CreateBox("Other Receiver", 6).AddComponent<QuickStartDamageReceiver>();

            int registered = _bus.RegisteredTargeted;
            Assert.That(registered, Is.EqualTo(_initialRegistrations + 2), "Each receiver must register one distinct target.");

            ILogger logger = Debug.unityLogger;
            ILogHandler originalHandler = logger.logHandler;
            HealthLogHandler log = new(originalHandler);
            logger.logHandler = log;
            try
            {
                Physics.SyncTransforms();
                physics.Simulate(PhysicsStep);
                Assert.That((int)health.GetValue(targetReceiver), Is.EqualTo(100), "The separated target must start at 100 health.");
                Assert.That((int)health.GetValue(otherReceiver), Is.EqualTo(100), "The separated receiver must start at 100 health.");
                Assert.That(log.Entries, Is.Empty, "Separation must produce no health log.");

                hazard.transform.position = target.transform.position;
                Physics.SyncTransforms();
                physics.Simulate(PhysicsStep);

                Assert.That((int)health.GetValue(targetReceiver), Is.EqualTo(75), "Overlap must remove 25 health from the target.");
                Assert.That((int)health.GetValue(otherReceiver), Is.EqualTo(100), "Overlap must leave the other receiver at 100 health.");
                Assert.That(log.Entries, Has.Count.EqualTo(1), "Overlap must produce exactly one health log.");
                (string message, Object context) = log.Entries[0];
                Assert.That(message, Is.EqualTo("Health: 75"), "The logged health must match the walkthrough.");
                Assert.That(context, Is.SameAs(targetReceiver), "The log context must select the target receiver.");
            }
            finally
            {
                logger.logHandler = originalHandler;
            }
        }

        [UnityTearDown]
        public IEnumerator UnloadWalkthroughScene()
        {
            if (_ownedScene.IsValid() && _ownedScene.isLoaded)
            {
                AsyncOperation unload = SceneManager.UnloadSceneAsync(_ownedScene);
                Assert.That(unload, Is.Not.Null, "Unity must start unloading the walkthrough scene.");
                yield return unload;
                Assert.That(!_ownedScene.IsValid() || !_ownedScene.isLoaded, Is.True, "Unity must finish unloading the walkthrough scene.");
            }
            _ownedScene = default;

            if (_bus != null)
            {
                int remaining = _bus.RegisteredTargeted - _initialRegistrations;
                _bus = null;
                Assert.That(remaining, Is.Zero, "Scene unload must release both targeted registrations.");
            }
        }

        private GameObject CreateBox(string name, float x)
        {
            GameObject box = new(name);
            SceneManager.MoveGameObjectToScene(box, _ownedScene);
            box.transform.position = new Vector3(x, 0, 0);
            box.AddComponent<BoxCollider>();
            return box;
        }

        private sealed class HealthLogHandler : ILogHandler
        {
            private readonly ILogHandler _originalHandler;

            public HealthLogHandler(ILogHandler originalHandler)
            {
                _originalHandler = originalHandler;
            }

            public List<(string Message, Object Context)> Entries { get; } = new();

            public void LogFormat(LogType logType, Object context, string format, params object[] args)
            {
                _originalHandler.LogFormat(logType, context, format, args);
                if (logType != LogType.Log)
                {
                    return;
                }

                string message = string.Format(CultureInfo.InvariantCulture, format, args);
                if (message.StartsWith("Health: ", StringComparison.Ordinal))
                {
                    Entries.Add((message, context));
                }
            }

            public void LogException(Exception exception, Object context)
            {
                _originalHandler.LogException(exception, context);
            }
        }
    }

    [DxTargetedMessage]
    [DxAutoConstructor]
    public readonly partial struct QuickStartDamageRequested
    {
        public readonly int Amount;
    }

    public sealed class QuickStartDamageReceiver : MessageAwareComponent
    {
        public int Health { get; private set; } = 100;

        protected override void RegisterMessageHandlers()
        {
            base.RegisterMessageHandlers();
            _ = Token.RegisterGameObjectTargeted<QuickStartDamageRequested>(gameObject, OnDamageRequested);
        }

        private void OnDamageRequested(in QuickStartDamageRequested message)
        {
            Health = Mathf.Max(0, Health - Mathf.Max(0, message.Amount));
            Debug.Log($"Health: {Health}", this);
        }
    }

    public sealed class QuickStartHazard : MonoBehaviour
    {
        [SerializeField]
        private int damage = 25;

        private void OnTriggerEnter(Collider other)
        {
            QuickStartDamageRequested message = new(damage);
            message.EmitGameObjectTargeted(other.gameObject);
        }
    }
}
#endif
