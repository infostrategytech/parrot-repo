namespace Parrot.Mobile.Components.Features.Overview;

/// <summary>
/// Where the workspace is (designer, 1 December 2026: "does this depend on the stage the workspace is in?"). Each stage
/// changes what the Overview can honestly say: nothing can need you before a customer can write; there's no money
/// before orders; the AI has nothing to report before it answers.
/// </summary>
public enum OverviewStage
{
    /// <summary>Just signed up: no channel, no agent.</summary>
    New,
    /// <summary>A channel is connected and customers write; no agent yet, so the owner replies to everyone.</summary>
    Connected,
    /// <summary>An agent exists but isn't answering yet (a draft, or not tested).</summary>
    AgentReady,
    /// <summary>The agent answers; a busy day with things waiting.</summary>
    Live,
    /// <summary>The agent answers; nothing waiting.</summary>
    CaughtUp,
    /// <summary>The agent answers, but something is broken (a channel disconnected).</summary>
    Problem,
}

public enum NeedKind { Handover, Question, Approval, Payment, LateTask, Unanswered }

/// <summary>One thing that needs the owner, with how long it has waited and the one thing to do.</summary>
public sealed record OverviewNeed(NeedKind Kind, string Customer, string Title, string Detail, string Waited, string Action, string? Channel = null);

/// <summary>Money today: received (paid through the chat), waiting (links sent, not paid yet) and orders.</summary>
public sealed record OverviewMoney(decimal Received, int Paid, decimal Waiting, int Unpaid, int Orders, IReadOnlyList<OverviewPayment> Payments);

public sealed record OverviewPayment(string Customer, string What, decimal Amount, bool Paid, string When, string Channel);

/// <summary>Something to do today: a delivery, a pickup or a booking, from Tasks.</summary>
public sealed record OverviewPlanItem(string Time, string Title, string Customer, string Kind, bool Done = false);

/// <summary>How the AI did today, in the owner's words.</summary>
public sealed record OverviewAi(string AgentName, int Conversations, int AnsweredAlone, int PassedToYou, IReadOnlyList<string> DidntKnow)
{
    public int Share => Conversations == 0 ? 0 : (int)Math.Round(100.0 * AnsweredAlone / Conversations);
}

/// <summary>A setup step while the workspace isn't answering customers yet: done, the one to do now, or later.</summary>
public sealed record OverviewStep(string Title, string Detail, string Action, bool Done, bool Now);

/// <summary>Something broken that stops the AI replying somewhere.</summary>
public sealed record OverviewProblem(string Title, string Detail, string Action, string Channel);

/// <summary>Everything the Overview can say for one stage of a workspace.</summary>
public sealed record OverviewDay(
    OverviewStage Stage,
    IReadOnlyList<string> Channels,
    IReadOnlyList<OverviewStep> Steps,
    IReadOnlyList<OverviewNeed> Needs,
    OverviewMoney? Money,
    bool PaymentsSetUp,
    IReadOnlyList<OverviewPlanItem> Plan,
    OverviewAi? Ai,
    OverviewProblem? Problem)
{
    public bool SettingUp => Stage is OverviewStage.New or OverviewStage.Connected or OverviewStage.AgentReady;
}
