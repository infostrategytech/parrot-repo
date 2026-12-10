using Parrot.Application.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Which Google permissions let Parrot add events and check availability (Google's events.insert and events.list).
public sealed class GoogleCalendarScopesTests
{
    [Theory]
    [InlineData("https://www.googleapis.com/auth/calendar.events", true, true)]
    [InlineData("https://www.googleapis.com/auth/calendar.events.owned", true, true)]
    [InlineData("https://www.googleapis.com/auth/calendar", true, true)]
    [InlineData("https://www.googleapis.com/auth/calendar.events.readonly", false, true)]
    [InlineData("https://www.googleapis.com/auth/calendar.freebusy", false, false)]
    [InlineData("openid email", false, false)]
    public void Can_ReadsWhatTheGrantedScopesAllow(string granted, bool canCreateEvents, bool canCheckAvailability)
    {
        string[] scopes = granted.Split(' ');

        Assert.Equal((canCreateEvents, canCheckAvailability), (GoogleCalendarScopes.CanCreateEvents(scopes), GoogleCalendarScopes.CanCheckAvailability(scopes)));
    }
}
