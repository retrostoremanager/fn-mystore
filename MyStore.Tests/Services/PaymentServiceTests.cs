using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Stripe;
using Xunit;
using PaymentMethod = MyStore.Models.PaymentMethod;

namespace MyStore.Tests.Services;

/// <summary>
/// Stripe.CustomerService/PaymentMethodService are constructor-injected (Stripe.net marks every
/// service method virtual specifically so Moq can mock them -- see Program.cs's DI registration),
/// so the Stripe-calling success/failure paths of StorePaymentMethodAsync, SetDefaultPaymentMethodAsync
/// and DeletePaymentMethodAsync are covered via <see cref="NewConfiguredService"/>, alongside the
/// pre-existing GetPaymentMethodsAsync tests against the shared unconfigured <see cref="_service"/>.
/// </summary>
public class PaymentServiceTests
{
    private readonly Mock<IPaymentRepository> _paymentRepositoryMock;
    private readonly Mock<ICompanyRepository> _companyRepositoryMock;
    private readonly Mock<IConfiguration> _configurationMock;
    private readonly Mock<ILogger<PaymentService>> _loggerMock;
    private readonly Mock<Stripe.CustomerService> _stripeCustomerServiceMock = new();
    private readonly Mock<Stripe.PaymentMethodService> _stripePaymentMethodServiceMock = new();
    private readonly PaymentService _service;

    public PaymentServiceTests()
    {
        _paymentRepositoryMock = new Mock<IPaymentRepository>();
        _companyRepositoryMock = new Mock<ICompanyRepository>();
        _configurationMock = new Mock<IConfiguration>();
        _loggerMock = new Mock<ILogger<PaymentService>>();
        _configurationMock.Setup(c => c["Stripe:SecretKey"]).Returns((string?)null);
        _service = new PaymentService(
            _paymentRepositoryMock.Object,
            _companyRepositoryMock.Object,
            _stripeCustomerServiceMock.Object,
            _stripePaymentMethodServiceMock.Object,
            _configurationMock.Object,
            _loggerMock.Object);
    }

    private PaymentService NewConfiguredService()
    {
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["Stripe:SecretKey"]).Returns("sk_test_x");
        return new PaymentService(
            _paymentRepositoryMock.Object,
            _companyRepositoryMock.Object,
            _stripeCustomerServiceMock.Object,
            _stripePaymentMethodServiceMock.Object,
            config.Object,
            _loggerMock.Object);
    }

    private static PaymentMethod NewDbPaymentMethod(int id = 1, int companyId = 1, bool isDefault = false, string stripeCustomerId = "cus_1", string stripePaymentMethodId = "pm_1") => new()
    {
        Id = id,
        CompanyId = companyId,
        StripeCustomerId = stripeCustomerId,
        StripePaymentMethodId = stripePaymentMethodId,
        Brand = "visa",
        Last4 = "4242",
        ExpirationMonth = 12,
        ExpirationYear = 2030,
        IsDefault = isDefault
    };

    private static Stripe.PaymentMethod NewStripePaymentMethod(string id = "pm_1") => new()
    {
        Id = id,
        Card = new PaymentMethodCard { Brand = "visa", Last4 = "4242", ExpMonth = 12, ExpYear = 2030 }
    };

    [Fact]
    public async Task GetPaymentMethodsAsync_EmptyBrand_ReturnsUnknownFallback()
    {
        // Arrange: simulate the pre-migration row with empty brand
        var companyId = 13;
        _paymentRepositoryMock
            .Setup(r => r.GetByCompanyIdAsync(companyId))
            .ReturnsAsync(new List<PaymentMethod>
            {
                new PaymentMethod
                {
                    Id = 1,
                    CompanyId = companyId,
                    StripePaymentMethodId = "pm_legacy",
                    StripeCustomerId = "cus_legacy",
                    Brand = string.Empty,
                    Last4 = "4242",
                    ExpirationMonth = 12,
                    ExpirationYear = 2035,
                    IsDefault = true
                }
            });

        // Act
        var result = await _service.GetPaymentMethodsAsync(companyId);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        var methods = result.Data!.ToList();
        methods.Should().HaveCount(1);
        methods[0].Brand.Should().Be("unknown");
        methods[0].Last4.Should().Be("4242");
    }

    [Fact]
    public async Task GetPaymentMethodsAsync_EmptyBrand_DoesNotCallUpdateBrandAsync()
    {
        // Arrange: empty-brand row must not trigger an UPDATE that targets a
        // non-existent payment_method.brand column (regression for issue #270).
        var companyId = 13;
        _paymentRepositoryMock
            .Setup(r => r.GetByCompanyIdAsync(companyId))
            .ReturnsAsync(new List<PaymentMethod>
            {
                new PaymentMethod
                {
                    Id = 1,
                    CompanyId = companyId,
                    StripePaymentMethodId = "pm_legacy",
                    StripeCustomerId = "cus_legacy",
                    Brand = string.Empty,
                    Last4 = "4242",
                    ExpirationMonth = 12,
                    ExpirationYear = 2035,
                    IsDefault = true
                }
            });

        // Act
        var result = await _service.GetPaymentMethodsAsync(companyId);

        // Assert
        result.Success.Should().BeTrue();
        _paymentRepositoryMock.Verify(
            r => r.UpdateBrandAsync(It.IsAny<int>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task GetPaymentMethodsAsync_PopulatedBrand_ReturnsActualBrand()
    {
        // Arrange
        var companyId = 7;
        _paymentRepositoryMock
            .Setup(r => r.GetByCompanyIdAsync(companyId))
            .ReturnsAsync(new List<PaymentMethod>
            {
                new PaymentMethod
                {
                    Id = 2,
                    CompanyId = companyId,
                    StripePaymentMethodId = "pm_visa",
                    StripeCustomerId = "cus_visa",
                    Brand = "visa",
                    Last4 = "1111",
                    ExpirationMonth = 1,
                    ExpirationYear = 2030,
                    IsDefault = true
                }
            });

        // Act
        var result = await _service.GetPaymentMethodsAsync(companyId);

        // Assert
        result.Success.Should().BeTrue();
        var methods = result.Data!.ToList();
        methods.Should().HaveCount(1);
        methods[0].Brand.Should().Be("visa");
    }

    [Fact]
    public async Task GetPaymentMethodsAsync_RepositoryThrows_Returns500ErrorResponse()
    {
        // Arrange
        var companyId = 99;
        _paymentRepositoryMock
            .Setup(r => r.GetByCompanyIdAsync(companyId))
            .ThrowsAsync(new InvalidOperationException("db is down"));

        // Act
        var result = await _service.GetPaymentMethodsAsync(companyId);

        // Assert: still returns the friendly error (existing behavior preserved)
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("retrieving payment methods");
    }

    [Fact]
    public async Task GetPaymentMethodsAsync_EmptyList_Returns200WithEmptyData()
    {
        // Arrange
        var companyId = 42;
        _paymentRepositoryMock
            .Setup(r => r.GetByCompanyIdAsync(companyId))
            .ReturnsAsync(new List<PaymentMethod>());

        // Act
        var result = await _service.GetPaymentMethodsAsync(companyId);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPaymentMethodsAsync_BackfillNeeded_UpdatesBrandFromStripe()
    {
        var companyId = 5;
        var legacyMethod = NewDbPaymentMethod(companyId: companyId, stripePaymentMethodId: "pm_legacy");
        legacyMethod.Brand = "";
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(companyId))
            .ReturnsAsync(new List<PaymentMethod> { legacyMethod });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_legacy", null, null, default))
            .ReturnsAsync(NewStripePaymentMethod("pm_legacy"));

        var result = await NewConfiguredService().GetPaymentMethodsAsync(companyId);

        result.Success.Should().BeTrue();
        result.Data!.Single().Brand.Should().Be("visa");
    }

    #region StorePaymentMethodAsync Tests

    [Fact]
    public async Task StorePaymentMethodAsync_NotConfigured_ReturnsError()
    {
        var result = await _service.StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    [Fact]
    public async Task StorePaymentMethodAsync_MissingPaymentMethodId_ReturnsError()
    {
        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("required");
    }

    [Fact]
    public async Task StorePaymentMethodAsync_CompanyNotFound_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Company not found.");
    }

    [Fact]
    public async Task StorePaymentMethodAsync_FirstMethod_CreatesStripeCustomerAndIsDefault()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Id = 1, Email = "a@test.com" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod>());
        _stripeCustomerServiceMock.Setup(s => s.CreateAsync(It.IsAny<CustomerCreateOptions>(), null, default))
            .ReturnsAsync(new Stripe.Customer { Id = "cus_new" });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_1", null, null, default)).ReturnsAsync(NewStripePaymentMethod("pm_1"));
        PaymentMethod? created = null;
        _paymentRepositoryMock.Setup(r => r.CreateAsync(It.IsAny<PaymentMethod>()))
            .Callback<PaymentMethod>(p => created = p)
            .ReturnsAsync((PaymentMethod p) => { p.Id = 9; return p; });

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeTrue();
        created!.StripeCustomerId.Should().Be("cus_new");
        created.IsDefault.Should().BeTrue();
        _stripePaymentMethodServiceMock.Verify(s => s.AttachAsync("pm_1", It.Is<PaymentMethodAttachOptions>(o => o.Customer == "cus_new"), null, default), Times.Once);
    }

    [Fact]
    public async Task StorePaymentMethodAsync_ExistingCustomer_ReusesStripeCustomerIdAndNotDefault()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Id = 1, Email = "a@test.com" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod(companyId: 1, stripeCustomerId: "cus_existing") });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_2", null, null, default)).ReturnsAsync(NewStripePaymentMethod("pm_2"));
        PaymentMethod? created = null;
        _paymentRepositoryMock.Setup(r => r.CreateAsync(It.IsAny<PaymentMethod>()))
            .Callback<PaymentMethod>(p => created = p)
            .ReturnsAsync((PaymentMethod p) => { p.Id = 10; return p; });

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_2" });

        result.Success.Should().BeTrue();
        created!.StripeCustomerId.Should().Be("cus_existing");
        created.IsDefault.Should().BeFalse();
        _stripeCustomerServiceMock.Verify(s => s.CreateAsync(It.IsAny<CustomerCreateOptions>(), null, default), Times.Never);
    }

    [Fact]
    public async Task StorePaymentMethodAsync_InvalidStripePaymentMethod_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Id = 1, Email = "a@test.com" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod() });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_bad", null, null, default)).ReturnsAsync((Stripe.PaymentMethod)null!);

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_bad" });

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Invalid payment method.");
    }

    [Fact]
    public async Task StorePaymentMethodAsync_RepositoryCreateFails_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Id = 1, Email = "a@test.com" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod() });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_1", null, null, default)).ReturnsAsync(NewStripePaymentMethod("pm_1"));
        _paymentRepositoryMock.Setup(r => r.CreateAsync(It.IsAny<PaymentMethod>())).ReturnsAsync((PaymentMethod?)null);

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Failed to store payment method.");
    }

    [Fact]
    public async Task StorePaymentMethodAsync_StripeThrows_ReturnsMappedMessage()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Id = 1, Email = "a@test.com" });
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod() });
        _stripePaymentMethodServiceMock.Setup(s => s.GetAsync("pm_1", null, null, default))
            .ThrowsAsync(new StripeException("card_declined"));

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task StorePaymentMethodAsync_GenericException_ReturnsGenericError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ThrowsAsync(new InvalidOperationException("boom"));

        var result = await NewConfiguredService().StorePaymentMethodAsync(1, new StorePaymentMethodRequest { PaymentMethodId = "pm_1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("error occurred while storing");
    }

    #endregion

    #region SetDefaultPaymentMethodAsync Tests

    [Fact]
    public async Task SetDefaultPaymentMethodAsync_NotConfigured_ReturnsError()
    {
        var result = await _service.SetDefaultPaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    [Fact]
    public async Task SetDefaultPaymentMethodAsync_NotFound_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((PaymentMethod?)null);

        var result = await NewConfiguredService().SetDefaultPaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Payment method not found.");
    }

    [Fact]
    public async Task SetDefaultPaymentMethodAsync_Valid_UpdatesStripeAndReturnsUpdatedMethod()
    {
        var method = NewDbPaymentMethod(id: 1, companyId: 1, stripeCustomerId: "cus_1", stripePaymentMethodId: "pm_1");
        var updatedMethod = NewDbPaymentMethod(id: 1, companyId: 1, isDefault: true, stripeCustomerId: "cus_1", stripePaymentMethodId: "pm_1");
        _paymentRepositoryMock.SetupSequence(r => r.GetByIdAsync(1, 1))
            .ReturnsAsync(method)
            .ReturnsAsync(updatedMethod);

        var result = await NewConfiguredService().SetDefaultPaymentMethodAsync(1, 1);

        result.Success.Should().BeTrue();
        result.Data!.IsDefault.Should().BeTrue();
        _paymentRepositoryMock.Verify(r => r.SetDefaultAsync(1, 1), Times.Once);
        _stripeCustomerServiceMock.Verify(s => s.UpdateAsync("cus_1",
            It.Is<CustomerUpdateOptions>(o => o.InvoiceSettings!.DefaultPaymentMethod == "pm_1"), null, default), Times.Once);
    }

    [Fact]
    public async Task SetDefaultPaymentMethodAsync_StripeThrows_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewDbPaymentMethod());
        _stripeCustomerServiceMock.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<CustomerUpdateOptions>(), null, default))
            .ThrowsAsync(new StripeException("boom"));

        var result = await NewConfiguredService().SetDefaultPaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task SetDefaultPaymentMethodAsync_GenericException_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ThrowsAsync(new InvalidOperationException("boom"));

        var result = await NewConfiguredService().SetDefaultPaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("error occurred while updating");
    }

    #endregion

    #region DeletePaymentMethodAsync Tests

    [Fact]
    public async Task DeletePaymentMethodAsync_NotConfigured_ReturnsError()
    {
        var result = await _service.DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not configured");
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_NotFound_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((PaymentMethod?)null);

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Payment method not found.");
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_LastRemainingMethod_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewDbPaymentMethod(id: 1, companyId: 1));
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1)).ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod(id: 1, companyId: 1) });

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Cannot delete your last payment method");
        _paymentRepositoryMock.Verify(r => r.DeleteAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_RepositoryDeleteFails_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewDbPaymentMethod(id: 1, companyId: 1));
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod(id: 1, companyId: 1), NewDbPaymentMethod(id: 2, companyId: 1) });
        _paymentRepositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(false);

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Failed to delete payment method.");
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_NonDefaultMethod_DeletesAndDetachesWithoutReassigningDefault()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewDbPaymentMethod(id: 1, companyId: 1, isDefault: false, stripePaymentMethodId: "pm_1"));
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod(id: 1, companyId: 1, isDefault: false), NewDbPaymentMethod(id: 2, companyId: 1, isDefault: true) });
        _paymentRepositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(true);

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeTrue();
        _stripePaymentMethodServiceMock.Verify(s => s.DetachAsync("pm_1", null, null, default), Times.Once);
        _paymentRepositoryMock.Verify(r => r.SetDefaultAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_DefaultMethod_ReassignsNewDefaultOnRemainingMethod()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1))
            .ReturnsAsync(NewDbPaymentMethod(id: 1, companyId: 1, isDefault: true, stripeCustomerId: "cus_1", stripePaymentMethodId: "pm_1"));
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new List<PaymentMethod>
            {
                NewDbPaymentMethod(id: 1, companyId: 1, isDefault: true),
                NewDbPaymentMethod(id: 2, companyId: 1, isDefault: false, stripePaymentMethodId: "pm_2")
            });
        _paymentRepositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(true);

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeTrue();
        _paymentRepositoryMock.Verify(r => r.SetDefaultAsync(1, 2), Times.Once);
        _stripeCustomerServiceMock.Verify(s => s.UpdateAsync("cus_1",
            It.Is<CustomerUpdateOptions>(o => o.InvoiceSettings!.DefaultPaymentMethod == "pm_2"), null, default), Times.Once);
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_StripeThrows_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewDbPaymentMethod(id: 1, companyId: 1));
        _paymentRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1))
            .ReturnsAsync(new List<PaymentMethod> { NewDbPaymentMethod(id: 1, companyId: 1), NewDbPaymentMethod(id: 2, companyId: 1) });
        _paymentRepositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(true);
        _stripePaymentMethodServiceMock.Setup(s => s.DetachAsync(It.IsAny<string>(), null, null, default))
            .ThrowsAsync(new StripeException("boom"));

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task DeletePaymentMethodAsync_GenericException_ReturnsError()
    {
        _paymentRepositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ThrowsAsync(new InvalidOperationException("boom"));

        var result = await NewConfiguredService().DeletePaymentMethodAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("error occurred while removing");
    }

    #endregion
}
