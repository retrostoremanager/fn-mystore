using Dapper;
using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Npgsql;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="StoreSalePriceRepository"/> (RSM-2).
///
/// The data-access methods are covered by <c>[IntegrationFact]</c> tests that run against an
/// ephemeral Postgres seeded from the <c>retrostoremanager/dbproj-mystore</c> migrations -- same
/// pattern as <see cref="SalesRepositoryTests"/>. Those run only in the integration-tests workflow,
/// which exports <c>RUN_DB_INTEGRATION_TESTS</c> and <c>MYSTORE_TEST_DB</c>; in ordinary unit runs
/// they are skipped. The plain <c>[Fact]</c> tests cover the connection-string contract.
/// </summary>
[Collection("ConnectionStringEnv")]
public class StoreSalePriceRepositoryTests
{
    [Fact]
    public void Constructor_NoConnectionStringEnvVar_Throws()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);
        Environment.SetEnvironmentVariable("PostgresConnectionString", null);

        Action act = () => _ = new StoreSalePriceRepository();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Connection string*");
    }

    [IntegrationFact]
    public async Task GetSaleSamplesAsync_ReturnsOnlyThatCompanysInWindowSamplesWithGameDbId()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var gameDbIdA = Random.Shared.Next(1_000_000, 2_000_000);
        var gameDbIdB = gameDbIdA + 1;
        var since = DateTime.UtcNow.AddDays(-30);

        var companyA = await IntegrationDb.SeedCompanyAsync(conn);
        var companyB = await IntegrationDb.SeedCompanyAsync(conn);

        // Company A: an in-window sale of a GameDB-linked item (the one expected sample), an older
        // sale of the same item, and an in-window sale of an item with no GameDB id.
        var itemA = await SeedLinkedItemAsync(conn, companyA, gameDbIdA, hasBox: true);
        var unlinkedA = await SeedLinkedItemAsync(conn, companyA, null, hasBox: false);
        await SeedSaleAsync(conn, companyA, itemA, 24.99m, DateTime.UtcNow.AddDays(-1));
        await SeedSaleAsync(conn, companyA, itemA, 11.00m, DateTime.UtcNow.AddDays(-60));
        await SeedSaleAsync(conn, companyA, unlinkedA, 9.00m, DateTime.UtcNow.AddDays(-1));

        // Company B: an in-window sale of its own GameDB-linked item.
        var itemB = await SeedLinkedItemAsync(conn, companyB, gameDbIdB, hasBox: false);
        await SeedSaleAsync(conn, companyB, itemB, 30.00m, DateTime.UtcNow.AddDays(-1));

        var repo = new StoreSalePriceRepository();
        var samples = await repo.GetSaleSamplesAsync(companyA, since);

        var sample = samples.Should().ContainSingle().Subject;
        sample.GamedbGameId.Should().Be(gameDbIdA);
        sample.HasGame.Should().BeTrue();
        sample.HasBox.Should().BeTrue();
        sample.HasInstructions.Should().BeFalse();
        sample.UnitPrice.Should().Be(24.99m);
    }

    [IntegrationFact]
    public async Task Aggregates_UpsertGetAndDelete_RoundTrip()
    {
        IntegrationDb.UseForRepositories();
        var gameDbId = Random.Shared.Next(2_000_000, 3_000_000);
        var computedAt = new DateTime(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc);
        var repo = new StoreSalePriceRepository();
        var row = new StoreSalePriceAggregate
        {
            GamedbGameId = gameDbId,
            BucketCode = "complete",
            WindowDays = 180,
            MedianCents = 3000,
            P25Cents = 2000,
            P75Cents = 4000,
            SampleSize = 5,
            DistinctStoreCount = 3,
            ComputedAt = computedAt
        };

        await repo.UpsertAggregatesAsync(new[] { row });
        row.MedianCents = 3100;
        row.P75Cents = 4100;
        await repo.UpsertAggregatesAsync(new[] { row });

        var stored = (await repo.GetAggregatesAsync()).Where(r => r.GamedbGameId == gameDbId).ToList();
        stored.Should().ContainSingle();
        stored[0].MedianCents.Should().Be(3100);
        stored[0].P75Cents.Should().Be(4100);
        stored[0].ComputedAt.ToUniversalTime().Should().Be(computedAt);

        await repo.DeleteAggregateAsync(gameDbId, "complete", 180);

        (await repo.GetAggregatesAsync()).Should().NotContain(r => r.GamedbGameId == gameDbId);
    }

    private static async Task<int> SeedLinkedItemAsync(NpgsqlConnection conn, int companyId, int? gameDbGameId, bool hasBox)
    {
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var itemId = await IntegrationDb.SeedInventoryItemAsync(conn, companyId, locationId);
        await conn.ExecuteAsync(
            @"UPDATE game_inventory SET gamedb_game_id = @gameDbGameId, has_game = true, has_box = @hasBox, has_instructions = false
              WHERE id = @itemId",
            new { gameDbGameId, hasBox, itemId });
        return itemId;
    }

    private static async Task SeedSaleAsync(NpgsqlConnection conn, int companyId, int inventoryItemId, decimal unitPrice, DateTime saleDateUtc)
    {
        var customerId = await IntegrationDb.SeedCustomerAsync(conn, companyId);
        var saleId = await conn.ExecuteScalarAsync<int>(
            @"INSERT INTO sale (company_id, customer_id, subtotal, tax, total_amount, payment_method, sale_date)
              VALUES (@companyId, @customerId, @unitPrice, 0, @unitPrice, 'Cash', @saleDate)
              RETURNING id",
            new { companyId, customerId, unitPrice, saleDate = DateTime.SpecifyKind(saleDateUtc, DateTimeKind.Unspecified) });
        await conn.ExecuteAsync(
            @"INSERT INTO sale_item (sale_id, inventory_item_id, quantity, unit_price, total_price)
              VALUES (@saleId, @inventoryItemId, 1, @unitPrice, @unitPrice)",
            new { saleId, inventoryItemId, unitPrice });
    }
}
