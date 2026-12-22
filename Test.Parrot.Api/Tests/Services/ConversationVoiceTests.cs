using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using Moq;
using Parrot.Application.Conversations;
using Parrot.Application.Integrations;
using Parrot.Application.Logging;
using Parrot.Application.Messaging;
using Parrot.Application.Storage;
using Parrot.Domain.Entities;
using Parrot.Domain.Entities.Messages;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;
using Parrot.Infrastructure.SocialMediaIntegrations;
using Test.Parrot.Api.Tests.Services.Messaging;

namespace Test.Parrot.Api.Tests.Services;

/// <summary>Outbound voice notes: storage, channel routing, failure, and channel restrictions.</summary>
public class ConversationVoiceTests
{
    private const string Owner = "owner";
    private const string Recipient = "2348012345678";

    private readonly WhatsAppConnection _connection = new()
    {
        WorkspaceId = Owner, Name = "Test", VerifyTokenEncrypted = "encrypted",
        PhoneNumberId = "123", WhatsAppBusinessAccountId = "456", WebhookVerifiedAt = DateTime.UtcNow,
    };
    private readonly Mock<IWhatsAppConnectionRepository> _connections = new();
    private readonly Mock<IWhatsAppSender> _sender = new();
    private readonly MemoryStore _store = new();
    private readonly CountingSequence _sequence = new();
    private readonly IWhatsAppTokenProtector _protector = new WhatsAppTokenProtector(new EphemeralDataProtectionProvider());

    private const string PageId = "185860297939218";
    private const string Psid = "6215837091842310";
    private readonly FacebookConnection _page = new()
    {
        WorkspaceId = Owner, VerifyTokenEncrypted = "encrypted", PageId = PageId, PageName = "Oma's Kitchen",
        WebhookVerifiedAt = DateTime.UtcNow, AccessTokenEncrypted = "enc:page-token",
    };
    private readonly Mock<IFacebookConnectionRepository> _pages = new();
    private readonly Mock<IFacebookSender> _facebookSender = new();
    private readonly Mock<IInstagramConnectionRepository> _instagramAccounts = new();
    private readonly Mock<IInstagramSender> _instagramSender = new();
    private readonly Mock<IPrivateObjectStorage> _media = new();

    private sealed class PageProtector : IFacebookCredentialProtector
    {
        public string Protect(string value) => $"enc:{value}";
        public string Unprotect(string protectedValue) => protectedValue[4..];
    }
    private sealed class AccountProtector : IInstagramCredentialProtector
    {
        public string Protect(string value) => $"enc:{value}";
        public string Unprotect(string protectedValue) => protectedValue[4..];
    }

    public ConversationVoiceTests() => _connection.AccessTokenEncrypted = _protector.Protect("connection-token");

    private ConversationService Create()
    {
        _connections.Setup(x => x.GetByOwnerAndIdAsync(Owner, _connection.Id)).ReturnsAsync(_connection);
        _pages.Setup(x => x.GetByOwnerAsync(Owner, It.IsAny<CancellationToken>())).ReturnsAsync(_page);
        return new ConversationService(_store, _connections.Object, _sender.Object,
            _protector, _sequence, _pages.Object, _facebookSender.Object, new PageProtector(),
            _instagramAccounts.Object, _instagramSender.Object, new AccountProtector(), mediaStorage: _media.Object);
    }

    private static MessageDocument WhatsAppIncoming(DateTime sentAt) => new WhatsAppMessageDocument
    {
        MessageId = "wa:incoming", OwnerUserId = Owner, Platform = MessagingPlatform.WhatsApp,
        ExternalAccountId = "456", ChannelId = "123", ChannelDisplayName = "", From = Recipient,
        Timestamp = "0", Type = "text", SentAt = sentAt, ReceivedAt = sentAt,
        ConversationKey = "wa:456:2348012345678", Sequence = 1, Receiver = "123",
    };

    private static MessageDocument PageIncoming(DateTime sentAt) => new FacebookMessageDocument
    {
        MessageId = "fb:incoming", OwnerUserId = Owner, Platform = MessagingPlatform.Facebook,
        ExternalAccountId = PageId, ChannelId = PageId, ChannelDisplayName = "", From = Psid,
        Timestamp = "0", Type = "text", SentAt = sentAt, ReceivedAt = sentAt,
        ConversationKey = $"facebook:{PageId}:{Psid}", Sequence = 1, Receiver = PageId,
    };

    private static MessageDocument InstagramIncoming(DateTime sentAt) => new InstagramMessageDocument
    {
        MessageId = "ig:incoming", OwnerUserId = Owner, Platform = MessagingPlatform.Instagram,
        ExternalAccountId = "ig123", ChannelId = "ig123", ChannelDisplayName = "", From = Psid,
        Timestamp = "0", Type = "text", SentAt = sentAt, ReceivedAt = sentAt,
        ConversationKey = $"instagram:ig123:{Psid}", Sequence = 1, Receiver = "ig123",
    };

    private static OutgoingFile AudioFile(string contentType = "audio/ogg") =>
        new("voice.ogg", contentType, 4096, () => new MemoryStream(new byte[4096]));

    // ── Happy paths ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task AVoiceNote_ForAWhatsAppCustomer_IsStoredAsVoiceKind_AndSentAsAudio()
    {
        _store.LastIncoming = WhatsAppIncoming(DateTime.UtcNow);
        _sender.Setup(x => x.SendMediaAsync("123", "connection-token", Recipient, "audio",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync("wamid.voice1");

        ConversationMessage sent = await Create().SendVoiceAsync(Owner, _connection.Id, Recipient, Guid.NewGuid(), AudioFile(), default);

        Assert.Equal("accepted", sent.Status);
        MessageAttachment kept = Assert.Single(_store.Messages[sent.Id].Attachments!);
        Assert.Equal("voice", kept.Kind);     // stored as voice for the inbox player
        Assert.Equal("audio", _store.Messages[sent.Id].Type);  // WhatsApp message type
        _media.Verify(x => x.PutAsync(kept.StorageKey!, It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendVoiceAsync_ByATeammate_KeepsWhoSentIt()
    {
        _store.LastIncoming = WhatsAppIncoming(DateTime.UtcNow);
        _sender.Setup(x => x.SendMediaAsync("123", "connection-token", Recipient, "audio",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync("wamid.voice1");

        ConversationMessage sent = await Create().SendVoiceAsync(Owner, _connection.Id, Recipient, Guid.NewGuid(), AudioFile(), default, sentBy: "user-ada");

        Assert.Equal("user-ada", _store.Messages[sent.Id].SentByUserId);
    }

    [Fact]
    public async Task AVoiceNote_ForAMessengerCustomer_IsStoredAsVoiceKind_AndSentAsAudio()
    {
        _connections.Setup(x => x.GetByOwnerAndIdAsync(Owner, It.IsAny<Guid>())).ReturnsAsync((WhatsAppConnection?)null);
        _store.LastIncoming = PageIncoming(DateTime.UtcNow);
        _facebookSender.Setup(x => x.SendMediaAsync(PageId, "page-token", Psid, "audio",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("m_voice1");

        ConversationMessage sent = await Create().SendVoiceAsync(Owner, _page.Id, Psid, Guid.NewGuid(), AudioFile(), default);

        Assert.Equal("accepted", sent.Status);
        MessageAttachment kept = Assert.Single(_store.Messages[sent.Id].Attachments!);
        Assert.Equal("voice", kept.Kind);
        Assert.Equal("audio", _store.Messages[sent.Id].Type);
    }

    // ── Validation ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("text/plain")]
    [InlineData("image/png")]
    [InlineData("application/pdf")]
    [InlineData("video/mp4")]
    public async Task AVoiceSend_WithANonAudioMimeType_IsRefused(string contentType)
    {
        _store.LastIncoming = WhatsAppIncoming(DateTime.UtcNow);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Create().SendVoiceAsync(Owner, _connection.Id, Recipient, Guid.NewGuid(), AudioFile(contentType), default));
        _sender.Verify(x => x.SendMediaAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AVoiceNote_ForAnInstagramCustomer_IsStoredAsVoiceKind_AndSentAsAudio()
    {
        InstagramConnection account = new()
        {
            WorkspaceId = Owner, AccountId = "ig123", WebhookVerifiedAt = DateTime.UtcNow,
            VerifyTokenEncrypted = "encrypted", AccessTokenEncrypted = "enc:ig-token",
        };
        _instagramAccounts.Setup(x => x.GetByOwnerAsync(Owner, It.IsAny<CancellationToken>())).ReturnsAsync(account);
        _connections.Setup(x => x.GetByOwnerAndIdAsync(Owner, account.Id)).ReturnsAsync((WhatsAppConnection?)null);
        _instagramSender.Setup(x => x.SendMediaAsync("ig123", "ig-token", Psid, "audio",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("m_ig_voice1");
        _store.LastIncoming = InstagramIncoming(DateTime.UtcNow);

        ConversationMessage sent = await Create().SendVoiceAsync(Owner, account.Id, Psid, Guid.NewGuid(), AudioFile(), default);

        Assert.Equal("accepted", sent.Status);
        MessageAttachment kept = Assert.Single(_store.Messages[sent.Id].Attachments!);
        Assert.Equal("voice", kept.Kind);
        Assert.Equal("audio", _store.Messages[sent.Id].Type);
    }

    [Fact]
    public async Task AVoiceSend_WhenTheChannelFails_StoresTheMessageAsFailed()
    {
        _store.LastIncoming = WhatsAppIncoming(DateTime.UtcNow);
        _sender.Setup(x => x.SendMediaAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new WhatsAppRejectedException("131047"));

        ConversationMessage sent = await Create().SendVoiceAsync(Owner, _connection.Id, Recipient, Guid.NewGuid(), AudioFile(), default);

        Assert.Equal("failed", sent.Status);
        Assert.Equal("failed", _store.Messages[sent.Id].SendStatus);
    }

    [Fact]
    public async Task AVoiceSend_WithTheSameRequestId_ReturnsTheStoredResult()
    {
        _store.LastIncoming = WhatsAppIncoming(DateTime.UtcNow);
        _sender.Setup(x => x.SendMediaAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("wamid.v1");

        Guid requestId = Guid.NewGuid();
        ConversationMessage first = await Create().SendVoiceAsync(Owner, _connection.Id, Recipient, requestId, AudioFile(), default);
        ConversationMessage second = await Create().SendVoiceAsync(Owner, _connection.Id, Recipient, requestId, AudioFile(), default);

        Assert.Equal(first.Id, second.Id);
        _sender.Verify(x => x.SendMediaAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── In-memory store (mirrors the one in ConversationServiceTests) ────────────

    private sealed class MemoryStore : IConversationStore
    {
        public ConcurrentDictionary<string, MessageDocument> Messages { get; } = new();
        public MessageDocument? LastIncoming { get; set; }
        public Task<MessageDocument?> FindRequestAsync(string owner, Guid request, CancellationToken ct) =>
            Task.FromResult(Messages.GetValueOrDefault(ConversationService.RequestKey(owner, request)));
        public Task<bool> ReserveAsync(MessageDocument message, CancellationToken ct) => Task.FromResult(Messages.TryAdd(message.MessageId, message));
        public Task CompleteAsync(string id, string status, string? providerId, CancellationToken ct)
        {
            Messages[id].SendStatus = status; Messages[id].ProviderMessageId = providerId;
            return Task.CompletedTask;
        }
        public Task<MessageDocument?> LatestIncomingAsync(string owner, Guid connection, string sender, CancellationToken ct) => Task.FromResult(LastIncoming);
        public Task<bool> FailPendingAsync(string id, CancellationToken ct) { Messages[id].SendStatus = "failed"; return Task.FromResult(true); }
        public Task<IReadOnlyList<ConversationSummary>> ListAsync(string owner, int skip, int take, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<ConversationSummary>> FindAsync(string owner, IReadOnlyCollection<(Guid Connection, string Sender)> conversations, CancellationToken ct) => throw new NotImplementedException();
        public Task<MessagePage> ReadAsync(string owner, Guid connection, string sender, string? before, CancellationToken ct) => throw new NotImplementedException();
        public Task<MediaPage> ListMediaAsync(string owner, Guid connection, string sender, string? before, CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class CountingSequence : IConversationSequence
    {
        private long _n;
        public Task<long> NextAsync(string key, CancellationToken ct) => Task.FromResult(Interlocked.Increment(ref _n));
    }
}
