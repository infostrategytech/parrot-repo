using System.Reflection;
using System.Security.Claims;
using Moq;
using Parrot.Application.Auth;
using Parrot.Application.Models;
using Parrot.Application.Utils;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using WorkspaceAccess = Parrot.Application.Teams.WorkspaceAccess;

namespace Test.Parrot.Api.Tests.Services.Auth;

// The web app creates agents and switches channels on in the AI service with the owner's own session, and the AI
// service keeps them under that session's ids. Parrot's own calls must name the same ids, or they find nothing.
public class AiServiceTokenSessionMatchTests
{
    [Theory]
    [InlineData(false)] // since workspaces: the first workspace has an id of its own
    [InlineData(true)]  // before workspaces: the first workspace's id is the owner's user id
    public void MintForAiService_NamesTheSameUserWorkspaceAndTenantAsTheOwnersSession(bool workspaceIsTheUsersId)
    {
        ApplicationUser user = new() { Id = Guid.NewGuid().ToString(), Email = "owner@example.com", UserName = "owner@example.com" };
        string workspaceId = workspaceIsTheUsersId ? user.Id : WorkspaceService.FirstWorkspaceId(user.Id);
        Workspace workspace = new() { Id = workspaceId, OwnerId = user.Id, Name = "Acme" };

        List<Claim> session = Captured(jwt =>
        {
            object auth = CatalogClaimsTests.CreateService(jwt);
            MethodInfo build = auth.GetType().GetMethod("BuildAuthResponse", BindingFlags.Instance | BindingFlags.NonPublic)!;
            build.Invoke(auth, [user, WorkspaceAccess.ForOwner(workspace), Guid.NewGuid(), null, null]);
        });
        List<Claim> service = Captured(jwt => new ServiceTokenFactory(jwt).MintForAiService(user.Id, workspace.Id));

        foreach (string claim in new[] { "sub", WorkspaceClaims.WorkspaceId, ServiceScopes.TenantClaim })
            Assert.Equal(Single(session, claim), Single(service, claim));
        // A service token would be refused by ValidateUser: it must read as a person, as the session does.
        Assert.DoesNotContain(service, c => c.Type == ServiceScopes.ServiceClaim);
    }

    private static List<Claim> Captured(Action<IJwtHelper> issue)
    {
        List<Claim> captured = [];
        Mock<IJwtHelper> jwt = new();
        jwt.Setup(j => j.GetDefaultExpiration()).Returns(DateTime.UtcNow.AddHours(1));
        jwt.Setup(j => j.GenerateToken(It.IsAny<IEnumerable<Claim>>(), It.IsAny<DateTime?>()))
            .Callback<IEnumerable<Claim>, DateTime?>((claims, _) => captured.AddRange(claims))
            .Returns("token");
        issue(jwt.Object);
        return captured;
    }

    private static string Single(List<Claim> claims, string type) => Assert.Single(claims, c => c.Type == type).Value;
}
