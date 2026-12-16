using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Parrot.SharedComponents.Services;
using Parrot.Web.Components.Pages.Dashboard.Conversations;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.Conversations;

// The inbox shows times on the clock of the device it's read on, not the server's (a cloud server runs on UTC):
// a message that arrived at 9:00 in Lagos says 9:00 there, and 8:00 to someone reading in London.
public sealed class InboxTimesTests
{
    private static readonly DateTime EightUtc = new(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Africa/Lagos", "9:00 AM")]
    [InlineData("Europe/London", "8:00 AM")]
    [InlineData("America/New_York", "3:00 AM")]
    public async Task Message_ShowsTheTimeOnTheReadersDevice(string browserZone, string expected)
    {
        ConvMessage message = new() { Id = "m1", Text = "Is it still available?", Kind = MessageKind.Customer, Status = "read", ReceivedAt = EightUtc };

        string html = await RenderAsync<ConversationMessageItem>(browserZone, new Dictionary<string, object?>
        {
            ["Message"] = message,
            ["CustomerName"] = "Lebo Mokoena",
            ["CustomerSeed"] = "c1",
            ["AuthorName"] = "Tolu",
            ["AuthorSeed"] = "business",
            ["AgentLook"] = "Nova",
        });

        Assert.Contains(expected, html);
    }

    [Fact]
    public async Task ConversationList_ShowsTheLastMessageTimeOnTheReadersDevice()
    {
        DateTime now = DateTime.UtcNow;
        TimeZoneInfo lagos = TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos");
        string expected = TimeZoneInfo.ConvertTimeFromUtc(now, lagos).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

        string html = await RenderAsync<ConversationRow>("Africa/Lagos", new Dictionary<string, object?>
        {
            ["Conversation"] = new ConversationItem { Id = "c1", CustomerName = "Lebo Mokoena", LastMessage = "Hi", UpdatedAt = now },
            ["AgentLook"] = "Nova",
            ["TeamLooks"] = new[] { "Nova" },
        });

        Assert.Contains(expected, html);
    }

    private static async Task<string> RenderAsync<TComponent>(string browserZone, Dictionary<string, object?> parameters) where TComponent : IComponent
    {
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime>(new Browser(browserZone))
            .AddSingleton<AuroraInterop>().AddSingleton<UserClock>().AddSingleton<ToastService>().BuildServiceProvider();
        // As the dashboard does once the page is in the browser.
        await services.GetRequiredService<UserClock>().ReadAsync();
        await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            HtmlRootComponent root = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return System.Net.WebUtility.HtmlDecode(root.ToHtmlString());
        });
    }

    // A browser that says which time zone it's in; every other call does nothing.
    private sealed class Browser(string zone) : IJSRuntime, IJSObjectReference
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => id switch
        {
            "import" => ValueTask.FromResult((T)(object)this),
            "timeZone" => ValueTask.FromResult((T)(object)zone),
            _ => ValueTask.FromResult(default(T)!),
        };

        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken ct, object?[]? args) => InvokeAsync<T>(id, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
