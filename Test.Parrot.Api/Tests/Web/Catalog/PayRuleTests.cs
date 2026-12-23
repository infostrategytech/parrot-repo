using Parrot.Web.Features.Dashboard.Paying;

namespace Test.Parrot.Api.Tests.Web.Catalog;

// The business decides which ways it accepts and the customer picks from them (22 December 2026): how the screens' rule
// becomes the catalog's options and back, and how it reads.
public class PayRuleTests
{
    private static readonly PayRule Deposit = new() { Upfront = Upfront.Deposit, Deposit = 30m, RestDaysBefore = 1, FreeCancelHours = 24 };

    [Fact]
    public void Each_choice_is_sent_as_the_ways_it_accepts_and_read_back_the_same()
    {
        PayRule either = Deposit with { AlsoFull = true };
        PayRule full = new() { Upfront = Upfront.Full, FreeCancelHours = 0 };
        PayRule later = new() { Upfront = Upfront.Later };

        Assert.Equal(["full", "deposit"], PayRuleBody.From(either)!.Options);
        Assert.Equal(["deposit"], PayRuleBody.From(Deposit)!.Options);
        Assert.Equal(["full"], PayRuleBody.From(full)!.Options);
        Assert.Equal(["later"], PayRuleBody.From(later)!.Options);

        foreach (PayRule rule in new[] { either, Deposit, full, later })
            Assert.Equal(rule, PayRuleBody.From(rule)!.ToRule());
    }

    [Fact]
    public void An_unfinished_rule_isnt_sent()
    {
        Assert.Null(PayRuleBody.From(PayRule.Start));
        Assert.Null(PayRuleBody.From(Deposit with { RestDaysBefore = null }));
    }

    [Fact]
    public void The_summary_says_when_the_customer_can_choose()
    {
        Assert.Equal("30% deposit, rest 1 day before · free cancellation up to 24 hours before", PayWords.Summary(Deposit));
        Assert.Equal("Pay in full, or a 30% deposit with the rest 1 day before · free cancellation up to 24 hours before",
            PayWords.Summary(Deposit with { AlsoFull = true }));
        Assert.Equal("Pay in full, or a 30% deposit with the rest before it's sent or collected · free cancellation up to 24 hours before",
            PayWords.Summary(Deposit with { AlsoFull = true }, madeToOrder: true));
    }
}
