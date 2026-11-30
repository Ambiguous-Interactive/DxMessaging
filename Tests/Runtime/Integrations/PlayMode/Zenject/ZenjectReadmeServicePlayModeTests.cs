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
    /// Exercises the README service through a real Zenject scene container in PlayMode.
    /// The service owns its lease; the Zenject kernel owns the service; the scene owns
    /// the context. Scene unload must therefore release the selected-bus registration.
    /// </summary>
    [Category("UnityRuntime")]
    public sealed class ZenjectReadmeServicePlayModeTests
    {
        private MessageBus _bus;
        private GameObject _contextObject;
        private Scene _scene;
        private AsyncOperation _pendingUnload;
        private bool _ownsProjectContext;

        [UnityTest]
        public IEnumerator ReadmeServiceUsesOnlyTheInjectedBusAndCleansUpOnSceneUnload()
        {
            Assert.That(Application.isPlaying, Is.True, "The DI lifecycle fixture must run in Play Mode.");

            _scene = SceneManager.CreateScene("Zenject README DI scope");
            Assert.That(_scene.IsValid(), Is.True, "The fixture needs an owned scene.");
            _contextObject = new GameObject("Zenject README context");
            SceneManager.MoveGameObjectToScene(_contextObject, _scene);
            ZenjectReadmeInstaller installer = _contextObject.AddComponent<ZenjectReadmeInstaller>();
            SceneContext context = SceneContext.CreateComponent<SceneContext>(_contextObject);
            context.Installers = new[] { installer };
            _ownsProjectContext = !ProjectContext.HasInstance;
            context.Run();
            _bus = context.Container.Resolve<MessageBus>();
            ZenjectReadmeService service = context.Container.Resolve<ZenjectReadmeService>();
            yield return null;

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

            _pendingUnload = SceneManager.UnloadSceneAsync(_scene);
            Assert.That(_pendingUnload, Is.Not.Null, "Unity must start unloading the owned scene.");
            yield return _pendingUnload;
            Assert.That(!_scene.IsValid() || !_scene.isLoaded, Is.True, "Unity must finish unloading the owned scene.");
            _pendingUnload = null;
            _scene = default;
            _contextObject = null;
            CleanupProjectContext();

            Assert.That(_bus.RegisteredUntargeted, Is.Zero, "Scene-owned container disposal must release the registration.");
            service.PublishGameStarted();
            Assert.That(service.StartsObserved, Is.EqualTo(1), "The disposed service must not receive another message.");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_contextObject != null)
            {
                Object.DestroyImmediate(_contextObject);
                _contextObject = null;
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
            CleanupProjectContext();
        }

        private void CleanupProjectContext()
        {
            if (_ownsProjectContext && ProjectContext.HasInstance)
            {
                Object.DestroyImmediate(ProjectContext.Instance.gameObject);
            }
            _ownsProjectContext = false;
        }
    }

    public sealed class ZenjectReadmeInstaller : MonoInstaller
    {
        public override void InstallBindings()
        {
            Container.BindInterfacesAndSelfTo<MessageBus>().FromMethod(_ => new MessageBus()).AsSingle();
            Container.Bind<IMessageRegistrationBuilder>().FromMethod(_ => new MessageRegistrationBuilder()).AsTransient();
            Container.Bind<ZenjectReadmeService>().AsSingle();
            Container.Bind<IDisposable>().To<ZenjectReadmeService>().FromResolve();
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
