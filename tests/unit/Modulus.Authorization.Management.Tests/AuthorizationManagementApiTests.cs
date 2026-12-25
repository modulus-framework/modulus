using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulus.Authorization.Dimensions;
using Modulus.Authorization.EntityFrameworkCore;
using Modulus.Authorization.Extensions;
using Modulus.Authorization.Governance;
using Modulus.Authorization.Grants;
using Modulus.Authorization.Scopes;
using Modulus.Authorization.Management;
using Modulus.Core.Abstractions;
using Xunit;

namespace Modulus.Authorization.Management.Tests;

// Drives the admin API through a real TestServer host: authentication is
// enforced (the endpoints guard authorization data), writes land in the EF
// stores and are visible to the very next authorization decision, and invalid
// input comes back as RFC 7807 validation problems.
[Trait("Category", "Unit")]
public sealed class AuthorizationManagementApiTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private readonly FakeRoleDirectory _directory = new();
    private readonly FakeTenant _tenant = new();

    private sealed class FakeRoleDirectory : IUserRoleDirectory
    {
        private readonly Dictionary<Guid, string[]> _users = [];

        public Guid AddUser(params string[] roles)
        {
            var id = Guid.NewGuid();
            _users[id] = roles;
            return id;
        }

        public ValueTask<IReadOnlyCollection<string>?> GetRolesAsync(Guid userId, CancellationToken ct = default)
            => ValueTask.FromResult<IReadOnlyCollection<string>?>(_users.TryGetValue(userId, out var roles) ? roles : null);
    }

    private sealed class SalesOrder
    {
        public Guid CustomerId { get; init; }
    }

    private sealed class FakeTenant : ICurrentTenant
    {
        public Guid? TenantId { get; set; }
        public string? TenantSlug => null;
        public bool IsAvailable => TenantId is not null;
        public bool IsHost { get; set; } = true;
        public IDisposable Change(TenantInfo? tenant) => throw new NotSupportedException();
    }

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();

        builder.Services
            .AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", null);
        // These hosts carry the caller's permissions as claims; the grant store is the source by default now.
        builder.Services.AddModulusAuthorization(o => o.TrustPermissionClaims = true);
        builder.Services.AddEfCoreAuthorizationStores(o => o.UseSqlite(_connection));
        builder.Services.AddModulusAuthorizationManagement();
        builder.Services.AddPermissions("Orders", registry =>
        {
            registry.Add("orders:read", "Read orders.");
            registry.Add("orders:update", "Update orders.");
            registry.Add("orders:approve", "Approve orders.");
            registry.Add("orders:create", "Create orders.");
        });
        builder.Services.AddSegregationOfDuties(new SodConstraint(
            "maker-checker", ["orders:create", "orders:approve"], "Whoever creates an order must not approve it."));
        builder.Services.Configure<AuthorizationManagementOptions>(o =>
            o.BreakGlassProfiles["emergency"] = new BreakGlassProfile(["orders:update"], MaxHours: 2));
        builder.Services.AddScopeMap<SalesOrder>(m => m.AssignedKey("customer", o => o.CustomerId));
        builder.Services.AddSingleton(_directory);
        builder.Services.AddSingleton<IUserRoleDirectory>(_directory);
        builder.Services.AddSingleton<ICurrentTenant>(_tenant);

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapModulusAuthorizationManagement();
        _app.MapModulusAccessRequests();

        using (var db = _app.Services
                   .GetRequiredService<IDbContextFactory<AuthorizationStoreDbContext>>()
                   .CreateDbContext())
        {
            db.Database.EnsureCreated();
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
        _client.DefaultRequestHeaders.Add("X-Test-Authenticated", "yes");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _connection.Dispose();
    }

    // Authenticates any request carrying X-Test-Authenticated. By default the
    // principal carries the authorization:manage permission claim the endpoint
    // policy requires; when X-Test-Roles is present the principal instead
    // carries only those role claims, so access must come from the grant store.
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("X-Test-Authenticated"))
                return Task.FromResult(AuthenticateResult.NoResult());

            var userId = Request.Headers["X-Test-UserId"].ToString();
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.Length > 0 ? userId : Guid.NewGuid().ToString()),
            };
            var roles = Request.Headers["X-Test-Roles"].ToString();
            var permissions = Request.Headers["X-Test-Permissions"].ToString();
            if (roles.Length > 0)
                claims.AddRange(roles.Split(',')
                    .Select(role => new Claim(ClaimTypes.Role, role)));
            else if (permissions.Length > 0)
                claims.AddRange(permissions.Split(',').Select(p => new Claim("permission", p)));
            else
                claims.AddRange(new[]
                {
                    AuthorizationManagementExtensions.ManagePermission,
                    AuthorizationManagementExtensions.EntitlementsPermission,
                    "orders:read", "orders:update", "orders:approve", "orders:create",
                }.Select(p => new Claim("permission", p)));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    [Fact]
    public async Task Unauthenticated_requests_are_rejected()
    {
        using var anonymous = _app.GetTestClient();
        var response = await anonymous.GetAsync("/authorization/delegations");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Role_grant_in_the_ef_store_authorizes_without_a_permission_claim()
    {
        // A principal with only a role claim is denied until the store grants
        // the permission to that role — and allowed immediately afterwards,
        // proving HTTP authorization is server-resolved, not token-resolved.
        using var operators = _app.GetTestClient();
        operators.DefaultRequestHeaders.Add("X-Test-Authenticated", "yes");
        operators.DefaultRequestHeaders.Add("X-Test-Roles", "ops");

        (await operators.GetAsync("/authorization/delegations"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync(
            "ops",
            [AuthorizationManagementExtensions.ManagePermission],
            CancellationToken.None);

        (await operators.GetAsync("/authorization/delegations"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Grant_lifecycle_lands_in_the_store_and_is_listable()
    {
        var post = await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "manager",
            permissions = new[] { "orders:read", "orders:update" },
            type = "Allow",
        });
        post.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var listed = await _client.GetFromJsonAsync<GrantResponse[]>(
            "/authorization/grants/role/manager");
        listed.Should().HaveCount(2);

        // The write is visible to the authorization decision path immediately.
        var store = _app.Services.GetRequiredService<IPermissionGrantStore>();
        store.GetGrants(new PrincipalGrantQuery(null, ["manager"]))
            .Should().HaveCount(2);

        var delete = await _client.DeleteAsync(
            "/authorization/grants/role/manager/orders:update");
        delete.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.GetFromJsonAsync<GrantResponse[]>(
            "/authorization/grants/role/manager"))
            .Should().ContainSingle()
            .Which.Permission.Should().Be("orders:read");
    }

    [Fact]
    public async Task Invalid_holder_type_is_a_400_validation_problem()
    {
        var response = await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Team",
            holder = "x",
            permissions = new[] { "orders:read" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Role, User");
    }

    [Fact]
    public async Task Org_units_and_placements_round_trip_through_the_api()
    {
        var (root, team, userId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        (await _client.PostAsJsonAsync("/authorization/org/units",
            new { id = root }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsJsonAsync("/authorization/org/units",
            new { id = team, parents = new[] { root } }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var hierarchy = _app.Services.GetRequiredService<EfOrgHierarchy>();
        hierarchy.Descendants(root).Should().Contain(team);

        (await _client.PostAsJsonAsync("/authorization/org/placements",
            new { userId, orgUnitId = team, mode = "UnitOnly" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var placements = await _client.GetFromJsonAsync<List<PlacementView>>(
            $"/authorization/org/placements/{userId}");
        placements.Should().ContainSingle().Which.OrgUnitId.Should().Be(team);

        (await _client.DeleteAsync(
            $"/authorization/org/placements/{userId}/{team}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetFromJsonAsync<List<PlacementView>>(
            $"/authorization/org/placements/{userId}"))
            .Should().BeEmpty();
    }

    private sealed record PlacementView(Guid UserId, Guid OrgUnitId, int Mode);

    [Fact]
    public async Task Entitlements_flow_through_plans_assignments_and_overrides()
    {
        var tenant = Guid.NewGuid();

        (await _client.PutAsJsonAsync("/authorization/features/plans/pro",
            new { features = new[] { "invoicing", "reporting" } }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PutAsJsonAsync($"/authorization/features/tenants/{tenant}/plan",
            new { plan = "pro" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PutAsJsonAsync(
            $"/authorization/features/tenants/{tenant}/overrides/reporting",
            new { enabled = false }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var store = _app.Services.GetRequiredService<EfFeatureEntitlementStore>();
        store.AssignedPlan(tenant).Should().Be("pro");
        store.Override(tenant, "reporting").Should().BeFalse();

        (await _client.DeleteAsync(
            $"/authorization/features/tenants/{tenant}/overrides/reporting"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        store.Override(tenant, "reporting").Should().BeNull();

        (await _client.GetFromJsonAsync<string[]>("/authorization/features/plans/pro"))
            .Should().BeEquivalentTo(["invoicing", "reporting"]);
    }

    [Fact]
    public async Task Delegation_create_list_revoke_flow()
    {
        var now = DateTimeOffset.UtcNow;
        var from = _directory.AddUser("manager");
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync("manager", ["orders:approve"], CancellationToken.None);
        var create = await _client.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = from,
            toUserId = _directory.AddUser(),
            permissions = new[] { "orders:approve" },
            notBefore = now,
            notAfter = now.AddDays(7),
        });
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await create.Content.ReadFromJsonAsync<DelegationView>();

        (await _client.GetFromJsonAsync<List<DelegationView>>("/authorization/delegations"))
            .Should().ContainSingle().Which.Id.Should().Be(created!.Id);

        (await _client.DeleteAsync($"/authorization/delegations/{created.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.DeleteAsync($"/authorization/delegations/{created.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private sealed record DelegationView(Guid Id, Guid FromUserId, Guid ToUserId, bool Revoked);

    [Fact]
    public async Task Delegation_with_empty_permissions_is_a_400_validation_problem()
    {
        var now = DateTimeOffset.UtcNow;
        var response = await _client.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = Guid.NewGuid(),
            fromRoles = new[] { "manager" },
            toUserId = Guid.NewGuid(),
            permissions = Array.Empty<string>(),
            notBefore = now,
            notAfter = now.AddDays(1),
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync())
            .Should().Contain("At least one permission is required");
    }

    [Fact]
    public async Task Self_delegation_is_a_400_validation_problem()
    {
        var now = DateTimeOffset.UtcNow;
        var self = Guid.NewGuid();
        var response = await _client.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = self,
            fromRoles = new[] { "manager" },
            toUserId = self,
            permissions = new[] { "orders:approve" },
            notBefore = now,
            notAfter = now.AddDays(1),
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync())
            .Should().Contain("different user");
    }

    [Fact]
    public async Task Inverted_delegation_window_is_a_400_validation_problem()
    {
        var now = DateTimeOffset.UtcNow;
        var response = await _client.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = Guid.NewGuid(),
            fromRoles = Array.Empty<string>(),
            toUserId = Guid.NewGuid(),
            permissions = new[] { "x" },
            notBefore = now,
            notAfter = now,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync())
            .Should().Contain("end after it begins");
    }

    private HttpClient As(string permissions, Guid? userId = null)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Authenticated", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Permissions", permissions);
        if (userId is { } id)
            client.DefaultRequestHeaders.Add("X-Test-UserId", id.ToString());
        return client;
    }

    // ── Grants: only catalog permissions, only what you hold, never to yourself ──

    [Fact]
    public async Task Granting_an_unregistered_permission_is_refused()
    {
        var response = await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "manager",
            permissions = new[] { "orders:aprove" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("orders:aprove");
    }

    [Fact]
    public async Task A_wildcard_that_matches_nothing_is_refused()
    {
        var response = await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "manager",
            permissions = new[] { "payroll:*" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_administrator_cannot_grant_what_they_do_not_hold()
    {
        using var admin = As("authorization:manage,orders:read");

        var refused = await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "clerk",
            permissions = new[] { "orders:read", "orders:approve" },
        });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("orders:approve").And.NotContain("orders:read,");

        var allowed = await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "clerk",
            permissions = new[] { "orders:read" },
        });
        allowed.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_wildcard_grant_is_checked_against_everything_it_expands_to()
    {
        using var admin = As("authorization:manage,orders:read");

        (await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "clerk",
            permissions = new[] { "orders:*" },
        })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Grant_any_lifts_the_ceiling()
    {
        using var admin = As("authorization:manage,authorization:grant-any");

        (await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "clerk",
            permissions = new[] { "orders:approve" },
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Nobody_grants_to_themselves_even_with_grant_any()
    {
        var me = Guid.NewGuid();
        using var admin = As("authorization:manage,authorization:grant-any", me);

        (await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "User",
            holder = me.ToString(),
            permissions = new[] { "orders:approve" },
        })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Nobody_lifts_a_denial_that_applies_to_them()
    {
        var me = Guid.NewGuid();
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.DenyToUserAsync(me, ["orders:approve"], CancellationToken.None);
        using var admin = As("authorization:manage", me);

        (await admin.DeleteAsync($"/authorization/grants/user/{me}/orders:approve"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await store.GetGrantsForHolderAsync(GrantHolderType.User, me.ToString()))
            .Should().ContainSingle(g => g.Type == PermissionGrantType.Deny);
    }

    [Fact]
    public async Task A_refused_grant_is_not_applied()
    {
        using var admin = As("authorization:manage");
        await admin.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "clerk",
            permissions = new[] { "orders:approve" },
        });

        (await _client.GetFromJsonAsync<GrantResponse[]>("/authorization/grants/role/clerk")).Should().BeEmpty();
    }

    // ── SoD: role grants are checked, and so are the roles the identity store reports ──

    [Fact]
    public async Task A_role_grant_that_completes_a_toxic_pair_is_refused()
    {
        (await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "buyer",
            permissions = new[] { "orders:create" },
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "Role",
            holder = "buyer",
            permissions = new[] { "orders:approve" },
        })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_user_grant_is_checked_against_the_roles_the_directory_reports_not_the_request()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync("buyer", ["orders:create"], CancellationToken.None);
        var user = _directory.AddUser("buyer");

        // The caller claims the user has no roles; the identity store says otherwise.
        var response = await _client.PostAsJsonAsync("/authorization/grants", new
        {
            holderType = "User",
            holder = user.ToString(),
            permissions = new[] { "orders:approve" },
            holderRoles = Array.Empty<string>(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ── Platform-wide entitlements are host-only ──

    [Fact]
    public async Task A_company_administrator_cannot_touch_platform_entitlements()
    {
        using var admin = As("authorization:manage");

        (await admin.PutAsJsonAsync("/authorization/features/plans/pro", new { features = new[] { "x" } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync($"/authorization/features/tenants/{Guid.NewGuid()}/plan", new { plan = "pro" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Entitlements_are_refused_inside_a_company_even_for_the_permission_holder()
    {
        _tenant.IsHost = false;
        _tenant.TenantId = Guid.NewGuid();

        (await _client.PutAsJsonAsync("/authorization/features/plans/pro", new { features = new[] { "x" } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── Delegation: capped by what the server knows, not what the caller says ──

    private async Task<HttpResponseMessage> DelegateAsync(Guid from, string[] permissions, TimeSpan? length = null, string[]? claimedRoles = null)
    {
        var now = DateTimeOffset.UtcNow;
        return await _client.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = from,
            fromRoles = claimedRoles ?? Array.Empty<string>(),
            toUserId = _directory.AddUser(),
            permissions,
            notBefore = now,
            notAfter = now + (length ?? TimeSpan.FromDays(3)),
        });
    }

    [Fact]
    public async Task A_delegator_cannot_lend_authority_they_do_not_hold_whatever_roles_the_request_claims()
    {
        var from = _directory.AddUser("clerk");

        var response = await DelegateAsync(from, ["orders:approve"], claimedRoles: ["manager"]);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("does not hold");
    }

    [Fact]
    public async Task A_delegation_is_capped_by_the_delegators_real_roles()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync("manager", ["orders:approve"], CancellationToken.None);
        var from = _directory.AddUser("manager");

        (await DelegateAsync(from, ["orders:approve"])).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Security_administration_cannot_be_delegated()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        var from = _directory.AddUser();
        await store.GrantToUserAsync(from, ["authorization:manage"], CancellationToken.None);

        var response = await DelegateAsync(from, ["authorization:manage"]);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Not delegable");
    }

    [Fact]
    public async Task A_delegation_longer_than_the_limit_is_refused()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        var from = _directory.AddUser();
        await store.GrantToUserAsync(from, ["orders:approve"], CancellationToken.None);

        (await DelegateAsync(from, ["orders:approve"], TimeSpan.FromDays(90))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Delegating_to_or_from_an_unknown_user_is_refused()
    {
        (await DelegateAsync(Guid.NewGuid(), ["orders:approve"])).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Scoped, temporary and restricting grants ──

    private Task<HttpResponseMessage> PostScoped(HttpClient client, object body) => client.PostAsJsonAsync("/authorization/scoped-grants", body);

    private sealed record ScopedView(Guid Id, string Permission, string Type, string Scope, DateTimeOffset? ValidUntil, string? Reason);

    [Fact]
    public async Task A_scoped_grant_is_created_listed_and_removed()
    {
        var created = await PostScoped(_client, new
        {
            holderType = "Role",
            holder = "rep",
            permission = "orders:read",
            scope = "own",
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var listed = await _client.GetFromJsonAsync<ScopedView[]>("/authorization/scoped-grants/role/rep");
        var grant = listed.Should().ContainSingle().Subject;
        (grant.Type, grant.Scope).Should().Be(("Allow", "own"));

        (await _client.DeleteAsync($"/authorization/scoped-grants/{grant.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.DeleteAsync($"/authorization/scoped-grants/{grant.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetFromJsonAsync<ScopedView[]>("/authorization/scoped-grants/role/rep")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("everyone")]
    [InlineData("org:not-a-guid")]
    [InlineData("assigned:")]
    public async Task A_malformed_scope_is_refused(string scope)
        => (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:read", scope }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

    [Fact]
    public async Task A_scope_naming_an_unknown_org_unit_is_refused()
        => (await PostScoped(_client, new
        {
            holderType = "Role",
            holder = "rep",
            permission = "orders:read",
            scope = $"org:{Guid.NewGuid()}",
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

    [Fact]
    public async Task A_scoped_grant_obeys_the_catalog_the_ceiling_and_the_self_grant_rule()
    {
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:nope", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:*", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var limited = As("authorization:manage,orders:read");
        (await PostScoped(limited, new { holderType = "Role", holder = "rep", permission = "orders:approve", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var me = Guid.NewGuid();
        using var selfGranting = As("authorization:manage,authorization:grant-any", me);
        (await PostScoped(selfGranting, new { holderType = "User", holder = me.ToString(), permission = "orders:read", scope = "tenant" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_temporary_grant_needs_a_future_end_a_reason_and_a_sane_length()
    {
        var soon = DateTimeOffset.UtcNow.AddDays(3);

        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:approve", validUntil = soon }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:approve", validUntil = DateTimeOffset.UtcNow.AddDays(-1), reason = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:approve", validUntil = DateTimeOffset.UtcNow.AddDays(400), reason = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:approve", validUntil = soon, reason = "cover for Dana" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        var grant = (await _client.GetFromJsonAsync<ScopedView[]>("/authorization/scoped-grants/role/rep")).Should().ContainSingle().Subject;
        grant.Reason.Should().Be("cover for Dana");
        grant.ValidUntil.Should().BeCloseTo(soon, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_restriction_needs_a_narrower_scope_and_a_deny_takes_none()
    {
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:read", type = "Restrict", scope = "tenant" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:read", type = "Deny", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostScoped(_client, new { holderType = "Role", holder = "rep", permission = "orders:read", type = "Restrict", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_scoped_grant_that_completes_a_toxic_pair_is_refused()
    {
        (await PostScoped(_client, new { holderType = "Role", holder = "buyer", permission = "orders:create", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        (await PostScoped(_client, new { holderType = "Role", holder = "buyer", permission = "orders:approve", scope = "own" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Nobody_lifts_a_restriction_that_applies_to_them()
    {
        var me = Guid.NewGuid();
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        var restriction = await store.AddScopedGrantAsync(new PermissionGrant(
            GrantHolderType.User, me.ToString(), "orders:read", PermissionGrantType.Restrict, PermissionScope.Own), null, DateTimeOffset.UtcNow);
        using var admin = As("authorization:manage", me);

        (await admin.DeleteAsync($"/authorization/scoped-grants/{restriction.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.DeleteAsync($"/authorization/scoped-grants/{restriction.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // ── Assignments ──

    [Fact]
    public async Task Assignments_round_trip_through_the_api_and_reject_unknown_users()
    {
        var user = _directory.AddUser();
        var target = Guid.NewGuid();

        (await _client.PostAsJsonAsync("/authorization/assignments", new { userId = user, assignmentType = "Customer", targetId = target }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetFromJsonAsync<Assignment[]>($"/authorization/assignments/{user}"))
            .Should().ContainSingle().Which.TargetId.Should().Be(target);

        (await _client.PostAsJsonAsync("/authorization/assignments", new { userId = Guid.NewGuid(), assignmentType = "customer", targetId = target }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync("/authorization/assignments", new { userId = user, assignmentType = " ", targetId = target }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.DeleteAsync($"/authorization/assignments/{user}/customer/{target}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.DeleteAsync($"/authorization/assignments/{user}/customer/{target}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Approval limits ──

    private sealed record LimitView(Guid Id, string HolderType, string Holder, string Permission, decimal MaxAmount, string? Currency);

    [Fact]
    public async Task Approval_limits_round_trip_and_reach_the_store()
    {
        using var admin = As("authorization:manage,authorization:grant-any");

        var created = await admin.PostAsJsonAsync("/authorization/approval-authorities",
            new { holderType = "Role", holder = "Manager", permission = "orders:approve", maxAmount = 10_000m, currency = "usd" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var limit = (await created.Content.ReadFromJsonAsync<LimitView>())!;
        limit.Currency.Should().Be("USD");

        (await admin.GetFromJsonAsync<LimitView[]>("/authorization/approval-authorities/Role/Manager"))
            .Should().ContainSingle().Which.MaxAmount.Should().Be(10_000m);
        _app.Services.GetRequiredService<Modulus.Authorization.Approval.IApprovalAuthorityStore>()
            .GetAuthorities(new PrincipalGrantQuery(null, ["Manager"]), "orders:approve")
            .Should().ContainSingle();

        (await admin.DeleteAsync($"/authorization/approval-authorities/{limit.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/authorization/approval-authorities/{limit.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Approval_limits_reject_unknown_permissions_wildcards_and_negative_amounts()
    {
        using var admin = As("authorization:manage,authorization:grant-any");

        foreach (var body in new object[]
        {
            new { holderType = "Role", holder = "Manager", permission = "orders:nope", maxAmount = 1m },
            new { holderType = "Role", holder = "Manager", permission = "orders:*", maxAmount = 1m },
            new { holderType = "Role", holder = "Manager", permission = "orders:approve", maxAmount = -1m },
            new { holderType = "User", holder = "not-a-guid", permission = "orders:approve", maxAmount = 1m },
        })
        {
            (await admin.PostAsJsonAsync("/authorization/approval-authorities", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    // ── Composite roles ──

    private async Task<HttpResponseMessage> Include(HttpClient admin, string role, string includes)
        => await admin.PostAsJsonAsync("/authorization/roles/inclusions", new { role, includes });

    [Fact]
    public async Task An_including_role_gets_the_included_roles_grants_and_limits_through_levels()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync("operator", ["orders:read"], CancellationToken.None);
        await store.GrantToRoleAsync("supervisor", ["orders:update"], CancellationToken.None);
        var limits = _app.Services.GetRequiredService<EfApprovalAuthorityStore>();
        await limits.AddAsync(new Modulus.Authorization.Approval.ApprovalAuthority(GrantHolderType.Role, "Operator", "orders:approve", 500m, "USD", null, null, null, null),
            null, DateTimeOffset.UtcNow);
        using var admin = As("authorization:manage,authorization:grant-any");

        (await Include(admin, "Manager", "Supervisor")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Include(admin, "supervisor", "OPERATOR")).StatusCode.Should().Be(HttpStatusCode.Created);

        var grants = store.GetGrants(new PrincipalGrantQuery(null, ["manager"]));
        grants.Select(g => g.Permission).Should().BeEquivalentTo("orders:read", "orders:update");
        _app.Services.GetRequiredService<Modulus.Authorization.Approval.IApprovalAuthorityStore>()
            .GetAuthorities(new PrincipalGrantQuery(null, ["Manager"]), "orders:approve").Should().ContainSingle();
        store.GetGrants(new PrincipalGrantQuery(null, ["operator"])).Select(g => g.Permission).Should().BeEquivalentTo("orders:read");

        (await admin.GetFromJsonAsync<string[]>("/authorization/roles/expanded?role=Manager"))!.Select(r => r.ToUpperInvariant())
            .Should().BeEquivalentTo("MANAGER", "SUPERVISOR", "OPERATOR");

        (await admin.DeleteAsync("/authorization/roles/inclusions?role=Manager&includes=Supervisor")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        store.GetGrants(new PrincipalGrantQuery(null, ["manager"])).Should().BeEmpty();
    }

    [Fact]
    public async Task Role_inclusions_refuse_self_cycles_and_a_caller_without_grant_any()
    {
        using var admin = As("authorization:manage,authorization:grant-any");
        (await Include(admin, "A", "a")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Include(admin, "A", "B")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Include(admin, "B", "C")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Include(admin, "C", "A")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Include(admin, "a", "b")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Include(admin, "", "b")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.DeleteAsync("/authorization/roles/inclusions?role=Z&includes=Y")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var plain = As("authorization:manage");
        (await Include(plain, "X", "Y")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Nobody_widens_their_own_access_through_an_indirect_path()
    {
        var me = _directory.AddUser("Operator");
        var other = _directory.AddUser("Manager");
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToUserAsync(other, ["orders:approve"], CancellationToken.None);
        using var admin = As("authorization:manage,authorization:grant-any");
        admin.DefaultRequestHeaders.Add("X-Test-UserId", me.ToString());
        var target = Guid.NewGuid();

        (await admin.PostAsJsonAsync("/authorization/delegations", new
        {
            fromUserId = other,
            toUserId = me,
            permissions = new[] { "orders:approve" },
            notBefore = DateTimeOffset.UtcNow,
            notAfter = DateTimeOffset.UtcNow.AddDays(1),
        })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync("/authorization/assignments", new { userId = me, assignmentType = "customer", targetId = target }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync("/authorization/org/placements", new { userId = me, orgUnitId = target }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var created = await admin.PostAsJsonAsync("/authorization/positions", new { code = "SELF", name = "P", roles = new[] { "Supervisor" } });
        var position = (await created.Content.ReadFromJsonAsync<PositionView>())!;
        (await admin.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders", new { userId = me }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Someone else put me in it: I still may not decide what it grants.
        (await admin.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders", new { userId = other }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        using var holder = As("authorization:manage,authorization:grant-any");
        holder.DefaultRequestHeaders.Add("X-Test-UserId", other.ToString());
        (await holder.PutAsJsonAsync($"/authorization/positions/{position.Id}",
            new { name = "P", roles = new[] { "Supervisor", "Manager" }, isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var operatorAdmin = _app.GetTestClient();
        operatorAdmin.DefaultRequestHeaders.Add("X-Test-Authenticated", "yes");
        operatorAdmin.DefaultRequestHeaders.Add("X-Test-Roles", "Operator");
        await store.GrantToRoleAsync("Operator", ["authorization:manage", "authorization:grant-any"], CancellationToken.None);
        (await Include(operatorAdmin, "Operator", "Manager")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── Positions ──

    private sealed record PositionView(Guid Id, string Code, string Name, string[] Roles, bool IsActive);

    private sealed record HoldView(Guid Id, Guid PositionId, Guid UserId, DateTimeOffset? ValidUntil);

    [Fact]
    public async Task A_position_grants_its_roles_only_while_held()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.GrantToRoleAsync("operator", ["orders:read"], CancellationToken.None);
        await store.GrantToRoleAsync("supervisor", ["orders:update"], CancellationToken.None);
        using var admin = As("authorization:manage,authorization:grant-any");
        var userId = Guid.NewGuid();

        var created = await admin.PostAsJsonAsync("/authorization/positions",
            new { code = "SEW-L3-SUP", name = "Line 3 supervisor", roles = new[] { "Supervisor" } });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var position = (await created.Content.ReadFromJsonAsync<PositionView>())!;
        (await Include(admin, "Supervisor", "Operator")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PostAsJsonAsync("/authorization/positions", new { code = "sew-l3-sup", name = "dup", roles = Array.Empty<string>() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        store.GetGrants(new PrincipalGrantQuery(userId, [])).Should().BeEmpty();

        // Future holding: nothing yet.
        (await admin.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders",
            new { userId, validFrom = DateTimeOffset.UtcNow.AddDays(1) })).StatusCode.Should().Be(HttpStatusCode.Created);
        store.GetGrants(new PrincipalGrantQuery(userId, [])).Should().BeEmpty();

        // Current holding: the position's role and what it includes.
        var current = await admin.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders", new { userId });
        current.StatusCode.Should().Be(HttpStatusCode.Created);
        var hold = (await current.Content.ReadFromJsonAsync<HoldView>())!;
        store.GetGrants(new PrincipalGrantQuery(userId, [])).Select(g => g.Permission).Should().BeEquivalentTo("orders:update", "orders:read");
        store.GetGrants(new PrincipalGrantQuery(Guid.NewGuid(), [])).Should().BeEmpty();

        // Switched off, then back on.
        (await admin.PutAsJsonAsync($"/authorization/positions/{position.Id}",
            new { name = "Line 3 supervisor", roles = new[] { "Supervisor" }, isActive = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        store.GetGrants(new PrincipalGrantQuery(userId, [])).Should().BeEmpty();
        (await admin.PutAsJsonAsync($"/authorization/positions/{position.Id}",
            new { name = "Line 3 supervisor", roles = new[] { "Supervisor" }, isActive = true })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Releasing the holding takes the access away.
        (await admin.DeleteAsync($"/authorization/positions/holders/{hold.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        store.GetGrants(new PrincipalGrantQuery(userId, [])).Should().BeEmpty();
        (await admin.DeleteAsync($"/authorization/positions/holders/{hold.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.GetFromJsonAsync<HoldView[]>($"/authorization/positions/held-by/{userId}"))!.Should().HaveCount(2);
    }

    [Fact]
    public async Task Positions_need_grant_any_and_refuse_an_empty_period()
    {
        using var admin = As("authorization:manage,authorization:grant-any");
        var created = await admin.PostAsJsonAsync("/authorization/positions", new { code = "P1", name = "P", roles = new[] { "Supervisor" } });
        var position = (await created.Content.ReadFromJsonAsync<PositionView>())!;

        var now = DateTimeOffset.UtcNow;
        (await admin.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders",
            new { userId = Guid.NewGuid(), validFrom = now, validUntil = now.AddDays(-1) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync($"/authorization/positions/{Guid.NewGuid()}/holders", new { userId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var plain = As("authorization:manage");
        (await plain.PostAsJsonAsync("/authorization/positions", new { code = "P2", name = "P", roles = new[] { "Supervisor" } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await plain.PostAsJsonAsync($"/authorization/positions/{position.Id}/holders", new { userId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.DeleteAsync($"/authorization/positions/{position.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/authorization/positions/{position.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── External-party users ──

    private async Task<HttpResponseMessage> Link(HttpClient client, Guid userId, string kind, Guid partyId)
        => await client.PutAsJsonAsync("/authorization/parties/links", new { userId, kind, partyId });

    [Fact]
    public async Task A_linked_party_account_keeps_only_what_its_kind_ceiling_covers()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        using var admin = As("authorization:manage,authorization:grant-any");
        var buyer = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var user in new[] { buyer, other })
            await store.GrantToUserAsync(user, ["orders:read", "orders:update", "costing:read"], CancellationToken.None);
        await store.DenyToUserAsync(buyer, ["orders:delete"], CancellationToken.None);

        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", new { kind = "Buyer", permission = "orders:read" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await Link(admin, buyer, "Buyer", Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.OK);

        var grants = store.GetGrants(new PrincipalGrantQuery(buyer, []));
        grants.Where(g => g.Type == PermissionGrantType.Allow).Select(g => g.Permission).Should().BeEquivalentTo("orders:read");
        grants.Should().Contain(g => g.Type == PermissionGrantType.Deny && g.Permission == "orders:delete");

        // An account with no link is untouched.
        store.GetGrants(new PrincipalGrantQuery(other, [])).Select(g => g.Permission)
            .Should().BeEquivalentTo("orders:read", "orders:update", "costing:read");

        // A module prefix in the ceiling covers the module.
        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", new { kind = "buyer", permission = "orders:*" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        store.GetGrants(new PrincipalGrantQuery(buyer, [])).Where(g => g.Type == PermissionGrantType.Allow)
            .Select(g => g.Permission).Should().BeEquivalentTo("orders:read", "orders:update");
    }

    [Fact]
    public async Task A_kind_without_a_ceiling_gets_nothing()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        using var admin = As("authorization:manage,authorization:grant-any");
        var supplier = Guid.NewGuid();
        await store.GrantToUserAsync(supplier, ["orders:read"], CancellationToken.None);

        (await Link(admin, supplier, "supplier", Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.OK);
        store.GetGrants(new PrincipalGrantQuery(supplier, [])).Where(g => g.Type == PermissionGrantType.Allow).Should().BeEmpty();

        // Unlinking returns the account to its own grants.
        (await admin.DeleteAsync($"/authorization/parties/links/{supplier}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        store.GetGrants(new PrincipalGrantQuery(supplier, [])).Select(g => g.Permission).Should().BeEquivalentTo("orders:read");
    }

    [Fact]
    public async Task Linking_writes_moves_and_removes_the_party_assignment()
    {
        var assignments = _app.Services.GetRequiredService<EfAssignmentStore>();
        using var admin = As("authorization:manage");
        var user = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        (await Link(admin, user, "buyer", first)).StatusCode.Should().Be(HttpStatusCode.OK);
        assignments.TargetsFor(user, "buyer", now).Should().BeEquivalentTo([first]);

        (await Link(admin, user, "buyer", second)).StatusCode.Should().Be(HttpStatusCode.OK);
        assignments.TargetsFor(user, "buyer", now).Should().BeEquivalentTo([second]);

        (await admin.DeleteAsync($"/authorization/parties/links/{user}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        assignments.TargetsFor(user, "buyer", now).Should().BeEmpty();
        (await admin.DeleteAsync($"/authorization/parties/links/{user}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Link(admin, Guid.Empty, "buyer", first)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Widening_a_party_ceiling_needs_grant_any_and_never_reaches_authorization()
    {
        using var admin = As("authorization:manage,authorization:grant-any");
        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", new { kind = "buyer", permission = "*" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", new { kind = "buyer", permission = "authorization:*" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = new { kind = "subcontractor", permission = "wip:read" };
        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", body)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PostAsJsonAsync("/authorization/parties/ceilings", body)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var plain = As("authorization:manage");
        (await plain.PostAsJsonAsync("/authorization/parties/ceilings", new { kind = "buyer", permission = "orders:read" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.DeleteAsync("/authorization/parties/ceilings?kind=subcontractor&permission=wip:read")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteAsync("/authorization/parties/ceilings?kind=subcontractor&permission=wip:read")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Segregation-of-duties rules as data ──

    private sealed record SodRuleView(Guid? Id, string Source, string Name, string[] Permissions, string? Rationale, bool IsEnabled);

    private IReadOnlyCollection<SodViolation> Violations(params string[] permissions)
    {
        using var scope = _app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ISodPolicy>()
            .Evaluate(new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_code_rule_is_listed_as_a_seed_and_still_enforced()
    {
        using var admin = As("authorization:manage");

        var rules = (await admin.GetFromJsonAsync<SodRuleView[]>("/authorization/sod/rules"))!;

        rules.Should().ContainSingle().Which.Should().Match<SodRuleView>(r => r.Source == "code" && r.Name == "maker-checker" && r.Id == null);
        Violations("orders:create", "orders:approve").Should().ContainSingle();
    }

    [Fact]
    public async Task A_stored_rule_is_enforced_on_the_next_decision_and_removed_on_delete()
    {
        // Switching a rule off needs grant-any.
        using var admin = As("authorization:manage,authorization:grant-any");

        var created = await admin.PostAsJsonAsync("/authorization/sod/rules",
            new { name = "read-update", permissions = new[] { "orders:read", "orders:update" }, rationale = "test" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var rule = (await created.Content.ReadFromJsonAsync<SodRuleView>())!;
        rule.Source.Should().Be("stored");

        Violations("orders:read", "orders:update").Should().ContainSingle().Which.Constraint.Name.Should().Be("read-update");
        (await admin.GetFromJsonAsync<SodRuleView[]>("/authorization/sod/rules"))!.Should().HaveCount(2);

        (await admin.DeleteAsync($"/authorization/sod/rules/{rule.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/authorization/sod/rules/{rule.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        Violations("orders:read", "orders:update").Should().BeEmpty();
    }

    [Fact]
    public async Task A_stored_rule_with_a_seed_name_replaces_it_and_a_disabled_one_removes_it()
    {
        // Switching a rule off needs grant-any.
        using var admin = As("authorization:manage,authorization:grant-any");

        var replaced = await admin.PostAsJsonAsync("/authorization/sod/rules",
            new { name = "Maker-Checker", permissions = new[] { "orders:create", "orders:update" } });
        replaced.StatusCode.Should().Be(HttpStatusCode.Created);
        var rule = (await replaced.Content.ReadFromJsonAsync<SodRuleView>())!;

        Violations("orders:create", "orders:approve").Should().BeEmpty();
        Violations("orders:create", "orders:update").Should().ContainSingle();

        (await admin.PutAsJsonAsync($"/authorization/sod/rules/{rule.Id}",
            new { name = "Maker-Checker", permissions = new[] { "orders:create", "orders:update" }, isEnabled = false }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        Violations("orders:create", "orders:update").Should().BeEmpty();
        Violations("orders:create", "orders:approve").Should().BeEmpty();
    }

    [Fact]
    public async Task Weakening_a_rule_needs_grant_any_and_strengthening_does_not()
    {
        using var manager = As("authorization:manage");
        var body = new { name = "Maker-Checker", permissions = new[] { "orders:create", "orders:update" } };

        // Replacing the rule declared in code by one that no longer covers orders:approve.
        (await manager.PostAsJsonAsync("/authorization/sod/rules", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var created = await manager.PostAsJsonAsync("/authorization/sod/rules",
            new { name = "extra", permissions = new[] { "orders:read", "orders:update" } });
        var rule = (await created.Content.ReadFromJsonAsync<SodRuleView>())!;
        var url = $"/authorization/sod/rules/{rule.Id}";

        (await manager.PutAsJsonAsync(url, new { name = "extra", permissions = new[] { "orders:read", "orders:update", "orders:create" } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PutAsJsonAsync(url, new { name = "extra", permissions = new[] { "orders:read", "orders:update" } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.PutAsJsonAsync(url, new { name = "extra", permissions = new[] { "orders:read", "orders:update", "orders:create" }, isEnabled = false }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Violations("orders:read", "orders:update").Should().ContainSingle();
    }

    [Fact]
    public async Task A_delegation_between_others_is_capped_by_the_administrator_too()
    {
        var from = _directory.AddUser("Manager");
        var to = _directory.AddUser("Clerk");
        await _app.Services.GetRequiredService<EfPermissionGrantStore>()
            .GrantToUserAsync(from, ["orders:approve"], CancellationToken.None);
        object Body() => new
        {
            fromUserId = from,
            toUserId = to,
            permissions = new[] { "orders:approve" },
            notBefore = DateTimeOffset.UtcNow,
            notAfter = DateTimeOffset.UtcNow.AddDays(1),
        };

        using var manager = As("authorization:manage");
        (await manager.PostAsJsonAsync("/authorization/delegations", Body())).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var approver = As("authorization:manage,orders:approve");
        (await approver.PostAsJsonAsync("/authorization/delegations", Body())).StatusCode.Should().Be(HttpStatusCode.Created);

        // The delegator needs only their own authority.
        using var owner = As("authorization:manage");
        owner.DefaultRequestHeaders.Add("X-Test-UserId", from.ToString());
        (await owner.PostAsJsonAsync("/authorization/delegations", Body())).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Lifting_a_denial_needs_the_authority_to_grant_it()
    {
        var store = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        await store.DenyToRoleAsync("clerks", ["orders:approve"], CancellationToken.None);
        const string url = "/authorization/grants/Role/clerks/orders:approve";

        using var manager = As("authorization:manage");
        (await manager.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var approver = As("authorization:manage,orders:approve");
        (await approver.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_rule_name_is_unique_and_input_is_validated()
    {
        using var admin = As("authorization:manage");
        var first = await admin.PostAsJsonAsync("/authorization/sod/rules",
            new { name = "one", permissions = new[] { "orders:read", "orders:update" } });
        first.StatusCode.Should().Be(HttpStatusCode.Created);

        (await admin.PostAsJsonAsync("/authorization/sod/rules",
            new { name = "ONE", permissions = new[] { "orders:read", "orders:create" } })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        foreach (var body in new object[]
        {
            new { name = "", permissions = new[] { "orders:read", "orders:update" } },
            new { name = "x", permissions = new[] { "orders:read" } },
            new { name = "x", permissions = new[] { "orders:read", "orders:read" } },
            new { name = "x", permissions = new[] { "orders:read", "orders:*" } },
            new { name = "x", permissions = new[] { "orders:read", "orders:nope" } },
        })
        {
            (await admin.PostAsJsonAsync("/authorization/sod/rules", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        var other = (await first.Content.ReadFromJsonAsync<SodRuleView>())!;
        (await admin.PutAsJsonAsync($"/authorization/sod/rules/{Guid.NewGuid()}",
            new { name = "ghost", permissions = new[] { "orders:read", "orders:update" } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        other.Id.Should().NotBeNull();
    }

    [Fact]
    public async Task Rules_need_the_manage_permission()
    {
        using var nobody = As("orders:read");

        (await nobody.GetAsync("/authorization/sod/rules")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_administrator_cannot_give_a_limit_above_their_own_or_to_themselves()
    {
        var me = Guid.NewGuid();
        var store = _app.Services.GetRequiredService<EfApprovalAuthorityStore>();
        await store.AddAsync(new Modulus.Authorization.Approval.ApprovalAuthority(
            GrantHolderType.User, me.ToString(), "orders:approve", 5_000m), null, DateTimeOffset.UtcNow);
        using var admin = As("authorization:manage", me);

        (await admin.PostAsJsonAsync("/authorization/approval-authorities",
            new { holderType = "Role", holder = "Clerk", permission = "orders:approve", maxAmount = 5_001m }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync("/authorization/approval-authorities",
            new { holderType = "Role", holder = "Clerk", permission = "orders:approve", maxAmount = 5_000m }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PostAsJsonAsync("/authorization/approval-authorities",
            new { holderType = "User", holder = me.ToString(), permission = "orders:approve", maxAmount = 1m }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Only_assignment_types_a_scope_map_declares_are_accepted()
    {
        var user = _directory.AddUser();
        (await _client.GetFromJsonAsync<string[]>("/authorization/assignment-types")).Should().Equal("customer");

        (await _client.PostAsJsonAsync("/authorization/assignments", new { userId = user, assignmentType = "custmer", targetId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.PostAsJsonAsync("/authorization/scoped-grants",
            new { holderType = "Role", holder = "Sales", permission = "orders:read", scope = "assigned:custmer" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.PostAsJsonAsync("/authorization/scoped-grants",
            new { holderType = "Role", holder = "Sales", permission = "orders:read", scope = "assigned:Customer" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ── Company and unit profiles ──

    private async Task<Guid> CreateUnitAsync(params Guid[] parents)
    {
        var id = Guid.NewGuid();
        (await _client.PostAsJsonAsync("/authorization/org/units", new { id, parents })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return id;
    }

    private Task<HttpResponseMessage> ProfileAsync(Guid unit, string code, string kind = "Factory", Guid? manager = null)
        => _client.PutAsJsonAsync($"/authorization/org/units/{unit}/profile", new { code, name = $"Unit {code}", kind, managerUserId = manager });

    private sealed record UnitView(Guid UnitId, string Code, string Name, string Kind, bool IsClosed);

    [Fact]
    public async Task The_company_profile_is_validated_and_round_trips()
    {
        (await _client.GetAsync("/authorization/org/company-profile")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.PutAsJsonAsync("/authorization/org/company-profile", new { legalName = " ", currency = "US", fiscalYearStartMonth = 13 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.PutAsJsonAsync("/authorization/org/company-profile",
            new { legalName = "Acme Garments Ltd", currency = "bdt", country = "bd", fiscalYearStartMonth = 7, taxId = "TIN-1" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var profile = await _client.GetFromJsonAsync<Modulus.Authorization.EntityFrameworkCore.CompanyProfile>("/authorization/org/company-profile");
        profile!.LegalName.Should().Be("Acme Garments Ltd");
        profile.Currency.Should().Be("BDT");
        profile.Country.Should().Be("BD");
        profile.FiscalYearStartMonth.Should().Be(7);
    }

    [Fact]
    public async Task A_unit_profile_needs_an_existing_unit_a_unique_code_and_a_known_manager()
    {
        var factory = await CreateUnitAsync();
        var warehouse = await CreateUnitAsync(factory);

        (await ProfileAsync(Guid.NewGuid(), "X1")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProfileAsync(factory, " ")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProfileAsync(factory, "F-01", manager: Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var manager = _directory.AddUser();
        (await ProfileAsync(factory, "F-01", manager: manager)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ProfileAsync(warehouse, "f-01", "warehouse")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProfileAsync(warehouse, "W-01", "warehouse")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var units = (await _client.GetFromJsonAsync<UnitView[]>("/authorization/org/units"))!;
        units.Select(u => u.Code).Should().Equal("F-01", "W-01");
        units[0].Kind.Should().Be("factory", "kinds are stored lower-case");
    }

    [Fact]
    public async Task A_unit_cannot_close_while_units_below_it_operate_or_reopen_below_a_closed_one()
    {
        var factory = await CreateUnitAsync();
        var line = await CreateUnitAsync(factory);
        await ProfileAsync(factory, "F-01");
        await ProfileAsync(line, "L-01", "team");

        var blocked = await _client.PostAsync($"/authorization/org/units/{factory}/close", null);
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.Content.ReadAsStringAsync()).Should().Contain("L-01");

        (await _client.PostAsync($"/authorization/org/units/{line}/close", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsync($"/authorization/org/units/{factory}/close", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsync($"/authorization/org/units/{line}/reopen", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.PostAsync($"/authorization/org/units/{factory}/reopen", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsync($"/authorization/org/units/{line}/reopen", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsync($"/authorization/org/units/{Guid.NewGuid()}/close", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Access requests and break-glass ──

    private sealed record RequestView(Guid Id, string Kind, Guid RequesterId, string[] Permissions, string Status, DateTimeOffset? AccessEndsAt);

    private async Task<RequestView> AskAsync(Guid user, string permission = "orders:update", int hours = 2)
    {
        using var asker = As("orders:read", user);
        var response = await asker.PostAsJsonAsync("/authorization/access-requests",
            new { permissions = new[] { permission }, reason = "Month-end close", hours });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RequestView>())!;
    }

    [Fact]
    public async Task An_approved_request_becomes_a_temporary_grant_that_cannot_be_decided_twice()
    {
        var user = _directory.AddUser();
        var request = await AskAsync(user);
        using var approver = As("authorization:manage,orders:update", Guid.NewGuid());

        (await approver.GetFromJsonAsync<RequestView[]>("/authorization/access-requests/pending")).Should().ContainSingle(r => r.Id == request.Id);
        (await approver.PostAsJsonAsync($"/authorization/access-requests/{request.Id}/approve", new { note = "ok" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var grants = _app.Services.GetRequiredService<EfPermissionGrantStore>();
        var scoped = (await grants.GetScopedGrantsForHolderAsync(GrantHolderType.User, user.ToString())).Should().ContainSingle().Which.Grant;
        scoped.Permission.Should().Be("orders:update");
        scoped.ValidUntil.Should().NotBeNull().And.Subject.Should().BeAfter(DateTimeOffset.UtcNow);
        using var asker = As("orders:read", user);
        (await asker.GetFromJsonAsync<RequestView[]>("/authorization/access-requests/mine")).Should().ContainSingle().Which.Status.Should().Be("Approved");
        (await approver.PostAsJsonAsync($"/authorization/access-requests/{request.Id}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Nobody_approves_their_own_request_or_grants_what_they_do_not_hold()
    {
        var user = _directory.AddUser();
        var request = await AskAsync(user);

        using var self = As("authorization:manage,orders:update", user);
        (await self.PostAsJsonAsync($"/authorization/access-requests/{request.Id}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var withoutIt = As("authorization:manage", Guid.NewGuid());
        (await withoutIt.PostAsJsonAsync($"/authorization/access-requests/{request.Id}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var ordinary = As("orders:read", Guid.NewGuid());
        (await ordinary.PostAsJsonAsync($"/authorization/access-requests/{request.Id}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _app.Services.GetRequiredService<EfPermissionGrantStore>().GetScopedGrantsForHolderAsync(GrantHolderType.User, user.ToString())).Should().BeEmpty();
    }

    [Fact]
    public async Task A_request_can_be_denied_or_cancelled_and_must_be_well_formed()
    {
        var user = _directory.AddUser();
        var toDeny = await AskAsync(user);
        var toCancel = await AskAsync(user);
        using var approver = As("authorization:manage,orders:update", Guid.NewGuid());
        using var asker = As("orders:read", user);
        using var stranger = As("orders:read", Guid.NewGuid());

        (await approver.PostAsJsonAsync($"/authorization/access-requests/{toDeny.Id}/deny", new { note = "no" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await stranger.DeleteAsync($"/authorization/access-requests/{toCancel.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await asker.DeleteAsync($"/authorization/access-requests/{toCancel.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await asker.DeleteAsync($"/authorization/access-requests/{toCancel.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        foreach (var body in new object[]
        {
            new { permissions = new[] { "orders:update" }, reason = " ", hours = 2 },
            new { permissions = new[] { "orders:*" }, reason = "x", hours = 2 },
            new { permissions = new[] { "orders:nope" }, reason = "x", hours = 2 },
            new { permissions = new[] { "orders:update" }, reason = "x", hours = 0 },
            new { permissions = new[] { "orders:update" }, reason = "x", hours = 24 * 365 },
        })
        {
            (await asker.PostAsJsonAsync("/authorization/access-requests", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Break_glass_gives_profile_access_at_once_and_waits_for_a_review_by_someone_else()
    {
        var user = _directory.AddUser();
        using var holder = As("authorization:break-glass", user);

        (await holder.PostAsJsonAsync("/authorization/access-requests/break-glass", new { profile = "nope", reason = "Payment run is blocked" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await holder.PostAsJsonAsync("/authorization/access-requests/break-glass", new { profile = "emergency", reason = "short" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await holder.PostAsJsonAsync("/authorization/access-requests/break-glass", new { profile = "emergency", reason = "Payment run is blocked", hours = 3 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the profile allows 2 hours");

        var created = await holder.PostAsJsonAsync("/authorization/access-requests/break-glass", new { profile = "emergency", reason = "Payment run is blocked" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var use = (await created.Content.ReadFromJsonAsync<RequestView>())!;
        use.Status.Should().Be("Activated");
        (await _app.Services.GetRequiredService<EfPermissionGrantStore>().GetScopedGrantsForHolderAsync(GrantHolderType.User, user.ToString()))
            .Should().ContainSingle(g => g.Grant.Permission == "orders:update" && g.Grant.ValidUntil != null);

        using var ordinary = As("orders:read", Guid.NewGuid());
        (await ordinary.PostAsJsonAsync("/authorization/access-requests/break-glass", new { profile = "emergency", reason = "Payment run is blocked" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var reviewer = As("authorization:manage", Guid.NewGuid());
        (await reviewer.GetFromJsonAsync<RequestView[]>("/authorization/access-requests/break-glass/unreviewed")).Should().ContainSingle(r => r.Id == use.Id);
        using var self = As("authorization:manage,authorization:break-glass", user);
        (await self.PostAsJsonAsync($"/authorization/access-requests/{use.Id}/review", new { note = "fine" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewer.PostAsJsonAsync($"/authorization/access-requests/{use.Id}/review", new { note = "fine" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await reviewer.PostAsJsonAsync($"/authorization/access-requests/{use.Id}/review", new { })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reviewer.GetFromJsonAsync<RequestView[]>("/authorization/access-requests/break-glass/unreviewed")).Should().BeEmpty();
    }

    // ── Dimension values and assignment by code ──

    [Fact]
    public async Task Dimension_codes_register_once_list_and_reject_bad_input()
    {
        var first = await _client.PostAsJsonAsync("/authorization/dimensions/customer", new { code = "cust-7", label = "Acme Ltd" });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var value = await first.Content.ReadFromJsonAsync<DimensionValue>();

        var again = await (await _client.PostAsJsonAsync("/authorization/dimensions/customer", new { code = " CUST-7 ", label = "ignored" }))
            .Content.ReadFromJsonAsync<DimensionValue>();
        again!.Id.Should().Be(value!.Id, "the same code keeps its id");

        var listed = await _client.GetFromJsonAsync<DimensionValue[]>("/authorization/dimensions/customer");
        listed.Should().ContainSingle().Which.Code.Should().Be("CUST-7");

        var badDimension = await _client.PostAsJsonAsync("/authorization/dimensions/Bad Name!", new { code = "X" });
        badDimension.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badDimension.Content.ReadAsStringAsync()).Should().Contain("dimension");

        var emptyCode = await _client.PostAsJsonAsync("/authorization/dimensions/customer", new { code = "  " });
        emptyCode.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await emptyCode.Content.ReadAsStringAsync()).Should().Contain("code");
    }

    [Fact]
    public async Task A_value_is_placed_under_a_parent_and_a_loop_or_an_unknown_parent_is_refused()
    {
        await _client.PostAsJsonAsync("/authorization/dimensions/region", new { code = "EU" });
        await _client.PostAsJsonAsync("/authorization/dimensions/warehouse", new { code = "WH-01" });

        var placed = await _client.PutAsJsonAsync(
            "/authorization/dimensions/warehouse/WH-01/parent", new { parentDimension = "region", parentCode = "EU" });
        placed.StatusCode.Should().Be(HttpStatusCode.OK);
        var value = await placed.Content.ReadFromJsonAsync<DimensionValue>();
        value!.ParentId.Should().NotBeNull();

        var loop = await _client.PutAsJsonAsync(
            "/authorization/dimensions/region/EU/parent", new { parentDimension = "warehouse", parentCode = "WH-01" });
        loop.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var unknown = await _client.PutAsJsonAsync(
            "/authorization/dimensions/warehouse/WH-01/parent", new { parentDimension = "region", parentCode = "NOPE" });
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Data_quality_findings_are_read_by_the_host_and_only_by_their_own_company()
    {
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var store = _app.Services.GetRequiredService<DataQualityFindingStore>();
        await store.AddAsync(
        [
            new Modulus.Core.Abstractions.DataQuality.DataQualityFinding(companyA, "Shipment", "1", "update", ["OrgUnitId"]),
            new Modulus.Core.Abstractions.DataQuality.DataQualityFinding(companyB, "Shipment", "2", "update", ["OrgUnitId"]),
        ]);

        // The host reads every company, or one company when asked.
        (await _client.GetFromJsonAsync<DataQualityFindingRecord[]>("/authorization/findings")).Should().HaveCount(2);
        (await _client.GetFromJsonAsync<DataQualityFindingRecord[]>($"/authorization/findings?tenantId={companyA}"))
            .Should().ContainSingle().Which.RecordId.Should().Be("1");

        // A company's administrator reads only its own, and cannot name another company.
        _tenant.IsHost = false;
        _tenant.TenantId = companyA;
        (await _client.GetFromJsonAsync<DataQualityFindingRecord[]>("/authorization/findings"))
            .Should().ContainSingle().Which.TenantId.Should().Be(companyA);
        (await _client.GetAsync($"/authorization/findings?tenantId={companyB}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_assignment_by_code_links_the_registered_value_and_refuses_unknown_codes()
    {
        var user = _directory.AddUser();
        await _client.PostAsJsonAsync("/authorization/dimensions/customer", new { code = "CUST-9" });

        (await _client.PostAsJsonAsync("/authorization/assignments/by-code", new { userId = user, assignmentType = "customer", code = "cust-9" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var registered = (await _client.GetFromJsonAsync<DimensionValue[]>("/authorization/dimensions/customer")).Should().ContainSingle().Which;
        (await _client.GetFromJsonAsync<Assignment[]>($"/authorization/assignments/{user}"))
            .Should().ContainSingle().Which.TargetId.Should().Be(registered.Id);

        (await _client.PostAsJsonAsync("/authorization/assignments/by-code", new { userId = user, assignmentType = "customer", code = "NOPE" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync("/authorization/assignments/by-code", new { userId = Guid.NewGuid(), assignmentType = "customer", code = "CUST-9" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.PostAsJsonAsync("/authorization/assignments/by-code", new { userId = user, assignmentType = " ", code = "CUST-9" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
