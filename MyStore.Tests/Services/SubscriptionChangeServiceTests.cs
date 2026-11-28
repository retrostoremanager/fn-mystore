using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Stripe;
using Xunit;
using Subscription = MyStore.Models.Subscription;

namespace MyStore.Tests.Services;

/// <summary>
/// Stripe.SubscriptionService is now constructor-injected (Stripe.net marks every service method
/// virtual specifically so Moq can mock them -- see Program.cs's DI registration), so the upgrade
/// and downgrade Stripe-call branches are covered directly here, along with the in-trial path
/// (which never reaches Stripe) and every validation branch that precedes a Stripe call.
/// </summary>
public class SubscriptionChangeServiceTests
{
    private readonly Mock<ICompanyRepository> _companyRepositoryMock = new();
    private readonly Mock<ISubscriptionRepository> _subscriptionRepositoryMock = new();
    private readonly Mock<Stripe.SubscriptionService> _stripeSubscriptionServiceMock = new();

    private SubscriptionChangeService NewService(StripeOptions? options = null) => new(
        _companyRepositoryMock.Object,
        _subscriptionRepositoryMock.Object,
        _stripeSubscriptionServiceMock.Object,
        Options.Create(options ?? new StripeOptions { SecretKey = "sk_test_x", PriceIdBasic = "price_basic", PriceIdPro = "price_pro", PriceIdEnterprise = "price_ent" }),
        NullLogger<SubscriptionChangeService>.Instance);

    private void SetUpPostTrialSubscription(string currentTier) =>
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1))
            .ReturnsAsync(new Company { SubscriptionTier = currentTier, TrialEndDate = DateTime.UtcNow.AddDays(-5) });

    [Theory]
    [InlineData("")]
    [InlineData("Trial")]
    public async Task ChangeTierAsync_InvalidTier_ReturnsError(string tier)
    {
        // Note: NormalizeTier only recognizes basic/premium/pro/enterprise (case-insensitive)
        // and otherwise returns the input unchanged -- so only the exact-case "Trial" hits this
        // check; a differently-cased variant like "trial" falls through to the company lookup.
        var result = await NewService().ChangeTierAsync(1, tier, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Invalid tier");
    }

    [Fact]
    public async Task ChangeTierAsync_CompanyNotFound_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);

        var result = await NewService().ChangeTierAsync(1, "Basic", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Company not found.");
    }

    [Fact]
    public async Task ChangeTierAsync_SameTier_ReturnsSuccessNoOp()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { SubscriptionTier = "Basic" });

        var result = await NewService().ChangeTierAsync(1, "Basic", 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Be("Already on this tier.");
    }

    [Fact]
    public async Task ChangeTierAsync_DowngradeExceedsLocationLimit_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { SubscriptionTier = "Enterprise" });

        var result = await NewService().ChangeTierAsync(1, "Basic", 3);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Cannot downgrade to Basic");
    }

    [Fact]
    public async Task ChangeTierAsync_InTrial_UpdatesTierWithoutCallingStripe()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1))
            .ReturnsAsync(new Company { SubscriptionTier = "Basic", TrialEndDate = DateTime.UtcNow.AddDays(5) });

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("takes effect when your trial ends");
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(1, "Premium"), Times.Once);
        _subscriptionRepositoryMock.Verify(r => r.GetByCompanyIdAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ChangeTierAsync_PostTrialNoSubscription_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1))
            .ReturnsAsync(new Company { SubscriptionTier = "Basic", TrialEndDate = DateTime.UtcNow.AddDays(-5) });
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync((Subscription?)null);

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("No active subscription found");
    }

    [Fact]
    public async Task ChangeTierAsync_StripeNotConfigured_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1))
            .ReturnsAsync(new Company { SubscriptionTier = "Basic", TrialEndDate = DateTime.UtcNow.AddDays(-5) });
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });

        var result = await NewService(new StripeOptions()).ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    private static Stripe.Subscription StripeSubWithItem(string itemId = "si_abc") =>
        new() { Id = "sub_123", Items = new StripeList<SubscriptionItem> { Data = new List<SubscriptionItem> { new() { Id = itemId } } } };

    [Fact]
    public async Task ChangeTierAsync_Upgrade_UpdatesStripeAndTierAndReturnsSuccess()
    {
        SetUpPostTrialSubscription("Basic");
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _stripeSubscriptionServiceMock.Setup(s => s.GetAsync("sub_123", null, null, default)).ReturnsAsync(StripeSubWithItem());

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Upgraded to Premium");
        _stripeSubscriptionServiceMock.Verify(s => s.UpdateAsync(
            "sub_123",
            It.Is<SubscriptionUpdateOptions>(o => o.ProrationBehavior == "create_prorations" && o.Items!.Single().Id == "si_abc" && o.Items!.Single().Price == "price_pro"),
            null, default), Times.Once);
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(1, "Premium"), Times.Once);
    }

    [Fact]
    public async Task ChangeTierAsync_Downgrade_UpdatesStripeWithoutProrationAndSchedulesEffectiveDate()
    {
        SetUpPostTrialSubscription("Enterprise");
        var periodEnd = DateTime.UtcNow.AddDays(10);
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123", CurrentPeriodEnd = periodEnd });
        _stripeSubscriptionServiceMock.Setup(s => s.GetAsync("sub_123", null, null, default)).ReturnsAsync(StripeSubWithItem());

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Downgrade to Premium scheduled");
        result.EffectiveDate.Should().Be(periodEnd);
        _stripeSubscriptionServiceMock.Verify(s => s.UpdateAsync(
            "sub_123",
            It.Is<SubscriptionUpdateOptions>(o => o.ProrationBehavior == "none" && o.Items!.Single().Price == "price_pro"),
            null, default), Times.Once);
    }

    [Fact]
    public async Task ChangeTierAsync_StripeSubscriptionHasNoItems_ReturnsError()
    {
        SetUpPostTrialSubscription("Basic");
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _stripeSubscriptionServiceMock.Setup(s => s.GetAsync("sub_123", null, null, default))
            .ReturnsAsync(new Stripe.Subscription { Id = "sub_123", Items = new StripeList<SubscriptionItem> { Data = new List<SubscriptionItem>() } });

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Could not find subscription item");
        _stripeSubscriptionServiceMock.Verify(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<SubscriptionUpdateOptions>(), null, default), Times.Never);
    }

    [Fact]
    public async Task ChangeTierAsync_StripeThrows_ReturnsErrorWithStripeMessageAndLeavesTierUnchanged()
    {
        SetUpPostTrialSubscription("Basic");
        _subscriptionRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new Subscription { Id = 1, StripeSubscriptionId = "sub_123" });
        _stripeSubscriptionServiceMock.Setup(s => s.GetAsync("sub_123", null, null, default))
            .ThrowsAsync(new StripeException("card_declined"));

        var result = await NewService().ChangeTierAsync(1, "Premium", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("card_declined");
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("basic", "Basic")]
    [InlineData("pro", "Premium")]
    [InlineData("premium", "Premium")]
    [InlineData("ENTERPRISE", "Enterprise")]
    [InlineData("Unrecognized", "Unrecognized")]
    public void NormalizeTier_MapsAliasesCaseInsensitively(string input, string expected)
    {
        var method = typeof(SubscriptionChangeService).GetMethod(
            "NormalizeTier", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var result = (string)method.Invoke(null, new object?[] { input })!;

        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("Basic", "Premium", true)]
    [InlineData("Premium", "Basic", false)]
    [InlineData("Basic", "Basic", false)]
    public void IsUpgrade_ComparesTierOrder(string current, string target, bool expected)
    {
        var method = typeof(SubscriptionChangeService).GetMethod(
            "IsUpgrade", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var result = (bool)method.Invoke(null, new object?[] { current, target })!;

        result.Should().Be(expected);
    }
}
