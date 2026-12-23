using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Parrot.SharedComponents.Services;
using Parrot.Web.Components.Pages.Dashboard.Tools;
using Parrot.Web.Features.Dashboard.Tools;

namespace Test.Parrot.Api.Tests.Web.Tools;

// The agent page's "With your tools" switches: a save the server refuses must say why, not quietly flip back.
public sealed class AgentToolsTests
{
    private static readonly ToolConnection Calendar = new(Guid.Parse("8f0d1c52-4b0e-4c55-9d61-2f8a3c9e7a10"), "google-calendar",
        "calendar@example.test", null, null, ["create-events"], false, ToolConnectionStatus.Connected, DateTimeOffset.UnixEpoch, 1);

    [Fact]
    public async Task SetOnAsync_WhenTheServerRefuses_KeepsShowingWhy()
    {
        RefusingTools store = new(new HttpRequestException("The AI service has no record of that.", null, HttpStatusCode.NotFound));
        Capture capture = new();
        await using ServiceProvider services = new ServiceCollection().AddLogging()
            .AddSingleton<IWorkspaceTools>(store).AddSingleton<NavigationManager>(new TestNavigation()).AddSingleton<ToastService>()
            .AddSingleton<IComponentActivator>(capture).BuildServiceProvider();
        await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<AgentTools>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["AgentId"] = "agt_controlled", ["AgentName"] = "Cunha" })));
        await root.QuiescenceTask;

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            AgentTools tools = capture.Components.OfType<AgentTools>().Single();
            Task save = (Task)typeof(AgentTools).GetMethod("SetOnAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tools, [Calendar, true])!;
            await save;
        });

        Assert.Equal(1, store.Saves);
        Assert.Equal(2, store.Reads);
        Assert.Equal("The AI service has no record of that.",
            typeof(AgentTools).GetField("_error", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(capture.Components.OfType<AgentTools>().Single()));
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

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/dashboard/ai-operations/agt_controlled");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }

    private sealed class RefusingTools(Exception refusal) : IWorkspaceTools
    {
        public int Reads { get; private set; }
        public int Saves { get; private set; }
        public bool Available => true;
        public bool IsPreview => false;
        public bool SupportsAgentAccess => true;

        public Task<WorkspaceToolsSnapshot> ReadAsync(string? agentId = null, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(new WorkspaceToolsSnapshot([Calendar], [], true));
        }

        public Task<ToolAgentAccess> SetAccessAsync(ToolAgentAccess access, CancellationToken ct = default)
        {
            Saves++;
            return Task.FromException<ToolAgentAccess>(refusal);
        }

        public Task<ToolSetup> BeginAsync(string toolId, Guid? connectionId = null, bool signInAgain = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ToolSetup> CheckAuthorizationAsync(Guid setupId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ToolSignInResult> FinishSignInAsync(string? code, string? state, string? error, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ToolSetup> SubmitKeysAsync(Guid setupId, string publicKey, string secretKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SheetDetails> ReadSheetAsync(Guid setupId, string spreadsheetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ToolConnection> ConfigureAsync(Guid setupId, ConfigureToolRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DisconnectAsync(Guid connectionId, int expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ToolConnection> UpdateGoogleCalendarSettingsAsync(Guid connectionId, bool allowDoubleBooking, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
