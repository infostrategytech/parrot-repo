using Parrot.Application.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// An agent books through one tool (owner, 14 December 2026). The catalog says which tools take that one place, and
// which an agent loses when it's given another.
public sealed class ToolCatalogTests
{
    [Fact]
    public void Scheduling_IsEveryBookingTool() =>
        Assert.Equal([ToolCatalog.GoogleCalendar, ToolCatalog.Calendly, ToolCatalog.CalCom], ToolCatalog.Scheduling);

    [Fact]
    public void ReplacedBy_ABookingTool_TakesTheAgentsOtherBookingToolsOnce() =>
        Assert.Equal(
            [ToolCatalog.Calendly, ToolCatalog.GoogleCalendar],
            ToolCatalog.ReplacedBy(ToolCatalog.CalCom, [ToolCatalog.Calendly, ToolCatalog.CalCom, "google-sheets", ToolCatalog.GoogleCalendar, ToolCatalog.Calendly]));

    [Fact]
    public void ReplacedBy_WhenTheAgentHasOnlyThisTool_TakesNothing() =>
        Assert.Empty(ToolCatalog.ReplacedBy(ToolCatalog.Calendly, [ToolCatalog.Calendly]));

    [Fact]
    public void ReplacedBy_AToolTheServerDoesntRun_TakesNothing() =>
        Assert.Empty(ToolCatalog.ReplacedBy("google-sheets", [ToolCatalog.Calendly, ToolCatalog.GoogleCalendar]));
}
