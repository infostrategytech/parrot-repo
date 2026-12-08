using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// "Agents involved", as on the web (designer, 6 December 2026): a super agent answers every message in the background
/// and asks the business's agents for what it needs; the faces on a reply are the agents whose answers it used, one or
/// several. A tap on them lists each one: its face, name and job, what it was asked, what it answered (long answers
/// fold), and a way to its page. A reply from an older API, with names only, lists the faces and names.
/// </summary>
public partial class ConversationPage
{
    [Inject] private MobileAgents Agents { get; set; } = default!;

    // About four lines of the sheet's width; longer answers fold, so three agents fit without much scrolling.
    private const int FoldAt = 180;
    private readonly HashSet<string> _unfolded = [];

    private void ShowAgents(InboxChatMessage message)
    {
        _unfolded.Clear();
        ShowInvolved(message);
        // For each agent's job and its page. Once a session; the list fills in when it arrives.
        if (!Agents.Loaded) _ = InvokeAsync(async () => { await Agents.LoadAsync(); StateHasChanged(); });
    }

    // The business's own agent, by id and then by name; one the AI service named that isn't set up here has neither.
    private AiAgent? KnownAgent(InboxAuthorIdentity agent) =>
        Agents.Find(agent.Id) ?? Agents.All.FirstOrDefault(each => string.Equals(each.Name, agent.Name, StringComparison.OrdinalIgnoreCase));

    private void ToggleAnswer(string id) { if (!_unfolded.Remove(id)) _unfolded.Add(id); }

    private void OpenAgent(AiAgent agent)
    {
        _agentSheetOpen = false;
        Nav.NavigateTo(MobileRoutes.AgentPage(agent.Id));
    }
}
