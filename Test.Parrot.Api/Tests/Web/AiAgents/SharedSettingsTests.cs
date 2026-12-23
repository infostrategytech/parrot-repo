using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// An agent's page sends the owner to the Agents page's Settings tab, now that how replies sound is set once for all agents.
public sealed class SharedSettingsTests
{
    [Theory]
    [InlineData(AgentSetting.Voice)]
    [InlineData(AgentSetting.FirstMessage)]
    [InlineData(AgentSetting.Avoid)]
    [InlineData(AgentSetting.Fallback)]
    public void Link_OpensTheAgentsPageOnThatSetting(AgentSetting setting)
    {
        string link = SharedSettings.Link(setting);

        Assert.StartsWith("/dashboard/ai-operations?settings=", link);
        Assert.Equal(setting, SharedSettings.FromQuery(link[(link.IndexOf('=') + 1)..]));
    }
}
