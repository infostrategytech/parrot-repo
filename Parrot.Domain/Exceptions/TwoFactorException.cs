using System.Net;

namespace Parrot.Domain.Exceptions;

/// <summary>
/// Why a two-factor code didn't work, each with its own errorCode for clients to branch on: a wrong code can be tried
/// again; an expired challenge or a locked account can't, and the person starts again.
/// </summary>
public sealed class TwoFactorException : DomainException
{
    public const string WrongCodeError = "TWO_FACTOR_WRONG_CODE";
    public const string ExpiredError = "TWO_FACTOR_EXPIRED";
    public const string LockedError = "TWO_FACTOR_LOCKED";
    public const string ResendWaitError = "TWO_FACTOR_RESEND_WAIT";
    public const string NotSentError = "TWO_FACTOR_NOT_SENT";

    private readonly HttpStatusCode _status;
    private readonly string _code;

    private TwoFactorException(HttpStatusCode status, string code, string message) : base(message)
    {
        _status = status;
        _code = code;
    }

    public override HttpStatusCode StatusCode => _status;
    public override string ErrorCode => _code;

    public static TwoFactorException WrongCode() =>
        new(HttpStatusCode.BadRequest, WrongCodeError, "That code isn't right or has expired. Check it and try again.");

    // A 401 only while signing in, where there's no session yet. Turning two-factor on happens signed in, and the apps
    // take a 401 there to mean the session has ended and sign the person out; that's a 400 instead.

    /// <param name="signingIn">True for a sign-in waiting for its code, false for turning two-factor on.</param>
    public static TwoFactorException Expired(bool signingIn) =>
        new(signingIn ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest, ExpiredError, signingIn
            ? "This sign-in has expired. Sign in again."
            : "This setup has expired. Start again.");

    // Ends the sign-in, as an expired one does (the apps already start again on that code); only the words differ.
    public static TwoFactorException TooManyResends() =>
        new(HttpStatusCode.Unauthorized, ExpiredError, "You've asked for a new code too many times. Sign in again.");

    public static TwoFactorException ResendTooSoon() =>
        new(HttpStatusCode.BadRequest, ResendWaitError, "A code was just sent. Wait a few seconds, then ask for another.");

    public static TwoFactorException NotSent() =>
        new(HttpStatusCode.ServiceUnavailable, NotSentError, "We couldn't send the code just now. Try again in a moment.");

    public static TwoFactorException Locked(bool signingIn) =>
        new(signingIn ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest, LockedError, signingIn
            ? "Too many incorrect codes. Please wait 15 minutes, then sign in again."
            : "Too many incorrect codes. Please wait 15 minutes, then start again.");
}
