using System.Reflection;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Configuration;
using MyStore.Functions.Middleware;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Middleware;

/// <summary>
/// Tests for <see cref="CorsMiddleware"/>'s private helper logic.
///
/// Invoke() calls context.GetHttpRequestDataAsync() unconditionally as its very first
/// statement -- confirmed (see JwtAuthenticationMiddlewareTests) that this throws
/// NullReferenceException outside the real SDK pipeline (it depends on an internal,
/// inaccessible IFunctionBindingsFeature), so there is no path through Invoke() that's
/// reachable in a unit test. These tests cover the pure, FunctionContext-independent helpers
/// instead, via reflection.
/// </summary>
public class CorsMiddlewareTests
{
    private static CorsMiddleware NewMiddleware(string? corsSetting = null)
    {
        var config = corsSetting == null
            ? new ConfigurationBuilder().Build()
            : new ConfigurationBuilder().AddInMemoryCollection(
                new[] { new KeyValuePair<string, string?>("Cors__AllowedOrigins", corsSetting) }).Build();
        return new CorsMiddleware(config);
    }

    private static HashSet<string> GetAllowedOrigins(CorsMiddleware middleware)
    {
        var method = typeof(CorsMiddleware).GetMethod("GetAllowedOrigins", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (HashSet<string>)method.Invoke(middleware, null)!;
    }

    [Fact]
    public void GetAllowedOrigins_NotConfigured_ReturnsEmptySet()
    {
        GetAllowedOrigins(NewMiddleware()).Should().BeEmpty();
    }

    [Fact]
    public void GetAllowedOrigins_CommaSeparatedList_ParsesAndTrims()
    {
        var origins = GetAllowedOrigins(NewMiddleware(" https://app.example.test , https://admin.example.test "));

        origins.Should().BeEquivalentTo(new[] { "https://app.example.test", "https://admin.example.test" });
    }

    [Fact]
    public void GetAllowedOrigins_IsCaseInsensitive()
    {
        var origins = GetAllowedOrigins(NewMiddleware("https://App.Example.Test"));

        origins.Contains("https://app.example.test").Should().BeTrue();
    }

    private static string? GetOrigin(HttpRequestData request)
    {
        var method = typeof(CorsMiddleware).GetMethod("GetOrigin", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string?)method.Invoke(null, new object[] { request });
    }

    [Fact]
    public void GetOrigin_OriginHeaderPresent_ReturnsItsValue()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string> { ["Origin"] = "https://app.example.test" });

        GetOrigin(request).Should().Be("https://app.example.test");
    }

    [Fact]
    public void GetOrigin_NoOriginHeader_ReturnsNull()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string>());

        GetOrigin(request).Should().BeNull();
    }

    private static void AddCorsHeaders(HttpResponseData response, string? origin, HashSet<string> allowedOrigins)
    {
        var method = typeof(CorsMiddleware).GetMethod("AddCorsHeaders", BindingFlags.NonPublic | BindingFlags.Static)!;
        method.Invoke(null, new object?[] { response, origin, allowedOrigins });
    }

    private static HttpResponseData NewResponse()
    {
        var context = TestHelpers.CreateMockFunctionContext();
        var request = TestHelpers.CreateHttpRequestData(context);
        return request.CreateResponse();
    }

    [Fact]
    public void AddCorsHeaders_WildcardAllowed_AddsWildcardHeadersRegardlessOfOrigin()
    {
        var response = NewResponse();

        AddCorsHeaders(response, "https://anything.test", new HashSet<string> { "*" });

        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values).Should().BeTrue();
        values!.First().Should().Be("*");
        response.Headers.TryGetValues("Access-Control-Allow-Credentials", out _).Should().BeFalse();
    }

    [Fact]
    public void AddCorsHeaders_OriginInAllowList_AddsCredentialedHeaders()
    {
        var response = NewResponse();

        AddCorsHeaders(response, "https://app.example.test", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "https://app.example.test" });

        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values).Should().BeTrue();
        values!.First().Should().Be("https://app.example.test");
        response.Headers.TryGetValues("Access-Control-Allow-Credentials", out var creds).Should().BeTrue();
        creds!.First().Should().Be("true");
    }

    [Fact]
    public void AddCorsHeaders_OriginNotInAllowList_AddsNoHeaders()
    {
        var response = NewResponse();

        AddCorsHeaders(response, "https://evil.test", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "https://app.example.test" });

        response.Headers.TryGetValues("Access-Control-Allow-Origin", out _).Should().BeFalse();
    }

    [Fact]
    public void AddCorsHeaders_NullOrigin_AddsNoHeaders()
    {
        var response = NewResponse();

        AddCorsHeaders(response, null, new HashSet<string> { "*" });

        response.Headers.TryGetValues("Access-Control-Allow-Origin", out _).Should().BeFalse();
    }

    [Fact]
    public void AddCorsHeaders_EmptyAllowList_AddsNoHeaders()
    {
        var response = NewResponse();

        AddCorsHeaders(response, "https://app.example.test", new HashSet<string>());

        response.Headers.TryGetValues("Access-Control-Allow-Origin", out _).Should().BeFalse();
    }
}
