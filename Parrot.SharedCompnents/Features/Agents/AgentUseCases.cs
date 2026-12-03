using System.Text.RegularExpressions;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>
/// The jobs an agent can be created for (agent setup, Concept B, 13 October
/// 2026): what a small business hires an assistant to do on its chats. Each
/// maps to one of the roles the settings already know, for its sensible
/// defaults, and suggests what to try it with. One job per agent; an owner
/// can have several agents.
/// </summary>
public sealed record AgentUseCase(
    string Id,
    string Name,
    string Does,
    IconName Icon,
    AgentRoleTemplate Role,
    IReadOnlyList<string> TryWith)
{
    public const string Custom = "custom";

    public static readonly IReadOnlyList<AgentUseCase> All =
    [
        new("support", "Customer support", "Answers questions about what you sell, prices, delivery and opening hours.",
            IconName.RiCustomerService2Fill, AgentRoleTemplate.Support,
            ["How much is delivery?", "What time do you open?", "I'm not happy with my order"]),
        new("sales", "Sales & orders", "Helps customers choose, takes their order and shares how to pay.",
            IconName.RiShoppingBag3Fill, AgentRoleTemplate.Sales,
            ["I'd like to order 2 kaftans", "Can I get a discount?", "How do I pay?"]),
        new("tracking", "Order tracking", "Tells customers where their order is and when it will arrive.",
            IconName.RiTruckFill, AgentRoleTemplate.Orders,
            ["Where is my order?", "My order is late", "Can I change my delivery address?"]),
        new("bookings", "Bookings & appointments", "Books customers in at a time that suits them, and reminds them.",
            IconName.RiCalendarCheckFill, AgentRoleTemplate.Custom,
            ["Can I book for Saturday?", "I need to cancel my appointment", "What times are free tomorrow?"]),
        new("followups", "Follow-ups", "Reminds customers who asked about something but didn't buy.",
            IconName.RiRefreshFill, AgentRoleTemplate.Sales,
            ["I'm still thinking about it", "Is it still available?", "Can you do a better price?"]),
        new(Custom, "Something else", "Describe the job in your own words.",
            IconName.RiEditFill, AgentRoleTemplate.Custom,
            ["Hi, can you help me?", "How much is it?", "I want to speak to someone"]),
    ];

    public static AgentUseCase? Of(string? id) => All.FirstOrDefault(useCase => useCase.Id == id);

    /// <summary>The job as owners read it: its name, or the owner's own for Something else.</summary>
    public static string NameOf(AgentSettings settings) =>
        settings.UseCase != Custom && Of(settings.UseCase) is { } useCase ? useCase.Name
        : settings.Role != AgentRoleTemplate.Custom && settings.UseCase is null ? AgentRole.Of(settings.Role).Name
        : string.IsNullOrWhiteSpace(settings.CustomRole) ? "Your own job" : settings.CustomRole.Trim();
}

/// <summary>
/// What creating an agent from a job description sets: its job and kind of
/// business, the defaults its job brings (as choosing a role does in Concept
/// A), and the switches its job description implies, so setup asks none.
/// Every one of them can be changed on the agent's page.
/// </summary>
public static class AgentBriefDefaults
{
    public static void Apply(AgentForm form, AgentUseCase useCase, string customJob, string? industry, string website, AgentBrief brief)
    {
        var settings = form.Settings;
        settings.Role = useCase.Role;
        form.HasRole = true;
        settings.UseDefaultsFor(useCase.Role);
        settings.UseCase = useCase.Id;
        settings.Industry = industry;
        settings.Website = website.Trim();
        settings.Brief = brief.Copy();
        settings.CustomRole = useCase.Id == AgentUseCase.Custom ? customJob.Trim()
            : useCase.Role == AgentRoleTemplate.Custom ? useCase.Name
            : string.Empty;
        if (useCase.Id == "tracking") settings.CanCheckOrders = true;
        if (useCase.Id is "sales" or "followups") settings.CanRecommend = true;
        form.Job = brief.Job.Trim();

        Follow(settings, brief.Sentences());
    }

    /// <summary>
    /// The settings the job description's sentences decide, both ways, so the
    /// two never disagree: "Never give discounts" turns discounts off, "Small
    /// discounts are fine" turns them on; "Pass refund requests to me" keeps
    /// refunds with the owner; "Bring me in when a customer is upset" (or a big
    /// order comes in, or it can't answer) turns that handover on. Settings the
    /// sentences don't speak to stay as they are.
    /// </summary>
    public static void Follow(AgentSettings settings, IEnumerable<string> sentences)
    {
        foreach (var sentence in sentences)
        {
            var never = Never.IsMatch(sentence);
            var callMe = CallMe.IsMatch(sentence);
            var allows = !never && !callMe && Allows.IsMatch(sentence);
            if (Regex.IsMatch(sentence, @"\bdiscounts?\b", RegexOptions.IgnoreCase))
            {
                if (never || callMe) settings.CanOfferDiscounts = false;
                else if (allows) settings.CanOfferDiscounts = true;
            }
            if (Regex.IsMatch(sentence, @"\brefunds?\b", RegexOptions.IgnoreCase))
            {
                if (never || callMe) settings.CanApproveRefunds = false;
                else if (allows) settings.CanApproveRefunds = true;
            }
            if (!callMe) continue;
            if (Regex.IsMatch(sentence, @"\b(upset|angry|complain\w*)\b", RegexOptions.IgnoreCase)) settings.HandOverWhenUpset = true;
            if (Regex.IsMatch(sentence, @"\b(big|large|bulk)\s+orders?\b", RegexOptions.IgnoreCase)) settings.HandOverBigOrders = true;
            if (Regex.IsMatch(sentence, @"\b(can'?t|cannot) answer\b|\bdon'?t know\b", RegexOptions.IgnoreCase)) settings.HandOverAfterMisses = true;
        }
    }

    private static readonly Regex Never = new(@"\b(never|don'?t|do not|without asking)\b", RegexOptions.IgnoreCase);
    private static readonly Regex CallMe = new(@"\b(bring me in|tell me|call me|let me know|alert me|pass (it|them|refund requests|the customer|customers)? ?(on )?to me)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Allows = new(@"\b(fine|okay|ok|can|may|allowed|approve|offer|give)\b", RegexOptions.IgnoreCase);
}

/// <summary>The settings a job description decides, as they were (for Undo).</summary>
public sealed record AgentBriefRules(bool CanOfferDiscounts, bool CanApproveRefunds, bool HandOverWhenUpset, bool HandOverAfterMisses, bool HandOverBigOrders)
{
    public static AgentBriefRules Of(AgentSettings settings) =>
        new(settings.CanOfferDiscounts, settings.CanApproveRefunds, settings.HandOverWhenUpset, settings.HandOverAfterMisses, settings.HandOverBigOrders);

    public void Restore(AgentSettings settings)
    {
        settings.CanOfferDiscounts = CanOfferDiscounts;
        settings.CanApproveRefunds = CanApproveRefunds;
        settings.HandOverWhenUpset = HandOverWhenUpset;
        settings.HandOverAfterMisses = HandOverAfterMisses;
        settings.HandOverBigOrders = HandOverBigOrders;
    }
}
