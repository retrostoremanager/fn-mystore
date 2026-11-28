using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="SubscriptionAddOnRepository"/>. Real integration tests against an
/// ephemeral Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern.
///
/// Guards against a regression where subscription_addon didn't exist in prod at all
/// (migration 068 was never applied there) -- found 2026-11-28 auditing the full table list.
/// </summary>
[Collection("ConnectionStringEnv")]
public class SubscriptionAddOnRepositoryTests
{
    private static SubscriptionAddOn NewAddOn(int subscriptionId, string addonType = "lot_scanner") => new()
    {
        SubscriptionId = subscriptionId,
        AddonType = addonType,
        StripeSubscriptionItemId = $"si_{Guid.NewGuid():N}",
        StripePriceId = $"price_{Guid.NewGuid():N}",
        Status = "active",
        CreatedDate = DateTime.UtcNow,
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidAddOn_ReturnsWithId()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();

        var created = await repo.CreateAsync(NewAddOn(subscriptionId));

        created.Should().NotBeNull();
        created!.Id.Should().BeGreaterThan(0);
    }

    [IntegrationFact]
    public async Task CreateAsync_DuplicateAddonTypeOnSameSubscription_Throws()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();
        await repo.CreateAsync(NewAddOn(subscriptionId));

        var act = async () => await repo.CreateAsync(NewAddOn(subscriptionId));

        await act.Should().ThrowAsync<Npgsql.PostgresException>();
    }

    [IntegrationFact]
    public async Task GetBySubscriptionIdAndTypeAsync_ReturnsMatchingRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();
        await repo.CreateAsync(NewAddOn(subscriptionId));

        var fetched = await repo.GetBySubscriptionIdAndTypeAsync(subscriptionId, "lot_scanner");

        fetched.Should().NotBeNull();
        fetched!.Status.Should().Be("active");
    }

    [IntegrationFact]
    public async Task GetBySubscriptionIdAndTypeAsync_NoMatch_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();

        (await repo.GetBySubscriptionIdAndTypeAsync(subscriptionId, "lot_scanner")).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetBySubscriptionIdAsync_ReturnsAllAddOnsForThatSubscription()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var otherSubscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();
        await repo.CreateAsync(NewAddOn(subscriptionId, "lot_scanner"));
        await repo.CreateAsync(NewAddOn(otherSubscriptionId, "lot_scanner"));

        var found = (await repo.GetBySubscriptionIdAsync(subscriptionId)).ToList();

        found.Should().ContainSingle();
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingAddOn_UpdatesStatus()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var subscriptionId = await IntegrationDb.SeedSubscriptionAsync(conn, companyId);
        var repo = new SubscriptionAddOnRepository();
        var created = await repo.CreateAsync(NewAddOn(subscriptionId));

        created!.Status = "canceled";
        var updated = await repo.UpdateAsync(created);

        updated.Should().NotBeNull();
        var fetched = await repo.GetBySubscriptionIdAndTypeAsync(subscriptionId, "lot_scanner");
        fetched!.Status.Should().Be("canceled");
    }

    [IntegrationFact]
    public async Task UpdateAsync_NotFound_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        var repo = new SubscriptionAddOnRepository();
        var ghost = NewAddOn(999999);
        ghost.Id = 999999;

        (await repo.UpdateAsync(ghost)).Should().BeNull();
    }
}
