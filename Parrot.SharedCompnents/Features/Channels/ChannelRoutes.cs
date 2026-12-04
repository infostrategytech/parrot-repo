using Parrot.SharedComponents.DesignSystem;

namespace Parrot.Web.Features.Dashboard.Channels.Models;

/// <param name="Title">What the expectation is, in a few words.</param>
/// <param name="Body">Why it matters, in the SME's terms.</param>
/// <param name="Details">Optional, behind a disclosure — the step-by-step nobody needs unless they are stuck.</param>
public sealed record RouteExpectation(
    string Title,
    string Body,
    IconName Glyph,
    string? Details = null,
    string? DetailsLabel = null);

/// <summary>The one thing on the page that is irreversible or easy to miss.</summary>
public sealed record RoutePriority(string Title, string Body, IconName? Glyph = null);

/// <summary>
/// A route a channel offers on its first screen.
///
/// Every channel uses the same shape, so the choice modal, the preparation page
/// and the failure screen are one implementation rather than one per channel.
/// </summary>
public sealed record ChannelRoute
{
    public required ChannelPath Id { get; init; }
    public required string Label { get; init; }
    public required string Explanation { get; init; }

    /// <summary>The short tag on the choice card — "Fresh Number", "Keep Your App".</summary>
    public required string Marker { get; init; }

    public required IconName Glyph { get; init; }
    public required string PageTitle { get; init; }
    public required string PageIntro { get; init; }
    public RoutePriority? Priority { get; init; }
    public IReadOnlyList<RouteExpectation> Expectations { get; init; } = [];

    /// <summary>The label on the button that opens Meta.</summary>
    public required string Cta { get; init; }

    /// <summary>The assurance beside it, because handing over a login deserves one.</summary>
    public required string Assurance { get; init; }

    /// <summary>What the person confirms before the button unlocks.</summary>
    public required string Acknowledgement { get; init; }

    /// <summary>Shown on the failure screen when this route is the one that broke.</summary>
    public IReadOnlyList<string> Recovery { get; init; } = [];
}

public sealed record PathChoiceCopy(string Title, string Intro);

public sealed record ProviderPopupCopy(string Provider, IconName Glyph, string Header, string Body, string Cta);

public sealed record MessageTestCopy(string Title, string From, string Fallback);

/// <summary>
/// Everything the Channels flows say, per channel and per route.
///
/// It is data rather than markup because the three channels differ only in
/// wording — one set of screens reads all of this. WhatsApp offers three routes
/// because a number can arrive three ways; Instagram and Facebook offer one
/// each, because there is nothing to choose between.
/// </summary>
public static class ChannelRoutes
{
    private static readonly ChannelRoute[] Whatsapp =
    [
        new()
        {
            Id = ChannelPath.New,
            Label = "Connect a new number",
            Explanation = "Set up a fresh number for customer messages in yára.",
            Marker = "Fresh number",
            Glyph = IconName.RiAddCircleFill,
            PageTitle = "Connect your new number",
            PageIntro = "Meta will create the WhatsApp connection and verify that the number belongs to you.",
            Priority = new(
                "This number will be managed in yára",
                "After setup, new customer messages to this number will appear in yára. Use a number that is not currently active on WhatsApp.",
                IconName.RiSmartphoneFill),
            Expectations =
            [
                new("Keep the phone nearby", "Meta will send a code by SMS or call.", IconName.RiSmartphoneFill),
                new("Use the name customers know", "Enter the brand or business name your customers recognise. It does not have to be your registered company name.", IconName.RiStore2Fill)
            ],
            Cta = "Continue with Facebook",
            Assurance = "Meta handles your Facebook login. yára never sees your password.",
            Acknowledgement = "This number is not currently on WhatsApp, and I can receive a verification code on it.",
            Recovery =
            [
                "Confirm the number is not currently on WhatsApp.",
                "Make sure it can receive an SMS or voice call."
            ]
        },
        new()
        {
            Id = ChannelPath.Coexistence,
            Label = "Use my WhatsApp Business number",
            Explanation = "Connect the number customers already know and keep using the Business app.",
            Marker = "Keep your app",
            Glyph = IconName.RiSmartphoneFill,
            PageTitle = "Use your existing business number",
            PageIntro = "Your WhatsApp Business app stays active while yára helps manage the same number.",
            Priority = new(
                "Your chat history choice happens once",
                "Meta may ask whether to share up to 180 days of eligible chats. Choose Share if you want them in yára, you may not get another opportunity."),
            Expectations =
            [
                new("Your app stays available", "You can continue one-to-one conversations in WhatsApp Business.", IconName.RiChat3Fill),
                new("Group chats and calls stay in WhatsApp", "They will not appear in yára, and your AI agent cannot respond to them.", IconName.RiGroupFill),
                new("Some devices may need reconnecting", "Linked devices may sign out during setup. You can reconnect supported devices afterwards.", IconName.RiComputerFill,
                    "WhatsApp for Windows and Wear OS are not supported with this connection.", "View device limitations"),
                new("Keep the app active", "Open WhatsApp Business at least once every two weeks to stay connected.", IconName.RiCalendarCheckFill)
            ],
            Cta = "Continue with Facebook",
            Assurance = "Meta handles your Facebook login. yára never sees your password.",
            Acknowledgement = "I understand the one-time chat-history choice and that group chats, calls and some devices will not sync with yára.",
            Recovery =
            [
                "Update the WhatsApp Business app to the latest version.",
                "Open the app on the main phone before trying again."
            ]
        },
        new()
        {
            Id = ChannelPath.Migration,
            Label = "Move from another provider",
            Explanation = "Bring an existing WhatsApp API number from your current platform.",
            Marker = "Switch provider",
            Glyph = IconName.RiExchangeBoxFill,
            PageTitle = "Move your number to yára",
            PageIntro = "Meta will transfer your WhatsApp Business Platform number from your current provider.",
            Priority = new(
                "Your number moves, provider data does not",
                "Your WhatsApp number can move to yára. Chats, contacts, tags, notes and automations from your current provider will not.",
                IconName.RiExchangeBoxFill),
            Expectations =
            [
                new("Complete Meta's checks first", "Your business and WhatsApp account must be approved, with a valid payment method.", IconName.RiShieldCheckFill),
                new("Switch off two-step verification", "Do this in WhatsApp Manager, or ask your current provider to do it.", IconName.RiLock2Fill),
                new("Keep the number available", "Meta may send a verification code by SMS or phone call.", IconName.RiSmartphoneFill),
                new("Test before cancelling", "Keep your current provider until messages work in yára.", IconName.RiCheckboxCircleFill)
            ],
            Cta = "Continue with Facebook",
            Assurance = "Meta handles your Facebook login. yára never sees your password.",
            Acknowledgement = "I have completed Meta's requirements, saved the provider data I need and will keep my provider active until messages work in yára.",
            Recovery =
            [
                "Switch off two-step verification for the number.",
                "Confirm business verification and add a payment method in Meta."
            ]
        }
    ];

    // Instagram Login needs no Facebook Page and still covers messaging,
    // comments, publishing and insights, so a second route would only ask the
    // SME to make a choice with no real consequence.
    private static readonly ChannelRoute[] Instagram =
    [
        new()
        {
            Id = ChannelPath.InstagramLogin,
            Label = "Connect with Instagram",
            Explanation = "Sign in with Instagram. No Facebook Page needed.",
            Marker = "Simplest",
            Glyph = IconName.RiInstagramFill,
            PageTitle = "Connect with your Instagram Login",
            PageIntro = "Instagram opens a window where you approve yára. You never leave your Instagram account.",
            Priority = new(
                "You do not need a Facebook Page",
                "yára signs in with Instagram directly, so it makes no difference whether you have a Facebook Page or whether it is linked.",
                IconName.RiInstagramFill),
            Expectations =
            [
                new("You need a professional account", "Your Instagram must be a Business or Creator account. Switching is free and takes a minute in Instagram settings.", IconName.RiStore2Fill,
                    "Instagram → Settings → Account type and tools → Switch to professional account."),
                new("Approve the full list", "Instagram asks once, for your messages, comments and replies together. Approve all of it so your inbox is complete.", IconName.RiChat3Fill),
                new("Story replies and mentions arrive too", "Replies to your stories and @mentions come into the same inbox as DMs.", IconName.RiGroupFill),
                new("Messages stay in Instagram as well", "You can keep using the Instagram app. yára does not take the account over.", IconName.RiSmartphoneFill)
            ],
            Cta = "Continue with Instagram",
            Assurance = "Instagram handles the sign-in. yára never sees your password.",
            Acknowledgement = "My Instagram is a Business or Creator account, and I am ready to approve the full list.",
            Recovery =
            [
                "Check your Instagram is a Business or Creator account, not personal.",
                "Make sure you are signed in as the account owner, not a collaborator."
            ]
        }
    ];

    // Signing in and picking a Page is the only way in, so there is nothing to
    // choose between. Unlike WhatsApp this needs no Tech Provider approval.
    private static readonly ChannelRoute[] Facebook =
    [
        new()
        {
            Id = ChannelPath.FacebookPage,
            Label = "Connect your Facebook Page",
            Explanation = "Sign in with Facebook and pick the Page customers message.",
            Marker = "Your Page",
            Glyph = IconName.RiFacebookCircleFill,
            PageTitle = "Connect your Facebook Page",
            PageIntro = "Facebook opens a window where you choose the Page whose messages should reach yára.",
            Priority = new(
                "Messages come from a Page, not a profile",
                "yára connects to a Facebook Page. A personal profile cannot receive business messages, so you need a Page before you start.",
                IconName.RiFacebookCircleFill),
            Expectations =
            [
                new("You need a Page you manage", "Create one free in Facebook if you do not have one yet. It takes a few minutes.", IconName.RiStore2Fill,
                    "Facebook → Menu → Pages → Create new Page."),
                new("Your role must include messaging", "Not every Page role can reply to messages. If your Page list looks empty, ask the owner to give you messaging access.", IconName.RiShieldCheckFill),
                new("Approve the full list", "Facebook asks once, for your messages and your Page details together. Approve all of it so your inbox is complete.", IconName.RiChat3Fill),
                new("You keep replying in Facebook", "Facebook and Business Suite carry on working. yára does not take the Page over.", IconName.RiSmartphoneFill)
            ],
            Cta = "Continue with Facebook",
            Assurance = "Facebook handles the sign-in. yára never sees your password.",
            Acknowledgement = "I manage a Facebook Page and my role lets me reply to its messages.",
            Recovery =
            [
                "Check you are signed in to an account that manages the Page.",
                "Ask the Page owner for a role that includes messaging."
            ]
        }
    ];

    // X: one route, the same shape as Facebook's — sign in, approve DMs.
    private static readonly ChannelRoute[] X =
    [
        new()
        {
            Id = ChannelPath.XLogin,
            Label = "Connect your X account",
            Explanation = "Sign in with X and approve access to your DMs.",
            Marker = "Your account",
            Glyph = IconName.RiChat3Fill,
            PageTitle = "Connect your X account",
            PageIntro = "X opens a window where you approve yára. You stay signed in to X as usual.",
            Priority = new(
                "Customers must be able to DM you",
                "yára can only bring in the DMs X lets through. If only people you follow can message you, open your DMs to everyone before you start.",
                IconName.RiChat3Fill),
            Expectations =
            [
                new("Use your business's account", "Sign in with the X account your customers know, not a personal one.", IconName.RiUser3Fill),
                new("Open your DMs to everyone", "Allow message requests from everyone, so customers you don't follow can reach you.", IconName.RiLock2Fill,
                    "X → Settings → Privacy and safety → Direct messages → Allow message requests from everyone."),
                new("Approve read and write", "X asks once to read and send your DMs. Approve both so yára can reply.", IconName.RiShieldCheckFill),
                new("You keep replying in X", "The X app carries on working. yára does not take the account over.", IconName.RiSmartphoneFill)
            ],
            Cta = "Continue with X",
            Assurance = "X handles the sign-in. yára never sees your password.",
            Acknowledgement = "This is my business's X account and anyone can send it a DM.",
            Recovery =
            [
                "Check you are signed in to your business's X account.",
                "Allow message requests from everyone in X's DM settings."
            ]
        }
    ];

    public static IReadOnlyList<ChannelRoute> For(ChannelId channel) => channel switch
    {
        ChannelId.Whatsapp => WhatsappOffered,
        ChannelId.Instagram => Instagram,
        ChannelId.Facebook => Facebook,
        ChannelId.X => X,
        _ => []
    };

    /// <summary>
    /// Move from Another Provider is not offered for now (designer, 8 October
    /// 2026): its card gave way to manual setup. Its copy stays, for when it is.
    /// </summary>
    private static readonly ChannelRoute[] WhatsappOffered = [.. Whatsapp.Where(route => route.Id != ChannelPath.Migration)];

    /// <summary>
    /// The manual setup's card on the choice, beside the routes (WhatsApp,
    /// Facebook). No time on it (designer, 8 October 2026).
    /// </summary>
    public static string ManualExplanation(ChannelId channel) => channel switch
    {
        ChannelId.Whatsapp => "Use your own Meta app and connect your number step by step.",
        _ => "Use your own Meta app and connect your Page step by step."
    };

    public static ChannelRoute? Find(ChannelId channel, ChannelPath? path) =>
        path is null ? null : For(channel).FirstOrDefault(route => route.Id == path);

    public static PathChoiceCopy Choice(ChannelId channel) => channel switch
    {
        // Sentence case, and a subtitle that fits a manual option as well as
        // the kinds of number (designer, 8 October 2026).
        ChannelId.Whatsapp => new("How do you want to connect WhatsApp?",
            "Choose how you’d like to connect. We’ll guide you through the rest."),
        ChannelId.Instagram => new("How do you want to connect Instagram?",
            "Both routes bring your DMs into yára. Choose the one that matches your account."),
        ChannelId.X => new("How do you want to connect X?",
            "Choose the option that matches your account."),
        _ => new("How do you want to connect Facebook?",
            "Choose how you’d like to connect. We’ll guide you through the rest.")
    };

    /// <summary>
    /// Whose window opens, and what it says. WhatsApp and Facebook hand off to
    /// Meta; Instagram Login hands off to Instagram itself, so calling it
    /// "Meta" there would name a company the SME never sees on screen.
    /// </summary>
    public static ProviderPopupCopy Popup(ChannelId channel) => channel switch
    {
        ChannelId.Whatsapp => new("Meta", IconName.RiFacebookCircleFill,
            "Facebook · Connect your WhatsApp Business account",
            "This is Meta’s window. Your business signs in, picks a business portfolio and WhatsApp account, verifies the number by SMS, and approves access.",
            "Finish in Meta"),
        ChannelId.Instagram => new("Instagram", IconName.RiInstagramFill,
            "Instagram · Connect your professional account",
            "This is Instagram’s window. You sign in, choose your professional account, and approve the access yára asked for.",
            "Finish in Instagram"),
        // The sprite has no X glyph; the popup draws ChannelIcon's X mark instead of this one.
        ChannelId.X => new("X", IconName.RiExternalLinkLine,
            "X · Authorize yára",
            "This is X’s window. You sign in, and approve read and write access to your direct messages for yára.",
            "Finish in X"),
        _ => new("Facebook", IconName.RiFacebookCircleFill,
            "Facebook · Connect your Page",
            "This is Facebook’s window. You sign in, choose the Page you manage, and approve the access yára asked for.",
            "Finish in Facebook")
    };

    /// <summary>The live check reads differently per channel: a number, a handle, a Page.</summary>
    public static MessageTestCopy Test(ChannelId channel) => channel switch
    {
        ChannelId.Whatsapp => new("Send a message to your number", "From another phone,", "your business number"),
        ChannelId.Instagram => new("Send a DM to your account", "From another Instagram account,", "your Instagram account"),
        ChannelId.X => new("Send a DM to your account", "From another X account,", "your X account"),
        ChannelId.TikTok => new("Send a message to your account", "From another TikTok account,", "your TikTok business account"),
        _ => new("Send a message to your Page", "From another Facebook account,", "your Facebook Page")
    };

    /// <summary>
    /// A phone number kept on one line ("+234 803 456 7890" never splits after
    /// "+234"); anything else as it is, so a long Page name can still wrap.
    /// </summary>
    public static string KeepTogether(string text) =>
        text.StartsWith('+') ? text.Replace(' ', ' ') : text;

    /// <summary>The three real calls after Meta hands back the code, named per channel.</summary>
    public static IReadOnlyList<string> ConnectingSteps(ChannelId channel) => channel switch
    {
        ChannelId.Whatsapp => ["Confirming your WhatsApp account", "Preparing your business number", "Turning on your messages"],
        ChannelId.Instagram => ["Confirming your Instagram account", "Linking your professional profile", "Turning on your messages"],
        ChannelId.X => ["Confirming your X account", "Checking your permissions", "Turning on your messages"],
        _ => ["Confirming your Facebook account", "Linking your Page", "Turning on your messages"]
    };

    /// <summary>The three stages those calls move through, in order.</summary>
    public static readonly EmbeddedStage[] ConnectingStages =
        [EmbeddedStage.Linking, EmbeddedStage.Registering, EmbeddedStage.Subscribing];
}
