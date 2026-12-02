namespace DxMessaging.Tests.Runtime.Core
{
    using System;
    using DxMessaging.Core;
    using DxMessaging.Core.Diagnostics;
    using DxMessaging.Core.Internal;
    using DxMessaging.Core.MessageBus;
    using NUnit.Framework;

    /// <summary>
    /// Reports the managed size of the value types copied at the registration API boundary.
    /// This is descriptive #502 copied-byte evidence, not a heap-allocation measurement.
    /// </summary>
    public sealed class RegistrationValueSizeProbeTests
    {
        [Test]
        public void ReportRegistrationValueSizes()
        {
            int handle = DxUnsafe.SizeOf<MessageRegistrationHandle>();
            int busRegistration = DxUnsafe.SizeOf<MessageBusRegistration>();
            int metadata = DxUnsafe.SizeOf<MessageRegistrationMetadata>();
            int instanceId = DxUnsafe.SizeOf<InstanceId>();
            TestContext.Out.WriteLine(
                "DXM_REGISTRATION_VALUE_SIZES_V1 handle="
                    + handle.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " busRegistration="
                    + busRegistration.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " metadata="
                    + metadata.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " instanceId="
                    + instanceId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " directBusCopiedBytesPerThousand="
                    + (busRegistration * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " tokenHandlesCopiedBytesPerThousand="
                    + (handle * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)
            );

            Assert.That(handle, Is.LessThanOrEqualTo(16), "The opaque token handle must stay within 16 bytes.");
            Assert.That(busRegistration, Is.LessThanOrEqualTo(96), "The bus registration value must stay bounded.");
            Assert.That(metadata, Is.LessThanOrEqualTo(48), "The diagnostic metadata value must stay bounded.");
            Assert.That(instanceId, Is.LessThanOrEqualTo(16), "The instance identity must stay within 16 bytes.");
        }
    }
}
