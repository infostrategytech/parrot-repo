using Parrot.Application.Contracts.SavedReplies;
using Parrot.Application.SavedReplies;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Tools;

namespace Test.Parrot.Api.Tests.Services;

public class SavedReplyServiceTests
{
    private const string BusinessId = "biz-001";
    private const string UserId = "user-001";

    private readonly FakeRepo _repo = new();
    private SavedReplyService Create() => new(_repo, new NullAppLogger<SavedReplyService>());

    // ── Create ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateAsync_WithValidInput_ReturnsSavedReply()
    {
        SavedReplyResponse result = await Create().CreateAsync(BusinessId, UserId,
            new SavedReplyRequest("Hello", "Hello, how can I help?"), default);

        Assert.Equal("Hello", result.Title);
        Assert.Equal("Hello, how can I help?", result.Body);
        Assert.Equal(UserId, result.CreatedByUserId);
        Assert.Single(_repo.All);
    }

    [Fact]
    public async Task CreateAsync_TrimsWhitespace()
    {
        SavedReplyResponse result = await Create().CreateAsync(BusinessId, UserId,
            new SavedReplyRequest("  Greeting  ", "  Hi there  "), default);

        Assert.Equal("Greeting", result.Title);
        Assert.Equal("Hi there", result.Body);
    }

    [Theory]
    [InlineData("", "body")]
    [InlineData("   ", "body")]
    [InlineData("title", "")]
    [InlineData("title", "   ")]
    public async Task CreateAsync_WithBlankTitleOrBody_ThrowsValidation(string title, string body)
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest(title, body), default));
    }

    [Fact]
    public async Task CreateAsync_WithTitleOverLimit_ThrowsValidation()
    {
        string longTitle = new('x', SavedReplyService.MaxTitleLength + 1);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest(longTitle, "body"), default));
    }

    [Fact]
    public async Task CreateAsync_WithBodyOverLimit_ThrowsValidation()
    {
        string longBody = new('x', SavedReplyService.MaxBodyLength + 1);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest("title", longBody), default));
    }

    // ── List ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListAsync_ReturnsOnlyThisWorkspace()
    {
        await Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest("Mine", "body"), default);
        await Create().CreateAsync("other-biz", UserId, new SavedReplyRequest("Theirs", "body"), default);

        IReadOnlyList<SavedReplyResponse> results = await Create().ListAsync(BusinessId, null, default);

        Assert.Single(results);
        Assert.Equal("Mine", results[0].Title);
    }

    [Fact]
    public async Task ListAsync_WithQuery_FiltersResults()
    {
        await Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest("Greeting", "Hello there"), default);
        await Create().CreateAsync(BusinessId, UserId, new SavedReplyRequest("Closing", "Goodbye"), default);

        IReadOnlyList<SavedReplyResponse> results = await Create().ListAsync(BusinessId, "hello", default);

        Assert.Single(results);
        Assert.Equal("Greeting", results[0].Title);
    }

    // ── Update ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateAsync_UpdatesTitleAndBody()
    {
        SavedReplyResponse created = await Create().CreateAsync(BusinessId, UserId,
            new SavedReplyRequest("Old title", "Old body"), default);

        SavedReplyResponse updated = await Create().UpdateAsync(BusinessId, created.Id,
            new SavedReplyRequest("New title", "New body"), default);

        Assert.Equal("New title", updated.Title);
        Assert.Equal("New body", updated.Body);
    }

    [Fact]
    public async Task UpdateAsync_WithUnknownId_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Create().UpdateAsync(BusinessId, "000000000000000000000000", new SavedReplyRequest("t", "b"), default));
    }

    [Fact]
    public async Task UpdateAsync_AnotherWorkspacesReply_ThrowsNotFound()
    {
        SavedReplyResponse other = await Create().CreateAsync("other-biz", "u",
            new SavedReplyRequest("title", "body"), default);

        // Existance of a reply in another workspace must look identical to not existing.
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Create().UpdateAsync(BusinessId, other.Id, new SavedReplyRequest("t", "b"), default));
    }

    // ── Delete ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteAsync_RemovesReply()
    {
        SavedReplyResponse created = await Create().CreateAsync(BusinessId, UserId,
            new SavedReplyRequest("title", "body"), default);

        await Create().DeleteAsync(BusinessId, created.Id, default);

        Assert.Empty(_repo.All.Where(r => r.BusinessId == BusinessId));
    }

    [Fact]
    public async Task DeleteAsync_WithUnknownId_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Create().DeleteAsync(BusinessId, "000000000000000000000000", default));
    }

    [Fact]
    public async Task DeleteAsync_AnotherWorkspacesReply_ThrowsNotFound()
    {
        SavedReplyResponse other = await Create().CreateAsync("other-biz", "u",
            new SavedReplyRequest("title", "body"), default);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            Create().DeleteAsync(BusinessId, other.Id, default));
    }

    // ── Fake repository ─────────────────────────────────────────────────────────

    private sealed class FakeRepo : ISavedReplyRepository
    {
        public List<FakeRecord> All { get; } = [];
        private int _nextId;

        public Task<IReadOnlyList<SavedReplyResponse>> ListAsync(string businessId, string? query, CancellationToken ct)
        {
            IEnumerable<FakeRecord> rows = All.Where(r => r.BusinessId == businessId);
            if (query is not null)
                rows = rows.Where(r => r.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                                    || r.Body.Contains(query, StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<SavedReplyResponse> result = [.. rows.OrderBy(r => r.Title).Select(r => r.ToResponse())];
            return Task.FromResult(result);
        }

        public Task<SavedReplyResponse> AddAsync(string businessId, string createdByUserId, string title, string body, CancellationToken ct)
        {
            FakeRecord record = new((_nextId++).ToString(), businessId, createdByUserId, title, body, DateTime.UtcNow);
            All.Add(record);
            return Task.FromResult(record.ToResponse());
        }

        public Task<SavedReplyResponse?> UpdateAsync(string businessId, string id, string title, string body, CancellationToken ct)
        {
            FakeRecord? record = All.FirstOrDefault(r => r.Id == id && r.BusinessId == businessId);
            if (record is null) return Task.FromResult<SavedReplyResponse?>(null);
            All[All.IndexOf(record)] = record with { Title = title, Body = body, UpdatedAt = DateTime.UtcNow };
            return Task.FromResult<SavedReplyResponse?>(All.First(r => r.Id == id).ToResponse());
        }

        public Task<bool> DeleteAsync(string businessId, string id, CancellationToken ct)
        {
            FakeRecord? record = All.FirstOrDefault(r => r.Id == id && r.BusinessId == businessId);
            if (record is null) return Task.FromResult(false);
            All.Remove(record);
            return Task.FromResult(true);
        }
    }

    private sealed record FakeRecord(string Id, string BusinessId, string CreatedByUserId, string Title, string Body, DateTime CreatedAt)
    {
        public DateTime UpdatedAt { get; init; } = CreatedAt;
        public SavedReplyResponse ToResponse() => new(Id, Title, Body, CreatedByUserId, CreatedAt, UpdatedAt);
    }
}
