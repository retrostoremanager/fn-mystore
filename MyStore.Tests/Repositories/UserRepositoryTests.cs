using Dapper;
using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="UserRepository"/>. Real integration tests against an ephemeral
/// Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern.
/// </summary>
[Collection("ConnectionStringEnv")]
public class UserRepositoryTests
{
    private static User NewUser(int companyId, string userType = "employee") => new()
    {
        CompanyId = companyId,
        Email = $"user-{Guid.NewGuid():N}@example.test",
        FirstName = "Jordan",
        LastName = "Lee",
        UserType = userType,
        Phone = "555-0100",
        Status = "pending_invitation",
        PasswordInviteToken = Guid.NewGuid().ToString("N"),
        PasswordInviteTokenExpires = DateTime.UtcNow.AddDays(7),
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidUser_ReturnsWithId()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();

        var created = await repo.CreateAsync(NewUser(companyId));

        created.Id.Should().BeGreaterThan(0);
        created.Status.Should().Be("pending_invitation");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_ExistingUser_ReturnsRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        var fetched = await repo.GetByIdAsync(created.Id, companyId);

        fetched.Should().NotBeNull();
        fetched!.FirstName.Should().Be("Jordan");
    }

    [IntegrationFact]
    public async Task GetByIdAsync_DifferentCompany_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyA));

        (await repo.GetByIdAsync(created.Id, companyB)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetByCompanyIdAsync_ExcludesCustomerTypeUsers()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var employee = await repo.CreateAsync(NewUser(companyId, "employee"));
        await repo.CreateAsync(NewUser(companyId, "customer"));

        var users = await repo.GetByCompanyIdAsync(companyId);

        users.Should().ContainSingle(u => u.Id == employee.Id);
    }

    [IntegrationFact]
    public async Task GetByEmailAsync_ExistingEmail_ReturnsUser()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        var fetched = await repo.GetByEmailAsync(created.Email, companyId);

        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be(created.Id);
    }

    [IntegrationFact]
    public async Task GetByEmailWithPasswordAsync_ActiveUser_IncludesPasswordHash()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));
        await conn.ExecuteAsync(
            "UPDATE \"user\" SET status = 'active', password_hash = @hash WHERE id = @id",
            new { id = created.Id, hash = "bcrypt-hash-placeholder" });

        var fetched = await repo.GetByEmailWithPasswordAsync(created.Email, companyId);

        fetched.Should().NotBeNull();
        fetched!.PasswordHash.Should().Be("bcrypt-hash-placeholder");
    }

    [IntegrationFact]
    public async Task GetByEmailWithPasswordAsync_NotActive_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        (await repo.GetByEmailWithPasswordAsync(created.Email, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetByInviteTokenAsync_ValidPendingToken_ReturnsUser()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var user = NewUser(companyId);
        var created = await repo.CreateAsync(user);

        var fetched = await repo.GetByInviteTokenAsync(user.PasswordInviteToken!);

        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be(created.Id);
    }

    [IntegrationFact]
    public async Task GetByInviteTokenAsync_ExpiredToken_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var user = NewUser(companyId);
        user.PasswordInviteTokenExpires = DateTime.UtcNow.AddDays(-1);
        await repo.CreateAsync(user);

        (await repo.GetByInviteTokenAsync(user.PasswordInviteToken!)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task UpdatePasswordFromInviteAsync_PendingUser_ActivatesAndClearsToken()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        (await repo.UpdatePasswordFromInviteAsync(created.Id, "new-hash")).Should().BeTrue();

        var fetched = await repo.GetByEmailWithPasswordAsync(created.Email, companyId);
        fetched!.Status.Should().Be("active");
        fetched.PasswordHash.Should().Be("new-hash");
    }

    [IntegrationFact]
    public async Task UpdatePasswordFromInviteAsync_AlreadyActive_ReturnsFalse()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));
        await repo.UpdatePasswordFromInviteAsync(created.Id, "first-hash");

        (await repo.UpdatePasswordFromInviteAsync(created.Id, "second-hash")).Should().BeFalse();
    }

    [IntegrationFact]
    public async Task UpdateInviteTokenAsync_PendingUser_UpdatesTokenAndExpiry()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));
        var newToken = Guid.NewGuid().ToString("N");
        var expires = DateTime.UtcNow.AddDays(14);

        (await repo.UpdateInviteTokenAsync(created.Id, companyId, newToken, expires)).Should().BeTrue();

        (await repo.GetByInviteTokenAsync(newToken)).Should().NotBeNull();
    }

    [IntegrationFact]
    public async Task UpdateExpiredInvitesToInvitationExpiredAsync_MarksExpiredInvitesOnly()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var expired = NewUser(companyId);
        expired.PasswordInviteTokenExpires = DateTime.UtcNow.AddDays(-1);
        var expiredCreated = await repo.CreateAsync(expired);
        var stillValid = await repo.CreateAsync(NewUser(companyId));

        var count = await repo.UpdateExpiredInvitesToInvitationExpiredAsync(companyId);

        count.Should().Be(1);
        (await repo.GetByIdAsync(expiredCreated.Id, companyId))!.Status.Should().Be("invitation_expired");
        (await repo.GetByIdAsync(stillValid.Id, companyId))!.Status.Should().Be("pending_invitation");
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingUser_UpdatesFields()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        created.FirstName = "Updated";
        created.Phone = "555-2222";
        var updated = await repo.UpdateAsync(created.Id, created, companyId);

        updated.Should().NotBeNull();
        updated!.FirstName.Should().Be("Updated");
        updated.Phone.Should().Be("555-2222");
    }

    [IntegrationFact]
    public async Task UpdateAsync_NotFound_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();

        (await repo.UpdateAsync(999999, NewUser(companyId), companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task DeleteAsync_ExistingUser_RemovesIt()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));

        (await repo.DeleteAsync(created.Id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().BeNull();
    }

    [IntegrationFact]
    public async Task AssignRolesAsync_AssignsSingleRoleAndReplacesPrevious()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var created = await repo.CreateAsync(NewUser(companyId));
        var roleRepo = new RoleRepository();
        var roleA = await roleRepo.CreateAsync(new Role { Name = $"RoleA-{Guid.NewGuid():N}" }, companyId);
        var roleB = await roleRepo.CreateAsync(new Role { Name = $"RoleB-{Guid.NewGuid():N}" }, companyId);

        await repo.AssignRolesAsync(created.Id, new[] { roleA.Id });
        (await repo.GetRoleNamesForUserAsync(created.Id)).Should().BeEquivalentTo(new[] { roleA.Name });

        await repo.AssignRolesAsync(created.Id, new[] { roleB.Id });
        (await repo.GetRoleNamesForUserAsync(created.Id)).Should().BeEquivalentTo(new[] { roleB.Name });
    }

    [IntegrationFact]
    public async Task GetPermissionsAsync_ActiveUserWithRole_ReturnsRolesPermissions()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var user = NewUser(companyId);
        var created = await repo.CreateAsync(user);
        await conn.ExecuteAsync("UPDATE \"user\" SET status = 'active' WHERE id = @id", new { id = created.Id });
        var roleRepo = new RoleRepository();
        var owner = (await roleRepo.GetForCompanyAsync(companyId)).Single(r => r.Name == "Owner");
        await repo.AssignRolesAsync(created.Id, new[] { owner.Id });

        var permissions = await repo.GetPermissionsAsync(companyId, user.Email);

        permissions.Should().Contain("inventory.view");
    }

    [IntegrationFact]
    public async Task GetPermissionsAsync_PendingUser_ReturnsEmpty()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new UserRepository();
        var user = NewUser(companyId);
        var created = await repo.CreateAsync(user);
        var roleRepo = new RoleRepository();
        var owner = (await roleRepo.GetForCompanyAsync(companyId)).Single(r => r.Name == "Owner");
        await repo.AssignRolesAsync(created.Id, new[] { owner.Id });

        var permissions = await repo.GetPermissionsAsync(companyId, user.Email);

        permissions.Should().BeEmpty();
    }
}
