using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="PaymentRepository"/>. Real integration tests against an ephemeral
/// Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern.
/// </summary>
[Collection("ConnectionStringEnv")]
public class PaymentRepositoryTests
{
    private static PaymentMethod NewPaymentMethod(int companyId, bool isDefault = false) => new()
    {
        CompanyId = companyId,
        StripeCustomerId = $"cus_{Guid.NewGuid():N}",
        StripePaymentMethodId = $"pm_{Guid.NewGuid():N}",
        Brand = "visa",
        Last4 = "4242",
        ExpirationMonth = 12,
        ExpirationYear = 2030,
        IsDefault = isDefault,
        CreatedDate = DateTime.UtcNow,
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidPaymentMethod_ReturnsWithId()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();

        var created = await repo.CreateAsync(NewPaymentMethod(companyId));

        created.Should().NotBeNull();
        created!.Id.Should().BeGreaterThan(0);
    }

    [IntegrationFact]
    public async Task GetByIdAsync_ExistingId_ReturnsRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var created = await repo.CreateAsync(NewPaymentMethod(companyId));

        var fetched = await repo.GetByIdAsync(created!.Id, companyId);

        fetched.Should().NotBeNull();
        fetched!.Last4.Should().Be("4242");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_DifferentCompany_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var created = await repo.CreateAsync(NewPaymentMethod(companyA));

        (await repo.GetByIdAsync(created!.Id, companyB)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetByCompanyIdAsync_OrdersDefaultFirst()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        await repo.CreateAsync(NewPaymentMethod(companyId));
        var defaultOne = await repo.CreateAsync(NewPaymentMethod(companyId, isDefault: true));

        var all = (await repo.GetByCompanyIdAsync(companyId)).ToList();

        all.Should().HaveCount(2);
        all[0].Id.Should().Be(defaultOne!.Id);
    }

    [IntegrationFact]
    public async Task SetDefaultAsync_SwitchesDefaultToTheNewOne()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var first = await repo.CreateAsync(NewPaymentMethod(companyId, isDefault: true));
        var second = await repo.CreateAsync(NewPaymentMethod(companyId));

        await repo.SetDefaultAsync(companyId, second!.Id);

        (await repo.GetByIdAsync(first!.Id, companyId))!.IsDefault.Should().BeFalse();
        (await repo.GetByIdAsync(second.Id, companyId))!.IsDefault.Should().BeTrue();
    }

    [IntegrationFact]
    public async Task DeleteAsync_ExistingPaymentMethod_RemovesIt()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var created = await repo.CreateAsync(NewPaymentMethod(companyId));

        (await repo.DeleteAsync(created!.Id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetCompanyIdByStripeCustomerIdAsync_ReturnsMatchingCompany()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var paymentMethod = NewPaymentMethod(companyId);
        await repo.CreateAsync(paymentMethod);

        var found = await repo.GetCompanyIdByStripeCustomerIdAsync(paymentMethod.StripeCustomerId);

        found.Should().Be(companyId);
    }

    [IntegrationFact]
    public async Task GetCompanyIdByStripeCustomerIdAsync_NoMatch_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        var repo = new PaymentRepository();

        (await repo.GetCompanyIdByStripeCustomerIdAsync($"cus_{Guid.NewGuid():N}")).Should().BeNull();
    }

    [IntegrationFact]
    public async Task UpdateBrandAsync_ChangesBrand()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new PaymentRepository();
        var created = await repo.CreateAsync(NewPaymentMethod(companyId));

        await repo.UpdateBrandAsync(created!.Id, "mastercard");

        (await repo.GetByIdAsync(created.Id, companyId))!.Brand.Should().Be("mastercard");
    }
}
