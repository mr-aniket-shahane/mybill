using System.Net;
using System.Text;
using MyBill.Blazor.Services;
using Xunit;

namespace MyBill.Tests;

public class ApiSessionTests
{
    [Fact]
    public async Task LoginAndSwitch_SendTokenAndSelectedTenantOnLaterRequests()
    {
        var handler = new FakeHandler();
        var session = new ApiSession(new ClientFactory(handler));
        await session.LoginAsync("admin@example.test", "password");
        await session.SwitchTenantAsync("jec");
        await session.GetAsync<List<string>>("api/items");

        Assert.Equal("Bearer example-token", handler.LastAuthorization);
        Assert.Equal("jec", handler.LastTenant);
        Assert.Equal("jec", session.TenantId);
        session.Logout();
        Assert.False(session.IsSignedIn);
    }

    [Fact]
    public async Task FailedSwitch_DoesNotChangeSelectedTenant()
    {
        var handler = new FakeHandler();
        var session = new ApiSession(new ClientFactory(handler));
        await session.LoginAsync("admin@example.test", "password");
        await session.SwitchTenantAsync("jec");
        handler.FailSwitch = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SwitchTenantAsync("eco"));
        Assert.Equal("jec", session.TenantId);
    }

    [Fact]
    public async Task PartySignInIsReadOnly()
    {
        var handler = new FakeHandler { Role = "Party" };
        var session = new ApiSession(new ClientFactory(handler));
        await session.LoginAsync("party@example.test", "password");
        Assert.False(session.CanWrite);
    }

    private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false) { BaseAddress = new Uri("http://localhost/") };
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public string? LastAuthorization { get; private set; }
        public string? LastTenant { get; private set; }
        public bool FailSwitch { get; set; }
        public string Role { get; set; } = "GlobalAdmin";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastAuthorization = request.Headers.Authorization?.ToString();
            LastTenant = request.Headers.TryGetValues("X-Tenant-Id", out var values) ? values.Single() : null;
            var path = request.RequestUri!.AbsolutePath;
            var response = path switch
            {
                "/api/auth/login" => Json($"{{\"token\":\"example-token\",\"role\":\"{Role}\",\"tenantId\":\"\",\"displayName\":\"Admin\"}}"),
                "/api/tenants/switch" when FailSwitch => new HttpResponseMessage(HttpStatusCode.Forbidden),
                "/api/tenants/switch" => Json("{}"),
                _ => Json("[]")
            };
            return Task.FromResult(response);
        }

        private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
        { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    }
}
