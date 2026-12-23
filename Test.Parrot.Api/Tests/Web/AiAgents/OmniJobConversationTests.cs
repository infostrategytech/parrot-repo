using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Parrot.SharedComponents.Services;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// A review form that arrives during a voice chat shows at once, above the voice bar: the microphone is
// off while it is open and back on once it is approved, and the call carries on (AI team, 23 December 2026).
public sealed class OmniJobConversationTests
{
    private const string AgentId = "agt_1";

    private const string PricesForm = """
        {"id": "prices", "title": "Check your prices", "questions": [{"id": "price", "type": "text", "question": "What does delivery cost?", "value": "2000"}]}
        """;

    [Fact]
    public async Task ArrivedAsync_InACall_ShowsTheFormAboveTheVoiceBarAndMutesTheMic()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.TalkAsync();

        await conversation.FormArrivesAsync("1-0");

        Assert.Equal([true], conversation.Js.Mutes);
        string html = await conversation.HtmlAsync();
        int form = html.IndexOf("Check your prices", StringComparison.Ordinal);
        int bar = html.IndexOf("Your mic is off while you check the form", StringComparison.Ordinal);
        Assert.True(form >= 0 && bar > form, "The form should show above the voice bar.");
        Assert.DoesNotContain("end", conversation.Js.CallMethods);
    }

    [Fact]
    public async Task LetAiDecideAsync_InACall_TurnsTheMicBackOnAndKeepsTheCall()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.TalkAsync();
        await conversation.FormArrivesAsync("1-0");

        await conversation.ApproveAsync();

        Assert.Equal([true, false], conversation.Js.Mutes);
        Assert.Single(conversation.Routes.Requests, r => r.Path == $"api/v1/orientation/forms/answer/{AgentId}");
        Assert.DoesNotContain("end", conversation.Js.CallMethods);
        Assert.DoesNotContain("Your mic is off", await conversation.HtmlAsync());
    }

    [Fact]
    public async Task ArrivedAsync_DuringTheQuietStart_MutesOnlyOnceTheAiHasOpened()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.TalkAsync(opened: false);

        await conversation.FormArrivesAsync("1-0");
        Assert.Empty(conversation.Js.Mutes);

        await conversation.Run(c => c.AiOpened());

        Assert.Equal([true], conversation.Js.Mutes);
    }

    [Fact]
    public async Task ArrivedAsync_WithTwoForms_KeepsTheMicOffUntilTheLastIsApproved()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.TalkAsync();
        await conversation.FormArrivesAsync("1-0");
        await conversation.FormArrivesAsync("2-0");

        await conversation.ApproveAsync();
        Assert.Equal([true], conversation.Js.Mutes);

        await conversation.ApproveAsync();
        Assert.Equal([true, false], conversation.Js.Mutes);
    }

    [Fact]
    public async Task ArrivedAsync_WithNoCall_ShowsTheFormInTheBoxsPlaceAndLeavesTheMicAlone()
    {
        await using Conversation conversation = await Conversation.OpenAsync();

        await conversation.FormArrivesAsync("1-0");

        Assert.Empty(conversation.Js.Mutes);
        string html = await conversation.HtmlAsync();
        Assert.Contains("Check your prices", html);
        Assert.DoesNotContain("Message Kemi", html);
    }

    [Fact]
    public async Task MessageArrivedAsync_AfterApprovingByText_ShowsTheNextTopicOnce()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.FormArrivesAsync("1-0");
        await conversation.ApproveAsync();

        await conversation.MessageArrivesAsync("5-0", "text");
        await conversation.MessageArrivesAsync("6-0", "text");

        string html = await conversation.HtmlAsync();
        Assert.Equal(1, Count(html, "Where do you deliver?"));
        Assert.Equal("6-0", conversation.MessagesUpTo());
    }

    [Fact]
    public async Task MessageArrivedAsync_SaidAloudInACall_LeavesItToTheTranscript()
    {
        await using Conversation conversation = await Conversation.OpenAsync();
        await conversation.TalkAsync();

        await conversation.MessageArrivesAsync("5-0", "voice");

        Assert.DoesNotContain("Where do you deliver?", await conversation.HtmlAsync());
        Assert.Equal("5-0", conversation.MessagesUpTo());
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    private sealed class Conversation : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly HtmlRenderer _renderer;
        private readonly HtmlRootComponent _root;
        private readonly OmniJobConversation _component;

        private Conversation(ServiceProvider services, HtmlRenderer renderer, HtmlRootComponent root, OmniJobConversation component,
            Routes routes, FakeJs js)
        {
            _services = services;
            _renderer = renderer;
            _root = root;
            _component = component;
            Routes = routes;
            Js = js;
        }

        public Routes Routes { get; }

        public FakeJs Js { get; }

        public static async Task<Conversation> OpenAsync()
        {
            Routes routes = new();
            routes.On("POST", $"api/v1/orientation/voice/session/{AgentId}", """{"signedUrl":"wss://voice.test/call","dynamicVariables":{},"firstMessage":""}""");
            routes.On("POST", $"api/v1/orientation/forms/answer/{AgentId}", "true");
            AuthState auth = new();
            auth.SetUser(new AuthResponse { Token = "session-token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
            Uri baseUrl = new("http://omni.test/");
            FakeJs js = new();
            Capture capture = new();
            ServiceProvider services = new ServiceCollection().AddLogging()
                .AddSingleton<IJSRuntime>(js)
                .AddSingleton(new OrientationApi(new OmniAiClient(new HttpClient(routes) { BaseAddress = baseUrl }, auth),
                    new OmniAiStreams(new HttpClient(routes) { BaseAddress = baseUrl })))
                .AddSingleton<AiVoiceInterop>().AddSingleton<VoiceInterop>().AddSingleton<AuroraInterop>()
                .AddSingleton<IComponentActivator>(capture)
                .BuildServiceProvider();
            HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());
            HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<OmniJobConversation>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["AgentId"] = AgentId, ["Name"] = "Kemi" })));
            await root.QuiescenceTask;
            OmniJobConversation component = capture.Components.OfType<OmniJobConversation>().Single();
            return new Conversation(services, renderer, root, component, routes, js);
        }

        // The microphone check runs after the first render in a browser; here the call is allowed outright.
        public async Task TalkAsync(bool opened = true)
        {
            Field("_canTalk").SetValue(_component, true);
            await Run(c => (Task)Method("TalkAsync").Invoke(c, [])!);
            if (opened) await Run(c => c.AiOpened());
        }

        public Task FormArrivesAsync(string eventId)
        {
            using JsonDocument form = JsonDocument.Parse(PricesForm);
            OrientationForm delivery = new(eventId, $"review-{eventId}", form.RootElement.Clone());
            return Run(c => (Task)Method("ArrivedAsync").Invoke(c, [delivery])!);
        }

        // The same message can come twice (a reconnect); each copy has its own place in the stream.
        public Task MessageArrivesAsync(string eventId, string channel)
        {
            OrientationMessage message = new(eventId, "resume:prices:1-0", "Thanks! Where do you deliver?", channel);
            return Run(c => (Task)Method("MessageArrivedAsync").Invoke(c, [message])!);
        }

        public string? MessagesUpTo() => (string?)Field("_messagesUpTo").GetValue(_component);

        // Approves the form on show, as "let the AI decide" does: the same path to the AI service as Approve.
        // The form's button is an EventCallback, which renders the conversation again once it is done.
        public Task ApproveAsync()
        {
            object asking = ((IList)Field("_forms").GetValue(_component)!)[0]!;
            return Run(async c =>
            {
                await (Task)Method("LetAiDecideAsync").Invoke(c, [asking])!;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, []);
            });
        }

        public Task Run(Func<OmniJobConversation, Task> act) => _renderer.Dispatcher.InvokeAsync(() => act(_component));

        public Task<string> HtmlAsync() => _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());

        private static FieldInfo Field(string name) =>
            typeof(OmniJobConversation).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        private static MethodInfo Method(string name) =>
            typeof(OmniJobConversation).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    // The browser: every module and call is a reference that remembers what it was asked; the voice call's
    // mute and end are what these tests read.
    public sealed class FakeJs : IJSRuntime
    {
        private readonly List<(string Method, object?[] Args)> _calls = [];

        public IReadOnlyList<bool> Mutes => _calls.Where(c => c.Method == "mute").Select(c => (bool)c.Args[0]!).ToList();

        public IReadOnlyList<string> CallMethods => _calls.Select(c => c.Method).ToList();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => Answer<TValue>(identifier, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            Answer<TValue>(identifier, args);

        private ValueTask<TValue> Answer<TValue>(string identifier, object?[]? args)
        {
            _calls.Add((identifier, args ?? []));
            if (typeof(TValue) == typeof(IJSObjectReference)) return new((TValue)(object)new Reference(this));
            return new(default(TValue)!);
        }

        private sealed class Reference(FakeJs js) : IJSObjectReference
        {
            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => js.Answer<TValue>(identifier, args);

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
                js.Answer<TValue>(identifier, args);

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Capture : IComponentActivator
    {
        public List<IComponent> Components { get; } = [];

        public IComponent CreateInstance(Type type)
        {
            IComponent component = (IComponent)Activator.CreateInstance(type)!;
            Components.Add(component);
            return component;
        }
    }
}
