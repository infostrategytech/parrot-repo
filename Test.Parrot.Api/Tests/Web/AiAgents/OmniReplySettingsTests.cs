using System.Net;
using System.Text.Json;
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

    [Fact]
    public async Task UpdateAsync_SendsOnlyWhatChangedAgainstTheVersionRead()
    {
        Fixture f = new();
        f.Omni.On("PATCH", Route, """{"tone":"upbeat","length":"balanced","emoji":"expressive","greeting":"","avoid_phrases":[],"version":5}""");
        WorkspaceReplySettings saved = new(ReplyVoice.Default, 4);

        WorkspaceReplySettings updated = await f.Settings.UpdateAsync(saved, saved.Voice with { Tone = AgentVoicePreset.Upbeat, Emoji = AgentEmojiUsage.Expressive });

        Recorded patch = f.Omni.Single("PATCH", Route);
        Assert.Equal("4", patch.Header("If-Match"));
        using JsonDocument body = JsonDocument.Parse(patch.Body!);
        Assert.Equal(["tone", "emoji"], body.RootElement.EnumerateObject().Select(field => field.Name));
        Assert.Equal("upbeat", body.RootElement.GetProperty("tone").GetString());
        Assert.Equal("expressive", body.RootElement.GetProperty("emoji").GetString());
        Assert.Equal(5, updated.Version);
        Assert.Equal(AgentVoicePreset.Upbeat, updated.Voice.Tone);
    }

    [Fact]
    public async Task UpdateAsync_WithWordsToAvoid_SendsTheWholeListTidied()
    {
        Fixture f = new();
        f.Omni.On("PATCH", Route, """{"tone":"warm","length":"balanced","emoji":"light","greeting":"","avoid_phrases":["Calm down","Cheap"],"version":2}""");
        WorkspaceReplySettings saved = new(ReplyVoice.Default with { AvoidPhrases = ["Calm down"] }, 1);

        await f.Settings.UpdateAsync(saved, saved.Voice with { AvoidPhrases = [" Calm down ", "", "Cheap", "Cheap"] });

        using JsonDocument body = JsonDocument.Parse(f.Omni.Single("PATCH", Route).Body!);
        Assert.Equal(["avoid_phrases"], body.RootElement.EnumerateObject().Select(field => field.Name));
        Assert.Equal(["Calm down", "Cheap"], body.RootElement.GetProperty("avoid_phrases").EnumerateArray().Select(phrase => phrase.GetString()));
    }

    // An empty first message clears it: each conversation then opens with a greeting in the workspace's voice.
    [Fact]
    public async Task UpdateAsync_WhenTheFirstMessageIsEmptied_SendsItEmpty()
    {
        Fixture f = new();
        f.Omni.On("PATCH", Route, """{"tone":"warm","length":"balanced","emoji":"light","greeting":"","avoid_phrases":[],"version":3}""");
        WorkspaceReplySettings saved = new(ReplyVoice.Default with { Greeting = "Welcome!" }, 2);

        await f.Settings.UpdateAsync(saved, saved.Voice with { Greeting = "   " });

        using JsonDocument body = JsonDocument.Parse(f.Omni.Single("PATCH", Route).Body!);
        Assert.Equal(string.Empty, body.RootElement.GetProperty("greeting").GetString());
    }

    [Fact]
    public async Task UpdateAsync_WhenNothingChanged_SendsNothing()
    {
        Fixture f = new();
        WorkspaceReplySettings saved = new(ReplyVoice.Default with { AvoidPhrases = ["Cheap"] }, 2);

        WorkspaceReplySettings updated = await f.Settings.UpdateAsync(saved, saved.Voice with { AvoidPhrases = ["Cheap "] });

        Assert.Same(saved, updated);
        Assert.Empty(f.Omni.Requests);
    }

    [Fact]
    public async Task UpdateAsync_WhenSomeoneElseSavedFirst_ThrowsTheConflict()
    {
        Fixture f = new();
        f.Omni.On("PATCH", Route, """{"errorCode":"VERSION_CONFLICT","message":"Read again."}""", HttpStatusCode.Conflict);
        WorkspaceReplySettings saved = new(ReplyVoice.Default, 1);

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => f.Settings.UpdateAsync(saved, saved.Voice with { Tone = AgentVoicePreset.Professional }));

        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
    }

    public static TheoryData<ReplyVoice, string> TooMuch => new()
    {
        { ReplyVoice.Default with { Greeting = new string('a', 501) }, "The first message can be up to 500 characters." },
        { ReplyVoice.Default with { AvoidPhrases = Enumerable.Range(1, 51).Select(n => $"phrase {n}").ToList() }, "You can add up to 50 words or phrases to avoid." },
        { ReplyVoice.Default with { AvoidPhrases = [new string('a', 101)] }, "Each word or phrase to avoid can be up to 100 characters." },
    };

    [Theory]
    [MemberData(nameof(TooMuch))]
    public async Task UpdateAsync_OverTheServicesLimits_SaysWhyAndSendsNothing(ReplyVoice voice, string message)
    {
        Fixture f = new();

        Assert.Equal(message, OmniReplySettings.FindProblem(voice));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Settings.UpdateAsync(new(ReplyVoice.Default, 1), voice));
        Assert.Empty(f.Omni.Requests);
    }

    // Fifty phrases once tidied: a repeat of one of them doesn't count towards the limit.
    [Fact]
    public void FindProblem_AtTheLimits_FindsNone()
    {
        ReplyVoice voice = ReplyVoice.Default with
        {
            Greeting = new string('a', 500),
            AvoidPhrases = [.. Enumerable.Range(1, 49).Select(n => $"phrase {n}"), new string('b', 100), "phrase 1"],
        };

        Assert.Null(OmniReplySettings.FindProblem(voice));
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
