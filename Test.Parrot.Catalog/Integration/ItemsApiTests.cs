using System.Net;
using System.Text.Json;
using Parrot.Catalog.Application.Contracts;
using Parrot.Catalog.Application.Security;
using Parrot.Catalog.Domain.Enums;
using Test.Parrot.Catalog.Fixtures;

namespace Test.Parrot.Catalog.Integration;

/// <summary>
/// The dashboard's items routes. Each test works in a fresh workspace so the catalog and
/// its two plain types are created on first use, as they are for a new workspace.
/// </summary>
[Collection(CatalogApiCollection.Name)]
public class ItemsApiTests
{
    private static readonly string[] Owner = [CatalogScopes.Read, CatalogScopes.Write, CatalogScopes.Publish];

    private readonly CatalogApiFixture _fx;

    public ItemsApiTests(CatalogApiFixture fx)
    {
        _fx = fx;
    }

    [PostgresFact]
    public async Task A_live_item_is_saved_whole_and_the_ai_reads_its_unit_and_lead_time()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        HttpResponseMessage created = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Adire dyeing class","kind":"service","description":"Two hours, all materials included.",
             "pricing":{"mode":"single","amount":20000,"per":"person"},
             "availability":{"mode":"made_to_order","lead_time_days":5},
             "status":"published"}
            """));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(created);
        Assert.Equal(ItemKind.Service, item.Kind);
        Assert.Equal(ProductStatus.Published, item.Status);
        Assert.Equal(PricingMode.Single, item.Pricing.Mode);
        Assert.Equal(20000m, item.Pricing.Amount);
        Assert.Equal("person", item.Pricing.Per);
        Assert.Equal("NGN", item.Pricing.Currency);
        Assert.Equal(new ItemAvailability(AvailabilityMode.MadeToOrder, true, null, 5), item.Availability);

        // Live means the read API and the AI tools see it, with the new fields.
        using HttpClient reader = _fx.Client(workspace, CatalogScopes.Read);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/catalog/products/{item.Id}")).StatusCode);

        using HttpClient ai = _fx.Client(workspace, CatalogScopes.AiTools);
        JsonElement offers = await Result(await ai.PostAsync("/api/catalog/ai/tools/get_product_offers", CatalogApiFixture.Body(new { id = item.Id })));
        JsonElement offer = offers.GetProperty("offers")[0];
        Assert.Equal("person", offer.GetProperty("unit").GetString());
        Assert.False(offer.GetProperty("price_on_request").GetBoolean());
        Assert.Equal(20000m, offer.GetProperty("prices")[0].GetProperty("amount").GetDecimal());

        JsonElement availability = await Result(await ai.PostAsync("/api/catalog/ai/tools/get_product_availability", CatalogApiFixture.Body(new { id = item.Id })));
        JsonElement row = availability.GetProperty("availability")[0];
        Assert.Equal("made_to_order", row.GetProperty("mode").GetString());
        Assert.Equal(5, row.GetProperty("lead_time_days").GetInt32());
    }

    [PostgresFact]
    public async Task Pricing_moves_between_variants_on_request_and_a_single_price()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Indigo adire kaftan","kind":"product",
             "pricing":{"mode":"variants","variants":[{"name":"Small","amount":25000},{"name":"Large","amount":60000}]},
             "availability":{"mode":"in_stock","quantity":4},"status":"published"}
            """)));
        Assert.Equal(PricingMode.Variants, item.Pricing.Mode);
        Assert.Equal(["Small", "Large"], item.Pricing.Variants.Select(v => v.Name));
        Assert.Equal(25000m, item.Pricing.MinAmount);
        Assert.Equal(60000m, item.Pricing.MaxAmount);

        // Keep Small with a new price, drop Large, add Medium.
        Guid small = item.Pricing.Variants[0].Id;
        HttpResponseMessage edited = await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw($$"""
            {"name":"Indigo adire kaftan","kind":"product",
             "pricing":{"mode":"variants","variants":[{"id":"{{small}}","name":"Small","amount":27000},{"name":"Medium","amount":40000}]},
             "availability":{"mode":"in_stock","quantity":4},"status":"published"}
            """));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        item = await CatalogApiFixture.ReadAsync<ItemResponse>(edited);
        Assert.Equal([(small, "Small", (decimal?)27000m)], item.Pricing.Variants.Take(1).Select(v => (v.Id, v.Name, v.Amount)));
        Assert.Equal(["Small", "Medium"], item.Pricing.Variants.Select(v => v.Name));

        // Price on request: the variants go and the AI is told to quote on request.
        item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw("""
            {"name":"Indigo adire kaftan","kind":"product","pricing":{"mode":"on_request"},
             "availability":{"mode":"in_stock"},"status":"published"}
            """)));
        Assert.Equal(PricingMode.OnRequest, item.Pricing.Mode);
        Assert.Empty(item.Pricing.Variants);

        using HttpClient ai = _fx.Client(workspace, CatalogScopes.AiTools);
        JsonElement offers = (await Result(await ai.PostAsync("/api/catalog/ai/tools/get_product_offers", CatalogApiFixture.Body(new { id = item.Id })))).GetProperty("offers");
        Assert.Equal(1, offers.GetArrayLength());
        Assert.True(offers[0].GetProperty("price_on_request").GetBoolean());
        Assert.Equal(0, offers[0].GetProperty("prices").GetArrayLength());

        // And back to one price on the same offer.
        item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw("""
            {"name":"Indigo adire kaftan","kind":"product","pricing":{"mode":"single","amount":45000},
             "availability":{"mode":"in_stock"},"status":"published"}
            """)));
        Assert.Equal(PricingMode.Single, item.Pricing.Mode);
        Assert.Equal(45000m, item.Pricing.Amount);
        Assert.Null(item.Pricing.Per);
    }

    [PostgresFact]
    public async Task Drafts_stay_off_the_read_side_and_going_live_needs_publish()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient writer = _fx.Client(workspace, CatalogScopes.Read, CatalogScopes.Write);
        const string Draft = """
            {"name":"Beaded evening clutch","kind":"product","pricing":{"mode":"single","amount":27000},
             "availability":{"mode":"in_stock","quantity":1},"status":"draft"}
            """;

        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Draft.Replace("\"draft\"", "\"published\"")))).StatusCode);
        HttpResponseMessage created = await writer.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Draft));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(created);
        Assert.Equal(ProductStatus.Draft, item.Status);

        using HttpClient reader = _fx.Client(workspace, CatalogScopes.Read);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/catalog/products/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/catalog/items/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Draft))).StatusCode);

        using HttpClient owner = _fx.Client(workspace, Owner);
        ItemResponse live = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(Draft.Replace("\"draft\"", "\"published\""))));
        Assert.Equal(ProductStatus.Published, live.Status);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/catalog/products/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(Draft))).StatusCode);
    }

    [PostgresFact]
    public async Task The_list_filters_by_tab_category_and_search_and_counts_each_tab()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        HttpResponseMessage newCategory = await owner.PostAsync("/api/catalog/categories", CatalogApiFixture.Body(new CreateItemCategoryRequest("Clothing")));
        Assert.Equal(HttpStatusCode.Created, newCategory.StatusCode);
        ItemCategory clothing = await CatalogApiFixture.ReadAsync<ItemCategory>(newCategory);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/catalog/categories", CatalogApiFixture.Body(new CreateItemCategoryRequest("clothing")))).StatusCode);
        Assert.Equal([clothing], await CatalogApiFixture.ReadAsync<List<ItemCategory>>(await owner.GetAsync("/api/catalog/categories")));

        await Add(owner, "Adire scarf", """{"mode":"in_stock","quantity":12}""", "published", clothing.Id);
        ItemResponse soldOut = await Add(owner, "Adire tote bag", """{"mode":"in_stock","quantity":0}""", "published");
        await Add(owner, "Made-to-measure tailoring", """{"mode":"made_to_order","available":false}""", "published", clothing.Id);
        await Add(owner, "Bust adire two-piece", """{"mode":"in_stock"}""", "draft", clothing.Id);

        ItemListResponse all = await List(owner, "");
        Assert.Equal(new ItemCounts(4, 1, 2, 1), all.Counts);
        Assert.Equal(4, all.Total);
        Assert.Equal("Bust adire two-piece", all.Items[0].Name);

        Assert.Equal(["Adire scarf"], (await List(owner, "?status=available")).Items.Select(i => i.Name));
        Assert.Equal(["Made-to-measure tailoring", "Adire tote bag"], (await List(owner, "?status=unavailable")).Items.Select(i => i.Name));
        Assert.Equal(["Bust adire two-piece"], (await List(owner, "?status=draft")).Items.Select(i => i.Name));

        ItemListResponse inClothing = await List(owner, $"?category_id={clothing.Id}");
        Assert.Equal(new ItemCounts(3, 1, 1, 1), inClothing.Counts);
        Assert.All(inClothing.Items, i => Assert.Equal(clothing, i.Category));

        Assert.Equal(["Bust adire two-piece", "Adire tote bag", "Adire scarf"], (await List(owner, "?q=ADIRE")).Items.Select(i => i.Name));
        Assert.Equal(["Adire scarf"], (await List(owner, "?q=adire%20s")).Items.Select(i => i.Name));
        Assert.Empty((await List(owner, "?q=50%25")).Items);

        ItemListResponse paged = await List(owner, "?page=2&page_size=3");
        Assert.Equal(4, paged.Total);
        Assert.Equal(["Adire scarf"], paged.Items.Select(i => i.Name));

        // Restocking from the list's dropdown moves it to Available.
        HttpResponseMessage restocked = await owner.PatchAsync($"/api/catalog/items/{soldOut.Id}/availability", CatalogApiFixture.Raw("""{"mode":"in_stock","quantity":3}"""));
        Assert.Equal(HttpStatusCode.OK, restocked.StatusCode);
        Assert.Equal(new ItemCounts(4, 2, 1, 1), (await List(owner, "")).Counts);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/catalog/items/{soldOut.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/catalog/items/{soldOut.Id}")).StatusCode);
        Assert.Equal(3, (await List(owner, "")).Total);
    }

    [PostgresFact]
    public async Task Invalid_forms_are_refused_with_a_reason()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        string Form(string pricing, string availability = """{"mode":"in_stock"}""", string kind = "product")
            => $$"""{"name":"Thing","kind":"{{kind}}","pricing":{{pricing}},"availability":{{availability}},"status":"published"}""";

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single"}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":-1}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"variants"}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"variants","amount":5,"variants":[{"name":"A","amount":5}]}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"on_request","amount":5}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5,"currency":"naira"}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5}""", """{"mode":"bookings","quantity":3}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5}""", """{"mode":"in_stock","lead_time_days":3}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5,"surprise":1}""")))).StatusCode);

        // Nothing half-saved: every refusal above left the workspace empty.
        Assert.Equal(0, (await List(owner, "")).Total);

        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5}"""))));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5}""", kind: "service")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(Form($$"""{"mode":"variants","variants":[{"id":"{{Guid.NewGuid()}}","name":"A","amount":5}]}""")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsync($"/api/catalog/items/{Guid.NewGuid()}", CatalogApiFixture.Raw(Form("""{"mode":"single","amount":5}""")))).StatusCode);
    }

    [PostgresFact]
    public async Task Another_workspace_cannot_see_or_change_an_item()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        ItemResponse item = await Add(owner, "Indigo cushion cover", """{"mode":"in_stock","quantity":2}""", "published");

        using HttpClient other = _fx.Client(Guid.NewGuid(), Owner);
        Assert.Equal(0, (await List(other, "")).Total);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/catalog/items/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw("""
            {"name":"hijacked","kind":"product","pricing":{"mode":"single","amount":1},"availability":{"mode":"in_stock"},"status":"published"}
            """))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsync($"/api/catalog/items/{item.Id}/availability", CatalogApiFixture.Raw("""{"mode":"in_stock","available":false}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/catalog/items/{item.Id}")).StatusCode);

        ItemResponse unchanged = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.GetAsync($"/api/catalog/items/{item.Id}"));
        Assert.Equal("Indigo cushion cover", unchanged.Name);
        Assert.True(unchanged.Availability!.Available);
    }

    [PostgresFact]
    public async Task A_draft_keeps_the_form_as_left_and_going_live_drops_it()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        // Half done: no price yet, availability not chosen, a variant row without its amount.
        HttpResponseMessage created = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Jollof party tray","kind":"food","lead_time":"About 2 days",
             "pricing":{"mode":"variants","variants":[{"name":"Small","amount":15000},{"name":"Large"}]},
             "status":"draft","form_draft":{"pricing":"variants","variants":[{"name":"Large","price":"25k"}]}}
            """));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ItemResponse draft = await CatalogApiFixture.ReadAsync<ItemResponse>(created);
        Assert.Equal(ItemKind.Food, draft.Kind);
        Assert.Equal("About 2 days", draft.LeadTime);
        Assert.Null(draft.Availability);
        Assert.Equal([15000m, null], draft.Pricing.Variants.Select(v => v.Amount));
        Assert.Equal("25k", draft.FormDraft!.Value.GetProperty("variants")[0].GetProperty("price").GetString());

        // A live item needs every amount and its availability.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync($"/api/catalog/items/{draft.Id}", CatalogApiFixture.Raw("""
            {"name":"Jollof party tray","kind":"food","pricing":{"mode":"variants","variants":[{"name":"Small","amount":15000},{"name":"Large"}]},
             "availability":{"mode":"made_to_order"},"status":"published"}
            """))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync($"/api/catalog/items/{draft.Id}", CatalogApiFixture.Raw("""
            {"name":"Jollof party tray","kind":"food","pricing":{"mode":"single","amount":15000},"status":"published"}
            """))).StatusCode);

        Guid small = draft.Pricing.Variants[0].Id;
        ItemResponse live = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{draft.Id}", CatalogApiFixture.Body(new
        {
            name = "Jollof party tray",
            kind = "food",
            lead_time = "About 2 days",
            pricing = new { mode = "variants", variants = new object[] { new { id = small, name = "Small", amount = 15000 }, new { name = "Large", amount = 25000 } } },
            availability = new { mode = "made_to_order", lead_time_days = 2 },
            status = "published",
            form_draft = new { pricing = "variants" },
        })));
        Assert.Equal(ProductStatus.Published, live.Status);
        Assert.Null(live.FormDraft);
        Assert.Equal([15000m, 25000m], live.Pricing.Variants.Select(v => v.Amount));
        Assert.Equal(ItemKind.Food, live.Kind);
    }

    [PostgresFact]
    public async Task A_variant_can_be_sold_out_and_a_service_keeps_its_length()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        ItemResponse dress = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Ankara wrap dress","kind":"product",
             "pricing":{"mode":"variants","variants":[{"name":"M","amount":30000},{"name":"L","amount":32000,"available":false}]},
             "availability":{"mode":"in_stock"},"status":"published"}
            """)));
        Assert.Equal([true, false], dress.Pricing.Variants.Select(v => v.Available));

        // Back on sale; the other one sold out.
        ItemResponse turned = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{dress.Id}", CatalogApiFixture.Body(new
        {
            name = "Ankara wrap dress",
            kind = "product",
            pricing = new
            {
                mode = "variants",
                variants = new object[]
                {
                    new { id = dress.Pricing.Variants[0].Id, name = "M", amount = 30000, available = false },
                    new { id = dress.Pricing.Variants[1].Id, name = "L", amount = 32000, available = true },
                },
            },
            availability = new { mode = "in_stock" },
            status = "published",
        })));
        Assert.Equal([false, true], turned.Pricing.Variants.Select(v => v.Available));

        ItemResponse braids = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Knotless braids","kind":"service","duration":"  5 hours ",
             "pricing":{"mode":"single","amount":25000},"availability":{"mode":"bookings"},"status":"published"}
            """)));
        Assert.Equal("5 hours", braids.Duration);

        // Hidden: kept, and off so nothing offers it.
        ItemResponse hidden = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{braids.Id}", CatalogApiFixture.Raw("""
            {"name":"Knotless braids","kind":"service","duration":"5 hours","hidden":true,
             "pricing":{"mode":"single","amount":25000},"availability":{"mode":"bookings"},"status":"published"}
            """)));
        Assert.True(hidden.Hidden);
        Assert.False(hidden.Availability!.Available);

        ItemResponse ebook = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Raw("""
            {"name":"Adire pattern book","kind":"digital","pricing":{"mode":"single","amount":5000},"availability":{"mode":"in_stock"},"status":"published"}
            """)));
        Assert.Equal(ItemKind.Digital, ebook.Kind);
    }

    [PostgresFact]
    public async Task Photos_are_kept_in_order_and_their_files_go_when_taken_off_or_the_item_is_deleted()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        ItemPhoto front = await Upload(owner, "image/jpeg");
        ItemPhoto back = await Upload(owner, "image/png");
        Assert.StartsWith($"tenants/{workspace:D}/items/", front.Key);
        Assert.True(_fx.Photos.Has(front.Key));

        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(new
        {
            name = "Beaded clutch",
            kind = "product",
            pricing = new { mode = "single", amount = 18000 },
            availability = new { mode = "in_stock" },
            status = "published",
            photos = new[] { front.Key, back.Key },
        })));
        Assert.Equal([front.Key, back.Key], item.Photos!.Select(p => p.Key));
        Assert.Equal($"https://photos.test/{front.Key}", item.Photos![0].Url);

        // Reordered, one taken off: its file is removed.
        ItemResponse changed = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Body(new
        {
            name = "Beaded clutch",
            kind = "product",
            pricing = new { mode = "single", amount = 18000 },
            availability = new { mode = "in_stock" },
            status = "published",
            photos = new[] { back.Key },
        })));
        Assert.Equal([back.Key], changed.Photos!.Select(p => p.Key));
        Assert.False(_fx.Photos.Has(front.Key));
        Assert.True(_fx.Photos.Has(back.Key));

        // Leaving photos out keeps them.
        ItemResponse kept = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw("""
            {"name":"Beaded clutch","kind":"product","pricing":{"mode":"single","amount":19000},"availability":{"mode":"in_stock"},"status":"published"}
            """)));
        Assert.Equal([back.Key], kept.Photos!.Select(p => p.Key));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/catalog/items/{item.Id}")).StatusCode);
        Assert.False(_fx.Photos.Has(back.Key));
    }

    [PostgresFact]
    public async Task Only_this_workspaces_uploaded_images_can_be_photos()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);

        using MultipartFormDataContent text = new MultipartFormDataContent();
        ByteArrayContent file = new ByteArrayContent([1, 2, 3]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        text.Add(file, "file", "notes.txt");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/catalog/items/photos", text)).StatusCode);

        ItemPhoto theirs = await Upload(_fx.Client(Guid.NewGuid(), Owner), "image/jpeg");
        HttpResponseMessage borrowed = await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(new
        {
            name = "Borrowed photo",
            kind = "product",
            pricing = new { mode = "single", amount = 1000 },
            availability = new { mode = "in_stock" },
            status = "draft",
            photos = new[] { theirs.Key },
        }));
        Assert.Equal(HttpStatusCode.BadRequest, borrowed.StatusCode);

        using HttpClient reader = _fx.Client(workspace, CatalogScopes.Read);
        using MultipartFormDataContent image = Image("image/jpeg");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/catalog/items/photos", image)).StatusCode);
    }

    private static async Task<ItemPhoto> Upload(HttpClient client, string contentType)
    {
        using MultipartFormDataContent form = Image(contentType);
        HttpResponseMessage response = await client.PostAsync("/api/catalog/items/photos", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await CatalogApiFixture.ReadAsync<ItemPhoto>(response);
    }

    [PostgresFact]
    public async Task Each_save_publishes_one_whole_item_event_with_text_and_photos_but_no_prices()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        ItemCategory clothing = await CatalogApiFixture.ReadAsync<ItemCategory>(
            await owner.PostAsync("/api/catalog/categories", CatalogApiFixture.Body(new CreateItemCategoryRequest("Clothing"))));
        ItemPhoto photo = await Upload(owner, "image/jpeg");

        object Form(int amount, bool hidden) => new
        {
            name = "Ankara wrap dress",
            kind = "product",
            description = "Hand-sewn, fully lined.",
            category_id = clothing.Id,
            pricing = new { mode = "single", amount },
            availability = new { mode = "in_stock" },
            status = "published",
            hidden,
            photos = new[] { photo.Key },
        };

        ItemResponse item = await CatalogApiFixture.ReadAsync<ItemResponse>(await owner.PostAsync("/api/catalog/items", CatalogApiFixture.Body(Form(18000, hidden: false))));

        // The save wrote several row events, and exactly one item event.
        Assert.True(await CountAsync(workspace, item.Id, null) > 2);
        Assert.Equal(1, await CountAsync(workspace, item.Id, "ItemChanged"));
        JsonElement created = await LatestAsync(workspace, item.Id, "ItemChanged");
        Assert.True(created.GetProperty("searchable").GetBoolean());
        // tenant_id on catalog.items is the account that owns the workspace; user_id is who did it.
        Assert.Equal($"owner-{workspace:N}", await ColumnAsync("owner_id", workspace, item.Id, "ItemChanged"));
        Assert.Equal($"user-{workspace:N}", await ColumnAsync("user_id", workspace, item.Id, "ItemChanged"));
        Assert.Equal("published", created.GetProperty("status").GetString());
        Assert.Equal("Ankara wrap dress", created.GetProperty("name").GetString());
        Assert.Equal(["Clothing"], created.GetProperty("category").GetProperty("path").EnumerateArray().Select(p => p.GetString()));
        string text = created.GetProperty("text").GetProperty("rendered").GetString()!;
        Assert.Contains("Ankara wrap dress", text);
        Assert.Contains("Clothing", text);
        Assert.DoesNotContain("18000", text);
        Assert.Equal($"https://photos.test/{photo.Key}", created.GetProperty("photos")[0].GetProperty("url").GetString());

        // A price change still says the item changed, but its text, and so its hash, stay the same.
        await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Body(Form(21000, hidden: false)));
        Assert.Equal(2, await CountAsync(workspace, item.Id, "ItemChanged"));
        JsonElement repriced = await LatestAsync(workspace, item.Id, "ItemChanged");
        Assert.Equal(
            created.GetProperty("text").GetProperty("content_hash").GetString(),
            repriced.GetProperty("text").GetProperty("content_hash").GetString());

        // Hidden: still an item, but not searchable.
        await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Body(Form(21000, hidden: true)));
        JsonElement hiddenItem = await LatestAsync(workspace, item.Id, "ItemChanged");
        Assert.True(hiddenItem.GetProperty("hidden").GetBoolean());
        Assert.False(hiddenItem.GetProperty("searchable").GetBoolean());

        // Deleted: one removal, however many rows went with it.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/catalog/items/{item.Id}")).StatusCode);
        Assert.Equal(1, await CountAsync(workspace, item.Id, "ItemRemoved"));
        Assert.Equal("deleted", (await LatestAsync(workspace, item.Id, "ItemRemoved")).GetProperty("reason").GetString());
        Assert.Equal($"owner-{workspace:N}", await ColumnAsync("owner_id", workspace, item.Id, "ItemRemoved"));
        Assert.Equal($"user-{workspace:N}", await ColumnAsync("user_id", workspace, item.Id, "ItemRemoved"));
    }

    [PostgresFact]
    public async Task The_backfill_publishes_every_live_item_once_and_skips_deleted_ones()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        ItemResponse live = await Add(owner, "Live item", """{"mode":"in_stock"}""", "published");
        ItemResponse draft = await Add(owner, "Draft item", """{"mode":"in_stock"}""", "draft");
        ItemResponse retired = await Add(owner, "Retired item", """{"mode":"in_stock"}""", "published");
        ItemResponse deleted = await Add(owner, "Deleted item", """{"mode":"in_stock"}""", "published");
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/catalog/admin/products/{retired.Id}/retire", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/catalog/items/{deleted.Id}")).StatusCode);

        Task<long> Changed(Guid id) => CountAsync(workspace, id, "ItemChanged");
        long liveBefore = await Changed(live.Id), draftBefore = await Changed(draft.Id), deletedBefore = await Changed(deleted.Id);
        long retiredBefore = await CountAsync(workspace, retired.Id, "ItemRemoved");

        Assert.Equal(3, await global::Parrot.Catalog.Tools.Commands.PublishItems.PublishAsync(() => _fx.Scope(workspace), batchSize: 2, dryRun: true, CancellationToken.None));
        Assert.Equal(liveBefore, await Changed(live.Id));

        // Batches of two: three live rows (retired counts, deleted doesn't) across two transactions.
        Assert.Equal(3, await global::Parrot.Catalog.Tools.Commands.PublishItems.PublishAsync(() => _fx.Scope(workspace), batchSize: 2, dryRun: false, CancellationToken.None));
        Assert.Equal(liveBefore + 1, await Changed(live.Id));
        Assert.Equal(draftBefore + 1, await Changed(draft.Id));
        Assert.False((await LatestAsync(workspace, draft.Id, "ItemChanged")).GetProperty("searchable").GetBoolean());
        Assert.Equal(retiredBefore + 1, await CountAsync(workspace, retired.Id, "ItemRemoved"));
        Assert.Equal("retired", (await LatestAsync(workspace, retired.Id, "ItemRemoved")).GetProperty("reason").GetString());
        Assert.Equal("test", await ColumnAsync("user_id", workspace, retired.Id, "ItemRemoved"));

        // The tool's scope has no owner claim; the owner the API's writes recorded is used.
        Assert.Equal($"owner-{workspace:N}", await ColumnAsync("owner_id", workspace, retired.Id, "ItemRemoved"));
        Assert.Equal(deletedBefore, await Changed(deleted.Id));

        // --owner names the owner outright, and is recorded for later events.
        await global::Parrot.Catalog.Tools.Commands.PublishItems.PublishAsync(() => _fx.Scope(workspace, ownerId: "account-7"), batchSize: 10, dryRun: false, CancellationToken.None);
        Assert.Equal("account-7", await ColumnAsync("owner_id", workspace, live.Id, "ItemChanged"));
        await global::Parrot.Catalog.Tools.Commands.PublishItems.PublishAsync(() => _fx.Scope(workspace), batchSize: 10, dryRun: false, CancellationToken.None);
        Assert.Equal("account-7", await ColumnAsync("owner_id", workspace, live.Id, "ItemChanged"));
    }

    // The activity log: one ItemActivity per person's action, named, with what an edit changed and which app it came
    // from; a save that changes nothing isn't one.
    [PostgresFact]
    public async Task Each_action_on_an_item_is_one_named_activity_event_for_the_log()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        owner.DefaultRequestHeaders.Add("X-Yara-Client", "mobile");
        owner.DefaultRequestHeaders.Add("X-Yara-Device", "Pixel 8");

        ItemResponse item = await Add(owner, "Quilted bag", """{"mode":"in_stock","quantity":5}""", "draft");
        const string same = """{"name":"Quilted bag","kind":"product","pricing":{"mode":"single","amount":1000},"availability":{"mode":"in_stock","quantity":5},"status":"draft"}""";
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(same))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(
            """{"name":"Quilted tote","kind":"product","pricing":{"mode":"single","amount":4500},"availability":{"mode":"in_stock","quantity":5},"status":"draft"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync($"/api/catalog/items/{item.Id}", CatalogApiFixture.Raw(
            """{"name":"Quilted tote","kind":"product","pricing":{"mode":"single","amount":4500},"availability":{"mode":"in_stock","quantity":5},"status":"published"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/catalog/items/{item.Id}")).StatusCode);

        string json = await _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            "SELECT json_agg(payload ORDER BY created_at, id)::text FROM catalog.outbox WHERE aggregate_id = @id AND event_type = 'ItemActivity'",
            new Npgsql.NpgsqlParameter("id", item.Id));
        JsonElement[] events = [.. JsonDocument.Parse(json).RootElement.EnumerateArray()];

        Assert.Equal(["added", "edited", "published", "deleted"], events.Select(e => e.GetProperty("action").GetString()));
        Assert.Equal(["Quilted bag", "Quilted bag", "Quilted tote", "Quilted tote"], events.Select(e => e.GetProperty("name").GetString()));
        Assert.All(events, e => Assert.Equal(("mobile", "Pixel 8"), (e.GetProperty("client").GetString(), e.GetProperty("device").GetString())));
        Assert.Equal(
            ["Name: Quilted bag → Quilted tote", "Price: NGN 1,000 → NGN 4,500"],
            events[1].GetProperty("changes").EnumerateArray().Select(c => $"{c.GetProperty("field").GetString()}: {c.GetProperty("from").GetString()} → {c.GetProperty("to").GetString()}"));
        Assert.Equal(["Status: Draft → Live"],
            events[2].GetProperty("changes").EnumerateArray().Select(c => $"{c.GetProperty("field").GetString()}: {c.GetProperty("from").GetString()} → {c.GetProperty("to").GetString()}"));
        Assert.Equal("user-" + workspace.ToString("N"), await ColumnAsync("user_id", workspace, item.Id, "ItemActivity"));
    }

    // The list's quick switch: one activity event saying what the availability was and is; the same again, none.
    [PostgresFact]
    public async Task The_quick_availability_switch_is_one_activity_event_with_before_and_after()
    {
        Guid workspace = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        ItemResponse item = await Add(owner, "Quilted bag", """{"mode":"in_stock","quantity":5}""", "draft");

        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsync($"/api/catalog/items/{item.Id}/availability", CatalogApiFixture.Raw("""{"mode":"in_stock","available":false}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsync($"/api/catalog/items/{item.Id}/availability", CatalogApiFixture.Raw("""{"mode":"in_stock","available":false}"""))).StatusCode);

        string json = await _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            "SELECT json_agg(payload ORDER BY created_at, id)::text FROM catalog.outbox WHERE aggregate_id = @id AND event_type = 'ItemActivity' AND payload->>'action' = 'availability'",
            new Npgsql.NpgsqlParameter("id", item.Id));
        JsonElement switched = Assert.Single(JsonDocument.Parse(json).RootElement.EnumerateArray());
        Assert.Equal("Quilted bag", switched.GetProperty("name").GetString());
        JsonElement change = Assert.Single(switched.GetProperty("changes").EnumerateArray());
        Assert.Equal(("Availability", "In stock (5)", "Not on offer"),
            (change.GetProperty("field").GetString(), change.GetProperty("from").GetString(), change.GetProperty("to").GetString()));
    }

    // Saved as part of an import: the event carries the import, so the log shows the lot as one entry.
    [PostgresFact]
    public async Task An_item_saved_in_an_import_says_which_import_and_where_from()
    {
        Guid workspace = Guid.NewGuid();
        Guid import = Guid.NewGuid();
        using HttpClient owner = _fx.Client(workspace, Owner);
        owner.DefaultRequestHeaders.Add("X-Yara-Import", import.ToString());
        owner.DefaultRequestHeaders.Add("X-Yara-Import-Source", "prices.xlsx");

        ItemResponse item = await Add(owner, "Quilted bag", """{"mode":"in_stock","quantity":5}""", "draft");

        string json = await _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            "SELECT json_agg(payload)::text FROM catalog.outbox WHERE aggregate_id = @id AND event_type = 'ItemActivity'",
            new Npgsql.NpgsqlParameter("id", item.Id));
        JsonElement added = Assert.Single(JsonDocument.Parse(json).RootElement.EnumerateArray());
        Assert.Equal((import.ToString(), "prices.xlsx"), (added.GetProperty("import_id").GetString(), added.GetProperty("import_source").GetString()));
    }

    [Fact]
    public void Item_facts_read_as_the_screens_show_them()
    {
        Assert.Equal("NGN 20,000 per person", global::Parrot.Catalog.Infrastructure.Services.ItemActivity.Price(
            new ItemPricing(PricingMode.Single, "NGN", 20000m, "person", null, null, [])));
        Assert.Equal("On request", global::Parrot.Catalog.Infrastructure.Services.ItemActivity.Price(
            new ItemPricing(PricingMode.OnRequest, "NGN", null, null, null, null, [])));
        Assert.Equal("In stock (3)", global::Parrot.Catalog.Infrastructure.Services.ItemActivity.Availability(new ItemAvailability(AvailabilityMode.InStock, true, 3, null)));
        Assert.Equal("Not on offer", global::Parrot.Catalog.Infrastructure.Services.ItemActivity.Availability(new ItemAvailability(AvailabilityMode.InStock, false, 3, null)));
        Assert.Equal("Made to order (5 days)", global::Parrot.Catalog.Infrastructure.Services.ItemActivity.Availability(new ItemAvailability(AvailabilityMode.MadeToOrder, true, null, 5)));
    }

    private async Task<long> CountAsync(Guid workspace, Guid productId, string? type)
        => await _fx.Database.ScalarAsync<long>(_fx.Database.Relay, workspace,
            "SELECT count(*) FROM catalog.outbox WHERE (aggregate_id = @id OR payload->>'product_id' = @text) AND (@type::text IS NULL OR event_type = @type)",
            new Npgsql.NpgsqlParameter("id", productId), new Npgsql.NpgsqlParameter("text", productId.ToString("D")),
            new Npgsql.NpgsqlParameter("type", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)type ?? DBNull.Value });

    /// <summary>An outbox column (owner_id or user_id) of the latest event of that type.</summary>
    private Task<string> ColumnAsync(string column, Guid workspace, Guid productId, string type)
        => _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            $"SELECT {column} FROM catalog.outbox WHERE aggregate_id = @id AND event_type = @type ORDER BY created_at DESC LIMIT 1",
            new Npgsql.NpgsqlParameter("id", productId), new Npgsql.NpgsqlParameter("type", type));

    private async Task<JsonElement> LatestAsync(Guid workspace, Guid productId, string type)
    {
        string json = await _fx.Database.ScalarAsync<string>(_fx.Database.Relay, workspace,
            "SELECT payload::text FROM catalog.outbox WHERE aggregate_id = @id AND event_type = @type ORDER BY created_at DESC LIMIT 1",
            new Npgsql.NpgsqlParameter("id", productId), new Npgsql.NpgsqlParameter("type", type));
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static MultipartFormDataContent Image(string contentType)
    {
        ByteArrayContent file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent { { file, "file", "photo" } };
    }

    private static async Task<ItemResponse> Add(HttpClient client, string name, string availability, string status, Guid? categoryId = null)
    {
        string category = categoryId is { } id ? $",\"category_id\":\"{id}\"" : string.Empty;
        HttpResponseMessage response = await client.PostAsync("/api/catalog/items", CatalogApiFixture.Raw(
            $$"""{"name":"{{name}}","kind":"product","pricing":{"mode":"single","amount":1000},"availability":{{availability}},"status":"{{status}}"{{category}}}"""));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await CatalogApiFixture.ReadAsync<ItemResponse>(response);
    }

    private static async Task<ItemListResponse> List(HttpClient client, string query)
    {
        HttpResponseMessage response = await client.GetAsync("/api/catalog/items" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await CatalogApiFixture.ReadAsync<ItemListResponse>(response);
    }

    private static async Task<JsonElement> Result(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("result").Clone();
    }
}
