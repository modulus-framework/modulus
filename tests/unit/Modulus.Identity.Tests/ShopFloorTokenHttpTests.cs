using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Identity.Abstractions;
using Modulus.Identity.Extensions;
using OpenIddict.Abstractions;
using Xunit;

namespace Modulus.Identity.Tests;

/// <summary>A PIN sign-in is limited to the floor roles: nothing may turn its token into one with the person's full access.</summary>
[Trait("Category", "Unit")]
public sealed class ShopFloorTokenHttpTests : OidcHostTestBase
{
    protected override void ConfigureSettings(Dictionary<string, string?> settings)
        => settings["Identity:ShopFloor:Enabled"] = "true";

    protected override void ConfigureServices(IServiceCollection services)
        => services.AddModulusShopFloor<ModulusUser, ModulusRole>(Configuration);

    private async Task<string> PinTokenAsync()
    {
        using (var scope = _app.Services.CreateScope())
        {
            var apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var tablet = (await apps.FindByClientIdAsync(Tablet))!;
            var descriptor = new OpenIddictApplicationDescriptor();
            await apps.PopulateAsync(descriptor, tablet);
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.GrantType + ShopFloorGrant.GrantType);
            await apps.UpdateAsync(tablet, descriptor);
            (await scope.ServiceProvider.GetRequiredService<IShopFloorAccountService>()
                .CreateAsync(s_company, "E1", "482913", roles: ["ShopFloor"])).Succeeded.Should().BeTrue();
        }

        var (status, body) = await TokenAsync(
            ("grant_type", ShopFloorGrant.GrantType), ("client_id", Tablet),
            (ShopFloorGrant.EmployeeCodeParameter, "E1"), (ShopFloorGrant.PinParameter, "482913"),
            (ShopFloorGrant.NewPinParameter, "739158"), ("scope", "openid roles"));
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        Amr(Jwt(body)).Should().Equal("pin");
        return body.GetProperty("access_token").GetString()!;
    }

    [Fact]
    public async Task A_pin_token_cannot_approve_a_device()
    {
        var bearer = await PinTokenAsync();
        using var http = NewClient();
        var started = await http.PostAsync("/connect/device", Form(("client_id", SpaClient), ("scope", "openid offline_access")));
        var device = JsonDocument.Parse(await started.Content.ReadAsStringAsync()).RootElement;
        using var approve = new HttpRequestMessage(HttpMethod.Post, "/connect/verify")
        {
            Content = Form(("user_code", device.GetProperty("user_code").GetString()!), ("decision", "approve")),
        };
        approve.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);

        var response = await http.SendAsync(approve);

        response.IsSuccessStatusCode.Should().BeFalse();
        var (status, _) = await TokenAsync(
            ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("client_id", SpaClient),
            ("device_code", device.GetProperty("device_code").GetString()!));
        status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("POST", "/account/2fa/setup")]
    [InlineData("GET", "/account/sessions")]
    [InlineData("POST", "/account/passkeys/register/options")]
    public async Task A_pin_token_cannot_manage_the_account(string method, string path)
    {
        var bearer = await PinTokenAsync();

        var response = await CallAsync(new HttpMethod(method), path, bearer);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
