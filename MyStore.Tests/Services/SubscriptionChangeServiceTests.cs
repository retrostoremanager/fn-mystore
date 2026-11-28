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
/// ChangeTierAsync's actual Stripe-call branches (upgrade/downgrade for a paid subscription)
/// instantiate Stripe.SubscriptionService directly and are not unit-testable; the in-trial
/// path never reaches Stripe at all and is fully covered here, along with every validation
/// branch that precedes any Stripe call.
/// </summary>
public class SubscriptionChangeServiceTests
{
    private readonly Mock<ICompanyRepository> _companyRepositoryMock = new();
    private readonly Mock<ISubscriptionRepository> _subscriptionRepositoryMock = new();

    private SubscriptionChangeService NewService(StripeOptions? options = null) => new(
        _companyRepositoryMock.Object,
        _subscriptionRepositoryMock.Object,
        Options.Create(options ?? new StripeOptions { SecretKey = "sk_test_x", PriceIdBasic = "price_basic", PriceIdPro = "price_pro", PriceIdEnterprise = "price_ent" }),
        NullLogger<SubscriptionChangeService>.Instance);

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
