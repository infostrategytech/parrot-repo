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
/// The agent's view of a customer's tasks, so it can answer "where's my order?". Read only: the team moves tasks.
/// The workspace comes from the agent's service token, never from the arguments.
/// </summary>
[McpServerToolType]
public sealed class TaskTools(TaskService tasks, IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [McpServerTool(Name = "get_customer_tasks", Title = "Customer's tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Where this customer's orders, quotes, bookings, refunds or complaints, call backs and other requests have got to. "
        + "Call it when the customer asks for an update (\"where's my order?\", \"is my booking confirmed?\", \"any news on my refund?\"). "
        + "Each task has a status with meaning (what it means) and for_the_customer (what to tell them); for_the_agent has the rules for all of them. "
        + "Only the team changes a status: never tell the customer something moved unless this says so. "
        + "A payment shows whether their money arrived; for a cart not yet paid, use get_payment_status.")]
    public async Task<JsonElement> GetCustomerTasks(
        [Description("The conversation's connection id.")] Guid connection_id,
        [Description("The customer's sender id in this conversation.")] string sender,
        CancellationToken ct = default)
    {
        try
        {
            return JsonSerializer.SerializeToElement(await tasks.ForCustomerAsync(Workspace(), connection_id, sender, ct), Json);
        }
        catch (ValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    private string Workspace() =>
        http.HttpContext?.User.FindFirstValue(ServiceScopes.TenantClaim) is { Length: > 0 } tenant
            ? tenant
            : throw new McpException("The token names no workspace.");
}
