using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MyStore.Models;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// Tests for <see cref="EmailService"/>.
///
/// Covers the "service not configured" branch every public method takes when
/// AzureCommunicationServices__ConnectionString is absent (also real-world local-dev behavior),
/// plus the constructor's configuration parsing/validation. The actual send path and its retry
/// logic (private, exercised indirectly via the public Send*Async methods) are covered in
/// <see cref="EmailServiceSendTests"/> using the internal test-seam constructor that swaps in a
/// mocked EmailClient -- Azure.Communication.Email's
/// EmailClient has virtual send methods and a protected parameterless constructor specifically
/// so it can be mocked (e.g. with Moq), no custom wrapper interface needed.
/// </summary>
public class EmailServiceTests
{
    private static IConfiguration EmptyConfig() => new ConfigurationBuilder().Build();

    private static IConfiguration ConfigWith(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();

    private static EmailService NewService(IConfiguration? config = null) =>
        new(config ?? EmptyConfig(), NullLogger<EmailService>.Instance);

    [Fact]
    public void Constructor_NoConnectionString_DoesNotThrow()
    {
        var act = () => NewService();

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_ConnectionStringPresentButNoFromEmail_Throws()
    {
        var config = ConfigWith(("AzureCommunicationServices__ConnectionString", "endpoint=https://x.communication.azure.com/;accesskey=fake"));

        var act = () => NewService(config);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Email__FromEmail*");
    }

    [Fact]
    public void Constructor_KeyVaultReferenceNotResolved_TreatedAsMissing()
    {
        var config = ConfigWith(("AzureCommunicationServices__ConnectionString", "@Microsoft.KeyVault(SecretUri=https://x/secrets/y)"));

        var act = () => NewService(config);

        // Falls through to the "not configured" branch rather than trying to use the literal
        // unresolved reference as a connection string.
        act.Should().NotThrow();
    }

    [Fact]
    public async Task SendVerificationEmailAsync_NotConfigured_ReturnsSuccessWithWarningMessage()
    {
        var service = NewService();

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().Be("Email service not configured");
    }

    [Fact]
    public async Task SendPasswordResetEmailAsync_NotConfigured_ReturnsSuccess()
    {
        var service = NewService();

        var result = await service.SendPasswordResetEmailAsync("test@example.test", "reset-token");

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task SendTrialExpirationEmailAsync_NotConfigured_ReturnsSuccess()
    {
        var service = NewService();

        var result = await service.SendTrialExpirationEmailAsync("test@example.test", 7);

        result.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(10)]
    public async Task SendTrialExpirationEmailAsync_InvalidDaysRemaining_ReturnsFailure(int days)
    {
        // The "not configured" early-return in SendTrialExpirationEmailAsync comes BEFORE the
        // daysRemaining validation, so reaching that validation needs a non-null EmailClient --
        // a syntactically valid (but fake) ACS connection string constructs one without ever
        // making a network call.
        var config = ConfigWith(
            ("AzureCommunicationServices__ConnectionString", "endpoint=https://fake.communication.azure.com/;accesskey=ZmFrZWtleQ=="),
            ("Email__FromEmail", "noreply@example.test"));
        var service = NewService(config);

        var result = await service.SendTrialExpirationEmailAsync("test@example.test", days);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("7, 3, or 1");
    }

    [Fact]
    public async Task SendUserInviteEmailAsync_NotConfigured_ReturnsSuccess()
    {
        var service = NewService();

        var result = await service.SendUserInviteEmailAsync("test@example.test", "invite-token", "Acme Co", "Jordan");

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task SendCustomerPortalInviteEmailAsync_NotConfigured_ReturnsSuccess()
    {
        var service = NewService();

        var result = await service.SendCustomerPortalInviteEmailAsync("test@example.test", "invite-token", "Acme Co", "Jordan");

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task SendReceiptEmailAsync_NotConfigured_ReturnsSuccess()
    {
        var service = NewService();
        var receipt = new ReceiptResponse
        {
            ReceiptNumber = "REC-1",
            Date = DateTime.UtcNow,
            StoreName = "Pixel Vault Games",
            Total = 44.99m,
            PaymentMethod = "Cash",
        };

        var result = await service.SendReceiptEmailAsync("test@example.test", receipt);

        result.Success.Should().BeTrue();
    }
}
