using Dapper;
using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="RoleRepository"/>. Real integration tests against an ephemeral
/// Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern. The 4 system roles
/// (Owner/Manager/Employee/Cashier, company_id NULL) and the permission catalog are seeded
/// once by migration 031 -- these tests only verify they're visible and shaped as expected,
/// not re-seed them.
/// </summary>
[Collection("ConnectionStringEnv")]
public class RoleRepositoryTests
{
    [IntegrationFact]
    public async Task GetForCompanyAsync_IncludesSystemRolesAndCompanysOwnRoles()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        await repo.CreateAsync(new Role { Name = $"Custom-{Guid.NewGuid():N}" }, companyId);

        var roles = await repo.GetForCompanyAsync(companyId);

        roles.Should().Contain(r => r.Name == "Owner" && r.CompanyId == null);
        roles.Should().Contain(r => r.CompanyId == companyId);
    }

    [IntegrationFact]
    public async Task GetForCompanyAsync_SystemRole_HasPermissionsPopulated()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();

        var roles = await repo.GetForCompanyAsync(companyId);

        var owner = roles.Should().ContainSingle(r => r.Name == "Owner").Subject;
        owner.Permissions.Should().Contain("inventory.view");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_SystemRole_VisibleToAnyCompany()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var owner = (await repo.GetForCompanyAsync(companyId)).Single(r => r.Name == "Owner");

        var fetched = await repo.GetByIdAsync(owner.Id, companyId);

        fetched.Should().NotBeNull();
        fetched!.Name.Should().Be("Owner");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_OtherCompanysRole_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"Custom-{Guid.NewGuid():N}" }, companyA);

        (await repo.GetByIdAsync(created.Id, companyB)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetAllPermissionsAsync_ReturnsSeededPermissions()
    {
        IntegrationDb.UseForRepositories();
        var repo = new RoleRepository();

        var permissions = await repo.GetAllPermissionsAsync();

        permissions.Should().Contain(p => p.Name == "inventory.view");
    }

    [IntegrationFact]
    public async Task CreateAsync_NewRole_ScopedToCompany()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var name = $"Stockroom-{Guid.NewGuid():N}";

        var created = await repo.CreateAsync(new Role { Name = name, Description = "Stockroom staff" }, companyId);

        created.Id.Should().BeGreaterThan(0);
        created.CompanyId.Should().Be(companyId);
        created.IsSystemRole.Should().BeFalse();
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingRole_UpdatesNameAndDescription()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"Before-{Guid.NewGuid():N}" }, companyId);

        var updated = await repo.UpdateAsync(created.Id, "After", "New description", companyId);

        updated.Should().NotBeNull();
        updated!.Name.Should().Be("After");
        updated.Description.Should().Be("New description");
    }

    [IntegrationFact]
    public async Task UpdateAsync_SystemRole_CannotBeUpdatedByACompany()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var owner = (await repo.GetForCompanyAsync(companyId)).Single(r => r.Name == "Owner");

        (await repo.UpdateAsync(owner.Id, "Hacked", null, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task AssignPermissionsAsync_ThenGetForCompany_ReflectsAssignedPermissions()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"Limited-{Guid.NewGuid():N}" }, companyId);

        await repo.AssignPermissionsAsync(created.Id, new[] { "inventory.view", "sales.view" });

        var fetched = await repo.GetByIdAsync(created.Id, companyId);
        fetched!.Permissions.Should().BeEquivalentTo(new[] { "inventory.view", "sales.view" });
    }

    [IntegrationFact]
    public async Task AssignPermissionsAsync_CalledAgain_ReplacesPreviousAssignment()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"Shifting-{Guid.NewGuid():N}" }, companyId);
        await repo.AssignPermissionsAsync(created.Id, new[] { "inventory.view" });

        await repo.AssignPermissionsAsync(created.Id, new[] { "sales.view" });

        var fetched = await repo.GetByIdAsync(created.Id, companyId);
        fetched!.Permissions.Should().BeEquivalentTo(new[] { "sales.view" });
    }

    [IntegrationFact]
    public async Task DeleteAsync_RoleWithNoAssignedUsers_RemovesIt()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"Deletable-{Guid.NewGuid():N}" }, companyId);

        (await repo.DeleteAsync(created.Id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task DeleteAsync_RoleWithAssignedUser_ReturnsFalseAndDoesNotDelete()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var userId = await IntegrationDb.SeedUserAsync(conn, companyId);
        var repo = new RoleRepository();
        var created = await repo.CreateAsync(new Role { Name = $"InUse-{Guid.NewGuid():N}" }, companyId);
        await conn.ExecuteAsync(
            "INSERT INTO user_role (user_id, role_id) VALUES (@userId, @roleId)",
            new { userId, roleId = created.Id });

        (await repo.DeleteAsync(created.Id, companyId)).Should().BeFalse();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().NotBeNull();
    }
}
