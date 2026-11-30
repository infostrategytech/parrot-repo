using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Monitoring;
using Parrot.Application.Tools;

namespace Parrot.Api.Controllers;

/// <summary>
/// Where Google sends the browser after the business signs in. No session comes with it: the sealed state names the
/// connection and workspace, and only lasts the sign-in. Always ends on the Tools page, saying how it went.
/// </summary>
[ApiController]
[Route("api/tools/google-calendar")]
[AllowAnonymous]
public sealed class GoogleCalendarCallbackController(ToolSetupService setups) : ControllerBase
{
    [HttpGet("callback")]
    [Monitor(Area = "tools", SlowMs = 3000)] // a round trip to Google
    [EndpointSummary("Google's answer to connecting Google Calendar")]
    [EndpointDescription("Called by Google. Redirects to the Tools page with tool=google-calendar, setup and result: allowed, refused (declined, or adding events not allowed) or expired (too slow, or the state was altered).")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken ct) =>
        Redirect(await setups.CompleteAsync(state, code, error, ct));
}
