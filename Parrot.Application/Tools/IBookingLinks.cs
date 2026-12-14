using Parrot.Application.Contracts.Tools;

namespace Parrot.Application.Tools;

/// <summary>A booking tool where the customer picks their own time from a link.</summary>
public interface IBookingLinks : ISchedulingProvider
{
    /// <summary>The services customers can book. Throws ValidationException when the tool can't be used now.</summary>
    Task<IReadOnlyList<BookingOption>> GetOptionsAsync(string workspaceId, CancellationToken ct);

    /// <summary>A link for one of those services. Throws NotFoundException for a service the tool doesn't offer.</summary>
    Task<BookingLinkResponse> CreateLinkAsync(string workspaceId, string optionId, CancellationToken ct);
}
