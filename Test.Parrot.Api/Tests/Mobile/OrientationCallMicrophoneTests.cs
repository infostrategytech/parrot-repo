using Parrot.Mobile.Components.Features.Agents;
using Xunit;

namespace Test.Parrot.Api.Tests.Mobile;

// The phone's voice call while a review form is open (AI team, 23 December 2026): the microphone is off until it is
// approved, then back to what the owner chose themselves.
public class OrientationCallMicrophoneTests
{
    [Fact]
    public void Change_WhenAFormOpens_TurnsTheMicrophoneOff()
    {
        Assert.True(OrientationCallMicrophone.Change(formOpen: true, mutedForForm: false, ownerMuted: false, opening: false));
    }

    [Fact]
    public void Change_WhenTheLastFormIsApproved_TurnsTheMicrophoneBackOn()
    {
        Assert.False(OrientationCallMicrophone.Change(formOpen: false, mutedForForm: true, ownerMuted: false, opening: false));
    }

    [Fact]
    public void Change_WhenTheOwnerHadMutedIt_KeepsItOffAfterTheForm()
    {
        Assert.True(OrientationCallMicrophone.Change(formOpen: false, mutedForForm: true, ownerMuted: true, opening: false));
    }

    [Fact]
    public void Change_DuringTheQuietStart_LeavesItUntilTheAiHasSpoken()
    {
        Assert.Null(OrientationCallMicrophone.Change(formOpen: true, mutedForForm: false, ownerMuted: false, opening: true));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Change_WhenNothingChanged_LeavesIt(bool formOpen, bool mutedForForm)
    {
        Assert.Null(OrientationCallMicrophone.Change(formOpen, mutedForForm, ownerMuted: false, opening: false));
    }
}
