using System.Net;

namespace Parrot.SharedComponents.Features.Customers;

public enum CustomerImportOutcome { Added, AlreadyExists, Rejected, Unconfirmed, Paused, NotAttempted }

public sealed record CustomerImportSaveRow(int Line, Guid RequestId, NewCustomer Customer);
public sealed record CustomerImportResult(CustomerImportSaveRow Row, CustomerImportOutcome Outcome, string? Message = null);

/// <summary>Use the existing one-customer API, without retrying a save with an unknown outcome.</summary>
public static class CustomerImportWriter
{
    public static async Task<IReadOnlyList<CustomerImportResult>> SaveAsync(ICustomerDirectory directory, string workspace,
        IReadOnlyList<CustomerImportSaveRow> rows, Action<int> progress, CancellationToken token)
    {
        var results = new List<CustomerImportResult>(rows.Count);
        var paused = false;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (paused)
            {
                results.Add(new(row, CustomerImportOutcome.NotAttempted));
                continue;
            }

            CustomerImportResult result;
            try
            {
                await directory.AddImportRowAsync(workspace, row.RequestId, row.Customer, token);
                result = new(row, CustomerImportOutcome.Added);
            }
            catch (CustomerAlreadyExistsException)
            { result = new(row, CustomerImportOutcome.AlreadyExists, "Already in Customers"); }
            catch (CustomerWriteUnconfirmedException)
            {
                result = new(row, CustomerImportOutcome.Unconfirmed, "Save unconfirmed. Look for this name in Customers before adding it again.");
                paused = true;
            }
            catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            { result = new(row, CustomerImportOutcome.Rejected, "These details couldn't be saved. Check the row."); }
            catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Conflict)
            { result = new(row, CustomerImportOutcome.Rejected, "These details may already belong to a customer. Check Customers."); }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
            {
                result = new(row, CustomerImportOutcome.Paused, "Couldn't continue. Check your connection and workspace, then check Customers.");
                paused = true;
            }
            results.Add(result);
            progress(results.Count);
        }
        return results;
    }
}
