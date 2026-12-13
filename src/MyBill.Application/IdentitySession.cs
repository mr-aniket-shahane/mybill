using System.Security.Claims;
using MyBill.Domain;

namespace MyBill.Application;

public static class IdentitySession
{
    public static bool Matches(ClaimsPrincipal principal, AppUser? user)
    {
        var stamp = principal.FindFirst("security_stamp")?.Value;
        return user is { IsActive: true } &&
            principal.FindFirst("user_id")?.Value == user.Id &&
            stamp is not null && stamp == user.SecurityStamp &&
            principal.FindFirst(ClaimTypes.Role)?.Value == user.Role &&
            principal.FindFirst("tenant_id")?.Value == user.TenantId &&
            Roles.All.Contains(user.Role);
    }
}
