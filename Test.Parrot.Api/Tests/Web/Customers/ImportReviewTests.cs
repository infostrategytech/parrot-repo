using Parrot.Web.Features.Dashboard.Customers;

namespace Test.Parrot.Api.Tests.Web.Customers;

public class ImportReviewTests
{
    private const string Known = "Already one of your customers";
    private static readonly IReadOnlySet<string> NoPhones = new HashSet<string>();

    private static List<string> ProblemsOf(ImportEntry entry, IReadOnlySet<string> phones, IReadOnlySet<string>? emails) =>
        ImportReview.Problems([new ImportDraft(1, entry)], phones, emails)[1];

    [Fact]
    public void Problems_EmailAlreadyACustomer_IsFlaggedWhateverItsCase()
    {
        List<string> problems = ProblemsOf(new ImportEntry("Ada", null, "Ada@Example.com"), NoPhones, new HashSet<string> { "ada@example.com" });

        Assert.Equal([Known], problems);
    }

    [Fact]
    public void Problems_PhoneAndEmailBothAlreadyACustomer_SaysSoOnce()
    {
        string number = CustomerImport.Phone("+2348012345678").Number!.TrimStart('+');

        List<string> problems = ProblemsOf(new ImportEntry("Ada", "+2348012345678", "ada@example.com"),
            new HashSet<string> { number }, new HashSet<string> { "ada@example.com" });

        Assert.Equal([Known], problems);
    }

    [Fact]
    public void Problems_NoKnownEmails_LeavesANewEmailReady()
    {
        Assert.Empty(ProblemsOf(new ImportEntry("Ada", null, "ada@example.com"), NoPhones, null));
    }
}
