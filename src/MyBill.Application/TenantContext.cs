namespace MyBill.Application;
public interface ITenantContext { string? TenantId {get;} bool IsGlobalAdmin {get;} string UserName {get;} }
public sealed class TenantContext(string? tenantId,bool global,string user) : ITenantContext { public string? TenantId {get;}=tenantId; public bool IsGlobalAdmin {get;}=global; public string UserName {get;}=user; public string RequireTenant() => !string.IsNullOrWhiteSpace(TenantId)?TenantId:throw new UnauthorizedAccessException("Tenant context is missing."); }
public sealed record LoginRequest(string Email,string Password);
public sealed record LoginResponse(string Token,string Role,string TenantId,string DisplayName);
public sealed record TenantSwitchRequest(string TenantId);
public sealed record PostDocumentRequest(string? Notes=null);
public sealed record AllocateNumberRequest(string DocumentCode);
