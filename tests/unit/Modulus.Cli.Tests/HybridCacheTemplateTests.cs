using System.Text.Json;
using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

[Trait("Category", "Unit")]
public sealed class HybridCacheTemplateTests
{
    private readonly TemplateEngine _engine = new();

    private static AppModel Model(string caching) => new()
    {
        RootNamespace = "Shop",
        AppName = "Shop",
        DbProvider = "SQLite",
        Auth = "none",
        CachingProvider = caching,
    };

    [Fact]
    public void Inmemory_host_registers_the_L1_fusion_cache()
    {
        var program = ApiHostSource.Render(_engine, Model("inmemory"));
        var csproj = _engine.Render("app/api.csproj", Model("inmemory"));

        program.Should().Contain("builder.Services.AddModulusFusionCache(builder.Configuration);");
        program.Should().NotContain("AddRedisFusionCache(builder.Configuration)");
        program.Should().Contain("using Modulus.Caching;");
        csproj.Should().Contain("Modulus.Platform");
        csproj.Should().NotContain("Modulus.Caching.Redis");
    }

    [Fact]
    public void Redis_host_registers_redis_L2_and_backplane()
    {
        var program = ApiHostSource.Render(_engine, Model("redis"));
        var csproj = _engine.Render("app/api.csproj", Model("redis"));

        program.Should().Contain("builder.Services.AddRedisFusionCache(builder.Configuration);");
        program.Should().NotContain("builder.Services.AddModulusFusionCache(builder.Configuration);");
        csproj.Should().Contain("Modulus.Caching.Redis");
    }

    [Fact]
    public void Redis_host_shares_the_migration_lock_and_idempotency_store_across_replicas()
    {
        var model = Model("redis");
        model.EnableIdempotency = true;
        var program = ApiHostSource.Render(_engine, model);
        var csproj = _engine.Render("app/api.csproj", model);

        program.Should().Contain("builder.Configuration.GetValue(\"Caching:Redis:SharedCoordination\", true)");
        program.Should().Contain("builder.Services.AddRedisDistributedLock();");
        program.Should().Contain("builder.Services.AddRedisIdempotencyStore();");
        program.Should().Contain("using Modulus.AspNetCore.Redis.Idempotency;");
        csproj.Should().Contain("Synvro.Modulus.AspNetCore.Redis");
    }

    [Fact]
    public void Inmemory_host_keeps_the_single_node_lock_and_idempotency_store()
    {
        var model = Model("inmemory");
        model.EnableIdempotency = true;
        var program = ApiHostSource.Render(_engine, model);

        program.Should().NotContain("AddRedisDistributedLock").And.NotContain("AddRedisIdempotencyStore");
        _engine.Render("app/api.csproj", model).Should().NotContain("Modulus.AspNetCore.Redis");
    }

    [Theory]
    [InlineData("openiddict", "redis")]
    [InlineData("keycloak", "redis")]
    [InlineData("keycloak", "inmemory")]
    [InlineData("none", "redis")]
    public void Test_settings_are_valid_json_and_only_warn_about_in_memory_stores(string auth, string caching)
    {
        var model = Model(caching);
        model.Auth = auth;

        using var doc = JsonDocument.Parse(_engine.Render("app/appsettings.Testing.json", model));
        var warns = doc.RootElement.TryGetProperty("Security", out var security)
            && security.GetProperty("InMemoryStores").GetProperty("Mode").GetString() == "Warn";
        warns.Should().Be(model.UseSecurityGuard, "the test host falls back to in-memory stores and is not production");
    }

    [Theory]
    [InlineData("openiddict", "redis")]
    [InlineData("openiddict", "inmemory")]
    [InlineData("none", "redis")]
    public void Development_and_testing_settings_run_without_redis(string auth, string caching)
    {
        var model = Model(caching);
        model.Auth = auth;
        foreach (var file in new[] { "app/appsettings.Development.json", "app/appsettings.Testing.json" })
        {
            using var doc = JsonDocument.Parse(_engine.Render(file, model));
            var coordination = doc.RootElement.TryGetProperty("Caching", out var c)
                && c.GetProperty("Redis").GetProperty("SharedCoordination").GetBoolean() == false;
            coordination.Should().Be(caching == "redis", file);
        }

        using var production = JsonDocument.Parse(_engine.Render("app/appsettings.json", model));
        if (caching == "redis")
            production.RootElement.GetProperty("Caching").GetProperty("Redis").GetProperty("SharedCoordination").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData("redis", true, new string[0])]
    [InlineData("inmemory", true, new[] { "IIdempotencyStore" })]
    [InlineData("inmemory", false, new[] { "IIdempotencyStore", "ISettingStore" })]
    [InlineData("redis", false, new[] { "ISettingStore" })]
    public void Production_refuses_in_memory_stores_except_the_ones_the_app_chose(string caching, bool multiTenancy, string[] allowed)
    {
        var model = Model(caching);
        model.Auth = "openiddict";
        model.EnableIdempotency = true;
        model.MultiTenancy = multiTenancy;

        using var doc = JsonDocument.Parse(_engine.Render("app/appsettings.json", model));
        var check = doc.RootElement.GetProperty("Security").GetProperty("InMemoryStores");
        check.GetProperty("Mode").GetString().Should().Be("Fail");
        check.GetProperty("Allow").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(allowed);
    }

    [Theory]
    [InlineData("inmemory")]
    [InlineData("redis")]
    public void Appsettings_seed_the_cache_section_as_valid_json(string caching)
    {
        var json = _engine.Render("app/appsettings.json", Model(caching));

        using var doc = JsonDocument.Parse(json);
        var caching_ = doc.RootElement.GetProperty("Caching");
        caching_.GetProperty("Fusion").GetProperty("CacheName").GetString().Should().Be("shop");
        caching_.TryGetProperty("Redis", out _).Should().Be(caching == "redis");
    }

    [Fact]
    public void Generated_queries_are_cached_and_commands_invalidate_the_same_tag()
    {
        var model = Model("inmemory");
        const string tag = "catalog:products";

        _engine.Render("module/Application/GetAllQuery", model).Should().Contain($"[CacheFor(30, Tags = [\"{tag}\"])]");
        _engine.Render("module/Application/GetByIdQuery", model).Should().Contain($"[CacheFor(30, Tags = [\"{tag}\"])]");
        foreach (var command in new[] { "CreateCommand", "UpdateCommand", "DeleteCommand" })
            _engine.Render($"module/Application/{command}", model).Should().Contain($"[InvalidatesCache(\"{tag}\")]");
    }
}
