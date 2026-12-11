using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Stripe;
using Xunit;
using PaymentMethod = MyStore.Models.PaymentMethod;
using Subscription = MyStore.Models.Subscription;

namespace MyStore.Tests.Services;

/// <summary>
/// SubscriptionItemService is now constructor-injected (Stripe.net marks every service method
/// virtual specifically so Moq can mock them -- see Program.cs's DI registration), so the Stripe
/// success/failure paths in SubscribeAsync/CancelAsync are covered directly here alongside every
/// validation branch that precedes a Stripe call.
/// </summary>
public class LotScannerAddOnServiceTests
{
    private readonly Mock<ISubscriptionRepository> _subscriptionRepositoryMock = new();
    private readonly Mock<ISubscriptionAddOnRepository> _addOnRepositoryMock = new();
    private readonly Mock<IPaymentRepository> _paymentRepositoryMock = new();
    private readonly Mock<SubscriptionItemService> _subscriptionItemServiceMock = new();

    private LotScannerAddOnService NewService(StripeOptions? options = null) => new(
        _subscriptionRepositoryMock.Object,
        _addOnRepositoryMock.Object,
        _paymentRepositoryMock.Object,
        _subscriptionItemServiceMock.Object,
        Options.Create(options ?? new StripeOptions { SecretKey = "sk_test_x", AddOnPriceIdLotScanner = "price_addon" }),
        NullLogger<LotScannerAddOnService>.Instance);

    private void SetUpActiveSubscriptionWithDefaultPaymentMethod()
    {
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { new() { IsDefault = true } });
    }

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

    [Fact]
    public async Task SubscribeAsync_NewAddOn_CreatesStripeItemAndRecordAndReturnsSuccess()
    {
        SetUpActiveSubscriptionWithDefaultPaymentMethod();
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync((SubscriptionAddOn?)null);
        _subscriptionItemServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionItemCreateOptions>(), null, default))
            .ReturnsAsync(new SubscriptionItem { Id = "si_new" });

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Prorated charge applied");
        _addOnRepositoryMock.Verify(r => r.CreateAsync(It.Is<SubscriptionAddOn>(a =>
            a.StripeSubscriptionItemId == "si_new" && a.Status == "active")), Times.Once);
        _subscriptionItemServiceMock.Verify(s => s.CreateAsync(
            It.Is<SubscriptionItemCreateOptions>(o => o.Subscription == "sub_123" && o.Price == "price_addon"),
            null, default), Times.Once);
    }

    [Fact]
    public async Task SubscribeAsync_PreviouslyCanceledAddOn_ReactivatesExistingRecord()
    {
        SetUpActiveSubscriptionWithDefaultPaymentMethod();
        var existing = new SubscriptionAddOn { Id = 9, Status = "canceled" };
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync(existing);
        _subscriptionItemServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionItemCreateOptions>(), null, default))
            .ReturnsAsync(new SubscriptionItem { Id = "si_reactivated" });

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeTrue();
        existing.Status.Should().Be("active");
        existing.StripeSubscriptionItemId.Should().Be("si_reactivated");
        _addOnRepositoryMock.Verify(r => r.UpdateAsync(existing), Times.Once);
        _addOnRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<SubscriptionAddOn>()), Times.Never);
    }

    [Fact]
    public async Task SubscribeAsync_StripeThrows_ReturnsErrorWithStripeMessage()
    {
        SetUpActiveSubscriptionWithDefaultPaymentMethod();
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync((SubscriptionAddOn?)null);
        _subscriptionItemServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionItemCreateOptions>(), null, default))
            .ThrowsAsync(new StripeException("card_declined"));

        var result = await NewService().SubscribeAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("card_declined");
        _addOnRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<SubscriptionAddOn>()), Times.Never);
    }

    [Fact]
    public async Task CancelAsync_ActiveAddOn_DeletesStripeItemAndMarksCanceled()
    {
        var existing = new SubscriptionAddOn { StripeSubscriptionItemId = "si_active", Status = "active" };
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1 });
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync(existing);
        _subscriptionItemServiceMock
            .Setup(s => s.DeleteAsync("si_active", It.IsAny<SubscriptionItemDeleteOptions>(), null, default))
            .ReturnsAsync(new SubscriptionItem { Id = "si_active" });

        var result = await NewService().CancelAsync(1);

        result.Success.Should().BeTrue();
        existing.Status.Should().Be("canceled");
        _addOnRepositoryMock.Verify(r => r.UpdateAsync(existing), Times.Once);
    }

    [Fact]
    public async Task CancelAsync_StripeThrows_ReturnsErrorAndLeavesRecordActive()
    {
        var existing = new SubscriptionAddOn { StripeSubscriptionItemId = "si_active", Status = "active" };
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1 });
        _addOnRepositoryMock.Setup(r => r.GetBySubscriptionIdAndTypeAsync(1, "lot_scanner")).ReturnsAsync(existing);
        _subscriptionItemServiceMock
            .Setup(s => s.DeleteAsync("si_active", It.IsAny<SubscriptionItemDeleteOptions>(), null, default))
            .ThrowsAsync(new StripeException("item_not_found"));

        var result = await NewService().CancelAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("item_not_found");
        existing.Status.Should().Be("active");
        _addOnRepositoryMock.Verify(r => r.UpdateAsync(It.IsAny<SubscriptionAddOn>()), Times.Never);
    }
}
