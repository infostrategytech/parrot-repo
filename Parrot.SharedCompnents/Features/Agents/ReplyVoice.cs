namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>
/// How the business's replies sound, set once for the workspace (designer, 10 December 2026). The super agent writes
/// every reply, so tone, length, emoji, the first message and words to avoid belong to the business, not to each
/// agent; each agent keeps its job, what it knows and can do, its limits and who it brings in.
/// </summary>
public sealed record ReplyVoice(AgentVoicePreset Tone, AgentResponseLength Length, AgentEmojiUsage Emoji, string Greeting, IReadOnlyList<string> AvoidPhrases)
{
    public static ReplyVoice Default { get; } = new(AgentVoicePreset.Warm, AgentResponseLength.Balanced, AgentEmojiUsage.Light, "", []);

    public static string ToneName(AgentVoicePreset tone) => tone switch { AgentVoicePreset.Professional => "Professional", AgentVoicePreset.Upbeat => "Upbeat", _ => "Warm" };
    public static string LengthName(AgentResponseLength length) => length switch { AgentResponseLength.Concise => "Short", AgentResponseLength.Detailed => "Detailed", _ => "Balanced" };
    public static string EmojiName(AgentEmojiUsage emoji) => emoji switch { AgentEmojiUsage.None => "No emoji", AgentEmojiUsage.Expressive => "More emoji", _ => "A little emoji" };

    /// <summary>"Warm · Balanced · A little emoji", the voice in a line.</summary>
    public string Summary => $"{ToneName(Tone)} · {LengthName(Length)} · {EmojiName(Emoji)}";
}

/// <summary>Who a handover goes to when no agent's own rule covers it, or the people it names aren't available.</summary>
public enum HandoverFallback { Owner, Team }

/// <summary>
/// The demo's copy of the workspace voice and the handover fallback, kept while the app is open. The real app keeps the
/// voice on the AI service (<see cref="ReplySettingsWire"/>); the AI service keeps no workspace handover fallback.
/// </summary>
public static class ReplyVoiceDemo
{
    public static ReplyVoice Voice { get; private set; } = ReplyVoice.Default;
    public static HandoverFallback Fallback { get; private set; } = HandoverFallback.Owner;
    public static event Action? Changed;

    public static void Save(ReplyVoice voice) { Voice = voice; Changed?.Invoke(); }
    public static void SaveFallback(HandoverFallback fallback) { Fallback = fallback; Changed?.Invoke(); }
}

/// <summary>
/// The sample conversation the voice is shown on: a customer's question and the reply the business would send, in
/// each tone and length, with emoji as chosen. Written for a seller of adire in Lagos, as most of our users sell.
/// </summary>
public static class ReplyVoiceSamples
{
    public const string Question = "Hi! Is the blue adire still available in 6 yards?";

    private static readonly Dictionary<(AgentVoicePreset, AgentResponseLength), string> Replies = new()
    {
        [(AgentVoicePreset.Warm, AgentResponseLength.Concise)] = "Yes, it is! 6 yards of the blue adire is ₦18,000. Shall I keep one for you?",
        [(AgentVoicePreset.Warm, AgentResponseLength.Balanced)] = "Yes, it's still available! 6 yards of the blue adire is ₦18,000, and each piece is hand-dyed here in Lagos. Shall I keep one for you?",
        [(AgentVoicePreset.Warm, AgentResponseLength.Detailed)] = "Yes, it's still available! 6 yards of the blue adire is ₦18,000. Each piece is hand-dyed here in Lagos, so the pattern is a little different every time. We deliver anywhere in Lagos in 1–2 days. Shall I keep one for you?",
        [(AgentVoicePreset.Professional, AgentResponseLength.Concise)] = "Yes, the blue adire is available in 6 yards at ₦18,000. Would you like to place an order?",
        [(AgentVoicePreset.Professional, AgentResponseLength.Balanced)] = "Yes, the blue adire is available in 6 yards at ₦18,000. Each piece is hand-dyed in Lagos. Would you like to place an order?",
        [(AgentVoicePreset.Professional, AgentResponseLength.Detailed)] = "Yes, the blue adire is available in 6 yards at ₦18,000. Each piece is hand-dyed in Lagos, so patterns vary slightly. Delivery within Lagos takes 1–2 business days. Would you like to place an order?",
        [(AgentVoicePreset.Upbeat, AgentResponseLength.Concise)] = "Good news, it's in stock! 6 yards of the blue adire is ₦18,000. Want me to set one aside?",
        [(AgentVoicePreset.Upbeat, AgentResponseLength.Balanced)] = "Good news, it's in stock! 6 yards of the blue adire is ₦18,000, and every piece is hand-dyed right here in Lagos. Want me to set one aside?",
        [(AgentVoicePreset.Upbeat, AgentResponseLength.Detailed)] = "Good news, it's in stock! 6 yards of the blue adire is ₦18,000. Every piece is hand-dyed right here in Lagos, so yours will be one of a kind. We can get it to you anywhere in Lagos in 1–2 days. Want me to set one aside?",
    };

    /// <summary>The reply in this voice. Emoji: none, one at the end, or a few through it.</summary>
    public static string Reply(ReplyVoice voice)
    {
        var text = Replies[(voice.Tone, voice.Length)];
        return voice.Emoji switch
        {
            AgentEmojiUsage.None => text,
            AgentEmojiUsage.Expressive => text.Replace("!", voice.Tone == AgentVoicePreset.Professional ? "." : "! 🎉", StringComparison.Ordinal).Replace("hand-dyed", "hand-dyed ✨", StringComparison.Ordinal) + " 💙",
            _ => text + (voice.Tone switch { AgentVoicePreset.Professional => " 🙂", AgentVoicePreset.Upbeat => " ✨", _ => " 😊" }),
        };
    }

    /// <summary>The first message, when the owner wrote one; otherwise none is shown (the agent writes one for its job).</summary>
    public static string? Greeting(ReplyVoice voice) => string.IsNullOrWhiteSpace(voice.Greeting) ? null : voice.Greeting.Trim();

    /// <summary>Common phrases owners don't want said, offered as suggestions.</summary>
    public static IReadOnlyList<string> AvoidSuggestions { get; } = ["Calm down", "That's not our fault", "As I said", "Sorry for the inconvenience", "Cheap"];
}
