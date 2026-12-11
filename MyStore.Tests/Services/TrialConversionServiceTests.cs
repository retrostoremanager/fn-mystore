using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Stripe;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// Stripe.SubscriptionService is now constructor-injected (Stripe.net marks every service
/// method virtual specifically so Moq can mock them -- see Program.cs's DI registration), so
/// the conversion success/failure paths are covered directly alongside the pre-existing
/// validation-branch tests.
/// </summary>
public class TrialConversionServiceTests
{
    private readonly Mock<ICompanyRepository> _companyRepositoryMock;
    private readonly Mock<Stripe.SubscriptionService> _stripeSubscriptionServiceMock = new();
    private readonly Mock<ILogger<TrialConversionService>> _loggerMock;
    private readonly TrialConversionService _service;

    public TrialConversionServiceTests()
    {
        _companyRepositoryMock = new Mock<ICompanyRepository>();
        _loggerMock = new Mock<ILogger<TrialConversionService>>();

        var stripeOptions = Options.Create(new StripeOptions
        {
            SecretKey = "sk_test_xxx",
            PriceIdBasic = "price_basic123",
            PriceIdPro = "price_pro123",
            PriceIdEnterprise = "price_ent123"
        });

        _service = new TrialConversionService(
            _companyRepositoryMock.Object,
            _stripeSubscriptionServiceMock.Object,
            stripeOptions,
            _loggerMock.Object);
    }

    private static TrialConversionCandidate NewCandidate(int id = 1, string tier = "Trial", string stripeCustomerId = "cus_1", string paymentMethodId = "pm_1") => new()
    {
        Id = id,
        Email = "a@test.com",
        Status = "Active",
        TrialStartDate = DateTime.UtcNow.AddDays(-30),
        TrialEndDate = DateTime.UtcNow.AddDays(-1),
        SubscriptionTier = tier,
        StripeCustomerId = stripeCustomerId,
        DefaultPaymentMethodId = paymentMethodId
    };

    [Fact]
    public async Task ProcessExpiredTrialsAsync_NoCandidates_ReturnsZero()
    {
        _companyRepositoryMock
            .Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(Array.Empty<TrialConversionCandidate>());

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(0);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_StripeNotConfigured_ReturnsZero()
    {
        var optionsNoStripe = Options.Create(new StripeOptions { SecretKey = "" });
        var service = new TrialConversionService(
            _companyRepositoryMock.Object,
            _stripeSubscriptionServiceMock.Object,
            optionsNoStripe,
            _loggerMock.Object);

        var result = await service.ProcessExpiredTrialsAsync();

        result.Should().Be(0);
        _companyRepositoryMock.Verify(r => r.GetExpiredTrialsForConversionAsync(), Times.Never);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_PriceIdNotConfigured_ReturnsZero()
    {
        var optionsNoPrice = Options.Create(new StripeOptions
        {
            SecretKey = "sk_test_xxx",
            PriceIdBasic = ""
        });
        var service = new TrialConversionService(
            _companyRepositoryMock.Object,
            _stripeSubscriptionServiceMock.Object,
            optionsNoPrice,
            _loggerMock.Object);

        var result = await service.ProcessExpiredTrialsAsync();

        result.Should().Be(0);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_TrialTier_ConvertsToBasicAndReturnsOne()
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(new[] { NewCandidate(tier: "Trial") });
        _stripeSubscriptionServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionCreateOptions>(), null, default))
            .ReturnsAsync(new Stripe.Subscription { Id = "sub_new" });

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(1);
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(1, "Basic"), Times.Once);
        _stripeSubscriptionServiceMock.Verify(s => s.CreateAsync(
            It.Is<SubscriptionCreateOptions>(o => o.Customer == "cus_1" && o.DefaultPaymentMethod == "pm_1"
                && o.Items!.Single().Price == "price_basic123"),
            null, default), Times.Once);
    }

    [Theory]
    [InlineData("pro", "Pro", "price_pro123")]
    [InlineData("enterprise", "Enterprise", "price_ent123")]
    public async Task ProcessExpiredTrialsAsync_PaidTier_ConvertsToMatchingTierPrice(string tier, string expectedStoredTier, string expectedPriceId)
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(new[] { NewCandidate(tier: tier) });
        _stripeSubscriptionServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionCreateOptions>(), null, default))
            .ReturnsAsync(new Stripe.Subscription { Id = "sub_new" });

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(1);
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(1, expectedStoredTier), Times.Once);
        _stripeSubscriptionServiceMock.Verify(s => s.CreateAsync(
            It.Is<SubscriptionCreateOptions>(o => o.Items!.Single().Price == expectedPriceId),
            null, default), Times.Once);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_MultipleCandidatesOneStripeFailure_ConvertsOthersAndReturnsCount()
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(new[] { NewCandidate(id: 1), NewCandidate(id: 2), NewCandidate(id: 3) });
        _stripeSubscriptionServiceMock.SetupSequence(s => s.CreateAsync(It.IsAny<SubscriptionCreateOptions>(), null, default))
            .ReturnsAsync(new Stripe.Subscription { Id = "sub_1" })
            .ThrowsAsync(new StripeException("card_declined"))
            .ReturnsAsync(new Stripe.Subscription { Id = "sub_3" });

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(2);
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(2, It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_SubscriptionCreatedWithNoId_DoesNotCountAsConverted()
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(new[] { NewCandidate() });
        _stripeSubscriptionServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionCreateOptions>(), null, default))
            .ReturnsAsync(new Stripe.Subscription { Id = "" });

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(0);
        _companyRepositoryMock.Verify(r => r.UpdateSubscriptionTierAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessExpiredTrialsAsync_GenericExceptionDuringConversion_SkipsAndContinues()
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForConversionAsync())
            .ReturnsAsync(new[] { NewCandidate() });
        _stripeSubscriptionServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<SubscriptionCreateOptions>(), null, default))
            .ThrowsAsync(new InvalidOperationException("unexpected"));

        var result = await _service.ProcessExpiredTrialsAsync();

        result.Should().Be(0);
    }
}
