using System.Net;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// The phone saves the workspace's reply settings as each tap is made: one save at a time, each against the version the
// last one returned, so quick taps never send a stale version (a 409) or get lost.
public sealed class ReplySettingsSaverTests
{
    private sealed class FakeService
    {
        public List<(int Version, ReplyVoice Voice)> Sent { get; } = [];
        public TaskCompletionSource? Hold { get; set; }
        public Exception? Refuse { get; set; }

        public async Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken)
        {
            Sent.Add((saved.Version, changed));
            if (Hold is { } hold) { Hold = null; await hold.Task; }
            if (Refuse is { } refusal) throw refusal;
            return new WorkspaceReplySettings(changed, saved.Version + 1);
        }
    }

    [Fact]
    public async Task SaveAsync_TapsMadeWhileOneSaves_AreSentTogetherNext_AgainstTheNewVersion()
    {
        FakeService service = new() { Hold = new TaskCompletionSource() };
        ReplySettingsSaver saver = new(new(ReplyVoice.Default, 1), service.UpdateAsync);
        TaskCompletionSource hold = service.Hold;

        Task first = saver.SaveAsync(ReplyVoice.Default with { Tone = AgentVoicePreset.Professional });
        await saver.SaveAsync(saver.Voice with { Length = AgentResponseLength.Concise });
        await saver.SaveAsync(saver.Voice with { Emoji = AgentEmojiUsage.None });
        hold.SetResult();
        await first;

        Assert.Equal([1, 2], service.Sent.Select(s => s.Version));
        Assert.Equal(new ReplyVoice(AgentVoicePreset.Professional, AgentResponseLength.Concise, AgentEmojiUsage.None, "", ReplyVoice.Default.AvoidPhrases), service.Sent[1].Voice);
        Assert.Equal(3, saver.Saved.Version);
        Assert.False(saver.Saving);
    }

    [Fact]
    public async Task SaveAsync_NothingChanged_SendsNothing()
    {
        FakeService service = new();
        ReplySettingsSaver saver = new(new(ReplyVoice.Default, 1), service.UpdateAsync);

        await saver.SaveAsync(ReplyVoice.Default with { AvoidPhrases = [" "] });

        Assert.Empty(service.Sent);
    }

    // A dropped connection keeps the choice on screen, to send with the next change.
    [Fact]
    public async Task SaveAsync_WhenTheSaveFails_KeepsWhatWasWantedAndTheSavedVersion()
    {
        FakeService service = new() { Refuse = new HttpRequestException("offline") };
        ReplySettingsSaver saver = new(new(ReplyVoice.Default, 4), service.UpdateAsync);
        ReplyVoice upbeat = ReplyVoice.Default with { Tone = AgentVoicePreset.Upbeat };

        await Assert.ThrowsAsync<HttpRequestException>(() => saver.SaveAsync(upbeat));

        Assert.Equal(upbeat, saver.Voice);
        Assert.Equal(4, saver.Saved.Version);
        Assert.False(saver.Saving);
    }

    [Fact]
    public async Task Reset_ShowsTheGivenSettingsInsteadOfWhatWasWanted()
    {
        FakeService service = new() { Refuse = new HttpRequestException("offline") };
        ReplySettingsSaver saver = new(new(ReplyVoice.Default, 4), service.UpdateAsync);
        await Assert.ThrowsAsync<HttpRequestException>(() => saver.SaveAsync(ReplyVoice.Default with { Tone = AgentVoicePreset.Upbeat }));
        WorkspaceReplySettings readAgain = new(ReplyVoice.Default with { Tone = AgentVoicePreset.Professional }, 5);

        saver.Reset(readAgain);

        Assert.Equal(readAgain.Voice, saver.Voice);
        Assert.Equal(5, saver.Saved.Version);
    }

    // The service's refusals in the owner's words; only another person's change means reading them again.
    [Theory]
    [InlineData(HttpStatusCode.Conflict, null, "Someone else changed these settings just now. Here they are as saved: make your change again.", true)]
    [InlineData(HttpStatusCode.Forbidden, null, "You don't have permission to change these settings. Ask the workspace owner to change them.", false)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "Tone must be one of warm, professional, upbeat.", "Tone must be one of warm, professional, upbeat.", false)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "", "That change can't be saved. Check it and try again.", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, "These settings can't be changed right now. Try again in a minute.", false)]
    public void RefusalFor_SaysWhyInTheOwnersWords(HttpStatusCode status, string? serviceMessage, string message, bool readAgain)
    {
        Assert.Equal((message, readAgain), ReplySettingsWire.RefusalFor(status, serviceMessage));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public void RefusalFor_AFailureThatIsNotARefusal_IsLeftToTheScreen(HttpStatusCode status)
    {
        Assert.Null(ReplySettingsWire.RefusalFor(status, "boom"));
    }
}
