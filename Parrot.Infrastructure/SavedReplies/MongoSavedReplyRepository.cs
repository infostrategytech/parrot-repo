using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Parrot.Application.Contracts.SavedReplies;
using Parrot.Application.SavedReplies;
using Parrot.Infrastructure.Messaging;

namespace Parrot.Infrastructure.SavedReplies;

public sealed class MongoSavedReplyRepository : ISavedReplyRepository
{
    private readonly IMongoCollection<SavedReplyDocument> _replies;

    public MongoSavedReplyRepository(IMongoClient client, IOptions<MongoDbSettings> options)
    {
        _replies = client.GetDatabase(options.Value.Database).GetCollection<SavedReplyDocument>("saved_replies");
        _replies.Indexes.CreateOne(new CreateIndexModel<SavedReplyDocument>(
            Builders<SavedReplyDocument>.IndexKeys.Ascending(x => x.BusinessId).Ascending(x => x.Id)));
    }

    public async Task<IReadOnlyList<SavedReplyResponse>> ListAsync(string businessId, string? query, CancellationToken ct)
    {
        FilterDefinition<SavedReplyDocument> filter = Builders<SavedReplyDocument>.Filter.Eq(x => x.BusinessId, businessId);
        if (query is not null)
        {
            FilterDefinition<SavedReplyDocument> keyword = Builders<SavedReplyDocument>.Filter.Or(
                Builders<SavedReplyDocument>.Filter.Regex(x => x.Title, new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(query), "i")),
                Builders<SavedReplyDocument>.Filter.Regex(x => x.Body, new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(query), "i")));
            filter &= keyword;
        }
        List<SavedReplyDocument> docs = await _replies.Find(filter).SortBy(x => x.Title).ToListAsync(ct);
        return docs.Select(ToResponse).ToList();
    }

    public async Task<SavedReplyResponse> AddAsync(string businessId, string createdByUserId, string title, string body, CancellationToken ct)
    {
        SavedReplyDocument doc = new()
        {
            Id = ObjectId.GenerateNewId(),
            BusinessId = businessId,
            CreatedByUserId = createdByUserId,
            Title = title,
            Body = body,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        await _replies.InsertOneAsync(doc, cancellationToken: ct);
        return ToResponse(doc);
    }

    public async Task<SavedReplyResponse?> UpdateAsync(string businessId, string id, string title, string body, CancellationToken ct)
    {
        if (!ObjectId.TryParse(id, out ObjectId objectId)) return null;
        DateTime now = DateTime.UtcNow;
        FindOneAndUpdateOptions<SavedReplyDocument> options = new() { ReturnDocument = ReturnDocument.After };
        SavedReplyDocument? updated = await _replies.FindOneAndUpdateAsync(
            x => x.Id == objectId && x.BusinessId == businessId,
            Builders<SavedReplyDocument>.Update.Set(x => x.Title, title).Set(x => x.Body, body).Set(x => x.UpdatedAt, now),
            options, ct);
        return updated is null ? null : ToResponse(updated);
    }

    public async Task<bool> DeleteAsync(string businessId, string id, CancellationToken ct)
    {
        if (!ObjectId.TryParse(id, out ObjectId objectId)) return false;
        DeleteResult result = await _replies.DeleteOneAsync(x => x.Id == objectId && x.BusinessId == businessId, ct);
        return result.DeletedCount > 0;
    }

    private static SavedReplyResponse ToResponse(SavedReplyDocument d) =>
        new(d.Id.ToString(), d.Title, d.Body, d.CreatedByUserId,
            DateTime.SpecifyKind(d.CreatedAt, DateTimeKind.Utc),
            DateTime.SpecifyKind(d.UpdatedAt, DateTimeKind.Utc));
}

[BsonIgnoreExtraElements]
internal sealed class SavedReplyDocument
{
    [BsonId]
    public ObjectId Id { get; set; }
    public string BusinessId { get; set; } = "";
    public string CreatedByUserId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
