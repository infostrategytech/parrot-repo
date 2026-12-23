using Parrot.Application.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// An agent books through one tool (owner, 14 December 2026). The catalog says which tools take that one place, and
// that the AI service knows them all as one bookings specialist (Omni, 23 December 2026).
public sealed class ToolCatalogTests
{
    [Fact]
    public void Scheduling_IsEveryBookingTool() =>
        Assert.Equal([ToolCatalog.GoogleCalendar, ToolCatalog.Calendly, ToolCatalog.CalCom], ToolCatalog.Scheduling);

    [Theory]
    [InlineData(ToolCatalog.GoogleCalendar)]
    [InlineData(ToolCatalog.Calendly)]
    [InlineData(ToolCatalog.CalCom)]
    public void SpecialistFor_ABookingTool_IsTheOneBookingsSpecialist(string toolId) =>
        Assert.Equal(ToolCatalog.BookingsSpecialist, ToolCatalog.SpecialistFor(toolId));

    [Fact]
    public void SpecialistFor_AnotherTool_IsTheToolItself() =>
        Assert.Equal("google-sheets", ToolCatalog.SpecialistFor("google-sheets"));
}
