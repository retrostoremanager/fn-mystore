using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="SubscriptionRepository"/>. Real integration tests against an
/// ephemeral Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern.
/// </summary>
[Collection("ConnectionStringEnv")]
public class SubscriptionRepositoryTests
{
    private static Subscription NewSubscription(int companyId) => new()
    {
        CompanyId = companyId,
        StripeSubscriptionId = $"sub_{Guid.NewGuid():N}",
        StripeCustomerId = $"cus_{Guid.NewGuid():N}",
        StripePriceId = "price_test_123",
        Status = "active",
        CurrentPeriodStart = DateTime.UtcNow,
        CurrentPeriodEnd = DateTime.UtcNow.AddMonths(1),
        CancelAtPeriodEnd = false,
        CreatedDate = DateTime.UtcNow,
    };

    [IntegrationFact]
    public async Task CreateAsync_ValidSubscription_ReturnsWithId()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();

        var created = await repo.CreateAsync(NewSubscription(companyId));

        created.Should().NotBeNull();
        created!.Id.Should().BeGreaterThan(0);
    }

    [IntegrationFact]
    public async Task CreateAsync_DuplicateStripeSubscriptionId_Throws()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();
        var subscription = NewSubscription(companyId);
        await repo.CreateAsync(subscription);

        var duplicate = NewSubscription(companyId);
        duplicate.StripeSubscriptionId = subscription.StripeSubscriptionId;

        var act = async () => await repo.CreateAsync(duplicate);

        await act.Should().ThrowAsync<Npgsql.PostgresException>();
    }

    [IntegrationFact]
    public async Task GetByStripeSubscriptionIdAsync_ReturnsMatchingRow()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();
        var subscription = NewSubscription(companyId);
        await repo.CreateAsync(subscription);

        var fetched = await repo.GetByStripeSubscriptionIdAsync(subscription.StripeSubscriptionId);

        fetched.Should().NotBeNull();
        fetched!.CompanyId.Should().Be(companyId);
    }

    [IntegrationFact]
    public async Task GetByStripeSubscriptionIdAsync_NoMatch_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        var repo = new SubscriptionRepository();

        (await repo.GetByStripeSubscriptionIdAsync($"sub_{Guid.NewGuid():N}")).Should().BeNull();
    }

    [IntegrationFact]
    public async Task GetByCompanyIdAsync_MultipleRows_ReturnsMostRecent()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();
        await repo.CreateAsync(NewSubscription(companyId));
        var second = NewSubscription(companyId);
        await repo.CreateAsync(second);

        var fetched = await repo.GetByCompanyIdAsync(companyId);

        fetched.Should().NotBeNull();
        fetched!.StripeSubscriptionId.Should().Be(second.StripeSubscriptionId);
    }

    [IntegrationFact]
    public async Task UpdateAsync_ExistingSubscription_UpdatesStatusAndCancelFlag()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();
        var created = await repo.CreateAsync(NewSubscription(companyId));

        created!.Status = "canceled";
        created.CancelAtPeriodEnd = true;
        var updated = await repo.UpdateAsync(created);

        updated.Should().NotBeNull();
        var fetched = await repo.GetByStripeSubscriptionIdAsync(created.StripeSubscriptionId);
        fetched!.Status.Should().Be("canceled");
        fetched.CancelAtPeriodEnd.Should().BeTrue();
    }

    [IntegrationFact]
    public async Task UpdateAsync_NotFound_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new SubscriptionRepository();
        var ghost = NewSubscription(companyId);
        ghost.Id = 999999;

        (await repo.UpdateAsync(ghost)).Should().BeNull();
    }
}
