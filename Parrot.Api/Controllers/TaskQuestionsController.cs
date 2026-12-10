using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Security;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Tasks;
using Parrot.Application.Teams;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// Questions about a task from one teammate to another, for whoever works conversations. A task is addressed by
/// its number in the workspace; who may read and change each question is the service's to say.
/// </summary>
[ApiController]
[Authorize]
[Route("api/tasks")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequireAnyPermission(WorkspacePermissions.ConversationsView, WorkspacePermissions.ConversationsTakeOver)]
public sealed class TaskQuestionsController(TaskQuestionService questions) : ControllerBase
{
    private string Workspace => User.WorkspaceId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private string Me => User.UserId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private WorkspaceAccess Access => HttpContext.WorkspaceAccess();

    /// <summary>The open questions you asked or were asked; the owner reads every open one.</summary>
    [HttpGet("questions")]
    public async Task<IActionResult> List(CancellationToken cancellationToken = default) =>
        Ok(await questions.ListAsync(Workspace, Me, Access, cancellationToken));

    [HttpGet("{number:int}/questions")]
    public async Task<IActionResult> ForTask(int number, CancellationToken cancellationToken = default) =>
        Ok(await questions.ForTaskAsync(Workspace, Me, Access, number, cancellationToken));

    /// <summary>Who the task can be passed to or asked about, you included.</summary>
    [HttpGet("{number:int}/teammates")]
    public async Task<IActionResult> Teammates(int number, CancellationToken cancellationToken = default) =>
        Ok(await questions.TeammatesAsync(Workspace, Access, number, cancellationToken));

    [HttpPost("{number:int}/questions")]
    public async Task<IActionResult> Ask(int number, [FromBody] AskTaskQuestionRequest request, CancellationToken cancellationToken = default)
    {
        TaskQuestionResponse asked = await questions.AskAsync(Workspace, Me, Access, number, request, cancellationToken);
        return Created($"api/tasks/{number}/questions/{asked.Id}", asked);
    }

    [HttpPost("{number:int}/questions/{questionId:guid}/answer")]
    public async Task<IActionResult> Answer(int number, Guid questionId, [FromBody] AnswerTaskQuestionRequest request, CancellationToken cancellationToken = default) =>
        Ok(await questions.AnswerAsync(Workspace, Me, Access, number, questionId, request, cancellationToken));

    [HttpPost("{number:int}/questions/{questionId:guid}/close")]
    public async Task<IActionResult> Close(int number, Guid questionId, [FromBody] CloseTaskQuestionRequest request, CancellationToken cancellationToken = default) =>
        Ok(await questions.CloseAsync(Workspace, Me, Access, number, questionId, request, cancellationToken));
}
