using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Parrot.Application.Auth;
using Parrot.Application.Tasks;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Mcp;

/// <summary>
/// The agent's view of a customer's tasks, so it can answer "where's my order?", and a note to pass on what the
/// customer said. Only the team moves a task or marks it paid.
/// The workspace comes from the agent's service token, never from the arguments.
/// </summary>
[McpServerToolType]
public sealed class TaskTools(TaskService tasks, IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [McpServerTool(Name = "get_customer_tasks", Title = "Customer's tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Where this customer's orders, quotes, bookings, refunds or complaints, call backs and other requests have got to. "
        + "Call it whenever the customer asks about something they ordered, booked or reported (\"where's my order?\", \"is my booking confirmed?\", \"did you send my quote?\"); never answer from memory. "
        + "Each task has a status with for_the_customer (what to tell them) and a payment, answered apart from the status. for_the_agent has the rules for all of them. "
        + "Pass order_id to get only the task for one checkout (e.g. when the customer quotes their order or you have it from create_cart); leave it out for all of their tasks. "
        + "Only the team moves a task: never say something changed unless this shows it. For a cart not yet paid, use get_payment_status.")]
    public async Task<JsonElement> GetCustomerTasks(
        [Description("The conversation's connection id.")] Guid connection_id,
        [Description("The customer's sender id in this conversation.")] string sender,
        [Description("Optional: a checkout's order_id (the UUID create_cart returned) or its prt_ reference, for just that order's task.")] string? order_id = null,
        CancellationToken ct = default)
    {
        try
        {
            return JsonSerializer.SerializeToElement(await tasks.ForCustomerAsync(Workspace(), connection_id, sender, ct, order_id), Json);
        }
        catch (ValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "add_task_note", Title = "Tell the team", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Tells the team something about one of this customer's tasks, as a note on it that only the team sees. "
        + "Use it when get_customer_tasks says to tell the team: a late task the customer asked about, a good time to call them back or a better number, "
        + "or a customer who says they've paid on delivery. Write one plain sentence of what the customer said or asked, e.g. "
        + "\"Customer asked about the late order; told them the team will update them.\" Don't use it to change anything: only the team moves a task or marks it paid.")]
    public async Task<JsonElement> AddTaskNote(
        [Description("The conversation's connection id.")] Guid connection_id,
        [Description("The customer's sender id in this conversation.")] string sender,
        [Description("The task's number, from get_customer_tasks.")] int number,
        [Description("What the team should know, up to 1000 characters.")] string note,
        [Description("Your agent id as you know it, such as agt_…. Leave out if you don't have one.")] string? agent_id = null,
        [Description("Your name as the business sees it. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        try
        {
            TaskResponse task = await tasks.AgentNoteAsync(Workspace(), connection_id, sender, number, note, agent_id, agent_name, ct);
            return JsonSerializer.SerializeToElement(new { noted = true, number = task.Number }, Json);
        }
        catch (Exception ex) when (ex is ValidationException or NotFoundException)
        {
            throw new McpException(ex is NotFoundException ? "That isn't one of this customer's tasks. Check the number with get_customer_tasks." : ex.Message);
        }
    }

    private string Workspace() =>
        http.HttpContext?.User.FindFirstValue(ServiceScopes.TenantClaim) is { Length: > 0 } tenant
            ? tenant
            : throw new McpException("The token names no workspace.");
}
