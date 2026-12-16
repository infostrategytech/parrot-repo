using Parrot.Mobile.AppHost;
using Xunit;

// MobileRoutes.PasswordResetLink takes the phone's reset link; it lives with password recovery, which isn't compiled here.
namespace Parrot.Mobile.AppHost
{
    public sealed record MobileResetLink(string UserId, string Token);
}

namespace Test.Parrot.Api.Tests.Mobile
{
    // Where a notification opens on the phone, from the web link the API gives it: the phone's own page for the same
    // thing, and Notifications for anything it can't place.
    public class MobileNotificationLinksTests
    {
        private const string Connection = "53d047a3-0000-4000-8000-000000000001";

        [Theory]
        [InlineData("/dashboard/tasks/T-1042", "/dashboard/tasks/task?id=T-1042")]
        [InlineData("/dashboard/tasks?view=mine", "/dashboard/tasks")]
        [InlineData("/dashboard/customers/C-7", "/dashboard/customers/customer?id=C-7")]
        [InlineData("/dashboard/wallet", "/dashboard/wallet")]
        [InlineData("/dashboard/tools", "/dashboard/tools")]
        [InlineData("/dashboard/channels", "/dashboard/channels")]
        [InlineData("/dashboard/ai-operations", "/dashboard/ai-operations")]
        [InlineData("/dashboard/ai-operations/agt-1", "/dashboard/ai-operations/agent?id=agt-1")]
        [InlineData("/dashboard/ai-operations/agt-1/builder", "/dashboard/ai-operations/agent?id=agt-1")]
        [InlineData("/dashboard/ai-operations/new-agent", "/dashboard/ai-operations")]
        [InlineData("/ai-operations/agt-1", "/dashboard/ai-operations/agent?id=agt-1")]
        [InlineData("/dashboard/knowledge", "/dashboard/knowledge")]
        [InlineData("/dashboard/knowledge?review=1", "/dashboard/knowledge/check")]
        [InlineData("/dashboard/knowledge?review=0", "/dashboard/knowledge")]
        [InlineData("/dashboard/knowledge/review", "/dashboard/knowledge/check")]
        [InlineData("/dashboard/settings/billing", "/dashboard/settings/billing")]
        [InlineData("/dashboard/settings/security", "/dashboard/settings/security")]
        [InlineData("/dashboard/settings/notifications", "/dashboard/settings/notifications")]
        [InlineData("/dashboard/settings/wallet", "/dashboard/wallet")]
        [InlineData("/dashboard/settings/team", "/dashboard/settings")]
        [InlineData("/dashboard/", "/dashboard")]
        public void A_web_link_opens_the_phones_page_for_it(string href, string route) =>
            Assert.Equal(route, MobileNotificationLinks.Route(href));

        [Fact]
        public void A_chat_opens_the_conversation_itself()
        {
            Assert.Equal(MobileRoutes.Thread(Guid.Parse(Connection), "2348012345678"),
                MobileNotificationLinks.Route($"/dashboard/inbox/{Connection}:2348012345678"));
            // A customer's reference may hold a colon of its own; an escaped one too.
            Assert.Equal(MobileRoutes.Thread(Guid.Parse(Connection), "ig:ada.obi"),
                MobileNotificationLinks.Route($"/dashboard/inbox/{Uri.EscapeDataString($"{Connection}:ig:ada.obi")}"));
        }

        [Theory]
        [InlineData("/dashboard/inbox")]
        [InlineData("/dashboard/inbox/not-a-chat")]
        [InlineData("/dashboard/inbox/not-a-guid:2348012345678")]
        [InlineData("/dashboard/inbox/" + Connection + ":")]
        public void A_chat_it_cant_read_opens_the_inbox(string href) =>
            Assert.Equal(MobileRoutes.Inbox, MobileNotificationLinks.Route(href));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("https://example.com/dashboard/tasks")]
        [InlineData("//example.com/dashboard")]
        [InlineData("/somewhere-else")]
        [InlineData("/dashboard/no-such-page")]
        public void Anything_else_opens_notifications(string? href) =>
            Assert.Equal(MobileRoutes.Notifications, MobileNotificationLinks.Route(href));
    }
}
