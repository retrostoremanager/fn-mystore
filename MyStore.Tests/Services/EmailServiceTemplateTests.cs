using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MyStore.Models;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// Covers EmailService's private HTML/plain-text template builders via reflection -- these are
/// pure string formatting with no external dependencies, unlike SendWithRetryAsync, which calls
/// Azure's EmailClient directly and would require a real or mocked transport (not attempted here,
/// consistent with EmailServiceTests.cs's documented scope).
/// </summary>
public class EmailServiceTemplateTests
{
    // Not-configured EmailService: _emailClient is null, but the instance template methods
    // (which read only _billingBaseUrl etc., all defaulted) are still safely invocable.
    private static readonly EmailService Service = new(
        new ConfigurationBuilder().Build(), NullLogger<EmailService>.Instance);

    private static string InvokeStatic(string methodName, params object?[] args)
    {
        var method = typeof(EmailService).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, args)!;
    }

    private static string InvokeInstance(string methodName, params object?[] args)
    {
        var method = typeof(EmailService).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (string)method.Invoke(Service, args)!;
    }

    [Theory]
    [InlineData(7, "expires in 7 days")]
    [InlineData(3, "expires in 3 days")]
    [InlineData(1, "expires tomorrow")]
    public void GetTrialExpirationSubject_ReturnsExpectedSubjectPerDaysRemaining(int days, string expectedFragment)
    {
        InvokeStatic("GetTrialExpirationSubject", days).Should().Contain(expectedFragment);
    }

    [Fact]
    public void GetTrialExpirationPlainText_OneDayRemaining_SaysTomorrow()
    {
        var text = InvokeInstance("GetTrialExpirationPlainText", 1);

        text.Should().Contain("expire in tomorrow").And.Contain("billing");
    }

    [Fact]
    public void GetTrialExpirationPlainText_MultipleDaysRemaining_SaysDaysCount()
    {
        var text = InvokeInstance("GetTrialExpirationPlainText", 7);

        text.Should().Contain("expire in 7 days");
    }

    [Fact]
    public void GetTrialExpirationHtml_ContainsBillingLinkAndDaysText()
    {
        var html = InvokeInstance("GetTrialExpirationHtml", 3);

        html.Should().Contain("<html").And.Contain("3 days").And.Contain("Add Payment Method");
    }

    [Fact]
    public void GetPasswordResetPlainText_ContainsResetUrl()
    {
        var text = InvokeStatic("GetPasswordResetPlainText", "https://app.mystore.com/reset-password?token=abc123");

        text.Should().Contain("https://app.mystore.com/reset-password?token=abc123").And.Contain("1 hour");
    }

    [Fact]
    public void GetPasswordResetHtml_ContainsResetUrlAndButton()
    {
        var html = InvokeStatic("GetPasswordResetHtml", "https://app.mystore.com/reset-password?token=abc123");

        html.Should().Contain("https://app.mystore.com/reset-password?token=abc123").And.Contain("Reset Password");
    }

    [Fact]
    public void GetPlainTextContent_ContainsCompanyNameAndVerificationUrl()
    {
        var text = InvokeStatic("GetPlainTextContent", "Pixel Vault Games", "https://app.mystore.com/verify?token=xyz");

        text.Should().Contain("Pixel Vault Games").And.Contain("https://app.mystore.com/verify?token=xyz").And.Contain("24 hours");
    }

    [Fact]
    public void GetHtmlContent_ContainsCompanyNameAndVerificationUrl()
    {
        var html = InvokeStatic("GetHtmlContent", "Pixel Vault Games", "https://app.mystore.com/verify?token=xyz");

        html.Should().Contain("Pixel Vault Games").And.Contain("https://app.mystore.com/verify?token=xyz").And.Contain("Verify Email Address");
    }

    [Fact]
    public void GetUserInvitePlainText_ContainsFirstNameCompanyAndUrl()
    {
        var text = InvokeStatic("GetUserInvitePlainText", "Jamie", "Pixel Vault Games", "https://app.mystore.com/set-password?token=abc");

        text.Should().Contain("Hello Jamie").And.Contain("Pixel Vault Games").And.Contain("https://app.mystore.com/set-password?token=abc");
    }

    [Fact]
    public void GetUserInviteHtml_ContainsFirstNameCompanyAndUrl()
    {
        var html = InvokeStatic("GetUserInviteHtml", "Jamie", "Pixel Vault Games", "https://app.mystore.com/set-password?token=abc");

        html.Should().Contain("Jamie").And.Contain("Pixel Vault Games").And.Contain("Set Up Password");
    }

    [Fact]
    public void GetCustomerPortalInvitePlainText_ContainsFirstNameCompanyAndUrl()
    {
        var text = InvokeStatic("GetCustomerPortalInvitePlainText", "Jamie", "Pixel Vault Games", "https://app.mystore.com/set-password?token=abc");

        text.Should().Contain("Hello Jamie").And.Contain("Pixel Vault Games").And.Contain("7 days");
    }

    [Fact]
    public void GetCustomerPortalInviteHtml_ContainsFirstNameCompanyAndUrl()
    {
        var html = InvokeStatic("GetCustomerPortalInviteHtml", "Jamie", "Pixel Vault Games", "https://app.mystore.com/set-password?token=abc");

        html.Should().Contain("Jamie").And.Contain("Pixel Vault Games").And.Contain("Choose your password");
    }

    private static ReceiptResponse SampleReceipt(bool withTax = true, bool withOptionalFields = true) => new()
    {
        ReceiptNumber = "R-1001",
        Date = new DateTime(2026, 11, 28, 14, 30, 0),
        StoreName = "Pixel Vault Games",
        StoreAddress = withOptionalFields ? "123 Main St" : null,
        StorePhone = withOptionalFields ? "555-0100" : null,
        Items = new List<ReceiptLineItem>
        {
            new() { Name = "Chrono Trigger <SNES>", Qty = 1, UnitPrice = 45.00m, LineTotal = 45.00m },
        },
        Subtotal = 45.00m,
        TaxLabel = withTax ? "Sales Tax" : null,
        TaxRate = withTax ? 0.07m : 0m,
        TaxAmount = withTax ? 3.15m : 0m,
        Total = withTax ? 48.15m : 45.00m,
        PaymentMethod = "Cash",
        EmployeeName = withOptionalFields ? "Sam <Owner>" : null,
    };

    [Fact]
    public void GetReceiptPlainText_WithTaxAndOptionalFields_IncludesAllSections()
    {
        var text = InvokeStatic("GetReceiptPlainText", SampleReceipt());

        text.Should().Contain("Receipt #R-1001")
            .And.Contain("123 Main St")
            .And.Contain("555-0100")
            .And.Contain("Chrono Trigger <SNES>")
            .And.Contain("Sales Tax")
            .And.Contain("Served by: Sam <Owner>");
    }

    [Fact]
    public void GetReceiptPlainText_NoTaxOrOptionalFields_OmitsThoseLines()
    {
        var text = InvokeStatic("GetReceiptPlainText", SampleReceipt(withTax: false, withOptionalFields: false));

        text.Should().NotContain("Tax").And.NotContain("Served by:");
    }

    [Fact]
    public void GetReceiptHtml_EncodesItemNameAndIncludesTotals()
    {
        var html = InvokeStatic("GetReceiptHtml", SampleReceipt());

        html.Should().Contain("Chrono Trigger &lt;SNES&gt;")
            .And.Contain("Sam &lt;Owner&gt;")
            .And.NotContain("<SNES>")
            .And.Contain("123 Main St")
            .And.Contain("Thank you for your purchase!");
    }

    [Fact]
    public void GetReceiptHtml_NoTaxOrOptionalFields_OmitsThoseRows()
    {
        var html = InvokeStatic("GetReceiptHtml", SampleReceipt(withTax: false, withOptionalFields: false));

        html.Should().NotContain("Sales Tax").And.NotContain("Served by");
    }
}
