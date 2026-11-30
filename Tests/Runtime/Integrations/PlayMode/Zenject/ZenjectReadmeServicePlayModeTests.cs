#if UNITY_2021_3_OR_NEWER && ZENJECT_PRESENT
namespace DxMessaging.Tests.Runtime.Integrations.PlayMode
{
    using System;
    using System.Collections;
    using global::Zenject;
    using DxMessaging.Core;
    using DxMessaging.Core.Attributes;
    using DxMessaging.Core.Extensions;
    using DxMessaging.Core.MessageBus;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using Object = UnityEngine.Object;

    /// <summary>
    /// Exercises the README service through a real Zenject container in PlayMode.
    /// The service owns its lease; a scene-owned component owns the service. Scene
    /// unload must therefore release the selected-bus registration.
    /// </summary>
    [Category("UnityRuntime")]
    public sealed class ZenjectReadmeServicePlayModeTests
    {
        private MessageBus _bus;
        private ZenjectReadmeService _service;
        private ServiceSceneOwner _sceneOwner;
        private Scene _scene;
        private AsyncOperation _pendingUnload;

        [UnityTest]
        public IEnumerator ReadmeServiceUsesOnlyTheInjectedBusAndCleansUpOnSceneUnload()
        {
            Assert.That(Application.isPlaying, Is.True, "The DI lifecycle fixture must run in Play Mode.");

            DiContainer container = new();
            container.BindInterfacesAndSelfTo<MessageBus>().FromMethod(_ => new MessageBus()).AsSingle();
            container.Bind<IMessageRegistrationBuilder>().FromMethod(_ => new MessageRegistrationBuilder()).AsTransient();
            container.Bind<ZenjectReadmeService>().AsSingle();
            _bus = container.Resolve<MessageBus>();
            ZenjectReadmeService service = container.Resolve<ZenjectReadmeService>();
            _service = service;

            Assert.That(service.StartsObserved, Is.Zero, "A fresh service must have no delivery.");
            Assert.That(_bus.RegisteredUntargeted, Is.Zero, "No registration may be active before documented startup.");

            service.Initialize();
            Assert.That(_bus.RegisteredUntargeted, Is.EqualTo(1), "Documented startup must activate one selected-bus registration.");
            service.PublishGameStarted();
            Assert.That(service.StartsObserved, Is.EqualTo(1), "The selected bus must deliver exactly one message.");

            MessageBus independent = new();
            ZenjectGameStarted independentMessage = new();
            independentMessage.Emit(independent);
            Assert.That(service.StartsObserved, Is.EqualTo(1), "An independent bus must not deliver to the injected service.");

            _scene = SceneManager.CreateScene("Zenject README DI scope");
            Assert.That(_scene.IsValid(), Is.True, "The fixture needs an owned scene.");
            GameObject owner = new("Zenject README DI owner");
            SceneManager.MoveGameObjectToScene(owner, _scene);
            _sceneOwner = owner.AddComponent<ServiceSceneOwner>();
            _sceneOwner.Bind(_service);
            yield return null;

            _pendingUnload = SceneManager.UnloadSceneAsync(_scene);
            Assert.That(_pendingUnload, Is.Not.Null, "Unity must start unloading the owned scene.");
            yield return _pendingUnload;
            Assert.That(!_scene.IsValid() || !_scene.isLoaded, Is.True, "Unity must finish unloading the owned scene.");
            _pendingUnload = null;
            _scene = default;

            Assert.That(_bus.RegisteredUntargeted, Is.Zero, "Scene-owned container disposal must release the registration.");
            service.PublishGameStarted();
            Assert.That(service.StartsObserved, Is.EqualTo(1), "The disposed service must not receive another message.");
            Object.DestroyImmediate(owner);
            _sceneOwner = null;
            _service = null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_sceneOwner != null)
            {
                Object.DestroyImmediate(_sceneOwner.gameObject);
                _sceneOwner = null;
            }
            if (_pendingUnload != null)
            {
                yield return _pendingUnload;
                _pendingUnload = null;
            }
            if (_scene.IsValid() && _scene.isLoaded)
            {
                AsyncOperation unload = SceneManager.UnloadSceneAsync(_scene);
                if (unload != null)
                {
                    yield return unload;
                }
            }
            _scene = default;
            _service?.Dispose();
            _service = null;
        }

        private sealed class ServiceSceneOwner : MonoBehaviour
        {
            private ZenjectReadmeService _service;

            public void Bind(ZenjectReadmeService service)
            {
                _service = service;
            }

            private void OnDestroy()
            {
                _service?.Dispose();
                _service = null;
            }
        }
    }

    [DxUntargetedMessage]
    [DxAutoConstructor]
    public readonly partial struct ZenjectGameStarted { }

    public sealed class ZenjectReadmeService : IDisposable
    {
        private readonly IMessageBus _messageBus;
        private readonly MessageRegistrationLease _lease;

        public int StartsObserved { get; private set; }

        public ZenjectReadmeService(IMessageBus messageBus, IMessageRegistrationBuilder builder)
        {
            _messageBus = messageBus;
            _lease = builder.Build(
                new MessageRegistrationBuildOptions { PreferredMessageBus = messageBus, Configure = token => token.RegisterUntargeted<ZenjectGameStarted>(OnGameStarted) }
            );
        }

        public void Initialize() => _lease.Activate();

        public void Dispose() => _lease.Dispose();

        public void PublishGameStarted()
        {
            ZenjectGameStarted message = new();
            message.Emit(_messageBus);
        }

        private void OnGameStarted(ZenjectGameStarted message)
        {
            ++StartsObserved;
        }
    }
}
#endif
