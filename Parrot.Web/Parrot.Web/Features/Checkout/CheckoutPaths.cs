namespace Parrot.Web.Features.Checkout;

/// <summary>
/// Where a customer's checkout lives: /pay/{code}, the short link, or /checkout/{token}, the long signed link sent
/// before codes. Both open the same pages, signed out, and the API takes either.
/// </summary>
public static class CheckoutPaths
{
    public const string Short = "pay";

    public const string Signed = "checkout";

    /// <summary>The checkout pages' own paths, and the page the payment provider sends customers back to.</summary>
    public static bool IsCheckout(string path) =>
        path.StartsWith($"/{Short}/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith($"/{Signed}/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The prefix the customer came in on, so moving between the cart and the paid page keeps their link's form.</summary>
    public static string Of(string uri) =>
        new Uri(uri).AbsolutePath.StartsWith($"/{Short}/", StringComparison.OrdinalIgnoreCase) ? Short : Signed;
}
