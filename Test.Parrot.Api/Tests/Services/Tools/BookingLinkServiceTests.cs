using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Calendly booking links: only the workspace's own active Calendly connection is used; a workspace with no connection
// or a pending one answers "not connected"; token problems mark the connection NeedsAttention.
public sealed class BookingLinkServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeCalendlyAccessTokens _tokens = new();
    private readonly FakeCalendlyClient _calendly = new();

    private static readonly CalendlyConnectionSettings ActiveSettings = new()
    {
        UserUri = "https://api.calendly.com/users/abc",
        BooksInChat = true,
        Pending = false,
        EventTypes =
        [
            new CalendlyStoredEventType
            {
                Uri = "https://api.calendly.com/event_types/et1",
                Name = "30 Minute Meeting",
                SchedulingUrl = "https://calendly.com/owner/30min",
                DurationMinutes = 30,
                Active = true,
            },
            new CalendlyStoredEventType
            {
                Uri = "https://api.calendly.com/event_types/et2",
                Name = "60 Minute Meeting",
                SchedulingUrl = "https://calendly.com/owner/60min",
                DurationMinutes = 60,
                Active = true,
                Hidden = true,
            },
        ],
    };

    [Fact]
    public async Task GetStatusAsync_WhenNoCalendlyConnection_ReturnsNotConnected()
    {
        CalendlyStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.False(status.Connected);
        Assert.Empty(status.EventTypes);
    }

    [Fact]
    public async Task GetStatusAsync_WhenConnectionIsPending_ReturnsNotConnected()
    {
        CalendlyConnectionSettings pending = new() { Pending = true };
        Connected(Mine, settingsJson: pending.ToJson());

        CalendlyStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.False(status.Connected);
    }

    [Fact]
    public async Task GetStatusAsync_WhenConnected_ReturnsEventTypes()
    {
        Connected(Mine);

        CalendlyStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.True(status.Connected);
        Assert.True(status.BooksInChat);
        Assert.Equal(2, status.EventTypes.Count);
        CalendlyEventTypeItem first = status.EventTypes[0];
        Assert.Equal(("30 Minute Meeting", 30, false, false), (first.Name, first.DurationMinutes, first.Hidden, first.Paid));
    }

    [Fact]
    public async Task GetStatusAsync_DoesNotReturnAnotherWorkspacesConnection()
    {
        Connected(Theirs);

        CalendlyStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.False(status.Connected);
    }

    [Fact]
    public async Task CreateAsync_WhenNoCalendlyConnection_ThrowsValidation()
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "https://api.calendly.com/event_types/et1", default));

        Assert.Equal(BookingLinkService.NotConnected, error.Message);
    }

    [Fact]
    public async Task CreateAsync_WithUnknownEventTypeUri_ThrowsNotFound()
    {
        Connected(Mine);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CreateAsync(Mine, "https://api.calendly.com/event_types/unknown", default));
    }

    [Fact]
    public async Task CreateAsync_WhenPlanSupportsLinks_ReturnsOneTimeLink()
    {
        Connected(Mine);

        BookingLinkResponse link = await Service().CreateAsync(Mine, "https://api.calendly.com/event_types/et1", default);

        Assert.True(link.IsOneTimeLink);
        Assert.Equal("30 Minute Meeting", link.EventTypeName);
        Assert.Contains("calendly.com/d/link", link.Url);
    }

    [Fact]
    public async Task CreateAsync_WhenPlanNotSupported_FallsBackToSchedulingUrl()
    {
        Connected(Mine);
        _calendly.SchedulingLinkSupported = false;

        BookingLinkResponse link = await Service().CreateAsync(Mine, "https://api.calendly.com/event_types/et1", default);

        Assert.False(link.IsOneTimeLink);
        Assert.Equal("https://calendly.com/owner/30min", link.Url);
    }

    [Fact]
    public async Task CreateAsync_WhenAccessRevoked_MarksNeedsAttentionAndThrowsValidation()
    {
        ToolConnection connection = Connected(Mine);
        _tokens.Fails = new CalendlyAccessRevokedException("Access revoked.");

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "https://api.calendly.com/event_types/et1", default));

        Assert.Equal(BookingLinkService.NotConnected, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _repository.Connections.Single(c => c.Id == connection.Id).Status);
    }

    [Fact]
    public async Task CreateAsync_WhenTokenRejectedByCalendly_MarksNeedsAttentionAndThrowsValidation()
    {
        ToolConnection connection = Connected(Mine);
        _calendly.TokenRejectedFor = "https://api.calendly.com/event_types/et1";

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "https://api.calendly.com/event_types/et1", default));

        Assert.Equal(BookingLinkService.NotConnected, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _repository.Connections.Single(c => c.Id == connection.Id).Status);
    }

    private BookingLinkService Service() =>
        new(_repository, _tokens, _calendly, new NullAppLogger<BookingLinkService>());

    private ToolConnection Connected(string workspace, string? settingsJson = null)
    {
        ToolConnection connection = new()
        {
            WorkspaceId = workspace,
            ToolId = ToolCatalog.Calendly,
            Status = ToolConnectionStatus.Connected,
            AccountName = "owner@business.test",
            GrantedActions = ["check-availability", "create-bookings"],
            RefreshTokenEncrypted = "enc:refresh-1",
            ConnectedAt = DateTime.UtcNow,
            Revision = 2,
            SettingsJson = settingsJson ?? ActiveSettings.ToJson(),
        };
        _repository.Connections.Add(connection);
        return connection;
    }
}
