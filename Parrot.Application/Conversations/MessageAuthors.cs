using Microsoft.AspNetCore.Identity;
using Parrot.Application.Models;

namespace Parrot.Application.Conversations;

/// <summary>
/// Names the teammates who sent replies from the inbox, from their profile's first and last name, at the time of
/// reading: a renamed teammate shows their new name on older replies too. The ids come from the workspace's own
/// stored replies, so nothing outside the caller's workspace is looked up.
/// </summary>
public sealed class MessageAuthors(UserManager<ApplicationUser> users)
{
    public async Task<MessagePage> NameAsync(MessagePage page, CancellationToken ct)
    {
        Dictionary<string, string?> names = await NamesAsync(page.Messages, ct);
        return names.Count == 0 ? page : page with { Messages = [.. page.Messages.Select(m => Named(m, names))] };
    }

    public async Task<ConversationMessage> NameAsync(ConversationMessage message, CancellationToken ct) =>
        Named(message, await NamesAsync([message], ct));

    // One lookup per teammate on the page: a page holds a few at most.
    private async Task<Dictionary<string, string?>> NamesAsync(IEnumerable<ConversationMessage> messages, CancellationToken ct)
    {
        Dictionary<string, string?> names = [];
        foreach (string id in messages.Where(IsTeammates).Select(m => m.Author!.Id).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            names[id] = await users.FindByIdAsync(id) is { } user ? FullName(user) : null;
        }
        return names;
    }

    // A teammate with no name in their profile, or no longer found, shows as the business does today.
    private static ConversationMessage Named(ConversationMessage message, IReadOnlyDictionary<string, string?> names) =>
        !IsTeammates(message) || !names.TryGetValue(message.Author!.Id, out string? name) ? message
        : message with { Author = name is null ? null : message.Author with { Name = name } };

    // An agent's question carries the agent as its author: only a teammate's reply is looked up.
    private static bool IsTeammates(ConversationMessage message) => message is { Kind: "human", Author: not null };

    private static string? FullName(ApplicationUser user)
    {
        string name = $"{user.FirstName?.Trim()} {user.LastName?.Trim()}".Trim();
        return name.Length == 0 ? null : name;
    }
}
