using System.Net;

namespace Parrot.Domain.Exceptions;

/// <summary>
/// Fingerprint log-in asked for from a session whose sign-in didn't verify the phone (a password alone): the phone
/// logs in again and enters the emailed code first.
/// </summary>
public class DeviceNotVerifiedException : DomainException
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Forbidden;
    public override string ErrorCode => "DEVICE_NOT_VERIFIED";

    public DeviceNotVerifiedException(string message = "Verify this phone first: log in again and enter the code we email you.")
        : base(message)
    {
    }
}
