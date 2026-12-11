using System.Text.Json;
using Xunit;

namespace Architecture.Tests;

public sealed class IngressBoundaryTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void GatewayDoesNotRouteInternalResources()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "gateway", "appsettings.json")));
        var routes = config.RootElement.GetProperty("ReverseProxy").GetProperty("Routes");
        foreach (var route in routes.EnumerateObject())
        {
            var path = route.Value.GetProperty("Match").GetProperty("Path").GetString()!;
            foreach (var forbidden in new[] { "/internal", "/metrics", "/swagger", "/grpc", "/{**catch-all}" })
                Assert.DoesNotContain(forbidden, path, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("/", path);
            Assert.True(route.Value.GetProperty("Match").GetProperty("Methods").GetArrayLength() > 0);
        }
    }

    [Fact]
    public void DemoPublishesOnlyLoopbackIngress()
    {
        var compose = File.ReadAllLines(Path.Combine(Root, "compose.demo.yml"));
        var ports = compose.Select(line => line.Trim()).Where(line => line.StartsWith("ports:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "ports: [\"127.0.0.1:8080:8080\"]" }, ports);
    }

    [Fact]
    public void PublicOpenApiOperationsHaveGatewayRoutes()
    {
        using var openApi = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "contracts", "openapi", "public-v1.json")));
        using var gateway = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "gateway", "appsettings.json")));
        var routes = gateway.RootElement.GetProperty("ReverseProxy").GetProperty("Routes")
            .EnumerateObject().Select(route =>
            {
                var match = route.Value.GetProperty("Match");
                return (Path: match.GetProperty("Path").GetString()!.Replace("{id:long}", "{id}"),
                    Methods: match.GetProperty("Methods").EnumerateArray().Select(method => method.GetString()!).ToArray());
            }).ToArray();

        foreach (var path in openApi.RootElement.GetProperty("paths").EnumerateObject())
            foreach (var operation in path.Value.EnumerateObject())
                Assert.Contains(routes, route => route.Path == path.Name && route.Methods.Contains(operation.Name.ToUpperInvariant()));
    }

    [Fact]
    public void BusinessServicesDoNotReferenceEachOther()
    {
        foreach (var service in new[] { "auth", "user", "catalog", "fleet", "driver", "employee", "dispatch", "trip", "booking", "payment", "ticket", "notification", "tracking", "reporting", "audit" })
        {
            var project = Directory.GetFiles(Path.Combine(Root, service), "*.csproj").Single();
            var document = System.Xml.Linq.XDocument.Load(project);
            var references = document.Descendants("ProjectReference")
                .Select(element => (string?)element.Attribute("Include") ?? "");
            Assert.All(references, reference =>
            {
                var normalized = reference.Replace('\\', '/');
                Assert.True(normalized.Contains("shared/Bus.Api", StringComparison.OrdinalIgnoreCase) ||
                    ((service == "catalog" || service == "fleet" || service == "driver" || service == "dispatch" || service == "trip" || service == "booking" || service == "payment" || service == "ticket" || service == "tracking")
                        && normalized.Contains("contracts/BusBooking.Contracts", StringComparison.OrdinalIgnoreCase)),
                    $"Unexpected project dependency: {service} -> {normalized}");
            });
        }
    }

    private static string FindRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "BusBooking.sln")))
            current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}
