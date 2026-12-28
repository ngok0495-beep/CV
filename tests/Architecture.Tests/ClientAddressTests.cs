using System.Net;
using Bus.Api;
using Microsoft.AspNetCore.Http;
using Xunit;

public sealed class ClientAddressTests
{
    [Fact]
    public void DistinctNginxClientAddressesHaveDistinctPartitions()
    {
        var first = new DefaultHttpContext();
        first.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.5");
        first.Request.Headers["X-Client-IP"] = "192.0.2.10";
        var second = new DefaultHttpContext();
        second.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.5");
        second.Request.Headers["X-Client-IP"] = "192.0.2.11";
        Assert.NotEqual(ClientAddress.FromTrustedProxy(first), ClientAddress.FromTrustedProxy(second));
        second.Request.Headers["X-Client-IP"] = "invalid-header";
        Assert.Equal("172.18.0.5", ClientAddress.FromTrustedProxy(second));
    }
}
