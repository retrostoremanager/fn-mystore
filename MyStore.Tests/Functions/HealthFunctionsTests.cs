using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MyStore.Functions;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Functions;

[Collection("ConnectionStringEnv")]
public class HealthFunctionsTests
{
    private static HealthFunctions NewFunctions(IConfiguration? config = null) =>
        new(NullLoggerFactory.Instance, config ?? new ConfigurationBuilder().Build());

    [Fact]
    public async Task Health_NoConnectionStringConfigured_ReturnsDegraded()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);
        var req = TestHelpers.CreateHttpRequestData();

        var response = await NewFunctions().Health(req);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await TestHelpers.ReadResponseBody(response);
        body.Should().Contain("degraded").And.Contain("connection string not configured");
    }

    [Fact]
    public async Task Health_UnreachableHost_ReturnsUnhealthyWithHostDetail()
    {
        try
        {
            Environment.SetEnvironmentVariable(
                "ConnectionStrings__DefaultConnection",
                "Host=invalid-host-that-does-not-resolve.test;Port=5432;Database=x;Username=x;Password=x;Timeout=2");
            var req = TestHelpers.CreateHttpRequestData();

            var response = await NewFunctions().Health(req);

            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var body = await TestHelpers.ReadResponseBody(response);
            body.Should().Contain("unhealthy").And.Contain("connection failed");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);
        }
    }
}
