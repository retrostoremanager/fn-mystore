using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// SubscribeAsync/CancelAsync's success paths call Stripe's SubscriptionItemService directly
/// (constructed inline, not injected), so only the validation branches that return before
/// reaching Stripe are unit-testable here -- same limitation as SubscriptionChangeService.
/// </summary>
public class LotScannerAddOnServiceTests
{
    private readonly Mock<ISubscriptionRepository> _subscriptionRepositoryMock = new();
    private readonly Mock<ISubscriptionAddOnRepository> _addOnRepositoryMock = new();
    private readonly Mock<IPaymentRepository> _paymentRepositoryMock = new();

    private LotScannerAddOnService NewService(StripeOptions? options = null) => new(
        _subscriptionRepositoryMock.Object,
        _addOnRepositoryMock.Object,
        _paymentRepositoryMock.Object,
        Options.Create(options ?? new StripeOptions { SecretKey = "sk_test_x", AddOnPriceIdLotScanner = "price_addon" }),
        NullLogger<LotScannerAddOnService>.Instance);

    [Fact]
    public async Task SubscribeAsync_StripeNotConfigured_ReturnsError()
    {
        var result = await NewService(new StripeOptions()).SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    [Fact]
    public async Task SubscribeAsync_NoAddOnPriceConfigured_ReturnsError()
    {
        var result = await NewService(new StripeOptions { SecretKey = "sk_test_x" }).SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    [Fact]
    public async Task SubscribeAsync_NoSubscription_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync((Subscription?)null);

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Add a base plan first");
    }

    [Fact]
    public async Task SubscribeAsync_SubscriptionMissingStripeId_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "" });

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Add a base plan first");
    }

    [Fact]
    public async Task SubscribeAsync_NoDefaultPaymentMethod_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { new() { IsDefault = false } });

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("payment method");
    }

    [Fact]
    public async Task SubscribeAsync_AlreadyActive_ReturnsSuccessWithoutCallingStripe()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { new() { IsDefault = true } });
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner"))
            .ReturnsAsync(new SubscriptionAddOn { Status = "active" });

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("already active");
    }

    [Fact]
    public async Task CancelAsync_NoSubscription_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync((Subscription?)null);

        var result = await NewService().CancelAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("No subscription found");
    }

    [Fact]
    public async Task CancelAsync_NoAddOnRecord_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1 });
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync((SubscriptionAddOn?)null);

        var result = await NewService().CancelAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("No active Lot Scanner add-on");
    }

    [Fact]
    public async Task CancelAsync_AddOnAlreadyCanceled_ReturnsError()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1 });
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner"))
            .ReturnsAsync(new SubscriptionAddOn { Status = "canceled" });

        var result = await NewService().CancelAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("No active Lot Scanner add-on");
    }
}
