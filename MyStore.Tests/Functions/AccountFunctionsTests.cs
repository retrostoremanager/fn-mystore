using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Moq;
using MyStore.Functions;
using MyStore.Models;
using MyStore.Services;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Functions;

public class AccountFunctionsTests
{
    private readonly Mock<ICompanyService> _serviceMock;
    private readonly Mock<IUserService> _userServiceMock;
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly Mock<ILogger<AccountFunctions>> _loggerMock;
    private readonly AccountFunctions _functions;

    public AccountFunctionsTests()
    {
        _serviceMock = new Mock<ICompanyService>();
        _userServiceMock = new Mock<IUserService>();
        _loggerMock = new Mock<ILogger<AccountFunctions>>();
        _loggerFactoryMock = new Mock<ILoggerFactory>();
        
        _loggerFactoryMock
            .Setup(f => f.CreateLogger(It.IsAny<string>()))
            .Returns(_loggerMock.Object);
        
        _functions = new AccountFunctions(_serviceMock.Object, _userServiceMock.Object, _loggerFactoryMock.Object);
    }

    /// <summary>
    /// Helper method to create a valid RegisterAccountRequest for testing.
    /// </summary>
    private static RegisterAccountRequest CreateValidRequest(string? email = null, string? password = null, string? companyName = null, string? subscriptionTier = null)
    {
        return new RegisterAccountRequest
        {
            Email = email ?? "test@example.com",
            Password = password ?? "ValidPass123",
            CompanyName = companyName ?? "Test Company",
            SubscriptionTier = subscriptionTier ?? "Trial"
        };
    }

    [Fact]
    public async Task RegisterAccount_ValidRequest_Returns201Created()
    {
        // Arrange
        var request = CreateValidRequest();

        var response = new RegisterAccountResponse
        {
            Id = 1,
            Email = "test@example.com",
            Status = "Pending",
            TrialStartDate = DateTime.UtcNow,
            TrialEndDate = DateTime.UtcNow.AddDays(30),
            SubscriptionTier = "Trial"
        };

        var apiResponse = ApiResponse<RegisterAccountResponse>.SuccessResponse(response, "Account registered successfully");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Created);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<RegisterAccountResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeTrue();
        deserializedResponse.Data.Should().NotBeNull();
        deserializedResponse.Data!.Id.Should().Be(1);
        deserializedResponse.Data.Status.Should().Be("Pending");
    }

    [Fact]
    public async Task RegisterAccount_DuplicateEmail_Returns409Conflict()
    {
        // Arrange
        var request = CreateValidRequest(email: "existing@example.com");

        var apiResponse = ApiResponse<RegisterAccountResponse>.ErrorResponse(
            "An account with this email already exists");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<RegisterAccountResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("already exists", because: "Duplicate email should return 409");
    }

    [Fact]
    public async Task RegisterAccount_InvalidRequestBody_Returns400BadRequest()
    {
        // Arrange
        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, "invalid json");

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<RegisterAccountResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("Invalid request body", because: "Invalid JSON should return error");
    }

    [Fact]
    public async Task RegisterAccount_ServiceValidationError_Returns400BadRequest()
    {
        // Arrange
        var request = CreateValidRequest(email: "invalid-email");

        var apiResponse = ApiResponse<RegisterAccountResponse>.ErrorResponse("Invalid email format");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<RegisterAccountResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("Invalid email format", because: "Invalid email should return error");
    }

    [Fact]
    public async Task RegisterAccount_ServiceException_Returns500InternalServerError()
    {
        // Arrange
        var request = CreateValidRequest();

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ThrowsAsync(new Exception("Database connection failed"));

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<RegisterAccountResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("error occurred", because: "Exception should return error message");
    }

    [Fact]
    public async Task RegisterAccount_ResponseHasCorrectContentType()
    {
        // Arrange
        var request = CreateValidRequest();

        var response = new RegisterAccountResponse
        {
            Id = 1,
            Email = "test@example.com",
            Status = "Pending",
            TrialStartDate = DateTime.UtcNow,
            TrialEndDate = DateTime.UtcNow.AddDays(30),
            SubscriptionTier = "Trial"
        };

        var apiResponse = ApiResponse<RegisterAccountResponse>.SuccessResponse(response, "Account registered successfully");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        result.Headers.Should().ContainKey("Content-Type");
        result.Headers.GetValues("Content-Type").Should().Contain("application/json; charset=utf-8");
    }

    [Fact]
    public async Task RegisterAccount_ResponseUsesCamelCase()
    {
        // Arrange
        var request = CreateValidRequest();

        var response = new RegisterAccountResponse
        {
            Id = 1,
            Email = "test@example.com",
            Status = "Pending",
            TrialStartDate = DateTime.UtcNow,
            TrialEndDate = DateTime.UtcNow.AddDays(30),
            SubscriptionTier = "Trial"
        };

        var apiResponse = ApiResponse<RegisterAccountResponse>.SuccessResponse(response, "Account registered successfully");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.RegisterAccount(httpRequestData);

        // Assert
        var responseBody = await TestHelpers.ReadResponseBody(result);
        responseBody.Should().Contain("success"); // camelCase property
        responseBody.Should().Contain("data"); // camelCase property
        responseBody.Should().NotContain("Success"); // Not PascalCase
        responseBody.Should().NotContain("Data"); // Not PascalCase
    }

    [Fact]
    public async Task RegisterAccount_LogsInformation()
    {
        // Arrange
        var request = CreateValidRequest();

        var response = new RegisterAccountResponse
        {
            Id = 1,
            Email = "test@example.com",
            Status = "Pending",
            TrialStartDate = DateTime.UtcNow,
            TrialEndDate = DateTime.UtcNow.AddDays(30),
            SubscriptionTier = "Trial"
        };

        var apiResponse = ApiResponse<RegisterAccountResponse>.SuccessResponse(response, "Account registered successfully");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        await _functions.RegisterAccount(httpRequestData);

        // Assert
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Registering new account")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task RegisterAccount_ServiceException_LogsError()
    {
        // Arrange
        var request = CreateValidRequest();

        var exception = new Exception("Database connection failed");

        _serviceMock
            .Setup(s => s.RegisterAccountAsync(It.IsAny<RegisterAccountRequest>()))
            .ThrowsAsync(exception);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        await _functions.RegisterAccount(httpRequestData);

        // Assert
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error registering account")),
                It.Is<Exception>(e => e == exception),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #region ResendVerification Tests

    [Fact]
    public async Task ResendVerification_ValidRequest_Returns200OK()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        var response = new ResendVerificationEmailResponse
        {
            Success = true,
            Message = "A new verification email has been sent. Please check your inbox.",
            Email = "test@example.com"
        };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.SuccessResponse(response, "Verification email sent successfully.");

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeTrue();
        deserializedResponse.Data.Should().NotBeNull();
        deserializedResponse.Data!.Email.Should().Be("test@example.com");
    }

    [Fact]
    public async Task ResendVerification_RateLimitExceeded_Returns429TooManyRequests()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "ratelimited@example.com" };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.ErrorResponse(
            "Too many resend requests. Please wait 30 minute(s) before requesting another verification email.",
            new List<string> { "Rate limit exceeded. Maximum 3 requests per hour allowed." }
        );

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().ContainEquivalentOf("Too many");
    }

    [Fact]
    public async Task ResendVerification_AlreadyVerified_Returns400BadRequest()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "verified@example.com" };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.ErrorResponse(
            "This account is already verified. You can log in now.",
            new List<string> { "Account already verified" }
        );

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().ContainEquivalentOf("already verified");
    }

    [Fact]
    public async Task ResendVerification_InvalidRequestBody_Returns400BadRequest()
    {
        // Arrange
        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, "invalid json");

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("Invalid request body", because: "Invalid JSON should return error");
    }

    [Fact]
    public async Task ResendVerification_NullRequestBody_Returns400BadRequest()
    {
        // Arrange
        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, (object?)null);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("Invalid request body", because: "Null body should return error");
    }

    [Fact]
    public async Task ResendVerification_ServiceException_Returns500InternalServerError()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ThrowsAsync(new Exception("Database connection failed"));

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        
        var responseBody = await TestHelpers.ReadResponseBody(result);
        var deserializedResponse = JsonSerializer.Deserialize<ApiResponse<ResendVerificationEmailResponse>>(
            responseBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        deserializedResponse.Should().NotBeNull();
        deserializedResponse!.Success.Should().BeFalse();
        deserializedResponse.Message.Should().Contain("unexpected error", because: "Exception should return error message");
    }

    [Fact]
    public async Task ResendVerification_ResponseHasCorrectContentType()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        var response = new ResendVerificationEmailResponse
        {
            Success = true,
            Message = "A new verification email has been sent.",
            Email = "test@example.com"
        };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.SuccessResponse(response, "Verification email sent successfully.");

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        result.Headers.Should().ContainKey("Content-Type");
        result.Headers.GetValues("Content-Type").Should().Contain("application/json; charset=utf-8");
    }

    [Fact]
    public async Task ResendVerification_ResponseUsesCamelCase()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        var response = new ResendVerificationEmailResponse
        {
            Success = true,
            Message = "A new verification email has been sent.",
            Email = "test@example.com"
        };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.SuccessResponse(response, "Verification email sent successfully.");

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        var result = await _functions.ResendVerification(httpRequestData);

        // Assert
        var responseBody = await TestHelpers.ReadResponseBody(result);
        responseBody.Should().Contain("success"); // camelCase property
        responseBody.Should().Contain("data"); // camelCase property
        responseBody.Should().NotContain("Success"); // Not PascalCase
        responseBody.Should().NotContain("Data"); // Not PascalCase
    }

    [Fact]
    public async Task ResendVerification_LogsInformation()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        var response = new ResendVerificationEmailResponse
        {
            Success = true,
            Message = "A new verification email has been sent.",
            Email = "test@example.com"
        };

        var apiResponse = ApiResponse<ResendVerificationEmailResponse>.SuccessResponse(response, "Verification email sent successfully.");

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ReturnsAsync(apiResponse);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        await _functions.ResendVerification(httpRequestData);

        // Assert
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Resending verification email")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ResendVerification_ServiceException_LogsError()
    {
        // Arrange
        var request = new ResendVerificationEmailRequest { Email = "test@example.com" };

        var exception = new Exception("Database connection failed");

        _serviceMock
            .Setup(s => s.ResendVerificationEmailAsync(It.IsAny<ResendVerificationEmailRequest>()))
            .ThrowsAsync(exception);

        var context = new Mock<FunctionContext>();
        var httpRequestData = TestHelpers.CreateHttpRequestData(context.Object, request);

        // Act
        await _functions.ResendVerification(httpRequestData);

        // Assert
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error resending verification email")),
                It.Is<Exception>(e => e == exception),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #endregion

    #region GetCompanyBySlug Tests

    [Fact]
    public async Task GetCompanyBySlug_Found_Returns200OK()
    {
        var apiResponse = ApiResponse<CompanyBySlugResponse?>.SuccessResponse(
            new CompanyBySlugResponse { Id = 1, CompanyName = "Acme", Slug = "acme" }, "Company found.");
        _serviceMock.Setup(s => s.GetCompanyBySlugAsync("acme")).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData();

        var result = await _functions.GetCompanyBySlug(httpRequestData, "acme");

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetCompanyBySlug_BlankSlug_Returns400BadRequest()
    {
        var httpRequestData = TestHelpers.CreateHttpRequestData();

        var result = await _functions.GetCompanyBySlug(httpRequestData, "  ");

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _serviceMock.Verify(s => s.GetCompanyBySlugAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GetCompanyBySlug_NotFound_Returns404NotFound()
    {
        var apiResponse = ApiResponse<CompanyBySlugResponse?>.ErrorResponse("Company not found.");
        _serviceMock.Setup(s => s.GetCompanyBySlugAsync("missing")).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData();

        var result = await _functions.GetCompanyBySlug(httpRequestData, "missing");

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetCompanyBySlug_ServiceException_Returns500InternalServerError()
    {
        _serviceMock.Setup(s => s.GetCompanyBySlugAsync("acme")).ThrowsAsync(new Exception("db down"));
        var httpRequestData = TestHelpers.CreateHttpRequestData();

        var result = await _functions.GetCompanyBySlug(httpRequestData, "acme");

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region Login Tests

    [Fact]
    public async Task Login_ValidCredentials_Returns200OKWithToken()
    {
        var request = new LoginRequest { Email = "a@test.com", Password = "pw", Slug = "acme" };
        var apiResponse = ApiResponse<LoginResponse>.SuccessResponse(
            new LoginResponse { Token = "jwt-token", CompanyId = 1, Email = "a@test.com" }, "Login successful.");
        _serviceMock.Setup(s => s.LoginAsync(It.IsAny<LoginRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.Login(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_InvalidCredentials_Returns401Unauthorized()
    {
        var request = new LoginRequest { Email = "a@test.com", Password = "wrong", Slug = "acme" };
        var apiResponse = ApiResponse<LoginResponse>.ErrorResponse("Invalid email or password.");
        _serviceMock.Setup(s => s.LoginAsync(It.IsAny<LoginRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.Login(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_InvalidRequestBody_Returns400BadRequest()
    {
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: "invalid json");

        var result = await _functions.Login(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _serviceMock.Verify(s => s.LoginAsync(It.IsAny<LoginRequest>()), Times.Never);
    }

    [Fact]
    public async Task Login_ServiceException_Returns500InternalServerError()
    {
        var request = new LoginRequest { Email = "a@test.com", Password = "pw", Slug = "acme" };
        _serviceMock.Setup(s => s.LoginAsync(It.IsAny<LoginRequest>())).ThrowsAsync(new Exception("db down"));
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.Login(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region VerifyEmail Tests

    private static HttpRequestData RequestWithQuery(string queryString) =>
        TestHelpers.CreateHttpRequestDataWithRawBody("", null, "accounts/verify-email" + queryString);

    [Fact]
    public async Task VerifyEmail_ValidToken_Returns200OK()
    {
        var apiResponse = ApiResponse<VerifyEmailResponse>.SuccessResponse(
            new VerifyEmailResponse { Success = true, Message = "Verified.", Email = "a@test.com", Status = "Active" },
            "Email verified successfully.");
        _serviceMock.Setup(s => s.VerifyEmailAsync("tok")).ReturnsAsync(apiResponse);

        var result = await _functions.VerifyEmail(RequestWithQuery("?token=tok"));

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task VerifyEmail_MissingToken_Returns400BadRequest()
    {
        var result = await _functions.VerifyEmail(RequestWithQuery(""));

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _serviceMock.Verify(s => s.VerifyEmailAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task VerifyEmail_ExpiredToken_Returns410Gone()
    {
        var apiResponse = ApiResponse<VerifyEmailResponse>.ErrorResponse(
            "Your verification link has expired.", new List<string> { "Token expired" });
        _serviceMock.Setup(s => s.VerifyEmailAsync("tok")).ReturnsAsync(apiResponse);

        var result = await _functions.VerifyEmail(RequestWithQuery("?token=tok"));

        result.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task VerifyEmail_InvalidToken_Returns404NotFound()
    {
        var apiResponse = ApiResponse<VerifyEmailResponse>.ErrorResponse(
            "Invalid verification link.", new List<string> { "Invalid token" });
        _serviceMock.Setup(s => s.VerifyEmailAsync("bad")).ReturnsAsync(apiResponse);

        var result = await _functions.VerifyEmail(RequestWithQuery("?token=bad"));

        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task VerifyEmail_ServiceException_Returns500InternalServerError()
    {
        _serviceMock.Setup(s => s.VerifyEmailAsync("tok")).ThrowsAsync(new Exception("db down"));

        var result = await _functions.VerifyEmail(RequestWithQuery("?token=tok"));

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region ForgotPassword Tests

    [Fact]
    public async Task ForgotPassword_ValidEmail_Returns200OK()
    {
        var request = new ForgotPasswordRequest { Email = "a@test.com" };
        var apiResponse = ApiResponse<ForgotPasswordResponse>.SuccessResponse(
            new ForgotPasswordResponse { Success = true, Message = "Sent." }, "Sent.");
        _serviceMock.Setup(s => s.ForgotPasswordAsync(It.IsAny<ForgotPasswordRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ForgotPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ForgotPassword_RateLimited_Returns429TooManyRequests()
    {
        var request = new ForgotPasswordRequest { Email = "a@test.com" };
        var apiResponse = ApiResponse<ForgotPasswordResponse>.ErrorResponse(
            "Too many reset requests.", new List<string> { "Rate limit exceeded." });
        _serviceMock.Setup(s => s.ForgotPasswordAsync(It.IsAny<ForgotPasswordRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ForgotPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task ForgotPassword_InvalidRequestBody_Returns400BadRequest()
    {
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: "invalid json");

        var result = await _functions.ForgotPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _serviceMock.Verify(s => s.ForgotPasswordAsync(It.IsAny<ForgotPasswordRequest>()), Times.Never);
    }

    [Fact]
    public async Task ForgotPassword_ServiceException_Returns500InternalServerError()
    {
        var request = new ForgotPasswordRequest { Email = "a@test.com" };
        _serviceMock.Setup(s => s.ForgotPasswordAsync(It.IsAny<ForgotPasswordRequest>())).ThrowsAsync(new Exception("db down"));
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ForgotPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region ResetPassword Tests

    [Fact]
    public async Task ResetPassword_ValidRequest_Returns200OK()
    {
        var request = new ResetPasswordRequest { Token = "tok", NewPassword = "ValidPass123" };
        var apiResponse = ApiResponse<ResetPasswordResponse>.SuccessResponse(
            new ResetPasswordResponse { Success = true, Message = "Reset." }, "Reset.");
        _serviceMock.Setup(s => s.ResetPasswordAsync(It.IsAny<ResetPasswordRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ResetPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ResetPassword_ExpiredToken_Returns410Gone()
    {
        var request = new ResetPasswordRequest { Token = "tok", NewPassword = "ValidPass123" };
        var apiResponse = ApiResponse<ResetPasswordResponse>.ErrorResponse(
            "Your reset link has expired.", new List<string> { "Token expired" });
        _serviceMock.Setup(s => s.ResetPasswordAsync(It.IsAny<ResetPasswordRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ResetPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task ResetPassword_InvalidRequestBody_Returns400BadRequest()
    {
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: "invalid json");

        var result = await _functions.ResetPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _serviceMock.Verify(s => s.ResetPasswordAsync(It.IsAny<ResetPasswordRequest>()), Times.Never);
    }

    [Fact]
    public async Task ResetPassword_ServiceException_Returns500InternalServerError()
    {
        var request = new ResetPasswordRequest { Token = "tok", NewPassword = "ValidPass123" };
        _serviceMock.Setup(s => s.ResetPasswordAsync(It.IsAny<ResetPasswordRequest>())).ThrowsAsync(new Exception("db down"));
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.ResetPassword(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion

    #region SetPasswordForInvite Tests

    [Fact]
    public async Task SetPasswordForInvite_ValidRequest_Returns200OK()
    {
        var request = new SetPasswordFromInviteRequest { Token = "tok", Password = "ValidPass123" };
        var apiResponse = ApiResponse<SetPasswordFromInviteResponse>.SuccessResponse(
            new SetPasswordFromInviteResponse { Success = true, Slug = "acme", Message = "Set." }, "Set.");
        _userServiceMock.Setup(s => s.SetPasswordFromInviteAsync(It.IsAny<SetPasswordFromInviteRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.SetPasswordForInvite(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SetPasswordForInvite_ExpiredToken_Returns410Gone()
    {
        var request = new SetPasswordFromInviteRequest { Token = "tok", Password = "ValidPass123" };
        var apiResponse = ApiResponse<SetPasswordFromInviteResponse>.ErrorResponse(
            "Invite link has expired.", new List<string> { "Token expired" });
        _userServiceMock.Setup(s => s.SetPasswordFromInviteAsync(It.IsAny<SetPasswordFromInviteRequest>())).ReturnsAsync(apiResponse);
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.SetPasswordForInvite(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task SetPasswordForInvite_InvalidRequestBody_Returns400BadRequest()
    {
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: "invalid json");

        var result = await _functions.SetPasswordForInvite(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _userServiceMock.Verify(s => s.SetPasswordFromInviteAsync(It.IsAny<SetPasswordFromInviteRequest>()), Times.Never);
    }

    [Fact]
    public async Task SetPasswordForInvite_ServiceException_Returns500InternalServerError()
    {
        var request = new SetPasswordFromInviteRequest { Token = "tok", Password = "ValidPass123" };
        _userServiceMock.Setup(s => s.SetPasswordFromInviteAsync(It.IsAny<SetPasswordFromInviteRequest>())).ThrowsAsync(new Exception("db down"));
        var httpRequestData = TestHelpers.CreateHttpRequestData(body: request);

        var result = await _functions.SetPasswordForInvite(httpRequestData);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    #endregion
}
