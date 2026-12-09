using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Parrot.Catalog.Application.Contracts;
using Parrot.Catalog.Application.Data;
using Parrot.Catalog.Application.Security;
using Parrot.Catalog.Application.Services;
using Parrot.Catalog.Infrastructure.Data;
using Parrot.Domain.Exceptions;
using Test.Parrot.Catalog.Fixtures;

namespace Test.Parrot.Catalog.Integration;

/// <summary>
/// The catalog's unit of work against Postgres: work that writes in several places commits once or not at all, stock
/// holds and admin writes join an outer piece of work instead of opening their own transaction, a failure leaves
/// nothing staged for the next save, and after-commit actions wait for the commit.
/// </summary>
[Collection(CatalogApiCollection.Name)]
public class UnitOfWorkTests
{
    private static readonly string[] Owner = [CatalogScopes.Read, CatalogScopes.Write, CatalogScopes.Publish];

    private readonly CatalogApiFixture _fx;

    public UnitOfWorkTests(CatalogApiFixture fx)
    {
        _fx = fx;
    }

    [PostgresFact]
    public async Task Holds_placed_inside_work_that_fails_are_not_kept()
    {
        Guid workspace = Guid.NewGuid();
        Guid bag = await AddStockedAsync(workspace, "Quilted bag", 5);

        using (IServiceScope scope = _fx.Scope(workspace))
        {
            ICatalogUnitOfWork unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
            IStockHoldService holds = scope.ServiceProvider.GetRequiredService<IStockHoldService>();

            await Assert.ThrowsAsync<PaymentRefused>(() => unit.ExecuteAsync(async ct =>
            {
                // Joins the outer work: before, this opened a second transaction on the same connection and failed.
                StockHoldsResponse held = await holds.PlaceAsync(Place("ord_fail", bag, 3), ct);
                Assert.True(Assert.Single(held.Lines).Held);
                throw new PaymentRefused();
            }));
        }

        Assert.Equal(0, await HoldsAsync(workspace, "ord_fail"));
    }

    [PostgresFact]
    public async Task An_admin_write_and_a_stock_hold_commit_together()
    {
        Guid workspace = Guid.NewGuid();
        Guid catalogId = (await _fx.SeedAsync(workspace)).CatalogId;
        Guid bag = await AddStockedAsync(workspace, "Woven tote", 4);

        using (IServiceScope scope = _fx.Scope(workspace))
        {
            ICatalogUnitOfWork unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
            await unit.ExecuteAsync(async ct =>
            {
                await scope.ServiceProvider.GetRequiredService<ICategoryAdminService>()
                    .CreateAsync(new CreateCategoryRequest(catalogId, null, "gifts", "Gifts"), ct);
                await scope.ServiceProvider.GetRequiredService<IStockHoldService>().PlaceAsync(Place("ord_ok", bag, 1), ct);
            });
        }

        Assert.Equal(1, await HoldsAsync(workspace, "ord_ok"));
        Assert.True(await CategoryExistsAsync(workspace, "gifts"));
    }

    [PostgresFact]
    public async Task When_the_second_write_fails_the_first_is_rolled_back_too()
    {
        Guid workspace = Guid.NewGuid();
        Guid catalogId = (await _fx.SeedAsync(workspace)).CatalogId;
        Guid bag = await AddStockedAsync(workspace, "Beaded clutch", 1);

        using (IServiceScope scope = _fx.Scope(workspace))
        {
            ICatalogUnitOfWork unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
            await Assert.ThrowsAsync<ConflictException>(() => unit.ExecuteAsync(async ct =>
            {
                await scope.ServiceProvider.GetRequiredService<ICategoryAdminService>()
                    .CreateAsync(new CreateCategoryRequest(catalogId, null, "sale", "Sale"), ct);
                // Only one left: refused, so the category made above must go too.
                await scope.ServiceProvider.GetRequiredService<IStockHoldService>().PlaceAsync(Place("ord_short", bag, 2), ct);
            }));
        }

        Assert.False(await CategoryExistsAsync(workspace, "sale"));
        Assert.Equal(0, await HoldsAsync(workspace, "ord_short"));
    }

    [PostgresFact]
    public async Task A_failed_admin_write_leaves_nothing_staged_for_the_next_one()
    {
        Guid workspace = Guid.NewGuid();
        Guid catalogId = (await _fx.SeedAsync(workspace)).CatalogId;

        using IServiceScope scope = _fx.Scope(workspace);
        ICategoryAdminService categories = scope.ServiceProvider.GetRequiredService<ICategoryAdminService>();
        await categories.CreateAsync(new CreateCategoryRequest(catalogId, null, "shoes", "Shoes"), CancellationToken.None);

        // The same key again is refused...
        await Assert.ThrowsAnyAsync<DomainException>(() =>
            categories.CreateAsync(new CreateCategoryRequest(catalogId, null, "shoes", "Shoes again"), CancellationToken.None));

        // ...and the refused row isn't still staged on the scope's context, to be tried again (and refused again) by
        // the next write in the same scope.
        CategoryResponse bags = await categories.CreateAsync(new CreateCategoryRequest(catalogId, null, "bags", "Bags"), CancellationToken.None);
        Assert.Equal("bags", bags.Key);
        Assert.True(await CategoryExistsAsync(workspace, "bags"));
    }

    [PostgresFact]
    public async Task After_commit_actions_wait_for_the_commit_and_are_dropped_on_rollback()
    {
        Guid workspace = Guid.NewGuid();
        using IServiceScope scope = _fx.Scope(workspace);
        ICatalogUnitOfWork unit = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();
        List<string> ran = [];

        await unit.ExecuteAsync(async _ =>
        {
            await unit.AfterCommitAsync(() => { ran.Add("committed"); return Task.CompletedTask; });
            Assert.Empty(ran);
            Assert.True(unit.InTransaction);
        });
        Assert.Equal(["committed"], ran);
        Assert.False(unit.InTransaction);

        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(async _ =>
        {
            await unit.AfterCommitAsync(() => { ran.Add("rolled back"); return Task.CompletedTask; });
            throw new InvalidOperationException();
        }));
        Assert.Equal(["committed"], ran);

        // Outside any work: at once.
        await unit.AfterCommitAsync(() => { ran.Add("now"); return Task.CompletedTask; });
        Assert.Equal(["committed", "now"], ran);
    }

    /// <summary>Thrown on purpose, so no other failure can pass for it.</summary>
    private sealed class PaymentRefused : Exception;

    private static PlaceStockHoldsRequest Place(string reference, Guid product, int quantity) =>
        new(reference, DateTime.UtcNow.AddMinutes(10), [new StockHoldLine(product, null, quantity)]);

    private async Task<int> HoldsAsync(Guid workspace, string reference)
    {
        using IServiceScope scope = _fx.Scope(workspace);
        return await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().StockHolds.CountAsync(h => h.OrderReference == reference);
    }

    private async Task<bool> CategoryExistsAsync(Guid workspace, string key)
    {
        using IServiceScope scope = _fx.Scope(workspace);
        return await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Categories.AnyAsync(c => c.Key == key);
    }

    private async Task<Guid> AddStockedAsync(Guid workspace, string name, int quantity)
    {
        using HttpClient owner = _fx.Client(workspace, Owner);
        HttpResponseMessage response = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(new
        {
            name,
            kind = "product",
            pricing = new { mode = "single", amount = 4000 },
            availability = new { mode = "in_stock", quantity },
            status = "published",
        }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await CatalogApiFixture.ReadAsync<ItemResponse>(response)).Id;
    }
}
