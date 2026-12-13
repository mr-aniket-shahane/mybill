using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using MyBill.Domain;

namespace MyBill.Blazor.Services;

public sealed class ApiSession(IHttpClientFactory clients)
{
    private string? token;
    public string Role { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public string TenantId { get; private set; } = "";
    public bool IsSignedIn => token is not null;
    public bool CanWrite => Role is not (Roles.Viewer or Roles.Party);

    public async Task LoginAsync(string email, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/login")
        {
            Content = JsonContent.Create(new { Email = email, Password = password })
        };
        using var response = await clients.CreateClient("MyBillApi").SendAsync(request);
        await EnsureSuccessAsync(response);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>()
            ?? throw new InvalidOperationException("The API returned an empty login response.");
        token = result.Token;
        Role = result.Role;
        DisplayName = result.DisplayName;
        TenantId = result.TenantId;
    }

    public void Logout()
    {
        token = null;
        Role = DisplayName = TenantId = "";
    }

    public async Task SwitchTenantAsync(string tenantId)
    {
        await SendAsync(HttpMethod.Post, "api/tenants/switch", new { TenantId = tenantId });
        TenantId = tenantId;
    }

    public async Task<T> GetAsync<T>(string path)
    {
        using var response = await SendRequestAsync(HttpMethod.Get, path);
        return await response.Content.ReadFromJsonAsync<T>()
            ?? throw new InvalidOperationException("The API returned an empty response.");
    }

    public async Task SendAsync<T>(HttpMethod method, string path, T body)
    {
        using var response = await SendRequestAsync(method, path, JsonContent.Create(body));
    }

    public async Task<TResponse> PostAsync<TResponse>(string path, object body)
    {
        using var response = await SendRequestAsync(HttpMethod.Post, path, JsonContent.Create(body));
        return await response.Content.ReadFromJsonAsync<TResponse>()
            ?? throw new InvalidOperationException("The API returned an empty response.");
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrEmpty(TenantId))
            request.Headers.Add("X-Tenant-Id", TenantId);
        var response = await clients.CreateClient("MyBillApi").SendAsync(request);
        try { await EnsureSuccessAsync(response); return response; }
        catch { response.Dispose(); throw; }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Sign-in failed or your session expired. Please sign in again.",
            HttpStatusCode.Forbidden => "You do not have permission for this action.",
            HttpStatusCode.NotFound => "The requested record was not found.",
            HttpStatusCode.Conflict => "The request conflicts with an existing record.",
            _ => $"The API could not complete the request (HTTP {(int)response.StatusCode})."
        };
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiError>();
            if (!string.IsNullOrWhiteSpace(problem?.Error)) message = problem.Error;
        }
        throw new InvalidOperationException(message);
    }

    private sealed record LoginResult(string Token, string Role, string TenantId, string DisplayName);
    private sealed record ApiError(string? Error);
}
