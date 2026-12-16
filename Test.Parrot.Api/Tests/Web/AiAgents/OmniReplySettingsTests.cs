using System.Net;
using Microsoft.Extensions.Configuration;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.AiAgents;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// The Agents page's Settings tab shows how every reply sounds, as the AI service keeps it for the workspace.
public sealed class OmniReplySettingsTests
{
    private const string Route = "api/v1/workspace/reply-settings";

    [Fact]
    public async Task GetAsync_ReadsTheWorkspacesSettingsAsTheSignedInPerson()
    {
        Fixture f = new();
        f.Omni.On("GET", Route, """
            {"tone":"professional","length":"concise","emoji":"none","greeting":"Welcome to Blue Shop!","avoid_phrases":["Calm down","Cheap"],"version":4}
            """);

        WorkspaceReplySettings settings = await f.Settings.GetAsync();

        Assert.Equal(new ReplyVoice(AgentVoicePreset.Professional, AgentResponseLength.Concise, AgentEmojiUsage.None, "Welcome to Blue Shop!", settings.Voice.AvoidPhrases), settings.Voice);
        Assert.Equal(["Calm down", "Cheap"], settings.Voice.AvoidPhrases);
        Assert.Equal(4, settings.Version);
        Assert.Equal("Bearer session-token", f.Omni.Single("GET", Route).Header("Authorization"));
    }

    // A workspace no one has changed answers the defaults: warm, balanced, a little emoji, nothing else.
    [Fact]
    public async Task GetAsync_ForANewWorkspace_ReadsTheDefaults()
    {
        Fixture f = new();
        f.Omni.On("GET", Route, """{"tone":"warm","length":"balanced","emoji":"light","greeting":"","avoid_phrases":[],"version":1}""");

        WorkspaceReplySettings settings = await f.Settings.GetAsync();

        Assert.Equal("Warm · Balanced · A little emoji", settings.Voice.Summary);
        Assert.Equal("A greeting in your voice", SharedSettings.Summary(AgentSetting.FirstMessage, settings.Voice));
        Assert.Equal("None yet", SharedSettings.Summary(AgentSetting.Avoid, settings.Voice));
    }

    [Fact]
    public async Task GetAsync_WhenAValueIsNewToThisApp_ReadsTheDefaultForIt()
    {
        Fixture f = new();
        f.Omni.On("GET", Route, """{"tone":"playful","length":"balanced","emoji":"light","greeting":null,"avoid_phrases":null,"version":2}""");

        WorkspaceReplySettings settings = await f.Settings.GetAsync();

        Assert.Equal(AgentVoicePreset.Warm, settings.Voice.Tone);
        Assert.Equal(string.Empty, settings.Voice.Greeting);
        Assert.Empty(settings.Voice.AvoidPhrases);
    }

    [Fact]
    public async Task GetAsync_WhenTheServiceRefuses_ThrowsForThePageToSay()
    {
        Fixture f = new();
        f.Omni.On("GET", Route, """{"errorCode":"SERVICE_UNAVAILABLE","message":"Try again shortly."}""", HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<ApiException>(() => f.Settings.GetAsync());
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Enabled_IsOnOnlyWhenTheSwitchSaysTrue(string? value, bool enabled)
    {
        Fixture f = new(value);

        Assert.Equal(enabled, f.Settings.Enabled);
    }

    [Fact]
    public void Summary_WithMoreThanTwoWordsToAvoid_NamesTwoAndCountsTheRest()
    {
        ReplyVoice voice = ReplyVoice.Default with { AvoidPhrases = ["Calm down", "As I said", "Cheap", "That's not our fault"] };

        Assert.Equal("“Calm down”, “As I said” and 2 more", SharedSettings.Summary(AgentSetting.Avoid, voice));
    }

    private sealed class Fixture
    {
        public Routes Omni { get; } = new();
        public OmniReplySettings Settings { get; }

        public Fixture(string? replySettingsSwitch = "true")
        {
            AuthState auth = new();
            auth.SetUser(new AuthResponse { Token = "session-token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["OmniAi:ReplySettings"] = replySettingsSwitch })
                .Build();
            Settings = new OmniReplySettings(
                new OmniAiClient(new HttpClient(Omni) { BaseAddress = new Uri("http://omni.test/") }, auth),
                configuration);
        }
    }
}
