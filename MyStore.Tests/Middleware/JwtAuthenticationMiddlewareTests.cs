using System.Reflection;
using System.Security.Claims;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using FluentAssertions;
using Moq;
using MyStore.Functions.Middleware;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Middleware;

/// <summary>
/// Tests for <see cref="JwtAuthenticationMiddleware"/>.
///
/// The isolated-worker SDK resolves <c>context.GetHttpRequestDataAsync()</c> via an internal
/// (non-public) <c>IFunctionBindingsFeature</c> -- confirmed empirically (CS0122, inaccessible
/// due to protection level) -- so there is no supported way to fake it reaching a real
/// HttpRequestData from outside the SDK's own pipeline. These tests cover what's genuinely
/// testable without that: the AllowAnonymous fast-path through Invoke() (which never calls
/// GetHttpRequestDataAsync), and the pure, FunctionContext-independent private static helpers
/// via reflection -- exactly the logic class behind today's "admin endpoint 401'd because its
/// function name was never added to AnonymousFunctionNames" bug.
/// </summary>
public class JwtAuthenticationMiddlewareTests
{
    private static JwtAuthenticationMiddleware NewMiddleware(IConfiguration? config = null) =>
        new(config ?? new ConfigurationBuilder().Build(), NullLogger<JwtAuthenticationMiddleware>.Instance);

    private static FunctionContext MockContextWithFunctionName(string name)
    {
        var definitionMock = new Mock<FunctionDefinition>();
        definitionMock.Setup(d => d.Name).Returns(name);
        definitionMock.Setup(d => d.EntryPoint).Returns(string.Empty);

        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.FunctionDefinition).Returns(definitionMock.Object);
        return contextMock.Object;
    }

    [MyStore.Functions.Middleware.AllowAnonymous]
    private static class AllowAnonymousClassFixture
    {
        public static void SomeMethod() { }
    }

    private static class AllowAnonymousMethodFixture
    {
        [MyStore.Functions.Middleware.AllowAnonymous]
        public static void SomeMethod() { }

        public static void UnprotectedMethod() { }
    }

    private static FunctionContext MockContextForEntryPoint(string functionName, string entryPoint)
    {
        var definitionMock = new Mock<FunctionDefinition>();
        definitionMock.Setup(d => d.Name).Returns(functionName);
        definitionMock.Setup(d => d.EntryPoint).Returns(entryPoint);
        definitionMock.Setup(d => d.PathToAssembly).Returns(Assembly.GetExecutingAssembly().Location);

        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.FunctionDefinition).Returns(definitionMock.Object);
        return contextMock.Object;
    }

    [Fact]
    public async Task Invoke_MethodLevelAllowAnonymousAttribute_CallsNextWithoutTouchingHttpRequest()
    {
        var middleware = NewMiddleware();
        var context = MockContextForEntryPoint(
            "NotInTheHardcodedList",
            typeof(AllowAnonymousMethodFixture).FullName + ".SomeMethod");
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_ClassLevelAllowAnonymousAttribute_CallsNextWithoutTouchingHttpRequest()
    {
        var middleware = NewMiddleware();
        var context = MockContextForEntryPoint(
            "NotInTheHardcodedList",
            typeof(AllowAnonymousClassFixture).FullName + ".SomeMethod");
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Theory]
    [InlineData("Health")]
    [InlineData("Login")]
    [InlineData("CreateTestCompany")]
    [InlineData("StripeWebhook")]
    public async Task Invoke_KnownAnonymousFunctionName_CallsNextWithoutTouchingHttpRequest(string functionName)
    {
        var middleware = NewMiddleware();
        var context = MockContextWithFunctionName(functionName);
        var nextCalled = false;
        FunctionExecutionDelegate next = _ => { nextCalled = true; return Task.CompletedTask; };

        await middleware.Invoke(context, next);

        nextCalled.Should().BeTrue();
    }

    private static readonly MethodInfo TryGetTokenMethod = typeof(JwtAuthenticationMiddleware)
        .GetMethod("TryGetTokenFromRequest", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static bool TryGetToken(HttpRequestData? request, out string? token)
    {
        var args = new object?[] { request, null };
        var result = (bool)TryGetTokenMethod.Invoke(null, args)!;
        token = (string?)args[1];
        return result;
    }

    [Fact]
    public void TryGetTokenFromRequest_ValidBearerHeader_ReturnsToken()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string> { ["Authorization"] = "Bearer abc123" });

        var found = TryGetToken(request, out var token);

        found.Should().BeTrue();
        token.Should().Be("abc123");
    }

    [Fact]
    public void TryGetTokenFromRequest_CaseInsensitiveBearerPrefix_ReturnsToken()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string> { ["Authorization"] = "bearer abc123" });

        var found = TryGetToken(request, out var token);

        found.Should().BeTrue();
        token.Should().Be("abc123");
    }

    [Fact]
    public void TryGetTokenFromRequest_NoAuthorizationHeader_ReturnsFalse()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string>());

        TryGetToken(request, out var token).Should().BeFalse();
        token.Should().BeNull();
    }

    [Fact]
    public void TryGetTokenFromRequest_NonBearerScheme_ReturnsFalse()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string> { ["Authorization"] = "Basic dXNlcjpwYXNz" });

        TryGetToken(request, out _).Should().BeFalse();
    }

    [Fact]
    public void TryGetTokenFromRequest_BearerWithNoToken_ReturnsFalse()
    {
        var request = TestHelpers.CreateHttpRequestData(null, null, new Dictionary<string, string> { ["Authorization"] = "Bearer " });

        TryGetToken(request, out _).Should().BeFalse();
    }

    private static readonly MethodInfo ExtractCompanyIdMethod = typeof(JwtAuthenticationMiddleware)
        .GetMethod("ExtractCompanyId", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static int? ExtractCompanyId(ClaimsPrincipal principal, string claimName) =>
        (int?)ExtractCompanyIdMethod.Invoke(null, new object[] { principal, claimName });

    [Fact]
    public void ExtractCompanyId_ValidNumericClaim_ReturnsParsedValue()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("extension_CompanyId", "42") }));

        ExtractCompanyId(principal, "extension_CompanyId").Should().Be(42);
    }

    [Fact]
    public void ExtractCompanyId_NonNumericClaim_ReturnsNull()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("extension_CompanyId", "not-a-number") }));

        ExtractCompanyId(principal, "extension_CompanyId").Should().BeNull();
    }

    [Fact]
    public void ExtractCompanyId_MissingClaim_ReturnsNull()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());

        ExtractCompanyId(principal, "extension_CompanyId").Should().BeNull();
    }

    [Fact]
    public void ExtractCompanyId_CaseInsensitiveClaimTypeFallback_StillMatches()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("EXTENSION_COMPANYID", "7") }));

        ExtractCompanyId(principal, "extension_CompanyId").Should().Be(7);
    }

    [Fact]
    public void AnonymousFunctionNames_IncludesAllRouteNamesWithNoJwtRequirement()
    {
        // Regression guard for the exact class of bug found 2026-11-28: a new anonymous
        // admin/auth endpoint added to Functions without also being added here gets 401'd by
        // this middleware before its own auth check ever runs.
        var field = typeof(JwtAuthenticationMiddleware)
            .GetField("AnonymousFunctionNames", BindingFlags.NonPublic | BindingFlags.Static)!;
        var names = (HashSet<string>)field.GetValue(null)!;

        names.Should().BeEquivalentTo(new[]
        {
            "RegisterAccount", "VerifyEmail", "ResendVerification", "Login", "GetCompanyBySlug",
            "ForgotPassword", "ResetPassword", "SetPasswordForInvite", "StripeWebhook", "Health",
            "CreateTestCompany",
        });
    }
}
