using System.Security.Claims;
using MyBill.Application;
using MyBill.Domain;
using Xunit;

namespace MyBill.Tests;

public class IdentitySessionTests
{
    private static ClaimsPrincipal Token(string? stamp = "stamp", string role = Roles.Accountant, string tenant = "company-a", string id = "user-a")
    {
        var claims = new List<Claim>
        {
            new("user_id", id), new(ClaimTypes.Role, role), new("tenant_id", tenant)
        };
        if (stamp is not null) claims.Add(new Claim("security_stamp", stamp));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static AppUser User() => new()
    {
        Id = "user-a", TenantId = "company-a", Role = Roles.Accountant, SecurityStamp = "stamp", IsActive = true
    };

    [Fact]
    public void SessionIsRejectedAfterPasswordResetOrDeactivation()
    {
        var user = User();
        var token = Token();
        Assert.True(IdentitySession.Matches(token, user));
        user.SecurityStamp = "new-stamp";
        Assert.False(IdentitySession.Matches(token, user));
        user.SecurityStamp = "stamp";
        user.IsActive = false;
        Assert.False(IdentitySession.Matches(token, user));
    }

    [Fact]
    public void SessionIsRejectedWhenIdentityRoleOrTenantChanges()
    {
        var user = User();
        Assert.False(IdentitySession.Matches(Token(id: "other"), user));
        Assert.False(IdentitySession.Matches(Token(role: Roles.GlobalAdmin), user));
        Assert.False(IdentitySession.Matches(Token(tenant: "company-b"), user));
        Assert.False(IdentitySession.Matches(Token(stamp: null), user));
        Assert.False(IdentitySession.Matches(Token(), null));
    }

    [Fact]
    public void LegacyAccountRequiresAnExplicitEmptyStampClaim()
    {
        var user = User();
        user.SecurityStamp = "";
        Assert.True(IdentitySession.Matches(Token(stamp: ""), user));
        Assert.False(IdentitySession.Matches(Token(stamp: null), user));
    }
}
