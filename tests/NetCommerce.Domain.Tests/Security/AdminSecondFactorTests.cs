using System.Security.Claims;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Security.Authentication;
using NetCommerce.Kernel.Security.Authorization;

namespace NetCommerce.Domain.Tests.Security;

/// <summary>
///     An administrator's password alone must not open the shop: the admin role is granted only
///     when the token says that a one-time code was used.
/// </summary>
public class AdminSecondFactorTests
{
    private static async Task<ClaimsPrincipal> SignInAsync(bool required, string roles, params Claim[] extra)
    {
        var options = new AdminSecondFactorOptions { Required = required, AcceptedMethods = ["otp"] };
        var identity = new ClaimsIdentity("Bearer", "preferred_username", "roles");
        identity.AddClaim(new Claim("realm_access", $$"""{"roles":{{roles}}}"""));
        identity.AddClaims(extra);
        return await new OidcRoleClaimsTransformation(Options.Create(options)).TransformAsync(new ClaimsPrincipal(identity));
    }

    [Fact]
    public async Task PasswordAlone_ShouldNotMakeAnAdministrator()
    {
        var user = await SignInAsync(true, """["admin","customer"]""", new Claim("amr", "pwd"));

        user.IsInRole("admin").ShouldBeFalse();
        user.HasClaim(ClaimTypes.Role, "admin").ShouldBeFalse();
        user.IsInRole("customer").ShouldBeTrue();
        user.HasClaim(c => c.Type == OidcRoleClaimsTransformation.SecondFactorMissingClaim).ShouldBeTrue();
    }

    [Fact]
    public async Task OneTimeCode_ShouldMakeAnAdministrator()
    {
        var user = await SignInAsync(true, """["admin"]""", new Claim("amr", "pwd"), new Claim("amr", "otp"));

        user.IsInRole("admin").ShouldBeTrue();
        user.HasClaim(c => c.Type == OidcRoleClaimsTransformation.SecondFactorMissingClaim).ShouldBeFalse();
    }

    [Fact]
    public async Task RoleSentAsAFlatClaim_ShouldBeWithheldToo()
    {
        var user = await SignInAsync(true, "[]", new Claim("roles", "Admin"));

        user.IsInRole("Admin").ShouldBeFalse();
    }

    [Fact]
    public async Task Customers_ShouldNotNeedACode()
    {
        var user = await SignInAsync(true, """["customer"]""");

        user.IsInRole("customer").ShouldBeTrue();
        user.HasClaim(c => c.Type == OidcRoleClaimsTransformation.SecondFactorMissingClaim).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Production", null, true, false)]
    [InlineData("Production", false, false, true)]
    [InlineData("Staging", false, false, true)]
    [InlineData("Development", null, false, false)]
    [InlineData("Development", true, true, false)]
    public void Options_ShouldBeOnByDefault_AndFixedInProduction(string environment, bool? configured, bool required, bool refused)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var setup = new AdminSecondFactorOptionsSetup(host);
        var options = new AdminSecondFactorOptions { Required = configured };

        setup.PostConfigure(null, options);

        options.Required.ShouldBe(required);
        options.AcceptedMethods.ShouldBe(["otp"]);
        setup.Validate(null, options).Failed.ShouldBe(refused);
    }
}
