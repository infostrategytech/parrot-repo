using System.Net;
using System.Text.Json;
using Parrot.Catalog.Application.Contracts;
using Parrot.Catalog.Application.Security;
using Test.Parrot.Catalog.Fixtures;

namespace Test.Parrot.Catalog.Integration;

/// <summary>
/// Payment rules: the business's default, an item's own, and the terms the AI reads in
/// get_prices and in the item's event, so it can say how to pay before sending a link.
/// </summary>
[Collection(CatalogApiCollection.Name)]
public class PaymentRuleTests
{
    private static readonly string[] Owner = [CatalogScopes.Read, CatalogScopes.Write, CatalogScopes.Publish];

    private static readonly object ThirtyPercent = new { options = new[] { "deposit" }, deposit = 30, deposit_is_percent = true, rest_days_before = 1, free_cancel_hours = 24 };

    private readonly CatalogApiFixture _fx;

    public PaymentRuleTests(CatalogApiFixture fx)
    {
        _fx = fx;
    }

    [PostgresFact]
    public async Task The_default_rule_is_kept_and_an_incomplete_one_is_refused()
    {
        using HttpClient owner = _fx.Client(Guid.NewGuid(), Owner);

        Assert.Null((await DefaultAsync(owner)).Rule);

        HttpResponseMessage incomplete = await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(new { options = new[] { "deposit" }, deposit = 30, free_cancel_hours = 24 }));
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        Assert.Contains("rest_days_before", await incomplete.Content.ReadAsStringAsync());

        HttpResponseMessage whole = await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(new { options = new[] { "deposit" }, deposit = 100, deposit_is_percent = true, rest_days_before = 0, free_cancel_hours = 0 }));
        Assert.Equal(HttpStatusCode.BadRequest, whole.StatusCode);

        HttpResponseMessage saved = await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(ThirtyPercent));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new PaymentRule([PaymentUpfront.Deposit], 30m, true, 1, 24), (await DefaultAsync(owner)).Rule);

        // Pay later can't be offered beside other ways: everyone would take it.
        HttpResponseMessage mixed = await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(new { options = new[] { "deposit", "later" }, deposit = 30, rest_days_before = 1, free_cancel_hours = 24 }));
        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        Assert.Contains("pay later", await mixed.Content.ReadAsStringAsync());

        // Full and deposit together, kept in one order whatever order they came in.
        await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(new { options = new[] { "deposit", "full", "deposit" }, deposit = 30, rest_days_before = 1, free_cancel_hours = 24 }));
        Assert.Equal(new PaymentRule([PaymentUpfront.Full, PaymentUpfront.Deposit], 30m, true, 1, 24), (await DefaultAsync(owner)).Rule);

        // Switching to pay later drops what only a deposit uses.
        await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(new { options = new[] { "later" }, deposit = 30, rest_days_before = 1, free_cancel_hours = 24 }));
        Assert.Equal(new PaymentRule([PaymentUpfront.Later]), (await DefaultAsync(owner)).Rule);
    }

    [PostgresFact]
    public async Task An_item_keeps_its_own_rule_and_a_ready_made_one_cannot_have_one()
    {
        using HttpClient owner = _fx.Client(Guid.NewGuid(), Owner);
        object fixedDeposit = new { options = new[] { "full", "deposit" }, deposit = 5000, deposit_is_percent = false, rest_days_before = 3, free_cancel_hours = 72 };

        ItemResponse braids = await AddAsync(owner, "Knotless braids", "service", new { mode = "single", amount = 20000 }, new { mode = "bookings" }, fixedDeposit);
        Assert.Equal(new PaymentRule([PaymentUpfront.Full, PaymentUpfront.Deposit], 5000m, false, 3, 72), braids.Payment);

        HttpResponseMessage followDefault = await owner.PutAsync($"/api/catalog/items/{braids.Id}", CatalogApiFixture.Body(new
        {
            name = "Knotless braids",
            kind = "service",
            pricing = new { mode = "single", amount = 20000 },
            availability = new { mode = "bookings" },
            status = "published",
        }));
        Assert.Null((await CatalogApiFixture.ReadAsync<ItemResponse>(followDefault)).Payment);

        HttpResponseMessage readyMade = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(new
        {
            name = "Quilted bag",
            kind = "product",
            pricing = new { mode = "single", amount = 4000 },
            availability = new { mode = "in_stock" },
            status = "published",
            payment = fixedDeposit,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, readyMade.StatusCode);
    }

    [PostgresFact]
    public async Task Get_prices_gives_the_terms_each_item_is_paid_by()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        using HttpClient ai = _fx.Client(workspace, CatalogScopes.AiTools);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(ThirtyPercent))).StatusCode);

        Guid facial = (await AddAsync(owner, "Facial", "service", new { mode = "single", amount = 10000 }, new { mode = "bookings" })).Id;
        Guid styling = (await AddAsync(owner, "Wig styling", "service", new
        {
            mode = "variants",
            variants = new object[] { new { name = "Short", amount = 8000 }, new { name = "Long", amount = 15000 } },
        }, new { mode = "bookings" })).Id;
        Guid quoted = (await AddAsync(owner, "Bridal makeup", "service", new { mode = "on_request" }, new { mode = "bookings" })).Id;
        Guid quotedFixed = (await AddAsync(owner, "Event decor", "service", new { mode = "on_request" }, new { mode = "bookings" },
            new { options = new[] { "deposit" }, deposit = 50000, deposit_is_percent = false, rest_days_before = 7, free_cancel_hours = 0 })).Id;
        Guid cake = (await AddAsync(owner, "Birthday cake", "food", new { mode = "single", amount = 25000 }, new { mode = "made_to_order", lead_time_days = 3 })).Id;
        Guid later = (await AddAsync(owner, "Haircut", "service", new { mode = "single", amount = 5000 }, new { mode = "bookings" },
            new { options = new[] { "later" } })).Id;
        Guid bag = (await AddAsync(owner, "Quilted bag", "product", new { mode = "single", amount = 4000 }, new { mode = "in_stock" })).Id;

        Guid choice = (await AddAsync(owner, "Box braids", "service", new { mode = "single", amount = 20000 }, new { mode = "bookings" },
            new { options = new[] { "full", "deposit" }, deposit = 25, rest_days_before = 0, free_cancel_hours = 48 })).Id;

        AiPricesResult prices = await PricesAsync(ai, [facial, styling, quoted, quotedFixed, cake, later, bag, choice]);
        AiPaymentTerms Terms(Guid id) => prices.Items.Single(i => i.ProductId == id).Payment!;

        // The default: 30% now, the rest a day before, free cancellation up to a day before.
        AiPaymentTerms facialTerms = Terms(facial);
        AiPaymentOption deposit = Assert.Single(facialTerms.Options);
        Assert.Equal(PaymentUpfront.Deposit, deposit.Option);
        Assert.Equal((3000m, 7000m, 30m), (deposit.PayNow!.Value, deposit.Rest!.Value, deposit.DepositPercent!.Value));
        Assert.Equal(("1 day before", 1, 24), (deposit.RestDue, deposit.RestDueDaysBefore!.Value, facialTerms.FreeCancelHours!.Value));
        Assert.Equal("Free cancellation up to 24 hours before; no refund after that.", facialTerms.Cancellation);
        Assert.Equal("30% deposit, rest 1 day before · free cancellation up to 24 hours before", facialTerms.Summary);

        // The customer picks: in full, or a quarter now and the rest on the day.
        AiPaymentTerms either = Terms(choice);
        Assert.Equal(new[] { PaymentUpfront.Full, PaymentUpfront.Deposit }, either.Options.Select(o => o.Option));
        Assert.Equal((20000m, 0m), (either.Options[0].PayNow!.Value, either.Options[0].Rest!.Value));
        Assert.Equal((5000m, 15000m, "on the day"), (either.Options[1].PayNow!.Value, either.Options[1].Rest!.Value, either.Options[1].RestDue));
        Assert.Equal("Pay in full, or a 25% deposit with the rest on the day · free cancellation up to 2 days before", either.Summary);

        // Each option has its own deposit.
        AiItemPrice withOptions = prices.Items.Single(i => i.ProductId == styling);
        Assert.Equal(new[] { 2400m, 4500m }, withOptions.Variants.Select(v => v.Deposit!.Value));

        // A percentage of a price the business quotes has no amount yet; a fixed deposit does.
        AiPaymentOption percentOfQuote = Assert.Single(Terms(quoted).Options);
        Assert.Null(percentOfQuote.PayNow);
        Assert.Null(percentOfQuote.Rest);
        Assert.Equal(30m, percentOfQuote.DepositPercent);
        AiPaymentOption fixedOfQuote = Assert.Single(Terms(quotedFixed).Options);
        Assert.Equal(50000m, fixedOfQuote.PayNow);
        Assert.Null(fixedOfQuote.DepositPercent);
        Assert.Equal(("1 week before", "No refunds once paid."), (fixedOfQuote.RestDue, Terms(quotedFixed).Cancellation));

        // Made to order follows the default too, with the rest due before it goes out.
        AiPaymentOption made = Assert.Single(Terms(cake).Options);
        Assert.Equal((7500m, "before it's sent or collected"), (made.PayNow!.Value, made.RestDue));
        Assert.Null(made.RestDueDaysBefore);

        // Pay later: nothing now, all of it on the day, and no cancellation policy to state.
        AiPaymentOption onTheDay = Assert.Single(Terms(later).Options);
        Assert.Equal((PaymentUpfront.Later, 0m, 5000m, "on the day"), (onTheDay.Option, onTheDay.PayNow!.Value, onTheDay.Rest!.Value, onTheDay.RestDue));
        Assert.Null(Terms(later).Cancellation);

        // Ready-made items are paid in full, whatever the default.
        AiPaymentOption full = Assert.Single(Terms(bag).Options);
        Assert.Equal((PaymentUpfront.Full, 4000m, 0m), (full.Option, full.PayNow!.Value, full.Rest!.Value));
        Assert.Equal("Pay in full", Terms(bag).Summary);
        Assert.Null(prices.Items.Single(i => i.ProductId == bag).Variants.FirstOrDefault()?.Deposit);
    }

    [PostgresFact]
    public async Task The_item_event_carries_its_terms_and_a_new_default_sends_its_followers_again()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        Guid facial = (await AddAsync(owner, "Facial", "service", new { mode = "single", amount = 10000 }, new { mode = "bookings" })).Id;
        Guid own = (await AddAsync(owner, "Massage", "service", new { mode = "single", amount = 10000 }, new { mode = "bookings" }, new { options = new[] { "later" } })).Id;
        Guid bag = (await AddAsync(owner, "Quilted bag", "product", new { mode = "single", amount = 4000 }, new { mode = "in_stock" })).Id;

        JsonElement before = (await LatestAsync(workspace, facial)).GetProperty("payment");
        Assert.Equal(("not_set", "full"), (before.GetProperty("source").GetString(), before.GetProperty("options")[0].GetString()));
        long ownEvents = await CountAsync(workspace, own);
        long bagEvents = await CountAsync(workspace, bag);

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync("/api/catalog/payment-rule", CatalogApiFixture.Body(ThirtyPercent))).StatusCode);

        JsonElement after = (await LatestAsync(workspace, facial)).GetProperty("payment");
        Assert.Equal(("default", "deposit", 30m), (after.GetProperty("source").GetString(), Assert.Single(after.GetProperty("options").EnumerateArray()).GetString(), after.GetProperty("deposit").GetDecimal()));
        Assert.Equal(1, after.GetProperty("rest_days_before").GetInt32());

        // An item with its own rule, and one no rule applies to, aren't sent again.
        Assert.Equal(ownEvents, await CountAsync(workspace, own));
        Assert.Equal(bagEvents, await CountAsync(workspace, bag));
        Assert.Equal("own", (await LatestAsync(workspace, own)).GetProperty("payment").GetProperty("source").GetString());
    }

    private static async Task<PaymentDefaultResponse> DefaultAsync(HttpClient owner)
    {
        HttpResponseMessage response = await owner.GetAsync("/api/catalog/payment-rule");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await CatalogApiFixture.ReadAsync<PaymentDefaultResponse>(response);
    }

    private static async Task<ItemResponse> AddAsync(HttpClient owner, string name, string kind, object pricing, object availability, object? payment = null)
    {
        HttpResponseMessage response = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(new
        {
            name,
            kind,
            pricing,
            availability,
            status = "published",
            payment,
        }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await CatalogApiFixture.ReadAsync<ItemResponse>(response);
    }

    private static async Task<AiPricesResult> PricesAsync(HttpClient ai, Guid[] ids)
    {
        HttpResponseMessage response = await ai.PostAsync("/api/catalog/ai/tools/get_prices", CatalogApiFixture.Body(new { ids }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await CatalogApiFixture.ReadAsync<AiToolResponse<AiPricesResult>>(response)).Result;
    }

    private async Task<long> CountAsync(Guid workspace, Guid productId)
        => await _fx.Database.ScalarAsync<long>(_fx.Database.Relay, workspace,
            "SELECT count(*) FROM catalog.outbox WHERE aggregate_id = @id AND event_type = 'ItemChanged'",
            new Npgsql.NpgsqlParameter("id", productId));

    private async Task<JsonElement> LatestAsync(Guid workspace, Guid productId)
    {
        string json = await _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            "SELECT payload::text FROM catalog.outbox WHERE aggregate_id = @id AND event_type = 'ItemChanged' ORDER BY created_at DESC LIMIT 1",
            new Npgsql.NpgsqlParameter("id", productId));
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
