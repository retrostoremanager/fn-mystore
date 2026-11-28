using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Functions;
using MyStore.Functions.Middleware;
using MyStore.Services;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Functions;

public class PermissionFunctionsTests
{
    private readonly Mock<IPermissionService> _permissionServiceMock = new();

    private static FunctionContext MockContextWithJwt(int companyId, string? email)
    {
        var claims = new List<Claim> { new("extension_CompanyId", companyId.ToString()) };
        if (email != null)
            claims.Add(new Claim(ClaimTypes.Email, email));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims));
        var feature = new JwtPrincipalFeature(principal, companyId);

        var featuresMock = new Mock<IInvocationFeatures>();
        featuresMock.Setup(f => f.Get<JwtPrincipalFeature>()).Returns(feature);

        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.Features).Returns(featuresMock.Object);
        return contextMock.Object;
    }

    [Fact]
    public async Task GetMyPermissions_AuthenticatedUser_ReturnsPermissionList()
    {
        var context = MockContextWithJwt(1, "jordan@example.test");
        var req = TestHelpers.CreateHttpRequestData(context);
        _permissionServiceMock.Setup(s => s.GetPermissionsAsync(1, "jordan@example.test", default))
            .ReturnsAsync(new HashSet<string> { "inventory.view", "sales.view" });
        var functions = new PermissionFunctions(_permissionServiceMock.Object, NullLoggerFactory.Instance);

        var response = await functions.GetMyPermissions(req, context);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await TestHelpers.ReadResponseBody(response);
        body.Should().Contain("inventory.view").And.Contain("sales.view");
    }

    [Fact]
    public async Task GetMyPermissions_NoEmailClaim_ReturnsUnauthorized()
    {
        var context = MockContextWithJwt(1, email: null);
        var req = TestHelpers.CreateHttpRequestData(context);
        var functions = new PermissionFunctions(_permissionServiceMock.Object, NullLoggerFactory.Instance);

        var response = await functions.GetMyPermissions(req, context);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetMyPermissions_NoCompanyIdInToken_ReturnsUnauthorized()
    {
        var featuresMock = new Mock<IInvocationFeatures>();
        featuresMock.Setup(f => f.Get<JwtPrincipalFeature>()).Returns((JwtPrincipalFeature?)null);
        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.Features).Returns(featuresMock.Object);
        var context = contextMock.Object;
        var req = TestHelpers.CreateHttpRequestData(context);
        var functions = new PermissionFunctions(_permissionServiceMock.Object, NullLoggerFactory.Instance);

        var response = await functions.GetMyPermissions(req, context);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
