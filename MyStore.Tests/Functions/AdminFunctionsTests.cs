using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Functions;
using MyStore.Models;
using MyStore.Services;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Functions;

public class AdminFunctionsTests
{
    private readonly Mock<IAdminService> _adminServiceMock = new();

    private static IConfiguration ConfigWithAdminKey(string key = "test-admin-key") =>
        new ConfigurationBuilder().AddInMemoryCollection(
            new[] { new KeyValuePair<string, string?>("AdminApiKey", key) }).Build();

    private AdminFunctions NewFunctions(IConfiguration? config = null) =>
        new(_adminServiceMock.Object, config ?? ConfigWithAdminKey(), NullLogger<AdminFunctions>.Instance);

    private static CreateTestCompanyRequest ValidRequest() => new()
    {
        Email = "test@example.test",
        CompanyName = "Test Co",
        Password = "Password123!",
        GrantLotScannerAddOn = true,
    };

    [Fact]
    public async Task CreateTestCompany_CorrectAdminKey_ReturnsSuccess()
    {
        _adminServiceMock.Setup(s => s.CreateTestCompanyAsync(It.IsAny<CreateTestCompanyRequest>()))
            .ReturnsAsync(new CreateTestCompanyResponse { CompanyId = 1, Email = "test@example.test", CompanyName = "Test Co", Status = "Active" });
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string> { ["X-Admin-Key"] = "test-admin-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await TestHelpers.ReadResponseBody(response);
        body.Should().Contain("Test Co");
    }

    [Fact]
    public async Task CreateTestCompany_MissingAdminKeyHeader_ReturnsUnauthorized()
    {
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string>());

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _adminServiceMock.Verify(s => s.CreateTestCompanyAsync(It.IsAny<CreateTestCompanyRequest>()), Times.Never);
    }

    [Fact]
    public async Task CreateTestCompany_WrongAdminKey_ReturnsUnauthorized()
    {
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string> { ["X-Admin-Key"] = "wrong-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateTestCompany_AdminApiKeyNotConfigured_ReturnsUnauthorizedEvenWithAnyHeader()
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string> { ["X-Admin-Key"] = "anything" });

        var response = await NewFunctions(emptyConfig).CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateTestCompany_InvalidJsonBody_ReturnsInternalServerError()
    {
        // JsonSerializer.Deserialize throws JsonException on malformed JSON (distinct from a
        // well-formed-but-empty body, which deserializes to null and hits the explicit
        // "Invalid request body" 400 below) -- that's caught only by the generic handler.
        var req = TestHelpers.CreateHttpRequestDataWithRawBody(
            "not valid json",
            new Dictionary<string, string> { ["X-Admin-Key"] = "test-admin-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task CreateTestCompany_EmptyBody_ReturnsBadRequest()
    {
        var req = TestHelpers.CreateHttpRequestDataWithRawBody(
            "null",
            new Dictionary<string, string> { ["X-Admin-Key"] = "test-admin-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateTestCompany_ServiceThrowsArgumentException_ReturnsBadRequest()
    {
        _adminServiceMock.Setup(s => s.CreateTestCompanyAsync(It.IsAny<CreateTestCompanyRequest>()))
            .ThrowsAsync(new ArgumentException("Email already in use"));
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string> { ["X-Admin-Key"] = "test-admin-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await TestHelpers.ReadResponseBody(response);
        body.Should().Contain("Email already in use");
    }

    [Fact]
    public async Task CreateTestCompany_ServiceThrowsGenericException_ReturnsInternalServerErrorWithGenericMessage()
    {
        _adminServiceMock.Setup(s => s.CreateTestCompanyAsync(It.IsAny<CreateTestCompanyRequest>()))
            .ThrowsAsync(new InvalidOperationException("duplicate key value violates unique constraint"));
        var req = TestHelpers.CreateHttpRequestData(null, ValidRequest(), new Dictionary<string, string> { ["X-Admin-Key"] = "test-admin-key" });

        var response = await NewFunctions().CreateTestCompany(req);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await TestHelpers.ReadResponseBody(response);
        body.Should().NotContain("duplicate key").And.Contain("An error occurred");
    }
}
