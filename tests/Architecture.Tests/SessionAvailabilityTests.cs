using System.Net;
using Bus.Api;
using Microsoft.AspNetCore.Http;
using Xunit;

public sealed class SessionAvailabilityTests
{
    [Fact]
    public async Task AuthOutageIsDistinctFromRevokedSession()
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = "Bearer synthetic-token";
        var unavailable = new FakeFactory(HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<SessionServiceUnavailableException>(
            () => ServiceSessionValidation.IsActiveAsync(request, unavailable));

        var revoked = new FakeFactory(HttpStatusCode.Unauthorized);
        Assert.False(await ServiceSessionValidation.IsActiveAsync(request, revoked));
    }

    private sealed class FakeFactory(HttpStatusCode status) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new FakeHandler(status))
        { BaseAddress = new Uri("http://localhost") };
    }

    private sealed class FakeHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}
