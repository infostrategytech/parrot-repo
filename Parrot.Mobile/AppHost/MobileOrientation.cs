using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// How far along an agent's orientation is (the AI service's, as the web's OrientationProgress). Ready: every topic it
/// must know is approved. CanActivate: the service will let it be turned on.
/// </summary>
public sealed record MobileOrientationProgress(int Percent, bool Ready, int RequiredCount, int ReviewedCount,
    IReadOnlyList<string>? PendingReview = null, IReadOnlyList<string>? GeneratingReview = null,
    MobileOrientationTopic? ActiveTopic = null, IReadOnlyList<MobileOrientationTopic>? Topics = null, bool CanActivate = false);

/// <summary>One topic: not_started, in_progress, generating_review, pending_review or reviewed.</summary>
public sealed record MobileOrientationTopic(string Key, string Label, bool Required, string? Status = null,
    int DetailsCovered = 0, int DetailsTotal = 0);

/// <summary>A form the AI sent during orientation: EventId acknowledges it, ReviewId is what it reviews.</summary>
public sealed record MobileOrientationForm(string EventId, string ReviewId, JsonElement Form);

/// <summary>
/// Telling an agent its job on the real app (designer, 6 December 2026): the same conversation as the web's, run by
/// the AI service (api/v1/orientation). What the owner types or says goes to it and its answer comes back in pieces;
/// the forms it sends are approved where the box is; how far along it is, topic by topic. What it learns it keeps.
/// </summary>
public interface IMobileOrientation
{
    bool Available { get; }
    IAsyncEnumerable<string> StartAsync(string agentId, CancellationToken cancellationToken);
    IAsyncEnumerable<string> SendAsync(string agentId, string text, CancellationToken cancellationToken);
    IAsyncEnumerable<MobileOrientationForm> FormsAsync(string agentId, CancellationToken cancellationToken);
    IAsyncEnumerable<MobileOrientationProgress> ProgressStreamAsync(string agentId, CancellationToken cancellationToken);
    /// <summary>What the AI says once a form is approved; reconnect with the last EventId to get what came since.</summary>
    IAsyncEnumerable<Parrot.Web.Services.OrientationMessage> MessagesAsync(string agentId, string? lastEventId, CancellationToken cancellationToken);
    Task<MobileOrientationProgress> ProgressAsync(string agentId, CancellationToken cancellationToken);
    Task AnswerAsync(string agentId, MobileOrientationForm form, IReadOnlyDictionary<string, object?> answers, CancellationToken cancellationToken);
    /// <summary>The live voice call about this agent's job: the AI service's signed ElevenLabs link, as the web's Talk to me.</summary>
    Task<Parrot.SharedComponents.Services.AiVoiceSession> StartVoiceAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>The demo, and the real app away from the production backend: the phone's own conversation instead.</summary>
internal sealed class UnavailableMobileOrientation : IMobileOrientation
{
    public bool Available => false;
    public IAsyncEnumerable<string> StartAsync(string agentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public IAsyncEnumerable<string> SendAsync(string agentId, string text, CancellationToken cancellationToken) => throw new NotSupportedException();
    public async IAsyncEnumerable<MobileOrientationForm> FormsAsync(string agentId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield break;
    }
    public async IAsyncEnumerable<MobileOrientationProgress> ProgressStreamAsync(string agentId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield break;
    }
    public async IAsyncEnumerable<Parrot.Web.Services.OrientationMessage> MessagesAsync(string agentId, string? lastEventId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield break;
    }
    public Task<MobileOrientationProgress> ProgressAsync(string agentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task AnswerAsync(string agentId, MobileOrientationForm form, IReadOnlyDictionary<string, object?> answers, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    public Task<Parrot.SharedComponents.Services.AiVoiceSession> StartVoiceAsync(string agentId, CancellationToken cancellationToken) => throw new NotSupportedException();
}
