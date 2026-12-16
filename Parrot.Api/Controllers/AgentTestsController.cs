using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Api.Utils;
using Parrot.Application.Agents;
using Parrot.Application.Contracts.AgentTests;
using Parrot.Application.Teams;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// "Test as a customer" for one agent, for whoever builds agents. A message sent here is answered by the AI service as
/// that agent; the screen reads the reply from the session's history there.
/// </summary>
[ApiController]
[Authorize]
[Route("api/agents/{agentId}/test")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequireAnyPermission(WorkspacePermissions.AgentsCreate, WorkspacePermissions.AgentsEdit)]
[Monitor(Area = "agent-tests", SlowMs = 2000)] // reads the workspace's agents from the AI service, then publishes
public sealed class AgentTestsController(AgentTestService tests) : ControllerBase
{
    private string Workspace => User.WorkspaceId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private string AiTenant => User.AiTenantId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private string Me => User.UserId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    /// <summary>Sends a test message to the agent. 202: the reply comes later, in the session's history.</summary>
    [HttpPost("messages")]
    [EnableRateLimiting(RateLimitPolicies.AgentTest)]
    public async Task<IActionResult> Send(string agentId, [FromBody] SendAgentTestMessageRequest request, CancellationToken cancellationToken = default) =>
        Accepted(await tests.SendAsync(Workspace, AiTenant, Me, agentId, request, cancellationToken));
}
