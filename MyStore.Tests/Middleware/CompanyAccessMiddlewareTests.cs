using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Functions.Middleware;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Tests.Helpers;
using Xunit;

namespace MyStore.Tests.Middleware;

/// <summary>
/// Tests for <see cref="CompanyAccessMiddleware"/>.
///
/// Unlike the other three middleware classes, every "allow" path here is reachable in a unit
/// test: it checks context.Features.Get&lt;JwtPrincipalFeature&gt;() and the billing-exempt
/// function-name set BEFORE ever calling context.GetHttpRequestDataAsync() (confirmed
/// elsewhere in this test project to throw outside the real SDK pipeline) -- that call only
/// happens inside ReturnForbidden, so only the two "blocked" (403) paths are untestable here.
/// </summary>
public class CompanyAccessMiddlewareTests
{
    private static FunctionContext NewContextWithCompany(int companyId, string functionName)
    {
        var context = TestHelpers.CreateMockFunctionContextWithJwt(companyId);
        Mock.Get(context).Setup(c => c.FunctionDefinition.Name).Returns(functionName);
        return context;
    }

    private static CompanyAccessMiddleware NewMiddleware(Company? company, IEnumerable<PaymentMethod>? paymentMethods = null)
    {
        var companyRepoMock = new Mock<ICompanyRepository>();
        companyRepoMock.Setup(r => r.GetByIdAsync(It.IsAny<int>())).ReturnsAsync(company);
        var paymentRepoMock = new Mock<IPaymentRepository>();
        paymentRepoMock.Setup(r => r.GetByCompanyIdAsync(It.IsAny<int>()))
            .ReturnsAsync(paymentMethods ?? Enumerable.Empty<PaymentMethod>());

        var services = new ServiceCollection();
        services.AddSingleton(companyRepoMock.Object);
        services.AddSingleton(paymentRepoMock.Object);
        var provider = services.BuildServiceProvider();

        return new CompanyAccessMiddleware(provider, NullLogger<CompanyAccessMiddleware>.Instance);
    }

    private static Company ActiveNonTrialCompany() => new()
    {
        Id = 1,
        Status = "Active",
        SubscriptionTier = "Premium",
        TrialEndDate = DateTime.UtcNow.AddDays(-30),
    };

    [Fact]
    public async Task Invoke_NoJwtFeature_CallsNextWithoutCheckingCompany()
    {
        var featuresMock = new Mock<IInvocationFeatures>();
        featuresMock.Setup(f => f.Get<JwtPrincipalFeature>()).Returns((JwtPrincipalFeature?)null);
        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.Features).Returns(featuresMock.Object);
        var context = contextMock.Object;
        var middleware = NewMiddleware(company: null);
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Theory]
    [InlineData("GetTrialStatus")]
    [InlineData("GetPaymentMethods")]
    [InlineData("StorePaymentMethod")]
    [InlineData("SetDefaultPaymentMethod")]
    [InlineData("DeletePaymentMethod")]
    public async Task Invoke_BillingExemptFunction_CallsNextEvenForSuspendedCompany(string functionName)
    {
        var context = NewContextWithCompany(1, functionName);
        var middleware = NewMiddleware(new Company { Id = 1, Status = "Suspended" });
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_CompanyNotFound_CallsNext()
    {
        var context = NewContextWithCompany(1, "GetInventory");
        var middleware = NewMiddleware(company: null);
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_ActiveCompanyNotOnTrial_CallsNext()
    {
        var context = NewContextWithCompany(1, "GetInventory");
        var middleware = NewMiddleware(ActiveNonTrialCompany());
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_TrialNotYetExpired_CallsNextEvenWithoutPaymentMethod()
    {
        var context = NewContextWithCompany(1, "GetInventory");
        var company = new Company { Id = 1, Status = "Active", SubscriptionTier = "Trial", TrialEndDate = DateTime.UtcNow.AddDays(5) };
        var middleware = NewMiddleware(company);
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_TrialExpiredButHasPaymentMethod_CallsNext()
    {
        var context = NewContextWithCompany(1, "GetInventory");
        var company = new Company { Id = 1, Status = "Active", SubscriptionTier = "Trial", TrialEndDate = DateTime.UtcNow.AddDays(-1) };
        var middleware = NewMiddleware(company, new[] { new PaymentMethod { Id = 1, CompanyId = 1 } });
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }
}
