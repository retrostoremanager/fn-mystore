using Azure;
using Azure.Communication.Email;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Models;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// Covers EmailService's actual send path and retry logic via the internal test-seam
/// constructor, which builds the service from configuration exactly like production (so
/// SendWithRetryAsync's early "not configured" branch is never hit) and then swaps in a mocked
/// EmailClient. EmailClient.SendAsync is virtual with a protected parameterless constructor --
/// Azure SDK's standard mockability pattern -- so no wrapper interface is needed.
/// </summary>
public class EmailServiceSendTests
{
    private static IConfiguration ConfiguredSettings() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["AzureCommunicationServices__ConnectionString"] = "endpoint=https://fake.communication.azure.com/;accesskey=ZmFrZWtleQ==",
            ["Email__FromEmail"] = "noreply@example.test",
        }).Build();

    private static EmailService NewService(EmailClient emailClient) =>
        new(ConfiguredSettings(), NullLogger<EmailService>.Instance, emailClient);

    private static Mock<EmailSendOperation> SucceededOperation()
    {
        var op = new Mock<EmailSendOperation>();
        op.Setup(o => o.HasValue).Returns(true);
        return op;
    }

    [Fact]
    public async Task SendVerificationEmailAsync_ClientSendsSuccessfully_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(),
            It.Is<EmailMessage>(m => m.Recipients.To.Single().Address == "test@example.test"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendReceiptEmailAsync_ClientSendsSuccessfully_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);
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
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendPasswordResetEmailAsync_ClientSendsSuccessfully_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendPasswordResetEmailAsync("test@example.test", "reset-token");

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendUserInviteEmailAsync_ClientSendsSuccessfully_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendUserInviteEmailAsync("test@example.test", "invite-token", "Acme Co", "Jordan");

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendCustomerPortalInviteEmailAsync_ClientSendsSuccessfully_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendCustomerPortalInviteEmailAsync("test@example.test", "invite-token", "Acme Co", "Jordan");

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(3)]
    [InlineData(1)]
    public async Task SendTrialExpirationEmailAsync_ClientSendsSuccessfully_ReturnsSuccess(int daysRemaining)
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendTrialExpirationEmailAsync("test@example.test", daysRemaining);

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendVerificationEmailAsync_NonRetryableFailure_ReturnsFailureAfterOneAttempt()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(400, "Invalid sender address"));
        var service = NewService(clientMock.Object);

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Failed to send email after retries");
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendVerificationEmailAsync_RetryableFailureExhaustsRetries_ReturnsFailureAfterThreeAttempts()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(503, "Service unavailable"));
        var service = NewService(clientMock.Object);

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Failed to send email after retries");
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task SendVerificationEmailAsync_SucceedsOnSecondAttemptAfterTransientFailure_ReturnsSuccess()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.SetupSequence(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(429, "Too many requests"))
            .ReturnsAsync(SucceededOperation().Object);
        var service = NewService(clientMock.Object);

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeTrue();
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SendVerificationEmailAsync_NonRequestFailedException_RetriesAndEventuallyFails()
    {
        var clientMock = new Mock<EmailClient>();
        clientMock.Setup(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("unexpected SDK failure"));
        var service = NewService(clientMock.Object);

        var result = await service.SendVerificationEmailAsync("test@example.test", "token123", "Acme Co");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Failed to send email after retries");
        clientMock.Verify(c => c.SendAsync(It.IsAny<WaitUntil>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }
}
