using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Parrot.Application.Payments;
using Parrot.Domain.Entities.Messages;
using Parrot.Infrastructure.Messaging;

namespace Parrot.Infrastructure.Payments;

/// <summary>
/// Finds an order's conversation in the message store: its key and channel from the newest message, and when
/// the customer last wrote from their newest own message. Both reads use the (owner, connection, sender, id)
/// index the inbox uses. System events are left out, as the inbox leaves them out.
/// </summary>
public sealed class MongoPaymentConversationLookup(IMongoClient client, IOptions<MongoDbSettings> options) : IPaymentConversationLookup
{
    private readonly IMongoCollection<MessageDocument> _messages =
        client.GetDatabase(options.Value.Database).GetCollection<MessageDocument>(options.Value.Collection);

    public async Task<PaymentConversation?> FindAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct)
    {
        FilterDefinitionBuilder<MessageDocument> filter = Builders<MessageDocument>.Filter;
        FilterDefinition<MessageDocument> thread = filter.Where(x => x.OwnerUserId == workspaceId && x.ConnectionId == connectionId && x.From == sender)
            & filter.Ne(x => x.Type, "system");

        MessageDocument? newest = await _messages.Find(thread & filter.Ne(x => x.ConversationKey, null))
            .SortByDescending(x => x.Id).Limit(1).FirstOrDefaultAsync(ct);
        if (newest?.ConversationKey is null)
        {
            return null;
        }

        MessageDocument? fromCustomer = await _messages.Find(thread & filter.Ne(x => x.Outgoing, true))
            .SortByDescending(x => x.Id).Limit(1).FirstOrDefaultAsync(ct);
        return new PaymentConversation(
            newest.ConversationKey,
            newest.Platform,
            fromCustomer is null ? null : fromCustomer.SentAt ?? fromCustomer.ReceivedAt,
            fromCustomer?.ContactName ?? newest.ContactName);
    }
}
