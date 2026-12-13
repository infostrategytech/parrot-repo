namespace Parrot.Mobile.Components.Features.Auth;

/// <summary>Where fingerprint log-in is: waiting to be turned on, the phone's prompt open, matched, or not matched.</summary>
public enum FingerprintPhase { Waiting, Scanning, Passed, Failed }
