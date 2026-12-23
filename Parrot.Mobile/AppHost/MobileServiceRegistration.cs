using Microsoft.Extensions.DependencyInjection;
using Parrot.SharedComponents.Services;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;
using Parrot.SharedComponents.Features.Customers;

namespace Parrot.Mobile.AppHost;

/// <summary>The shared Android/iOS composition root. No web-server dependency or fake API fallback.</summary>
public static class MobileServiceRegistration
{
    public static IServiceCollection AddMobileFrontend(this IServiceCollection services)
    {
        services.AddMauiBlazorWebView();
        services.AddSingleton<MobileHostState>();
        services.AddSingleton(new MobileAppVersion(AppInfo.Current.VersionString, AppInfo.Current.BuildString));
        services.AddScoped<IMobileProfile, UnavailableMobileProfile>();
        services.AddScoped<IMobileProfileEmail, UnavailableMobileProfileEmail>();
        services.AddScoped<IMobileSessions, UnavailableMobileSessions>();
        // Settings › Activity log: live registration reads the API's (owner only).
        services.AddScoped<Parrot.Web.Features.Settings.IActivityLog, Parrot.Web.Features.Settings.UnavailableActivityLog>();
        services.AddScoped(_ => new MobileAuthSession(requireSignIn: true));
        services.AddScoped<MobileEnrollmentDraft>();
        services.AddScoped<MobileSignInDraft>();
        services.AddScoped<IMobileTwoFactorSignIn, UnavailableMobileTwoFactorSignIn>();
        services.AddScoped<IMobileWorkspaceSetup, UnavailableMobileWorkspaceSetup>();
        services.AddScoped<IMobileWorkspaceCreation, UnavailableMobileWorkspaceCreation>();
        // Settings › Business profile: live registration adds the workspace name and logo; extra details are demo only.
        services.AddScoped<IMobileBusinessProfile, UnavailableMobileBusinessProfile>();
        services.AddScoped<Parrot.SharedComponents.Features.Billing.IWorkspaceBilling, Parrot.SharedComponents.Features.Billing.UnavailableWorkspaceBilling>();
        services.AddScoped<IMobileEnrollment, UnavailableMobileEnrollment>();
        services.AddScoped<IMobileSocialSignIn, UnavailableMobileSocialSignIn>();
        services.AddScoped<MobileRecoveryDraft>();
        services.AddScoped<IMobilePasswordRecovery, UnavailableMobilePasswordRecovery>();
        services.AddScoped<IMobilePasswordChange, UnavailableMobilePasswordChange>();
        // Notifications: none without the API (the bell says they're on the way; live registration reads the API's); choices aren't saved yet.
        services.AddScoped<Parrot.Web.Features.Notifications.INotificationFeed, Parrot.Web.Features.Notifications.UnavailableNotificationFeed>();
        services.AddScoped<Parrot.Web.Features.Settings.INotificationSettingsStore, Parrot.Web.Features.Settings.UnavailableNotificationSettings>();
        // The phone's own notifications: the permission, a channel per group, and opening the page when tapped.
        services.AddScoped<IMobilePush, PlatformServices.NativeMobilePush>();
        // Logging back in: who was here last, their fingerprint, and the device log-in it unlocks (demo only until the API has one).
        services.AddSingleton<IMobileDeviceMemory, PlatformServices.NativeDeviceMemory>();
        services.AddSingleton<MobileReturningSignIn>();
        services.AddSingleton<MobileLastPlace>();
        services.AddScoped<IMobileBiometrics, PlatformServices.NativeMobileBiometrics>();
        services.AddScoped<IMobileDeviceSignIn, UnavailableMobileDeviceSignIn>();
        // A felt reply to a few meaningful moments (Agents: a switch, a choice, going live).
        services.AddSingleton<IMobileHaptics, PlatformServices.NativeMobileHaptics>();
        // An agent's voice, while the owner is talking to it.
        services.AddSingleton<IMobileSpeech, PlatformServices.NativeMobileSpeech>();
        // Agents: the list and an agent's page share one view of them; which agents have been tested as a customer.
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.AgentReadiness>();
        services.AddScoped<MobileAgents>();
        // How every reply sounds, set once for the workspace: the demo's copy until the real app connects the AI service's.
        services.AddScoped<IMobileReplySettings, DemoMobileReplySettings>();
        // Telling an agent its job through the AI service: the real app connects it (MobileLiveBackend).
        services.AddScoped<IMobileOrientation, UnavailableMobileOrientation>();
        // The live voice call with the AI (the web's ai-voice.js, in the app's page).
        services.AddScoped<Parrot.SharedComponents.Services.AiVoiceInterop>();
        services.AddScoped<IMobileAiActivity, UnavailableMobileAiActivity>();
        services.AddScoped<IMobileAgentDirectory, UnavailableMobileAgentDirectory>();
        // With sample data the phone posts its own notifications; in the real app the API sends them.
        services.AddScoped(provider => new MobileNotificationDelivery(
            provider.GetRequiredService<Parrot.Web.Features.Notifications.INotificationFeed>(),
            provider.GetRequiredService<Parrot.Web.Features.Settings.INotificationSettingsStore>(),
            provider.GetRequiredService<IMobilePush>(), provider.GetRequiredService<MobileHostState>(),
            postsOnPhone: provider.GetService<IMobileNotificationSamples>() is not null,
            agents: provider.GetService<Parrot.SharedComponents.Features.Inbox.IInboxAgentActions>(),
            inbox: provider.GetService<Parrot.SharedComponents.Features.Inbox.IInboxData>()));
        services.AddScoped<IMobileSignIn, UnavailableMobileSignIn>();
        services.AddScoped<IMobileShellData, UnavailableMobileShellData>();
        services.AddScoped<IInboxData, UnavailableInboxData>();
        services.AddScoped<IInboxLiveData, UnavailableInboxLiveData>();
        services.AddScoped<IInboxAgentActions, UnavailableInboxAgentActions>();
        services.AddScoped<IInboxMediaData, UnavailableInboxMediaData>();
        services.AddScoped<IInboxCustomerData, UnavailableInboxCustomerData>();
        services.AddScoped<IInboxCustomerTasks, UnavailableInboxCustomerTasks>();
        services.AddScoped<IInboxTaskWork, UnavailableInboxTaskWork>();
        services.AddScoped<ITaskBoard, UnavailableTaskBoard>();
        services.AddScoped<ICustomerDirectory, UnavailableCustomerDirectory>();
        services.AddScoped<Parrot.Web.Features.Dashboard.Knowledge.IKnowledgeMemory, Parrot.Web.Features.Dashboard.Knowledge.UnavailableKnowledgeMemory>();
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAgentStore, Parrot.Web.Features.Dashboard.AiAgents.UnavailableAgentStore>();
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAiOperationsFeed, Parrot.Web.Features.Dashboard.AiAgents.UnavailableAiOperationsFeed>();
        services.AddSingleton<Parrot.Web.Features.Dashboard.AiAgents.IAgentCapabilities, Parrot.Web.Features.Dashboard.AiAgents.LiveAgentCapabilities>();
        services.AddScoped<Parrot.Mobile.Components.Features.Overview.IOverviewMoneySource, Parrot.Mobile.Components.Features.Overview.UnavailableOverviewMoneySource>();
        services.AddScoped<IMobileWallet, UnavailableMobileWallet>();
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IJobInterview, Parrot.Web.Features.Dashboard.AiAgents.UnavailableJobInterview>();
        services.AddScoped<Parrot.Web.Features.Dashboard.AiAgents.IAgentBriefing, Parrot.Web.Features.Dashboard.AiAgents.BasicAgentBriefing>();
        services.AddScoped<Parrot.Web.Features.Dashboard.Tools.IWorkspaceTools, Parrot.Web.Features.Dashboard.Tools.UnavailableWorkspaceTools>();
        services.AddSingleton<Parrot.Web.Features.Dashboard.Customers.ICustomerListReader, Parrot.Web.Features.Dashboard.Customers.UnavailableCustomerListReader>();
        services.AddScoped<IInboxConversationActions, UnavailableInboxConversationActions>();
        services.AddScoped<IInboxNotes, UnavailableInboxNotes>();
        services.AddScoped<IInboxSavedReplies, UnavailableInboxSavedReplies>();
        services.AddScoped<Parrot.Web.Features.Dashboard.Catalog.ICatalogStore, Parrot.Web.Features.Dashboard.Catalog.UnavailableCatalogStore>();
        services.AddScoped<Parrot.Web.Features.Dashboard.Catalog.ICatalogPhotos, Parrot.Web.Features.Dashboard.Catalog.UnavailableCatalogPhotos>();
        services.AddScoped<Parrot.Web.Features.Dashboard.Catalog.IOfferingDiscovery, Parrot.Web.Features.Dashboard.Catalog.UnavailableOfferingDiscovery>();
        services.AddSingleton<Parrot.Web.Features.Dashboard.Catalog.IPriceListReader, Parrot.Web.Features.Dashboard.Catalog.UnavailablePriceListReader>();
        services.AddScoped<Parrot.SharedComponents.Features.Channels.IChannelConnections, Parrot.SharedComponents.Features.Channels.UnavailableChannelConnections>();
        // Reading a caption is the frontend's own (as the web's), and what's being brought in lasts the session.
        services.AddSingleton<Parrot.Web.Features.Dashboard.Catalog.ConceptE.ICaptionReader, Parrot.Web.Features.Dashboard.Catalog.ConceptE.DemoCaptionReader>();
        services.AddScoped<Components.Features.Catalog.ProductImport>();
        // A price list file (Excel or CSV) is read on the phone, as the web reads it in the browser: no backend needed.
        services.AddScoped<Components.Features.Catalog.IPriceSheetPicker, PlatformServices.NativePriceSheetPicker>();
        // Customers import: a list file (Excel, CSV or contacts) and the phone's contacts, both read on the phone.
        services.AddScoped<Components.Features.Customers.ICustomerFilePicker, PlatformServices.NativeCustomerFilePicker>();
        services.AddScoped<Components.Features.Customers.IPhoneContacts, PlatformServices.NativePhoneContacts>();
        services.AddScoped<AppShellState>();
        services.AddScoped<AuroraInterop>();
        services.AddScoped<ToastService>();
        services.AddScoped<InboxSession>();
        services.AddScoped<InboxAgentSession>();
        services.AddScoped<IInboxAttachmentDevice, PlatformServices.NativeInboxAttachmentDevice>();
        services.AddScoped<IInboxPlatformNavigation, PlatformServices.NativeInboxPlatformNavigation>();
        services.AddScoped<ITaskDirections, PlatformServices.NativeTaskDirections>();
        services.AddScoped<Parrot.SharedComponents.Features.IYaraWebsite, PlatformServices.NativeYaraWebsite>();
        services.AddScoped<IInboxVoiceCapture, PlatformServices.NativeInboxVoiceCapture>();
        // Speaking instead of typing (Knowledge): the phone's own speech recogniser, nothing recorded or uploaded.
        services.AddScoped<IDictation, PlatformServices.NativeDictation>();
        // The code is in the email: open the phone's email app at its inbox.
        services.AddScoped<IMobileEmailApp, PlatformServices.NativeEmailApp>();
        services.AddScoped<VoiceInterop>();

        // Register reviewed feature contracts and explicit real/demo adapters here
        // when their first mobile journey is implemented. The current host has no
        // authenticated product clients: do not make placeholders imply otherwise.
        return services;
    }
}
