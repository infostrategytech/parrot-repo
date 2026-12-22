using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Conversations;
using Parrot.Application.Models;

namespace Test.Parrot.Api.Tests.Services;

public class MessageAuthorsTests
{
    private readonly Mock<UserManager<ApplicationUser>> _users =
        new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);

    private MessageAuthors Create() => new(_users.Object);

    private void Person(string id, string? first, string? last) =>
        _users.Setup(x => x.FindByIdAsync(id)).ReturnsAsync(new ApplicationUser { Id = id, FirstName = first, LastName = last });

    private static ConversationMessage Teammates(string id, string userId) =>
        new(id, "Hello", true, "accepted", DateTime.UtcNow) { Kind = "human", Author = new MessageAuthor(userId, "") };

    [Fact]
    public async Task NameAsync_ATeammatesReply_IsNamedFromTheirFirstAndLastName()
    {
        Person("user-ada", " Ada ", "Okafor");

        ConversationMessage named = await Create().NameAsync(Teammates("m1", "user-ada"), default);

        Assert.Equal(new MessageAuthor("user-ada", "Ada Okafor"), named.Author);
    }

    [Fact]
    public async Task NameAsync_EachTeammateOnAPage_IsNamedAndLookedUpOnce()
    {
        Person("user-ada", "Ada", "Okafor");
        Person("user-tolu", "Tolu", null);
        MessagePage page = new([Teammates("m1", "user-ada"), Teammates("m2", "user-tolu"), Teammates("m3", "user-ada")], null);

        MessagePage named = await Create().NameAsync(page, default);

        Assert.Equal(["Ada Okafor", "Tolu", "Ada Okafor"], named.Messages.Select(m => m.Author!.Name));
        _users.Verify(x => x.FindByIdAsync("user-ada"), Times.Once);
    }

    // Shown as the business is today, rather than as a blank name.
    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", "")]
    public async Task NameAsync_ATeammateWithNoNameInTheirProfile_NamesNoOne(string? first, string? last)
    {
        Person("user-ada", first, last);

        ConversationMessage named = await Create().NameAsync(Teammates("m1", "user-ada"), default);

        Assert.Null(named.Author);
        Assert.Equal("human", named.Kind);
    }

    [Fact]
    public async Task NameAsync_ATeammateNoLongerFound_NamesNoOne()
    {
        ConversationMessage named = await Create().NameAsync(Teammates("m1", "user-gone"), default);

        Assert.Null(named.Author);
    }

    [Fact]
    public async Task NameAsync_MessagesThatAreNotATeammatesReply_AreLeftAsTheyAre()
    {
        ConversationMessage customer = new("m1", "Hi", false, "received", DateTime.UtcNow);
        ConversationMessage ai = new("m2", "Hello", true, "accepted", DateTime.UtcNow) { Kind = "ai", Author = new MessageAuthor("agt_1", "Tobi") };
        MessagePage page = new([customer, ai], null);

        MessagePage named = await Create().NameAsync(page, default);

        Assert.Same(page, named);
        _users.Verify(x => x.FindByIdAsync(It.IsAny<string>()), Times.Never);
    }
}
