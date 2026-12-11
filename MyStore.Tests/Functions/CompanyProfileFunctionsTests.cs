using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Azure.Storage.Blobs;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Moq;
using MyStore.Functions;
using MyStore.Functions.Attributes;
using MyStore.Functions.Services;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Functions;

public class CompanyProfileFunctionsTests
{
    private readonly Mock<ICompanyRepository> _companyRepoMock;
    private readonly Mock<ILocationRepository> _locationRepoMock;
    private readonly Mock<IInventoryRepository> _inventoryRepoMock;
    private readonly FakeLogoStorageService _fakeLogoStorage;
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly Mock<ILogger> _loggerMock;
    private readonly CompanyProfileFunctions _functions;

    private const int TestCompanyId = 42;

    public CompanyProfileFunctionsTests()
    {
        _companyRepoMock = new Mock<ICompanyRepository>();
        _locationRepoMock = new Mock<ILocationRepository>();
        _inventoryRepoMock = new Mock<IInventoryRepository>();
        _fakeLogoStorage = new FakeLogoStorageService();
        _loggerMock = new Mock<ILogger>();
        _loggerFactoryMock = new Mock<ILoggerFactory>();

        _loggerFactoryMock
            .Setup(f => f.CreateLogger(It.IsAny<string>()))
            .Returns(_loggerMock.Object);

        _functions = new CompanyProfileFunctions(
            _companyRepoMock.Object,
            _locationRepoMock.Object,
            _inventoryRepoMock.Object,
            _fakeLogoStorage,
            _loggerFactoryMock.Object);
    }

    private static FunctionContext CreateAuthenticatedContext() =>
        TestHelpers.CreateMockFunctionContextWithJwt(TestCompanyId);

    private static IReadOnlyDictionary<string, string> CompanyIdHeaders() =>
        new Dictionary<string, string> { ["X-Company-Id"] = TestCompanyId.ToString() };

    private static CompanyProfile CreateTestProfile(int companyId = TestCompanyId) => new()
    {
        Id = companyId,
        CompanyName = "Test Store",
        CompanyAddress = "123 Main St",
        CompanyCity = "Springfield",
        CompanyState = "IL",
        CompanyZipCode = "62701",
        CompanyPhone = "555-1234",
        Locale = "en-US",
        LogoUrl = "https://example.com/logo.png"
    };

    #region GetProfile Tests

    [Fact]
    public async Task GetProfile_AuthenticatedCompany_Returns200WithProfile()
    {
        var profile = CreateTestProfile();
        var locations = new List<Location>
        {
            new() { Id = 1, CompanyId = TestCompanyId, Name = "Main Location" }
        };

        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(profile);
        _locationRepoMock
            .Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(locations);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfileResponse>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.Data.Should().NotBeNull();
        deserialized.Data!.Profile.CompanyName.Should().Be("Test Store");
        deserialized.Data.Locations.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetProfile_IncludesCompanyCountryInResponse()
    {
        var profile = CreateTestProfile();
        profile.CompanyCountry = "Canada";

        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(profile);
        _locationRepoMock
            .Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location>());

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfileResponse>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Data!.Profile.CompanyCountry.Should().Be("Canada",
            because: "GET /company/profile must include companyCountry so the frontend Company Profile page can display the saved value (issue #375)");
        body.Should().Contain("\"companyCountry\":\"Canada\"",
            because: "the JSON response key must be camelCase 'companyCountry' to match what CompanyProfilePage.jsx expects");
    }

    [Fact]
    public async Task GetProfile_MissingCompanyId_Returns401Unauthorized()
    {
        var context = new Mock<FunctionContext>();
        var req = TestHelpers.CreateHttpRequestData(context.Object);

        var result = await _functions.GetProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
    }

    [Fact]
    public async Task GetProfile_ProfileNotFound_Returns404NotFound()
    {
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync((CompanyProfile?)null);
        _locationRepoMock
            .Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location>());

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task GetProfile_ServiceException_Returns500()
    {
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ThrowsAsync(new Exception("DB error"));

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task GetProfile_ResponseHasCorrectContentType()
    {
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(CreateTestProfile());
        _locationRepoMock
            .Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location>());

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetProfile(req);

        result.Headers.Should().ContainKey("Content-Type");
        result.Headers.GetValues("Content-Type").Should().Contain("application/json; charset=utf-8");
    }

    #endregion

    #region UpdateProfile Tests

    [Fact]
    public async Task UpdateProfile_ValidRequest_Returns200WithUpdatedProfile()
    {
        var updateRequest = new CompanyProfileUpdateRequest
        {
            CompanyName = "Updated Store",
            CompanyCity = "Chicago"
        };

        var updatedProfile = CreateTestProfile();
        updatedProfile.CompanyName = "Updated Store";
        updatedProfile.CompanyCity = "Chicago";

        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(updatedProfile);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.Data.Should().NotBeNull();
        deserialized.Data!.CompanyName.Should().Be("Updated Store");
    }

    [Fact]
    public async Task UpdateProfile_EmptyBody_Returns400BadRequest()
    {
        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestDataWithRawBody(string.Empty, CompanyIdHeaders(), context: context);

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("Invalid request body");
    }

    [Fact]
    public async Task UpdateProfile_NullDeserializedBody_Returns400BadRequest()
    {
        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestDataWithRawBody("null", CompanyIdHeaders(), context: context);

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdateProfile_MissingCompanyId_Returns401Unauthorized()
    {
        var context = new Mock<FunctionContext>();
        var req = TestHelpers.CreateHttpRequestData(context.Object, new CompanyProfileUpdateRequest { CompanyName = "X" }, null);

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UpdateProfile_MalformedJson_Returns500()
    {
        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestDataWithRawBody("{ not valid json", CompanyIdHeaders(), context: context);

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError,
            because: "malformed JSON throws a JsonException that should surface as a server error and not crash the function");
    }

    [Fact]
    public async Task UpdateProfile_ServiceException_Returns500()
    {
        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .ThrowsAsync(new Exception("DB error"));

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, new CompanyProfileUpdateRequest { CompanyName = "X" }, CompanyIdHeaders());

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task UpdateProfile_CompanyAddress2_IsPersisted()
    {
        var updateRequest = new CompanyProfileUpdateRequest
        {
            CompanyName = "Test Store",
            CompanyAddress = "123 Main St",
            CompanyAddress2 = "Suite 400",
            CompanyCity = "Springfield"
        };

        CompanyProfileUpdateRequest? capturedRequest = null;
        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .Callback<int, CompanyProfileUpdateRequest>((_, r) => capturedRequest = r)
            .Returns(Task.CompletedTask);

        var updatedProfile = CreateTestProfile();
        updatedProfile.CompanyAddress2 = "Suite 400";
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(updatedProfile);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedRequest.Should().NotBeNull();
        capturedRequest!.CompanyAddress2.Should().Be("Suite 400", because: "the secondary address line must be passed through to the repository for persistence");

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        deserialized!.Data!.CompanyAddress2.Should().Be("Suite 400");

        _companyRepoMock.Verify(
            r => r.UpdateProfileAsync(TestCompanyId, It.Is<CompanyProfileUpdateRequest>(req => req.CompanyAddress2 == "Suite 400")),
            Times.Once);
    }

    [Fact]
    public async Task UpdateProfile_CompanyCountry_IsPersisted()
    {
        var updateRequest = new CompanyProfileUpdateRequest
        {
            CompanyName = "Test Store",
            CompanyCountry = "USA"
        };

        CompanyProfileUpdateRequest? capturedRequest = null;
        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .Callback<int, CompanyProfileUpdateRequest>((_, r) => capturedRequest = r)
            .Returns(Task.CompletedTask);

        var updatedProfile = CreateTestProfile();
        updatedProfile.CompanyCountry = "USA";
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(updatedProfile);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedRequest.Should().NotBeNull();
        capturedRequest!.CompanyCountry.Should().Be("USA", because: "the country must be passed through to the repository for persistence");

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        deserialized!.Data!.CompanyCountry.Should().Be("USA");

        _companyRepoMock.Verify(
            r => r.UpdateProfileAsync(TestCompanyId, It.Is<CompanyProfileUpdateRequest>(req => req.CompanyCountry == "USA")),
            Times.Once);
    }

    #endregion

    #region GetTaxSettings Tests

    [Fact]
    public async Task GetTaxSettings_AuthenticatedCompany_Returns200WithTaxSettings()
    {
        var taxSettings = new TaxSettingsResponse
        {
            TaxEnabled = true,
            TaxRate = 0.0875m,
            TaxLabel = "Sales Tax"
        };

        _companyRepoMock
            .Setup(r => r.GetTaxSettingsAsync(TestCompanyId))
            .ReturnsAsync(taxSettings);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<TaxSettingsResponse>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.Data.Should().NotBeNull();
        deserialized.Data!.TaxEnabled.Should().BeTrue();
        deserialized.Data.TaxRate.Should().Be(0.0875m);
        deserialized.Data.TaxLabel.Should().Be("Sales Tax");
    }

    [Fact]
    public async Task GetTaxSettings_MissingCompanyId_Returns401Unauthorized()
    {
        var context = new Mock<FunctionContext>();
        var req = TestHelpers.CreateHttpRequestData(context.Object);

        var result = await _functions.GetTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetTaxSettings_CompanyNotFound_Returns404NotFound()
    {
        _companyRepoMock
            .Setup(r => r.GetTaxSettingsAsync(TestCompanyId))
            .ReturnsAsync((TaxSettingsResponse?)null);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetTaxSettings_ServiceException_Returns500()
    {
        _companyRepoMock
            .Setup(r => r.GetTaxSettingsAsync(TestCompanyId))
            .ThrowsAsync(new Exception("DB error"));

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, null, CompanyIdHeaders());

        var result = await _functions.GetTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region UpdateTaxSettings Tests

    [Fact]
    public async Task UpdateTaxSettings_ValidRequest_Returns200WithUpdatedSettings()
    {
        var updateRequest = new TaxSettingsRequest
        {
            TaxEnabled = true,
            TaxRate = 0.07m,
            TaxLabel = "GST"
        };

        var updatedSettings = new TaxSettingsResponse
        {
            TaxEnabled = true,
            TaxRate = 0.07m,
            TaxLabel = "GST"
        };

        _companyRepoMock
            .Setup(r => r.UpdateTaxSettingsAsync(TestCompanyId, It.IsAny<TaxSettingsRequest>()))
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetTaxSettingsAsync(TestCompanyId))
            .ReturnsAsync(updatedSettings);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<TaxSettingsResponse>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.Data.Should().NotBeNull();
        deserialized.Data!.TaxRate.Should().Be(0.07m);
        deserialized.Data.TaxLabel.Should().Be("GST");
    }

    [Fact]
    public async Task UpdateTaxSettings_NegativeTaxRate_Returns400BadRequest()
    {
        var updateRequest = new TaxSettingsRequest
        {
            TaxEnabled = true,
            TaxRate = -0.05m,
            TaxLabel = "Sales Tax"
        };

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<TaxSettingsResponse>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("taxRate");
    }

    [Fact]
    public async Task UpdateTaxSettings_TaxRateEqualToOne_Returns400BadRequest()
    {
        var updateRequest = new TaxSettingsRequest
        {
            TaxEnabled = true,
            TaxRate = 1.0m,
            TaxLabel = "Sales Tax"
        };

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdateTaxSettings_MissingCompanyId_Returns401Unauthorized()
    {
        var context = new Mock<FunctionContext>();
        var req = TestHelpers.CreateHttpRequestData(context.Object, new TaxSettingsRequest { TaxRate = 0.05m }, null);

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UpdateTaxSettings_EmptyBody_Returns400BadRequest()
    {
        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestDataWithRawBody(string.Empty, CompanyIdHeaders(), context: context);

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdateTaxSettings_ServiceException_Returns500()
    {
        var updateRequest = new TaxSettingsRequest
        {
            TaxEnabled = false,
            TaxRate = 0.05m,
            TaxLabel = "Sales Tax"
        };

        _companyRepoMock
            .Setup(r => r.UpdateTaxSettingsAsync(TestCompanyId, It.IsAny<TaxSettingsRequest>()))
            .ThrowsAsync(new Exception("DB error"));

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, CompanyIdHeaders());

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region UploadLogo Tests

    [Fact]
    public async Task UploadLogo_ValidBase64Png_Returns200WithProfile()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-png-content");
        var base64 = Convert.ToBase64String(fileBytes);

        var uploadRequest = new LogoUploadRequest
        {
            File = base64,
            FileName = "logo.png",
            ContentType = "image/png"
        };

        _fakeLogoStorage.UploadResult = "https://blob.example.com/42/logo.png";

        var updatedProfile = CreateTestProfile();
        updatedProfile.LogoUrl = "https://blob.example.com/42/logo.png";

        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(updatedProfile);

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.Data.Should().NotBeNull();
        deserialized.Data!.LogoUrl.Should().Be("https://blob.example.com/42/logo.png");
    }

    [Fact]
    public async Task UploadLogo_EmptyBody_Returns400BadRequest()
    {
        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestDataWithRawBody(string.Empty, CompanyIdHeaders(), context: context);

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("required");
    }

    [Fact]
    public async Task UploadLogo_NoFileProvided_Returns400BadRequest()
    {
        var uploadRequest = new LogoUploadRequest
        {
            File = string.Empty,
            FileName = "logo.png",
            ContentType = "image/png"
        };

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("required");
    }

    [Fact]
    public async Task UploadLogo_MissingFileName_Returns400BadRequest()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-png-content");
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = string.Empty,
            ContentType = "image/png"
        };

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
    }

    [Fact]
    public async Task UploadLogo_InvalidBase64_Returns400BadRequest()
    {
        var uploadRequest = new LogoUploadRequest
        {
            File = "not-valid-base64!!!",
            FileName = "logo.png",
            ContentType = "image/png"
        };

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("Invalid base64");
    }

    [Fact]
    public async Task UploadLogo_UnsupportedMimeType_Returns400BadRequest()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-gif-content");
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = "logo.gif",
            ContentType = "image/gif"
        };

        _fakeLogoStorage.UploadException = new ArgumentException("Invalid content type. Allowed: image/png, image/jpeg, image/svg+xml. Got: image/gif");

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
    }

    [Fact]
    public async Task UploadLogo_MissingCompanyId_Returns401Unauthorized()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-png-content");
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = "logo.png",
            ContentType = "image/png"
        };

        var context = new Mock<FunctionContext>();
        var req = TestHelpers.CreateHttpRequestData(context.Object, uploadRequest, null);

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UploadLogo_ServiceException_Returns500()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-png-content");
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = "logo.png",
            ContentType = "image/png"
        };

        _fakeLogoStorage.UploadException = new Exception("Blob storage unreachable");

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task UploadLogo_ValidUpload_PersistsLogoUrlToRepository()
    {
        var fileBytes = Encoding.UTF8.GetBytes("fake-png-content");
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = "logo.png",
            ContentType = "image/png"
        };

        const string expectedUrl = "https://blob.example.com/42/logo.png";
        _fakeLogoStorage.UploadResult = expectedUrl;

        CompanyProfileUpdateRequest? capturedUpdate = null;
        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>()))
            .Callback<int, CompanyProfileUpdateRequest>((_, r) => capturedUpdate = r)
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(TestCompanyId))
            .ReturnsAsync(CreateTestProfile());

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedUpdate.Should().NotBeNull();
        capturedUpdate!.LogoUrl.Should().Be(expectedUrl,
            because: "the blob URL returned by storage must be persisted to the company's profile so subsequent GETs return it");
    }

    [Fact]
    public async Task UploadLogo_OversizedPayload_Returns400BadRequest()
    {
        var fileBytes = new byte[6 * 1024 * 1024];
        var uploadRequest = new LogoUploadRequest
        {
            File = Convert.ToBase64String(fileBytes),
            FileName = "logo.png",
            ContentType = "image/png"
        };

        _fakeLogoStorage.UploadException = new ArgumentException("File exceeds 5MB limit. Size: 6291456 bytes.");

        var context = CreateAuthenticatedContext();
        var req = TestHelpers.CreateHttpRequestData(context, uploadRequest, CompanyIdHeaders());

        var result = await _functions.UploadLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await TestHelpers.ReadResponseBody(result);
        var deserialized = JsonSerializer.Deserialize<ApiResponse<CompanyProfile>>(
            body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeFalse();
        deserialized.Message.Should().Contain("5MB", because: "oversized payloads must be rejected with a clear size-limit message");
    }

    #endregion

    #region Company Scoping Tests

    [Fact]
    public async Task UpdateProfile_OnlyUpdatesOwnCompany()
    {
        var updateRequest = new CompanyProfileUpdateRequest { CompanyName = "Owned Store" };

        int? capturedCompanyId = null;
        _companyRepoMock
            .Setup(r => r.UpdateProfileAsync(It.IsAny<int>(), It.IsAny<CompanyProfileUpdateRequest>()))
            .Callback<int, CompanyProfileUpdateRequest>((id, _) => capturedCompanyId = id)
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetProfileAsync(It.IsAny<int>()))
            .ReturnsAsync(CreateTestProfile());

        var context = CreateAuthenticatedContext();
        var spoofedHeaders = new Dictionary<string, string>
        {
            ["X-Company-Id"] = "999"
        };
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, spoofedHeaders);

        var result = await _functions.UpdateProfile(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedCompanyId.Should().Be(TestCompanyId,
            because: "the repository must receive the JWT's company ID, never a client-supplied X-Company-Id header (cross-tenant IDOR protection)");

        _companyRepoMock.Verify(
            r => r.UpdateProfileAsync(999, It.IsAny<CompanyProfileUpdateRequest>()),
            Times.Never,
            "the spoofed X-Company-Id header must be ignored");
    }

    [Fact]
    public async Task UpdateTaxSettings_OnlyUpdatesOwnCompany()
    {
        var updateRequest = new TaxSettingsRequest
        {
            TaxEnabled = true,
            TaxRate = 0.05m,
            TaxLabel = "Sales Tax"
        };

        int? capturedCompanyId = null;
        _companyRepoMock
            .Setup(r => r.UpdateTaxSettingsAsync(It.IsAny<int>(), It.IsAny<TaxSettingsRequest>()))
            .Callback<int, TaxSettingsRequest>((id, _) => capturedCompanyId = id)
            .Returns(Task.CompletedTask);
        _companyRepoMock
            .Setup(r => r.GetTaxSettingsAsync(It.IsAny<int>()))
            .ReturnsAsync(new TaxSettingsResponse { TaxEnabled = true, TaxRate = 0.05m, TaxLabel = "Sales Tax" });

        var context = CreateAuthenticatedContext();
        var spoofedHeaders = new Dictionary<string, string>
        {
            ["X-Company-Id"] = "999"
        };
        var req = TestHelpers.CreateHttpRequestData(context, updateRequest, spoofedHeaders);

        var result = await _functions.UpdateTaxSettings(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedCompanyId.Should().Be(TestCompanyId,
            because: "tax settings update must scope to the JWT's company ID, not any client-supplied header");

        _companyRepoMock.Verify(
            r => r.UpdateTaxSettingsAsync(999, It.IsAny<TaxSettingsRequest>()),
            Times.Never);
    }

    #endregion

    #region Permission Attribute Tests

    [Fact]
    public void GetTaxSettings_RequiresCompanyViewPermission()
    {
        var method = typeof(CompanyProfileFunctions).GetMethod(
            nameof(CompanyProfileFunctions.GetTaxSettings),
            BindingFlags.Public | BindingFlags.Instance);

        method.Should().NotBeNull();
        var attributes = method!.GetCustomAttributes<RequirePermissionAttribute>(inherit: false).ToList();
        attributes.Should().Contain(
            a => a.Permission == "company.view",
            because: "GET /company/tax must enforce the company.view permission via RbacMiddleware. A user lacking this permission must receive 403 Forbidden.");
    }

    [Fact]
    public void UpdateTaxSettings_RequiresCompanyEditPermission()
    {
        var method = typeof(CompanyProfileFunctions).GetMethod(
            nameof(CompanyProfileFunctions.UpdateTaxSettings),
            BindingFlags.Public | BindingFlags.Instance);

        method.Should().NotBeNull();
        var attributes = method!.GetCustomAttributes<RequirePermissionAttribute>(inherit: false).ToList();
        attributes.Should().Contain(
            a => a.Permission == "company.edit",
            because: "PUT /company/tax must enforce the company.edit permission via RbacMiddleware. A user lacking this permission must receive 403 Forbidden.");
    }

    #endregion

    #region CreateLocation Tests

    [Fact]
    public async Task CreateLocation_ValidRequest_Returns201Created()
    {
        _companyRepoMock.Setup(r => r.GetByIdAsync(TestCompanyId)).ReturnsAsync(new Company { Id = TestCompanyId, SubscriptionTier = "Premium" });
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId)).ReturnsAsync(new List<Location>());
        _locationRepoMock.Setup(r => r.CreateAsync(It.IsAny<Location>())).ReturnsAsync(7);
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationCreateRequest { Name = "Downtown" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task CreateLocation_CompanyNotFound_Returns404NotFound()
    {
        _companyRepoMock.Setup(r => r.GetByIdAsync(TestCompanyId)).ReturnsAsync((Company?)null);
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationCreateRequest { Name = "Downtown" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateLocation_TierLimitReached_Returns400BadRequest()
    {
        _companyRepoMock.Setup(r => r.GetByIdAsync(TestCompanyId)).ReturnsAsync(new Company { Id = TestCompanyId, SubscriptionTier = "Basic" });
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId)).ReturnsAsync(new List<Location> { new() { Id = 1, CompanyId = TestCompanyId } });
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationCreateRequest { Name = "Downtown" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await TestHelpers.ReadResponseBody(result);
        body.Should().Contain("Basic plan allows 1");
    }

    [Fact]
    public async Task CreateLocation_MissingName_Returns400BadRequest()
    {
        _companyRepoMock.Setup(r => r.GetByIdAsync(TestCompanyId)).ReturnsAsync(new Company { Id = TestCompanyId, SubscriptionTier = "Enterprise" });
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId)).ReturnsAsync(new List<Location>());
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationCreateRequest { Name = "" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateLocation_NoCompanyIdOnRequest_Returns401Unauthorized()
    {
        var req = TestHelpers.CreateHttpRequestData(TestHelpers.CreateMockFunctionContext(), new LocationCreateRequest { Name = "Downtown" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateLocation_RepositoryThrows_Returns500InternalServerError()
    {
        _companyRepoMock.Setup(r => r.GetByIdAsync(TestCompanyId)).ThrowsAsync(new Exception("db down"));
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationCreateRequest { Name = "Downtown" });

        var result = await _functions.CreateLocation(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region UpdateLocation Tests

    [Fact]
    public async Task UpdateLocation_ValidRequest_Returns200OK()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId, Name = "Old" });
        _locationRepoMock.Setup(r => r.UpdateAsync(It.IsAny<Location>())).ReturnsAsync(true);
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationUpdateRequest { Name = "New Name" });

        var result = await _functions.UpdateLocation(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await TestHelpers.ReadResponseBody(result);
        body.Should().Contain("New Name");
    }

    [Fact]
    public async Task UpdateLocation_NotFound_Returns404NotFound()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync((Location?)null);
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationUpdateRequest { Name = "New Name" });

        var result = await _functions.UpdateLocation(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdateLocation_MissingName_Returns400BadRequest()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId, Name = "Old" });
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationUpdateRequest { Name = "" });

        var result = await _functions.UpdateLocation(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdateLocation_RepositoryThrows_Returns500InternalServerError()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ThrowsAsync(new Exception("db down"));
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext(), new LocationUpdateRequest { Name = "New Name" });

        var result = await _functions.UpdateLocation(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region GetLocationDeletionInfo Tests

    [Fact]
    public async Task GetLocationDeletionInfo_HasInventory_ReturnsInfoWithCount()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId, Name = "Main" });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(5);
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location> { new() { Id = 1, CompanyId = TestCompanyId }, new() { Id = 2, CompanyId = TestCompanyId, Name = "Other" } });
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.GetLocationDeletionInfo(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await TestHelpers.ReadResponseBody(result);
        body.Should().Contain("\"hasInventory\":true").And.Contain("\"inventoryCount\":5");
    }

    [Fact]
    public async Task GetLocationDeletionInfo_NotFound_Returns404NotFound()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync((Location?)null);
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.GetLocationDeletionInfo(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetLocationDeletionInfo_RepositoryThrows_Returns500InternalServerError()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ThrowsAsync(new Exception("db down"));
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.GetLocationDeletionInfo(req, 1);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region DeleteLocation Tests

    private static HttpRequestData DeleteLocationRequest(string queryString = "") =>
        TestHelpers.CreateHttpRequestDataWithRawBody("", null, "company/locations/1" + queryString, CreateAuthenticatedContext());

    [Fact]
    public async Task DeleteLocation_NoInventory_Returns200OK()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(0);
        _locationRepoMock.Setup(r => r.DeleteAsync(1, TestCompanyId)).ReturnsAsync(true);

        var result = await _functions.DeleteLocation(DeleteLocationRequest(), 1);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DeleteLocation_NotFound_Returns404NotFound()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync((Location?)null);

        var result = await _functions.DeleteLocation(DeleteLocationRequest(), 1);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteLocation_HasInventoryNoAction_Returns400BadRequest()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(3);

        var result = await _functions.DeleteLocation(DeleteLocationRequest(), 1);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _locationRepoMock.Verify(r => r.DeleteAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task DeleteLocation_HasInventoryDeleteInventoryAction_DeletesInventoryThenLocation()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(3);
        _locationRepoMock.Setup(r => r.DeleteAsync(1, TestCompanyId)).ReturnsAsync(true);

        var result = await _functions.DeleteLocation(DeleteLocationRequest("?action=delete_inventory"), 1);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _inventoryRepoMock.Verify(r => r.DeleteByLocationIdAsync(1, TestCompanyId), Times.Once);
    }

    [Fact]
    public async Task DeleteLocation_HasInventoryReassignToValidTarget_ReassignsThenDeletes()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(3);
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location> { new() { Id = 1, CompanyId = TestCompanyId }, new() { Id = 2, CompanyId = TestCompanyId } });
        _locationRepoMock.Setup(r => r.DeleteAsync(1, TestCompanyId)).ReturnsAsync(true);

        var result = await _functions.DeleteLocation(DeleteLocationRequest("?action=reassign&targetLocationId=2"), 1);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _inventoryRepoMock.Verify(r => r.ReassignToLocationAsync(1, 2, TestCompanyId), Times.Once);
    }

    [Fact]
    public async Task DeleteLocation_HasInventoryReassignToInvalidTarget_Returns400BadRequest()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(3);
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location> { new() { Id = 1, CompanyId = TestCompanyId } });

        var result = await _functions.DeleteLocation(DeleteLocationRequest("?action=reassign&targetLocationId=999"), 1);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _locationRepoMock.Verify(r => r.DeleteAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task DeleteLocation_RepositoryDeleteReturnsFalse_Returns404NotFound()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ReturnsAsync(new Location { Id = 1, CompanyId = TestCompanyId });
        _inventoryRepoMock.Setup(r => r.GetCountByLocationIdAsync(1, TestCompanyId)).ReturnsAsync(0);
        _locationRepoMock.Setup(r => r.DeleteAsync(1, TestCompanyId)).ReturnsAsync(false);

        var result = await _functions.DeleteLocation(DeleteLocationRequest(), 1);

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteLocation_RepositoryThrows_Returns500InternalServerError()
    {
        _locationRepoMock.Setup(r => r.GetByIdAsync(1, TestCompanyId)).ThrowsAsync(new Exception("db down"));

        var result = await _functions.DeleteLocation(DeleteLocationRequest(), 1);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region DeleteLogo Tests

    [Fact]
    public async Task DeleteLogo_Success_Returns200OK()
    {
        _companyRepoMock.Setup(r => r.GetProfileAsync(TestCompanyId)).ReturnsAsync(CreateTestProfile());
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.DeleteLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _fakeLogoStorage.DeleteCalled.Should().BeTrue();
        _companyRepoMock.Verify(r => r.UpdateProfileAsync(TestCompanyId, It.Is<CompanyProfileUpdateRequest>(u => u.LogoUrl == string.Empty)), Times.Once);
    }

    [Fact]
    public async Task DeleteLogo_NoCompanyId_Returns401Unauthorized()
    {
        var req = TestHelpers.CreateHttpRequestData(TestHelpers.CreateMockFunctionContext());

        var result = await _functions.DeleteLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task DeleteLogo_RepositoryThrows_Returns500InternalServerError()
    {
        _companyRepoMock.Setup(r => r.UpdateProfileAsync(TestCompanyId, It.IsAny<CompanyProfileUpdateRequest>())).ThrowsAsync(new Exception("db down"));
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.DeleteLogo(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region GetLocations Tests

    [Fact]
    public async Task GetLocations_Success_Returns200WithLocations()
    {
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId))
            .ReturnsAsync(new List<Location> { new() { Id = 1, CompanyId = TestCompanyId, Name = "Main" } });
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.GetLocations(req);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await TestHelpers.ReadResponseBody(result);
        body.Should().Contain("Main");
    }

    [Fact]
    public async Task GetLocations_NoCompanyId_Returns401Unauthorized()
    {
        var req = TestHelpers.CreateHttpRequestData(TestHelpers.CreateMockFunctionContext());

        var result = await _functions.GetLocations(req);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetLocations_RepositoryThrows_Returns500InternalServerError()
    {
        _locationRepoMock.Setup(r => r.GetByCompanyIdAsync(TestCompanyId)).ThrowsAsync(new Exception("db down"));
        var req = TestHelpers.CreateHttpRequestData(CreateAuthenticatedContext());

        var result = await _functions.GetLocations(req);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion
}

/// <summary>
/// Testable subclass of LogoStorageService that bypasses blob storage.
/// </summary>
internal class FakeLogoStorageService : LogoStorageService
{
    public string UploadResult { get; set; } = "https://fake-blob/logo.png";
    public Exception? UploadException { get; set; }
    public bool DeleteCalled { get; private set; }

    public FakeLogoStorageService() : base(CreateFakeContainerClient())
    {
    }

    private static BlobContainerClient CreateFakeContainerClient()
    {
        return new BlobContainerClient(new Uri("https://fake.blob.core.windows.net/company-logos"), null);
    }

    public override Task<string> UploadAsync(int companyId, byte[] fileBytes, string fileName, string contentType)
    {
        if (UploadException != null)
            throw UploadException;
        return Task.FromResult(UploadResult);
    }

    public override Task DeleteAsync(int companyId)
    {
        DeleteCalled = true;
        return Task.CompletedTask;
    }
}
