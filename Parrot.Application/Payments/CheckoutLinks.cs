using Microsoft.Extensions.Options;
using Parrot.Application.Email;
using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>The checkout page's address for an order: the web app's /pay/{code}, or /checkout/{token} for an order made before codes.</summary>
public sealed class CheckoutLinks(CheckoutTokens tokens, IOptions<PaymentSettings> payments, IOptions<EmailSettings> email)
{
    /// <summary>The web app's base address, or null when none is configured.</summary>
    public string? BaseUrl
    {
        get
        {
            string? configured = string.IsNullOrWhiteSpace(payments.Value.CheckoutBaseUrl) ? email.Value.BaseUrl : payments.Value.CheckoutBaseUrl;
            return Uri.TryCreate(configured, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                ? configured!.TrimEnd('/')
                : null;
        }
    }

    public bool IsConfigured => BaseUrl is not null;

    /// <summary>
    /// The link for an order's checkout: /pay/{code}, about 40 characters, for an order with a short code (every order
    /// made since codes exist, and those the migration gave one). An order without one keeps the long signed link,
    /// /checkout/{token}. The same order always gets the same link.
    /// </summary>
    public string For(PaymentOrder order)
    {
        string baseUrl = BaseUrl ?? throw new InvalidOperationException("No checkout base URL is configured.");
        if (order.LinkCode is { } code)
        {
            return $"{baseUrl}/pay/{code}";
        }

        string token = tokens.Issue(order.Id, order.WorkspaceId, order.CheckoutExpiresAt ?? order.ExpiresAt ?? order.CreatedAt);
        return $"{baseUrl}/checkout/{token}";
    }

    /// <summary>Where Accelerate sends the customer after paying: their checkout's payment page, which asks Accelerate
    /// whether it was paid and waits for it to be recorded.</summary>
    public string ReturnFor(PaymentOrder order) => For(order) + "/paid";

    /// <summary>The order and workspace a signed (long) link's token names; null for anything else, a short code included.</summary>
    public (Guid OrderId, string WorkspaceId)? Read(string? token) => tokens.Read(token);

    /// <summary>
    /// The order a link names, by either kind of link: a short code (/pay/{code}) or a signed token (/checkout/{token},
    /// the links sent before codes, which keep working). Null when it names none. Whether the checkout is still open is
    /// the order's to say, not the link's.
    /// </summary>
    public async Task<PaymentOrder?> FindAsync(string? token, IPaymentOrderRepository orders, CancellationToken ct)
    {
        if (CheckoutLinkCodes.IsCode(token))
        {
            return await orders.FindByLinkCodeAsync(token!, ct);
        }

        return tokens.Read(token) is { } named ? await orders.FindAsync(named.WorkspaceId, named.OrderId, ct) : null;
    }
}
