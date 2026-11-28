using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="CustomerRepository"/>.
///
/// The repository instantiates <see cref="Npgsql.NpgsqlConnection"/> directly from a connection
/// string read out of the environment, so the data-access methods are covered by real integration
/// tests (the <c>[IntegrationFact]</c> ones below) that run against an ephemeral Postgres seeded
/// from the <c>retrostoremanager/dbproj-mystore</c> migrations -- same pattern as
/// <see cref="CompanyRepositoryTests"/>. Those run only in the integration-tests workflow, which
/// exports <c>RUN_DB_INTEGRATION_TESTS</c> and <c>MYSTORE_TEST_DB</c>; in ordinary unit runs they
/// are skipped.
/// </summary>
[Collection("ConnectionStringEnv")]
public class CustomerRepositoryTests
{
    private static Customer NewCustomer(int companyId, string email) => new()
    {
        CompanyId = companyId,
        FirstName = "Jane",
        LastName = "Doe",
        Email = email,
        Phone = "555-0100",
        Address = "123 Main St",
        City = "Springfield",
        State = "IL",
        ZipCode = "62701",
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidCustomer_ReturnsCustomerWithIdAndZeroPoints()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var email = $"jane-{Guid.NewGuid():N}@example.test";

        var created = await repo.CreateAsync(NewCustomer(companyId, email));

        created.Id.Should().BeGreaterThan(0);
        created.Email.Should().Be(email);
        created.PointsBalance.Should().Be(0);
    }

    [IntegrationFact]
    public async Task GetByIdAsync_ExistingId_ReturnsCustomer()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var created = await repo.CreateAsync(NewCustomer(companyId, $"get-{Guid.NewGuid():N}@example.test"));

        var fetched = await repo.GetByIdAsync(created.Id, companyId);

        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be(created.Id);
        fetched.FirstName.Should().Be("Jane");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_DifferentCompany_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var created = await repo.CreateAsync(NewCustomer(companyA, $"iso-{Guid.NewGuid():N}@example.test"));

        (await repo.GetByIdAsync(created.Id, companyB)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetByEmailAsync_CaseInsensitive_ReturnsCustomer()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var email = $"MixedCase-{Guid.NewGuid():N}@Example.Test";
        var created = await repo.CreateAsync(NewCustomer(companyId, email));

        var fetched = await repo.GetByEmailAsync(email.ToUpperInvariant(), companyId);

        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be(created.Id);
    }

    [IntegrationFact]
    public async Task GetAllAsync_ReturnsOnlyCompanysCustomersOrderedByName()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var zoe = NewCustomer(companyA, $"zoe-{Guid.NewGuid():N}@example.test");
        zoe.FirstName = "Zoe"; zoe.LastName = "Adams";
        var amy = NewCustomer(companyA, $"amy-{Guid.NewGuid():N}@example.test");
        amy.FirstName = "Amy"; amy.LastName = "Baker";
        await repo.CreateAsync(zoe);
        await repo.CreateAsync(amy);
        await repo.CreateAsync(NewCustomer(companyB, $"other-{Guid.NewGuid():N}@example.test"));

        var all = await repo.GetAllAsync(companyA);

        all.Should().HaveCount(2);
        all.Should().OnlyContain(c => c.CompanyId == companyA);
        all[0].LastName.Should().Be("Adams");
        all[1].LastName.Should().Be("Baker");
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingCustomer_UpdatesFieldsAndReturnsRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var created = await repo.CreateAsync(NewCustomer(companyId, $"upd-{Guid.NewGuid():N}@example.test"));

        created.Phone = "555-9999";
        created.City = "Decatur";
        var updated = await repo.UpdateAsync(created.Id, created, companyId);

        updated.Should().NotBeNull();
        updated!.Phone.Should().Be("555-9999");
        updated.City.Should().Be("Decatur");
    }

    [IntegrationFact]
    public async Task UpdateAsync_NotFound_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();

        (await repo.UpdateAsync(999999, NewCustomer(companyId, "ghost@example.test"), companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task DeleteAsync_ExistingCustomer_RemovesRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var created = await repo.CreateAsync(NewCustomer(companyId, $"del-{Guid.NewGuid():N}@example.test"));

        (await repo.DeleteAsync(created.Id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task SearchAsync_MatchesAcrossNameEmailAndPhone()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        var target = NewCustomer(companyId, $"findme-{Guid.NewGuid():N}@example.test");
        target.FirstName = "Unique123";
        await repo.CreateAsync(target);
        await repo.CreateAsync(NewCustomer(companyId, $"other-{Guid.NewGuid():N}@example.test"));

        var results = await repo.SearchAsync("unique123", companyId);

        results.Should().ContainSingle(c => c.Email == target.Email);
    }

    [IntegrationFact]
    public async Task SearchAsync_BlankTerm_ReturnsAllCustomers()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new CustomerRepository();
        await repo.CreateAsync(NewCustomer(companyId, $"blank-{Guid.NewGuid():N}@example.test"));

        var results = await repo.SearchAsync("   ", companyId);

        results.Should().HaveCount(1);
    }
}
