namespace Modulus.AI.Connector.EntityFrameworkCore.Tests;

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulus.AI.Connector.Data;
using Modulus.Core.Abstractions;
using Xunit;

[Trait("Category", "Unit")]
public sealed class ChangeJournalTests : IAsyncLifetime
{
    private readonly JournalTestHost _host = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task While_the_connector_is_off_saves_journal_nothing()
    {
        await using var off = new JournalTestHost(connectorEnabled: false);
        await off.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(new Product { Name = "Widget" });
            await db.SaveChangesAsync();
        });

        (await off.JournalAsync()).Should().BeEmpty("the application's saves must not touch connector data while it is off");
    }

    [Fact]
    public async Task Inserts_updates_and_deletes_are_journaled_with_the_company_and_key()
    {
        var product = new Product { Name = "Widget" };
        await _host.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(product);
            db.Notes.Add(new Note { Text = "not indexed" });
            await db.SaveChangesAsync();

            product.Name = "Widget 2";
            await db.SaveChangesAsync();

            db.Products.Remove(product);
            await db.SaveChangesAsync();
        });

        var rows = await _host.JournalAsync();

        rows.Select(r => r.Kind).Should().Equal(AiChangeKind.Upsert, AiChangeKind.Upsert, AiChangeKind.Delete);
        rows.Should().OnlyContain(r => r.ResourceType == "Shop.Product" && r.ResourceId == product.Id.ToString("D")
            && r.TenantId == JournalTestHost.CompanyA.TenantId);
        rows.Select(r => r.Sequence).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task A_composite_key_is_journaled_as_one_escaped_id()
    {
        await _host.InAsync(null, async sp =>
        {
            var db = sp.GetRequiredService<SalesDbContext>();
            db.OrderLines.Add(new OrderLine { OrderId = "SO|1\\x", LineNo = 7, Amount = 5m });
            await db.SaveChangesAsync();
        });

        var row = (await _host.JournalAsync()).Should().ContainSingle().Which;

        row.ResourceType.Should().Be("Sales.OrderLine");
        row.ResourceId.Should().Be("SO\\|1\\\\x|7");
        AiCompositeKey.Split(row.ResourceId).Should().Equal("SO|1\\x", "7");
    }

    [Fact]
    public async Task A_soft_delete_is_journaled_as_a_delete()
    {
        var product = new Product { Name = "Widget" };
        await _host.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(product);
            await db.SaveChangesAsync();
            product.IsDeleted = true;
            await db.SaveChangesAsync();
        });

        (await _host.JournalAsync()).Select(r => r.Kind).Should().Equal(AiChangeKind.Upsert, AiChangeKind.Delete);
    }

    [Fact]
    public async Task A_save_that_fails_journals_nothing()
    {
        var product = new Product { Name = "Widget" };
        await _host.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(product);
            await db.SaveChangesAsync();
        });

        var duplicate = () => _host.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(new Product { Id = product.Id, Name = "Clash" });
            await db.SaveChangesAsync();
        });

        await duplicate.Should().ThrowAsync<DbUpdateException>();
        (await _host.JournalAsync()).Should().ContainSingle("the journal row commits with the entity, or not at all");
    }

    [Fact]
    public async Task A_store_generated_key_fails_the_save()
    {
        var save = () => _host.InAsync(null, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Counters.Add(new Counter { Value = 1 });
            await db.SaveChangesAsync();
        });

        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("*store-generated key*");
    }

    [Fact]
    public async Task The_feed_merges_contexts_oldest_first_and_resumes_from_its_cursor()
    {
        await AddAsync(JournalTestHost.CompanyA, "P1");
        _host.Time.Advance(TimeSpan.FromSeconds(1));
        await AddOrderAsync("O1");
        _host.Time.Advance(TimeSpan.FromSeconds(1));
        await AddAsync(JournalTestHost.CompanyA, "P2");
        _host.Time.Advance(TimeSpan.FromSeconds(1));
        await AddOrderAsync("O2");
        _host.Time.Advance(TimeSpan.FromMinutes(1));

        var (all, _) = await ReadAllAsync(JournalTestHost.CompanyA.TenantId, max: 100);
        var (paged, pages) = await ReadAllAsync(JournalTestHost.CompanyA.TenantId, max: 1);

        all.Select(c => c.ResourceType).Should().Equal("Shop.Product", "Sales.Order", "Shop.Product", "Sales.Order");
        all.Where(c => c.ResourceType == "Sales.Order").Select(c => c.ResourceId).Should().Equal("O1", "O2");
        paged.Should().Equal(all);
        pages.Should().Be(4);
    }

    [Fact]
    public async Task The_feed_holds_back_rows_that_have_not_settled()
    {
        await AddAsync(JournalTestHost.CompanyA, "Old");
        var settled = _host.Time.Now;
        _host.Time.Advance(TimeSpan.FromSeconds(10));
        await AddAsync(JournalTestHost.CompanyA, "Fresh");

        var page = await _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, null, 10, settled));

        page.Changes.Should().ContainSingle();
        page.HasMore.Should().BeFalse("an unsettled row is not ready yet, so the platform need not poll again at once");

        var next = await _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, page.Cursor, 10, _host.Time.Now));
        next.Changes.Should().ContainSingle();
        next.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task The_feed_reads_one_company_only()
    {
        await AddAsync(JournalTestHost.CompanyA, "A");
        await AddAsync(JournalTestHost.CompanyB, "B");

        var (a, _) = await ReadAllAsync(JournalTestHost.CompanyA.TenantId, max: 10);
        var (b, _) = await ReadAllAsync(JournalTestHost.CompanyB.TenantId, max: 10);
        var (none, _) = await ReadAllAsync(Guid.NewGuid(), max: 10);

        a.Should().ContainSingle();
        b.Should().ContainSingle();
        a[0].ResourceId.Should().NotBe(b[0].ResourceId);
        none.Should().BeEmpty();
    }

    [Fact]
    public async Task The_head_moves_when_a_change_is_journaled()
    {
        var feed = (Func<Task<string>>)(() => _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>().GetHeadAsync(JournalTestHost.CompanyA.TenantId)));

        var empty = await feed();
        await AddAsync(JournalTestHost.CompanyA, "P");
        var first = await feed();
        await AddAsync(JournalTestHost.CompanyB, "Other company");
        var unchanged = await feed();

        EfAiChangeFeed.Decode(empty).Should().BeEmpty();
        first.Should().NotBe(empty);
        unchanged.Should().Be(first);
    }

    [Fact]
    public async Task A_cursor_the_purge_may_have_overtaken_is_refused()
    {
        Task<AiJournalPage> Read(string? cursor) => _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, cursor, 10, _host.Time.Now));
        await AddAsync(JournalTestHost.CompanyA, "P");
        var page = await Read(null);

        _host.Time.Advance(TimeSpan.FromDays(29));
        var still = await Read(page.Cursor);
        _host.Time.Advance(TimeSpan.FromDays(2));
        var old = () => Read(page.Cursor);

        await old.Should().ThrowAsync<AiCursorExpiredException>();
        (await Read(still.Cursor)).Changes.Should().BeEmpty("a cursor in use stays good");
    }

    [Fact]
    public async Task A_first_read_never_returns_a_cursor_that_has_already_expired()
    {
        Task<AiJournalPage> Read(string? cursor) => _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, cursor, 1, _host.Time.Now));
        // Two rows past retention that the hourly purge has not reached yet, and one inside it.
        await AddAsync(JournalTestHost.CompanyA, "Old 1");
        await AddOrderAsync("Old 2");
        await AddAsync(JournalTestHost.CompanyA, "Old 3");
        _host.Time.Advance(TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));
        await AddAsync(JournalTestHost.CompanyA, "New");

        var page = await Read(null);
        var changes = page.Changes.ToList();
        while (page.HasMore)
        {
            page = await Read(page.Cursor);
            changes.AddRange(page.Changes);
        }

        changes.Should().ContainSingle("rows past retention are no longer offered");
    }

    [Fact]
    public async Task With_the_purge_off_every_row_stays_readable_and_no_cursor_expires()
    {
        await using var kept = new JournalTestHost(s => s.Configure<AiChangeJournalOptions>(o => o.PurgeInterval = TimeSpan.Zero));
        Task<AiJournalPage> Read(string? cursor) => kept.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, cursor, 1, kept.Time.Now));
        foreach (var name in new[] { "Old 1", "Old 2" })
        {
            await kept.InAsync(JournalTestHost.CompanyA, async sp =>
            {
                var db = sp.GetRequiredService<ShopDbContext>();
                db.Products.Add(new Product { Name = name });
                await db.SaveChangesAsync();
            });
        }

        kept.Time.Advance(TimeSpan.FromDays(90));
        var first = await Read(null);
        kept.Time.Advance(TimeSpan.FromDays(90));
        var second = await Read(first.Cursor);

        first.Changes.Should().ContainSingle();
        second.Changes.Should().ContainSingle();
    }

    [Fact]
    public async Task With_the_purge_off_a_cursor_behind_rows_purged_earlier_is_still_refused()
    {
        await using var off = new JournalTestHost(s => s.Configure<AiChangeJournalOptions>(o => o.PurgeInterval = TimeSpan.Zero));
        Task<AiJournalPage> Read(string? cursor) => off.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>()
            .ReadAsync(JournalTestHost.CompanyA.TenantId, cursor, 1, off.Time.Now));
        foreach (var name in new[] { "Read", "Unread" })
        {
            await off.InAsync(JournalTestHost.CompanyA, async sp =>
            {
                var db = sp.GetRequiredService<ShopDbContext>();
                db.Products.Add(new Product { Name = name });
                await db.SaveChangesAsync();
            });
        }

        var page = await Read(null);
        off.Time.Advance(TimeSpan.FromDays(31));
        await off.Purger(TimeSpan.FromDays(30)).PurgeAsync(CancellationToken.None); // the purge of before it was turned off
        var old = () => Read(page.Cursor);

        await old.Should().ThrowAsync<AiCursorExpiredException>();
    }

    [Theory]
    [InlineData("not base64 !")]
    [InlineData("bm90IGpzb24")] // "not json"
    public void A_foreign_cursor_is_refused(string cursor)
        => ((Action)(() => EfAiChangeFeed.Decode(cursor))).Should().Throw<FormatException>();

    [Fact]
    public void Cursors_round_trip()
    {
        var positions = new Dictionary<string, long> { ["ShopDbContext"] = 4, ["SalesDbContext"] = 9 };

        EfAiChangeFeed.Decode(EfAiChangeFeed.Encode(positions)).Should().BeEquivalentTo(positions);
        EfAiChangeFeed.Encode([]).Should().NotBeEmpty("an empty journal still has a position to resume from");
        EfAiChangeFeed.Decode(EfAiChangeFeed.Encode([])).Should().BeEmpty();
        EfAiChangeFeed.Decode(null).Should().BeEmpty();
    }

    [Fact]
    public async Task The_purge_deletes_rows_past_retention_in_every_context()
    {
        await AddAsync(JournalTestHost.CompanyA, "Old");
        await AddOrderAsync("Old order");
        _host.Time.Advance(TimeSpan.FromDays(31));
        await AddAsync(JournalTestHost.CompanyB, "New");

        var deleted = await _host.Purger(TimeSpan.FromDays(30)).PurgeAsync(CancellationToken.None);

        deleted.Should().Be(2);
        (await _host.JournalAsync()).Should().ContainSingle(r => r.TenantId == JournalTestHost.CompanyB.TenantId);
    }

    private Task AddAsync(TenantInfo tenant, string name)
        => _host.InAsync(tenant, async sp =>
        {
            var db = sp.GetRequiredService<ShopDbContext>();
            db.Products.Add(new Product { Name = name });
            await db.SaveChangesAsync();
        });

    private Task AddOrderAsync(string id)
        => _host.InAsync(JournalTestHost.CompanyA, async sp =>
        {
            var db = sp.GetRequiredService<SalesDbContext>();
            db.Orders.Add(new Order { Id = id, Total = 1 });
            await db.SaveChangesAsync();
        });

    private async Task<(List<AiJournalChange> Changes, int Pages)> ReadAllAsync(Guid tenant, int max)
    {
        var changes = new List<AiJournalChange>();
        string? cursor = null;
        var pages = 0;
        while (pages < 50)
        {
            var page = await _host.InAsync(null, sp => sp.GetRequiredService<EfAiChangeFeed>().ReadAsync(tenant, cursor, max, _host.Time.Now));
            if (page.Changes.Count == 0)
                break;
            changes.AddRange(page.Changes);
            pages++;
            cursor = page.Cursor;
            if (!page.HasMore)
                break;
        }

        return (changes, pages);
    }
}
