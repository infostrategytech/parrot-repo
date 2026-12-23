using Microsoft.Extensions.DependencyInjection;
using Parrot.SharedComponents.Features.Channels;
using Parrot.SharedComponents.Features.Customers;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The real app (designer, 1 December 2026: "the demo for building and testing locally, and the one that uses the real
/// backend", as the web has). Added after <see cref="MobileServiceRegistration.AddMobileFrontend"/>, it puts the real
/// connections in place of the "not connected yet" ones: email auth, password recovery, workspace and Inbox.
/// Everything else keeps its unavailable state until it's connected.
/// </summary>
public static class MobileLiveBackend
{
    public static IServiceCollection AddMobileLiveBackend(this IServiceCollection services)
    {
        services.AddSingleton<MobileApiSession>();
        services.AddSingleton<MobileInboxRealtime>();
        services.AddSingleton<IMobileInboxRealtime>(provider => provider.GetRequiredService<MobileInboxRealtime>());
        services.AddSingleton<IMobileNotificationSignals>(provider => provider.GetRequiredService<MobileInboxRealtime>());
        // The bell from the API; the live connection tells it when to read again.
        services.AddScoped<Parrot.Web.Features.Notifications.INotificationFeed>(provider => new ApiMobileNotificationFeed(
            provider.GetRequiredService<MobileApiSession>(), provider.GetRequiredService<IMobileNotificationSignals>()));
        // Push from the API: this phone's token goes to its session while push is on (started in MauiProgram).
        services.AddSingleton(provider => new MobilePushRegistration(provider.GetRequiredService<MobileApiSession>(), new PlatformServices.NativeMobilePush()));
        services.AddScoped(provider =>
        {
            var api = provider.GetRequiredService<MobileApiSession>();
            var session = new MobileAuthSession(requireSignIn: true);
            // Opens signed in while the kept session lasts.
            if (api.Current is { } kept) session.Start(kept.ToSignInResult());
            // Logging out, or the session running out, forgets it on the phone; the API refusing it ends it.
            session.Changed += () =>
            {
                if (session.SignedIn) return;
                // Signed out (or the session ran out): the API ends it too, so its refresh token can't be used again.
                var leaving = api.Current;
                api.Clear();
                if (leaving is not null) _ = api.SignOutAsync(leaving, CancellationToken.None);
            };
            api.Refused += session.End;
            // A renewed session lasts longer: the phone stays signed in while it's used.
            api.Renewed += until => session.ExtendTo(until);
            return session;
        });
        services.AddScoped<IMobileSignIn, ApiMobileSignIn>();
        // Email two-factor: the code that finishes a sign-in, and turning it on and off in Settings › Security.
        services.AddScoped<ApiMobileTwoFactor>();
        services.AddScoped<IMobileTwoFactorSignIn>(provider => provider.GetRequiredService<ApiMobileTwoFactor>());
        services.AddScoped<IMobileEmailChallenge>(provider => provider.GetRequiredService<ApiMobileTwoFactor>());
        services.AddScoped<IMobileEmailFactor>(provider => provider.GetRequiredService<ApiMobileTwoFactor>());
        // Continue with Google or Facebook: the web's sign-in in the phone's browser, back to the app with a one-time code.
        services.AddScoped<IMobileSocialSignIn, ApiMobileSocialSignIn>();
        // Fingerprint log-in: the phone, once trusted, trades its device token for a session (Settings › Security).
        services.AddScoped<IMobileDeviceSignIn, ApiMobileDeviceSignIn>();
        services.AddScoped<IMobileEnrollment, ApiMobileEnrollment>();
        services.AddScoped<IMobilePasswordRecovery, ApiMobilePasswordRecovery>();
        services.AddScoped<IMobilePasswordChange, ApiMobilePasswordChange>();
        services.AddScoped<IMobileWorkspaceSetup, ApiMobileWorkspaceSetup>();
        services.AddScoped<IMobileWorkspaceCreation, ApiMobileWorkspaceCreation>();
        services.AddScoped<IMobileShellData, ApiMobileShellData>();
        services.AddScoped<ApiMobileProfile>();
        services.AddScoped<IMobileProfile>(provider => provider.GetRequiredService<ApiMobileProfile>());
        services.AddScoped<IMobileWorkspacePreference>(provider => provider.GetRequiredService<ApiMobileProfile>());
        services.AddScoped<IMobileBusinessProfile, ApiMobileBusinessProfile>();
        // Signed-in devices (api/auth/sessions, since 4 December 2026).
        services.AddScoped<IMobileSessions, ApiMobileSessions>();
        // Wallet, as the web's (api/payments/wallet and the links waiting to be paid); the Overview's money comes from it.
        services.AddScoped<IMobileWallet, ApiMobileWallet>();
        services.AddScoped<Parrot.Mobile.Components.Features.Overview.IOverviewMoneySource, Parrot.Mobile.Components.Features.Overview.WalletOverviewMoneySource>();
        services.AddScoped<ICustomerDirectory, ApiMobileCustomerDirectory>();
        services.AddScoped<IChannelConnections, ApiMobileChannelConnections>();
        services.AddScoped<IMobileAiActivity, ApiMobileAiActivity>();
        // The agents' day as the demo shows it (designer, 6 December 2026): the web's AI Operations API, owner only.
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAiOperationsFeed, ApiMobileAiOperationsFeed>();
        // Telling an agent its job: the AI service's orientation, as on the web (designer, 6 December 2026).
        services.AddScoped<IMobileOrientation, ApiMobileOrientation>();
        // Test as a customer: the AI service's turn on its web channel (designer, 8 December 2026).
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAgentBriefing, ApiMobileAgentBriefing>();
        // What the business's AI knows: the AI service's business knowledge, as on the web (designer, 7 December 2026).
        services.AddScoped<Parrot.Web.Features.Dashboard.Knowledge.IKnowledgeMemory>(provider => new ApiMobileKnowledge(provider.GetRequiredService<MobileApiSession>()));
        // How every reply sounds: the workspace's reply settings on the AI service, as on the web.
        services.AddScoped<IMobileReplySettings>(provider => new ApiMobileReplySettings(provider.GetRequiredService<MobileApiSession>()));
        services.AddScoped<Parrot.Web.Features.Settings.IActivityLog>(provider => new ApiMobileActivityLog(provider.GetRequiredService<MobileApiSession>()));
        services.AddScoped(provider => new ApiMobileAgentDirectory(provider.GetRequiredService<MobileApiSession>()));
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAgentStore>(provider => provider.GetRequiredService<ApiMobileAgentDirectory>());
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAgentCapabilities, MobileOmniAgentCapabilities>();
        // Products & Services: the catalog service the web uses, as the signed-in person (designer, 7 December 2026).
        // One connection for the items and the photos picked for them, so a photo's key goes with the save.
        if (ApiMobileCatalog.Available)
        {
            services.AddScoped(provider => new ApiMobileCatalog(provider.GetRequiredService<MobileApiSession>()));
            services.AddScoped<Parrot.Web.Features.Dashboard.Catalog.ICatalogStore>(provider => provider.GetRequiredService<ApiMobileCatalog>());
            services.AddScoped<Parrot.Web.Features.Dashboard.Catalog.ICatalogPhotos>(provider => provider.GetRequiredService<ApiMobileCatalog>());
        }
        services.AddScoped<ApiMobileTaskBoard>();
        services.AddScoped<ITaskBoard>(provider => provider.GetRequiredService<ApiMobileTaskBoard>());
        services.AddScoped<IInboxCustomerTasks>(provider => provider.GetRequiredService<ApiMobileTaskBoard>());
        // The Inbox: one connection behind each of its parts.
        services.AddScoped<ApiInboxData>();
        services.AddScoped<IInboxData>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IMobileAgentQuestions, ApiMobileAgentQuestions>();
        services.AddScoped<IInboxConversationActions>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxAgentActions>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxLiveData>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxMediaData>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxSearch>(provider => provider.GetRequiredService<ApiInboxData>());
        // Voice notes' bars, from their audio (the page can't read the API's media links itself).
        services.AddSingleton<Parrot.SharedComponents.Services.IVoiceNoteAudio, MobileVoiceNoteAudio>();
        services.AddScoped<IInboxNotes>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxSavedReplies>(provider => provider.GetRequiredService<ApiInboxData>());
        services.AddScoped<IInboxCustomerData>(provider => provider.GetRequiredService<ApiInboxData>());
        // Conversation events only. Tasks are read on demand; teammate questions aren't supported by the API.
        services.AddScoped<IInboxTaskWork>(provider => provider.GetRequiredService<ApiInboxData>());
        return services;
    }
}
