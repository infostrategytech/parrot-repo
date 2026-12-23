using System.Text;
using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Services;

namespace Parrot.Mobile.Components.Features.Agents;

/// <summary>
/// Telling an agent its job on the real app (designer, 6 December 2026): the same conversation, run by the AI service's
/// orientation, as the web's. What they type or say goes to it and its answer fills its bubble as it comes (said aloud
/// when they're talking); the forms it sends come up where the box is, to approve; its topics show as the demo's trail.
/// What it learns it keeps, so leaving loses nothing and coming back carries on. Turn on waits until it says it knows
/// enough. The demo keeps the phone's own conversation.
/// </summary>
public partial class AgentTellPage
{
    [Inject] private IMobileOrientation Orientation { get; set; } = default!;

    private sealed record OrientationAsk(MobileOrientationForm Delivery, OrientationQuestionnaire Questionnaire);

    private static readonly TimeSpan StreamRetryFirst = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StreamRetryMost = TimeSpan.FromSeconds(30);

    private MobileOrientationProgress? _orientation;
    private readonly List<OrientationAsk> _orientationAsks = [];
    private readonly HashSet<string> _orientationSeen = [];
    private readonly HashSet<string> _orientationSaid = [];
    // Where the messages stream got to, so a reconnect gets what came since.
    private string? _orientationMessagesUpTo;
    private CancellationTokenSource? _orientationFollow;
    private bool _orientationBusy, _orientationReadySaid;
    private string? _orientationError;

    /// <summary>The real app on the production backend: the AI service runs the conversation.</summary>
    private bool InOrientation => Orientation.Available && Agents.IsLive;

    // Something already said to it: coming back reads "Shall we carry on?" (it keeps what it learned).
    // Until its own read comes, what the agents list already knows (the agent page said Continue from it), so the page
    // doesn't open with "Hi, I'm …" and then turn into "Shall we carry on?" (designer, 8 December 2026).
    private bool OrientationStarted => _orientation is { } progress ? progress.Percent > 0 || progress.ReviewedCount > 0
        : _agent is { } agent && Agents.Started(agent);

    private OrientationAsk? OrientationAsking => _orientationAsks.FirstOrDefault();

    // Its topics, as the demo's trail: done once approved, under way while talked about or while its form is made or
    // waits for them, the rest to come.
    private IReadOnlyList<TopicTrailItem> OrientationTrail => _orientation?.Topics is { Count: > 0 } topics
        ? [.. topics.Select(topic => new TopicTrailItem(topic.Label, topic.Status switch
        {
            "reviewed" => TopicState.Done,
            "in_progress" or "pending_review" or "generating_review" => TopicState.Current,
            _ => TopicState.Upcoming,
        }))]
        : [];

    // Opened: how far along it is, and the forms, progress and messages it sends while the page is open.
    private void FollowOrientation(string agentId)
    {
        if (_orientationFollow is not null) return;
        _orientationFollow = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        CancellationToken token = _orientationFollow.Token;
        _ = OrientationNowAsync(agentId, token);
        _ = FollowAsync(read => Orientation.FormsAsync(agentId, read), FormArrivedAsync, token);
        _ = FollowAsync(read => Orientation.ProgressStreamAsync(agentId, read), ProgressedAsync, token);
        _ = FollowAsync(read => Orientation.MessagesAsync(agentId, _orientationMessagesUpTo, read), MessageArrivedAsync, token);
    }

    // Read once as well: a stream's first snapshot can fail to come. It never replaces a newer one from the stream.
    private async Task OrientationNowAsync(string agentId, CancellationToken token)
    {
        try
        {
            MobileOrientationProgress progress = await Orientation.ProgressAsync(agentId, token);
            await InvokeAsync(() =>
            {
                if (_orientation is not null) return;
                _orientation = progress;
                StateHasChanged();
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or System.Text.Json.JsonException) { }
    }

    // A stream drops when the sign-in renews, the connection does or the service has a fault: it's reopened, waiting
    // longer each time. Refused (signed out, no such agent): it stops.
    private async Task FollowAsync<T>(Func<CancellationToken, IAsyncEnumerable<T>> read, Func<T, Task> arrived, CancellationToken token)
    {
        TimeSpan wait = StreamRetryFirst;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await foreach (T item in read(token))
                {
                    wait = StreamRetryFirst;
                    await InvokeAsync(() => arrived(item));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException) { }
            try { await Task.Delay(wait, token); }
            catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, StreamRetryMost.Ticks));
        }
    }

    private Task ProgressedAsync(MobileOrientationProgress progress)
    {
        bool becameReady = progress.Ready && _orientation?.Ready != true;
        _orientation = progress;
        // Knows enough now: said once, in the conversation, with the way on (its page, where it's turned on).
        if (becameReady && _started && !_orientationReadySaid && _agent is { } agent)
        {
            _orientationReadySaid = true;
            Say($"I know enough to start now. Turn me on from my page whenever you're ready, or keep telling me more.");
            _ = TurnAsync();
        }
        StateHasChanged();
        return Task.CompletedTask;
    }

    // The same form can come again until it's answered: each is kept once. It waits where the box is (above the voice
    // bar in a call, the microphone off).
    private async Task FormArrivedAsync(MobileOrientationForm form)
    {
        if (!_orientationSeen.Add(form.EventId)) return;
        if (OrientationQuestionnaire.Read(form.Form) is not { } questionnaire) return;
        _orientationAsks.Add(new OrientationAsk(form, questionnaire));
        if (_phase == Phase.Idle) _phase = Phase.Asking;
        _scroll = true;
        await MuteWhileAskingAsync();
        StateHasChanged();
    }

    // What the AI says once a form is approved outside a call: the next topic, without waiting for them to type. In a
    // call it is said aloud and the transcript has it already. Each is kept once.
    private Task MessageArrivedAsync(OrientationMessage message)
    {
        _orientationMessagesUpTo = message.EventId;
        if (!message.ShowsInChat || !_orientationSaid.Add(message.MessageId)) return Task.CompletedTask;
        Say(message.Text);
        _spokenUpTo = _key;
        StateHasChanged();
        return Task.CompletedTask;
    }

    // Starting: with nothing said yet it speaks first; otherwise it carries on where it was.
    private async Task StartOrientationAsync()
    {
        if (_agent is not { } agent) return;
        // Talk to me: the AI's live voice call; it speaks first.
        if (_voice) { await CallAsync(); return; }
        if (_messages.Count == 0)
        {
            await StreamReplyAsync(token => Orientation.StartAsync(agent.Id, token), opening: true);
            if (!_messages.Any(message => message.Who == Who.Agent))
                Say(OrientationStarted ? "Let's carry on. What else should I know about my job?"
                    : $"Hi, I'm {agent.Name}. Tell me about my job: what should I do, what should I never do, and when should I bring you in?");
        }
        if (OrientationAsking is not null) _phase = Phase.Asking;
        await TurnAsync();
    }

    // Their words go to the AI; its answer fills a bubble as it comes.
    private Task SendToOrientationAsync(string text) =>
        _agent is { } agent ? StreamReplyAsync(token => Orientation.SendAsync(agent.Id, text, token)) : Task.CompletedTask;

    private async Task StreamReplyAsync(Func<CancellationToken, IAsyncEnumerable<string>> reply, bool opening = false)
    {
        _phase = Phase.Thinking;
        _scroll = true;
        await InvokeAsync(StateHasChanged);
        StringBuilder written = new();
        int? at = null;
        try
        {
            await foreach (string piece in reply(_life.Token))
            {
                written.Append(piece);
                string text = written.ToString().Trim();
                if (text.Length == 0) continue;
                if (at is { } index)
                {
                    _messages[index] = _messages[index] with { Text = text };
                }
                else
                {
                    Say(text);
                    at = _messages.Count - 1;
                    _phase = Phase.Idle;
                }
                _scroll = true;
                await InvokeAsync(StateHasChanged);
            }
            if (at is null && !opening) Toasts.ShowError($"{_agent?.Name ?? "Your agent"} didn't answer. Try saying it again.");
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { return; }
        // A service that can't speak first refuses the opening: the box is simply ready.
        catch (HttpRequestException ex) when (opening && ex.StatusCode == System.Net.HttpStatusCode.BadRequest) { }
        catch (MobileAgentSaveException ex) { Toasts.ShowError(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            Toasts.ShowError($"We couldn't reach {_agent?.Name ?? "your agent"}. Check your connection and try again.");
        }
        finally
        {
            _phase = OrientationAsking is not null ? Phase.Asking : Phase.Idle;
        }
    }

    private static string? OrientationSubtitle(OrientationQuestionnaire q) => q.Step is { } step && q.Steps is { } steps && steps > 1
        ? $"Step {step} of {steps}. {q.Subtitle}".Trim()
        : q.Subtitle ?? "Answer what's left, and change anything that isn't right.";

    private async Task ApproveOrientationAsync(OrientationAsk ask, IReadOnlyDictionary<string, FormAnswer> picked)
    {
        OrientationQuestionnaire q = ask.Questionnaire;
        IReadOnlyDictionary<string, object?> answers = q.FromForm(picked);
        if (q.Missing(answers) is { Count: > 0 } missing)
        {
            Question first = q.Questions.First(question => question.Id == missing[0]);
            _orientationError = first.Type == OrientationQuestionnaire.Consent
                ? $"Tick \"{first.ConsentLabel ?? "I agree"}\" to approve."
                : $"Answer \"{first.Text}\" to approve.";
            return;
        }
        List<Said> lines = [.. q.Questions
            .Select(question => (question.Text, Answer: Shown(question, answers.GetValueOrDefault(question.Id))))
            .Where(line => line.Answer is not null)
            .Select(line => new Said(line.Text, line.Answer!))];
        await DeliverOrientationAsync(ask, answers, q.Title, lines);
    }

    private Task LetAgentDecideAsync(OrientationAsk ask) =>
        DeliverOrientationAsync(ask, new Dictionary<string, object?>(OrientationQuestionnaire.AiDecides), ask.Questionnaire.Title,
            [new Said("Your answer", $"{_agent?.Name ?? "Your agent"} decides")]);

    // Approved: the answers go to the AI (approving that topic), and what was given stays in the chat, ticked.
    private async Task DeliverOrientationAsync(OrientationAsk ask, IReadOnlyDictionary<string, object?> answers, string title, IReadOnlyList<Said> lines)
    {
        if (_agent is not { } agent || _orientationBusy) return;
        _orientationBusy = true;
        _orientationError = null;
        try
        {
            await Orientation.AnswerAsync(agent.Id, ask.Delivery, answers, _life.Token);
            _orientationAsks.Remove(ask);
            Haptics.Play(MobileHaptic.Success);
            _messages.Add(new Message(Who.Approved, title, ++_key, Lines: lines));
            _phase = OrientationAsking is not null ? Phase.Asking : Phase.Idle;
            _scroll = true;
            await MuteWhileAskingAsync();
        }
        catch (MobileAgentSaveException ex) { _orientationError = ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _orientationError = "We couldn't send your answers. Check your connection and try again.";
        }
        finally { _orientationBusy = false; }
        if (_phase == Phase.Idle) await TurnAsync();
    }

    private static string? Shown(Question question, object? answer) => answer switch
    {
        true => question.Type == OrientationQuestionnaire.Consent ? "Agreed" : "Yes",
        false => question.Type == OrientationQuestionnaire.Consent ? null : "No",
        List<string> { Count: > 0 } many => string.Join(", ", many),
        string { Length: > 0 } text => text,
        _ => null,
    };

    private void StopOrientation()
    {
        // Its page reads again what it now knows (Turn on may be ready).
        if (_agent is { } agent) Agents.RefreshOrientation(agent.Id);
        _orientationFollow?.Cancel();
        _orientationFollow?.Dispose();
        _orientationFollow = null;
    }
}
