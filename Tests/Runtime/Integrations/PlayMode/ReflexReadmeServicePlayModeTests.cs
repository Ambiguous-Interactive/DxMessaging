#if UNITY_2021_3_OR_NEWER && REFLEX_PRESENT
namespace DxMessaging.Tests.Runtime.Integrations.PlayMode
{
    using System;
    using System.Collections;
    using DxMessaging.Core;
    using DxMessaging.Core.Attributes;
    using DxMessaging.Core.Extensions;
    using DxMessaging.Core.MessageBus;
    using DxMessaging.Unity.Integrations.Reflex;
    using global::Reflex.Core;
    using global::Reflex.Enums;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using Object = UnityEngine.Object;

    /// <summary>
    /// Exercises the README service through the pinned Reflex container in PlayMode.
    /// The service owns its lease; the container owns the service; the scene owns the
    /// container. Scene unload must therefore release the selected-bus registration.
    /// </summary>
    [Category("UnityRuntime")]
    public sealed class ReflexReadmeServicePlayModeTests
    {
        [UnityTest]
        public IEnumerator ReadmeServiceUsesOnlyTheInjectedBusAndCleansUpOnSceneUnload()
        {
            Assert.That(Application.isPlaying, Is.True, "The DI lifecycle fixture must run in Play Mode.");

            ContainerBuilder builder = new();
            builder.AddDxMessagingBus();
            new DxMessagingRegistrationInstaller().InstallBindings(builder);
            builder.RegisterType(typeof(ReflexReadmeService), Lifetime.Singleton, global::Reflex.Enums.Resolution.Lazy);
            Container container = builder.Build();
            ContainerSceneOwner sceneOwner = null;
            Scene scene = default;
            MessageBus bus = container.Resolve<MessageBus>();
            ReflexReadmeService service = container.Resolve<ReflexReadmeService>();
            try
            {
                Assert.That(service.StartsObserved, Is.Zero, "A fresh service must have no delivery.");
                service.PublishGameStarted();
                Assert.That(service.StartsObserved, Is.Zero, "No delivery may occur before documented startup.");
                Assert.That(bus.RegisteredUntargeted, Is.Zero, "No registration may be active before documented startup.");

                service.Initialize();
                Assert.That(bus.RegisteredUntargeted, Is.EqualTo(1), "Documented startup must activate one selected-bus registration.");
                service.PublishGameStarted();
                Assert.That(service.StartsObserved, Is.EqualTo(1), "The selected bus must deliver exactly one message.");

                MessageBus independent = new();
                ReflexGameStarted independentMessage = new();
                independentMessage.Emit(independent);
                Assert.That(service.StartsObserved, Is.EqualTo(1), "An independent bus must not deliver to the injected service.");

                scene = SceneManager.CreateScene("Reflex README DI scope");
                Assert.That(scene.IsValid(), Is.True, "The fixture needs an owned scene.");
                GameObject owner = new("Reflex README DI owner");
                SceneManager.MoveGameObjectToScene(owner, scene);
                sceneOwner = owner.AddComponent<ContainerSceneOwner>();
                sceneOwner.Bind(container);
                container = null;
                yield return null;

                AsyncOperation unload = SceneManager.UnloadSceneAsync(scene);
                Assert.That(unload, Is.Not.Null, "Unity must start unloading the owned scene.");
                yield return unload;
                Assert.That(!scene.IsValid() || !scene.isLoaded, Is.True, "Unity must finish unloading the owned scene.");

                Assert.That(bus.RegisteredUntargeted, Is.Zero, "Scene-owned container disposal must release the registration.");
                service.PublishGameStarted();
                Assert.That(service.StartsObserved, Is.EqualTo(1), "The disposed service must not receive another message.");
                Object.DestroyImmediate(owner);
            }
            finally
            {
                if (sceneOwner != null)
                {
                    Object.DestroyImmediate(sceneOwner.gameObject);
                }
                if (scene.IsValid() && scene.isLoaded)
                {
                    SceneManager.UnloadSceneAsync(scene);
                }
                container?.Dispose();
            }
        }

        private sealed class ContainerSceneOwner : MonoBehaviour
        {
            private Container _container;

            public void Bind(Container container)
            {
                _container = container;
            }

            private void OnDestroy()
            {
                _container?.Dispose();
                _container = null;
            }
        }
    }

    [DxUntargetedMessage]
    [DxAutoConstructor]
    public readonly partial struct ReflexGameStarted { }

    public sealed class ReflexReadmeService : IDisposable
    {
        private readonly IMessageBus _messageBus;
        private readonly MessageRegistrationLease _lease;

        public int StartsObserved { get; private set; }

        public ReflexReadmeService(IMessageBus messageBus, IMessageRegistrationBuilder builder)
        {
            _messageBus = messageBus;
            _lease = builder.Build(
                new MessageRegistrationBuildOptions { PreferredMessageBus = messageBus, Configure = token => token.RegisterUntargeted<ReflexGameStarted>(OnGameStarted) }
            );
        }

        public void Initialize() => _lease.Activate();

        public void Dispose() => _lease.Dispose();

        public void PublishGameStarted()
        {
            ReflexGameStarted message = new();
            message.Emit(_messageBus);
        }

        private void OnGameStarted(ReflexGameStarted message)
        {
            ++StartsObserved;
        }
    }
}
#endif
