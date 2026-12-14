using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// What an agent can offer from a workspace's Cal.com: only the services the owner chose and didn't hide, only once
// connecting is finished, and never another workspace's.
public sealed class CalComBookingServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();

    [Fact]
    public async Task GetStatusAsync_WhenConnected_ListsTheVisibleServices()
    {
        Add(Mine);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal(CalendarStatus.Connected, status.Status);
        CalComServiceItem service = Assert.Single(status.Services);
        Assert.Equal(("101", "Consultation", 30, "https://cal.com/ada-shop/consultation"), (service.Id, service.Name, service.DurationMinutes, service.BookingUrl));
    }

    [Fact]
    public async Task GetStatusAsync_WhileStillChoosingServices_IsNotConnected()
    {
        Add(Mine, pending: true);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal((CalendarStatus.NotConnected, 0), (status.Status, status.Services.Count));
    }

    [Fact]
    public async Task GetStatusAsync_WhenCalComStoppedAcceptingIt_NeedsAttentionAndOffersNothing()
    {
        Add(Mine, ToolConnectionStatus.NeedsAttention);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal((CalendarStatus.NeedsAttention, 0), (status.Status, status.Services.Count));
    }

    [Fact]
    public async Task GetStatusAsync_ForAnotherWorkspacesCalCom_IsNotConnected()
    {
        Add(Theirs);

        Assert.Equal(CalendarStatus.NotConnected, (await Service().GetStatusAsync(Mine, default)).Status);
    }

    [Fact]
    public async Task CreateLinkAsync_ReturnsTheServicesPublicBookingPage()
    {
        Add(Mine);

        BookingLinkResponse link = await Service().CreateLinkAsync(Mine, "101", default);

        Assert.Equal(new BookingLinkResponse("https://cal.com/ada-shop/consultation", "Consultation", false), link);
    }

    [Theory]
    [InlineData("999")] // not chosen by the owner
    [InlineData("102")] // hidden on Cal.com
    public async Task CreateLinkAsync_ForAServiceNotOffered_ThrowsNotFound(string optionId)
    {
        Add(Mine);

        NotFoundException error = await Assert.ThrowsAsync<NotFoundException>(() => Service().CreateLinkAsync(Mine, optionId, default));

        Assert.Equal(CalComBookingService.OptionNotFound, error.Message);
    }

    [Fact]
    public async Task CreateLinkAsync_WithAnotherWorkspacesService_ReadsAsNothingConnected()
    {
        Add(Theirs);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().CreateLinkAsync(Mine, "101", default));

        Assert.Equal(CalComBookingService.NotConnected, error.Message);
    }

    internal static ToolConnection Connection(string workspace, ToolConnectionStatus status = ToolConnectionStatus.Connected, bool pending = false) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.CalCom,
        Status = status,
        AccountName = "owner@business.test",
        GrantedActions = ["check-availability", "create-bookings"],
        RefreshTokenEncrypted = "enc:refresh-1",
        SettingsJson = new CalComConnectionSettings
        {
            Username = "ada-shop",
            TimeZone = "Africa/Lagos",
            Pending = pending,
            EventTypes =
            [
                new() { Id = "101", Slug = "consultation", Name = "Consultation", BookingUrl = "https://cal.com/ada-shop/consultation", DurationMinutes = 30 },
                new() { Id = "102", Slug = "fitting", Name = "Fitting", BookingUrl = "https://cal.com/ada-shop/fitting", DurationMinutes = 60, Hidden = true },
            ],
        }.ToJson(),
    };

    private void Add(string workspace, ToolConnectionStatus status = ToolConnectionStatus.Connected, bool pending = false) =>
        _repository.Connections.Add(Connection(workspace, status, pending));

    private CalComBookingService Service() => new(_repository, new NullAppLogger<CalComBookingService>());
}
