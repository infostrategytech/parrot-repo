using Parrot.SharedComponents.DesignSystem;

namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>
/// The settings every agent shares (designer, 10 December 2026), in short sections so none is a long form: how replies
/// sound, the first message, words to avoid, and where a handover goes when no agent's own rule covers it. Each shows
/// its value in a line and opens on its own. In the shared library (13 December 2026) so the phone shows the same settings.
/// </summary>
public enum AgentSetting { Voice, FirstMessage, Avoid, Fallback }

public static class SharedSettings
{
    /// <summary>The reply settings, then the handover one: the two groups the list shows.</summary>
    public static IReadOnlyList<AgentSetting> Replies { get; } = [AgentSetting.Voice, AgentSetting.FirstMessage, AgentSetting.Avoid];
    public static IReadOnlyList<AgentSetting> Handovers { get; } = [AgentSetting.Fallback];

    public static string Title(AgentSetting setting) => setting switch
    {
        AgentSetting.Voice => "How replies sound",
        AgentSetting.FirstMessage => "First message",
        AgentSetting.Avoid => "Words to avoid",
        _ => "When no one is set to step in",
    };

    /// <summary>The value, in a line, from the demo's copy.</summary>
    public static string Summary(AgentSetting setting) => Summary(setting, ReplyVoiceDemo.Voice);

    /// <summary>The value, in a line.</summary>
    public static string Summary(AgentSetting setting, ReplyVoice voice)
    {
        switch (setting)
        {
            case AgentSetting.Voice:
                return voice.Summary;
            case AgentSetting.FirstMessage:
                if (ReplyVoiceSamples.Greeting(voice) is not { } greeting) return "A greeting in your voice";
                return greeting.Length > 60 ? $"“{greeting[..57].TrimEnd()}…”" : $"“{greeting}”";
            case AgentSetting.Avoid:
                var phrases = voice.AvoidPhrases;
                if (phrases.Count == 0) return "None yet";
                var shown = string.Join(", ", phrases.Take(2).Select(phrase => $"“{phrase}”"));
                return phrases.Count > 2 ? $"{shown} and {phrases.Count - 2} more" : shown;
            default:
                return ReplyVoiceDemo.Fallback == HandoverFallback.Owner ? "They come to you" : "Anyone on your team picks them up";
        }
    }

    /// <summary>A line under the section's title when it is open, saying what it does.</summary>
    public static string Note(AgentSetting setting) => setting switch
    {
        AgentSetting.Voice => "Change a setting and the sample reply changes with it.",
        AgentSetting.FirstMessage => "Sent when someone messages your business for the first time.",
        AgentSetting.Avoid => "Never used in a reply.",
        _ => "Each agent's own choice of who to bring in comes first. This is for everything else.",
    };

    public static IconName Icon(AgentSetting setting) => setting switch
    {
        AgentSetting.Voice => IconName.RiChatSmile3Fill,
        AgentSetting.FirstMessage => IconName.RiMessage2Fill,
        AgentSetting.Avoid => IconName.RiMicOffFill,
        _ => IconName.RiUserSharedFill,
    };

    /// <summary>The Agents page with its Settings tab open on this setting, for a link from an agent's page.</summary>
    public static string Link(AgentSetting setting) => "/dashboard/ai-operations?settings=" + setting switch
    {
        AgentSetting.Voice => "voice",
        AgentSetting.FirstMessage => "first-message",
        AgentSetting.Avoid => "avoid",
        _ => "fallback",
    };

    /// <summary>?settings=voice and the like, from a link elsewhere (an agent's page).</summary>
    public static AgentSetting? FromQuery(string? value) => value switch
    {
        "voice" => AgentSetting.Voice,
        "first-message" => AgentSetting.FirstMessage,
        "avoid" => AgentSetting.Avoid,
        "fallback" => AgentSetting.Fallback,
        _ => null,
    };
}
