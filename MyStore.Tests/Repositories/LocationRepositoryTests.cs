using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="LocationRepository"/>, which calls the Postgres stored functions
/// location_create/location_update/location_delete/location_get_by_company_id. Real
/// integration tests against an ephemeral Postgres -- see <see cref="CompanyRepositoryTests"/>
/// for the pattern.
/// </summary>
[Collection("ConnectionStringEnv")]
public class LocationRepositoryTests
{
    private static Location NewLocation(int companyId, string name, bool isPrimary = false) => new()
    {
        CompanyId = companyId,
        Name = name,
        Address = "1 Main St",
        City = "Springfield",
        State = "IL",
        ZipCode = "62701",
        Phone = "555-0100",
        Timezone = "America/Chicago",
        IsPrimary = isPrimary,
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidLocation_PersistsAllFields()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();

        var id = await repo.CreateAsync(NewLocation(companyId, "Main Store", isPrimary: true));

        id.Should().BeGreaterThan(0);
        var fetched = await repo.GetByIdAsync(id, companyId);
        fetched.Should().NotBeNull();
        fetched!.Name.Should().Be("Main Store");
        fetched.Timezone.Should().Be("America/Chicago");
        fetched.IsPrimary.Should().BeTrue();
    }

    [IntegrationFact]
    public async Task CreateAsync_SecondPrimary_DemotesTheFirst()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        var firstId = await repo.CreateAsync(NewLocation(companyId, "First", isPrimary: true));

        await repo.CreateAsync(NewLocation(companyId, "Second", isPrimary: true));

        var first = await repo.GetByIdAsync(firstId, companyId);
        first!.IsPrimary.Should().BeFalse();
    }

    [IntegrationFact]
    public async Task GetByCompanyIdAsync_ReturnsPrimaryFirst()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        await repo.CreateAsync(NewLocation(companyId, "Secondary"));
        await repo.CreateAsync(NewLocation(companyId, "Primary", isPrimary: true));

        var all = (await repo.GetByCompanyIdAsync(companyId)).ToList();

        all.Should().HaveCount(2);
        all[0].Name.Should().Be("Primary");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_DifferentCompany_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        var id = await repo.CreateAsync(NewLocation(companyA, "Isolated"));

        (await repo.GetByIdAsync(id, companyB)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingLocation_UpdatesFields()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        var id = await repo.CreateAsync(NewLocation(companyId, "Before"));

        var toUpdate = NewLocation(companyId, "After");
        toUpdate.Id = id;
        toUpdate.Timezone = "America/New_York";
        (await repo.UpdateAsync(toUpdate)).Should().BeTrue();

        var fetched = await repo.GetByIdAsync(id, companyId);
        fetched!.Name.Should().Be("After");
        fetched.Timezone.Should().Be("America/New_York");
    }

    [IntegrationFact]
    public async Task UpdateAsync_NotFound_ReturnsFalse()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        var ghost = NewLocation(companyId, "Ghost");
        ghost.Id = 999999;

        (await repo.UpdateAsync(ghost)).Should().BeFalse();
    }

    [IntegrationFact]
    public async Task DeleteAsync_ExistingLocation_RemovesIt()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();
        var id = await repo.CreateAsync(NewLocation(companyId, "ToDelete"));

        (await repo.DeleteAsync(id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(id, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task DeleteAsync_NotFound_ReturnsFalse()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new LocationRepository();

        (await repo.DeleteAsync(999999, companyId)).Should().BeFalse();
    }
}
