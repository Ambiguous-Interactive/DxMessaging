namespace DxMessaging.Tests.Runtime.Core
{
    using System.Globalization;
    using DxMessaging.Core;
    using DxMessaging.Core.Diagnostics;
    using DxMessaging.Core.Internal;
    using DxMessaging.Core.MessageBus;
    using NUnit.Framework;

    /// <summary>
    /// Reports managed value sizes and estimates the logical return bytes for #502.
    /// The estimate does not measure physical copies or heap allocations.
    /// </summary>
    public sealed class RegistrationValueSizeProbeTests
    {
        private const int RegistrationCount = 1_000;

        [Test]
        public void ReportRegistrationValueSizes()
        {
            int handle = DxUnsafe.SizeOf<MessageRegistrationHandle>();
            int busRegistration = DxUnsafe.SizeOf<MessageBusRegistration>();
            int metadata = DxUnsafe.SizeOf<MessageRegistrationMetadata>();
            int instanceId = DxUnsafe.SizeOf<InstanceId>();
            TestContext.Out.WriteLine(
                "DXM_REGISTRATION_VALUE_SIZES_V1 handle="
                    + handle.ToString(CultureInfo.InvariantCulture)
                    + " busRegistration="
                    + busRegistration.ToString(CultureInfo.InvariantCulture)
                    + " metadata="
                    + metadata.ToString(CultureInfo.InvariantCulture)
                    + " instanceId="
                    + instanceId.ToString(CultureInfo.InvariantCulture)
                    + " directBusReturnValueBytesPerThousand="
                    + (busRegistration * RegistrationCount).ToString(CultureInfo.InvariantCulture)
                    + " tokenReturnValueBytesPerThousand="
                    + (handle * RegistrationCount).ToString(CultureInfo.InvariantCulture)
            );

            Assert.That(handle, Is.LessThanOrEqualTo(16), "The opaque token handle must stay within 16 bytes.");
        }
    }
}
