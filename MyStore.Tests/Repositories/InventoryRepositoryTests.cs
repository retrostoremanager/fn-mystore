using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="InventoryRepository"/>.
///
/// The repository instantiates <see cref="Npgsql.NpgsqlConnection"/> directly from a connection
/// string read out of the environment, so the data-access methods are covered by real integration
/// tests (the <c>[IntegrationFact]</c> ones below) that run against an ephemeral Postgres seeded
/// from the <c>retrostoremanager/dbproj-mystore</c> migrations -- same pattern as
/// <see cref="CompanyRepositoryTests"/>. Those run only in the integration-tests workflow, which
/// exports <c>RUN_DB_INTEGRATION_TESTS</c> and <c>MYSTORE_TEST_DB</c>; in ordinary unit runs they
/// are skipped.
///
/// These specifically guard against a regression where the hand-written SQL referenced columns
/// (price, cost, created_date) that don't exist on game_inventory -- the real columns are
/// sell_price, buy_price, added_date. A mocked unit test can't catch a wrong column name; only a
/// real round trip against the actual schema can.
/// </summary>
[Collection("ConnectionStringEnv")]
public class InventoryRepositoryTests
{
    private static InventoryItem NewItem(int companyId, int locationId, string? gameId = null, string? name = null, string? category = null) => new()
    {
        CompanyId = companyId,
        LocationId = locationId,
        Name = name ?? "",
        Category = category ?? "",
        Quantity = 3,
        SellPrice = 59.99m,
        BuyPrice = 25.00m,
        Condition = "Good",
        Game = gameId == null ? null : new Game { Id = gameId },
        Notes = "integration test item",
    };

    [IntegrationFact]
    public async Task CreateAsync_ThenGetByIdAsync_RoundTripsSellAndBuyPrice()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, gameId));

        created.Id.Should().BeGreaterThan(0);

        var fetched = await repo.GetByIdAsync(created.Id, companyId);

        fetched.Should().NotBeNull();
        fetched!.SellPrice.Should().Be(59.99m);
        fetched.BuyPrice.Should().Be(25.00m);
        fetched.Quantity.Should().Be(3);
        fetched.Condition.Should().Be("Good");
        fetched.LocationId.Should().Be(locationId);
    }

    [IntegrationFact]
    public async Task GetAllAsync_ReturnsCreatedItemWithPrices()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId));

        var all = await repo.GetAllAsync(companyId);

        var match = all.Should().ContainSingle(i => i.Id == created.Id).Subject;
        match.SellPrice.Should().Be(59.99m);
        match.BuyPrice.Should().Be(25.00m);
    }

    [IntegrationFact]
    public async Task UpdateAsync_ChangesSellAndBuyPrice()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId));

        var update = NewItem(companyId, locationId);
        update.SellPrice = 74.99m;
        update.BuyPrice = 30.00m;
        var updated = await repo.UpdateAsync(created.Id, update, companyId);

        updated.Should().NotBeNull();
        updated!.SellPrice.Should().Be(74.99m);
        updated.BuyPrice.Should().Be(30.00m);
    }

    // Regression: CreateAsync/UpdateAsync's hand-written SQL never included the name/category
    // columns, so a shop's own item name and category were silently dropped on every create and
    // update -- the API response looked right (returned the in-memory object) but a re-read from
    // the DB showed it was never actually persisted. Only a real round trip against the actual
    // schema catches a column missing from an INSERT/UPDATE list; a mocked unit test can't.
    [IntegrationFact]
    public async Task CreateAsync_WithNameAndCategory_PersistsBothFields()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, name: "SNES Console (Model 1)", category: "Console"));

        var fetched = await repo.GetByIdAsync(created.Id, companyId);

        fetched!.Name.Should().Be("SNES Console (Model 1)");
        fetched.Category.Should().Be("Console");
    }

    [IntegrationFact]
    public async Task UpdateAsync_ChangesNameAndCategory_PersistsBothFields()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, name: "Old Name", category: "Old Category"));

        var update = NewItem(companyId, locationId, name: "New Name", category: "New Category");
        await repo.UpdateAsync(created.Id, update, companyId);

        var fetched = await repo.GetByIdAsync(created.Id, companyId);

        fetched!.Name.Should().Be("New Name");
        fetched.Category.Should().Be("New Category");
    }

    [IntegrationFact]
    public async Task SearchAsync_ByGameTitle_ReturnsItemWithPrices()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, gameId));

        var results = await repo.SearchAsync("Test Game", companyId);

        var match = results.Should().ContainSingle(i => i.Id == created.Id).Subject;
        match.SellPrice.Should().Be(59.99m);
        match.BuyPrice.Should().Be(25.00m);
    }

    [IntegrationFact]
    public async Task DeleteAsync_ExistingItem_RemovesIt()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId));

        (await repo.DeleteAsync(created.Id, companyId)).Should().BeTrue();
        (await repo.GetByIdAsync(created.Id, companyId)).Should().BeNull();
    }

    // Regression: Npgsql maps a non-null Postgres `date` column to System.DateOnly, which Dapper
    // can't auto-convert into InventoryItemRow.GameReleaseDate (DateTime?) without an explicit SQL
    // cast. GameRepository already cast release_date::timestamp; InventoryRepository's four queries
    // didn't, so GetAllAsync/GetByIdAsync/SearchAsync/FindByCompanyGameConditionAsync threw
    // "Error parsing column ... DateOnly" for any item linked to a game with a release date --
    // i.e. nearly every real game. A null release_date (the prior SeedGameAsync default) never
    // exercised this, which is exactly why no test had caught it.
    [IntegrationFact]
    public async Task GetAllAsync_GameHasReleaseDate_MapsWithoutThrowing()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn, releaseDate: new DateTime(1995, 3, 11));

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, gameId));

        var all = await repo.GetAllAsync(companyId);
        var fetched = await repo.GetByIdAsync(created.Id, companyId);
        var found = await repo.FindByCompanyGameConditionAsync(companyId, gameId, "Good");
        var searched = await repo.SearchAsync("Test Game", companyId);

        all.Should().ContainSingle(i => i.Id == created.Id).Subject.Game!.ReleaseDate.Should().Be(new DateTime(1995, 3, 11));
        fetched!.Game!.ReleaseDate.Should().Be(new DateTime(1995, 3, 11));
        found!.Game!.ReleaseDate.Should().Be(new DateTime(1995, 3, 11));
        searched.Should().ContainSingle(i => i.Id == created.Id).Subject.Game!.ReleaseDate.Should().Be(new DateTime(1995, 3, 11));
    }

    [IntegrationFact]
    public async Task FindByCompanyGameConditionAsync_MatchingRow_ReturnsItem()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId, gameId));

        var found = await repo.FindByCompanyGameConditionAsync(companyId, gameId, "Good");

        found.Should().NotBeNull();
        found!.Id.Should().Be(created.Id);
    }

    [IntegrationFact]
    public async Task FindByCompanyGameConditionAsync_NoMatchingCondition_ReturnsNull()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn);

        var repo = new InventoryRepository();
        await repo.CreateAsync(NewItem(companyId, locationId, gameId));

        (await repo.FindByCompanyGameConditionAsync(companyId, gameId, "Mint")).Should().BeNull();
    }

    [IntegrationFact]
    public async Task UpdateQuantityAsync_PositiveChange_IncreasesQuantity()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId));

        (await repo.UpdateQuantityAsync(created.Id, 2, companyId)).Should().BeTrue();

        var fetched = await repo.GetByIdAsync(created.Id, companyId);
        fetched!.Quantity.Should().Be(5);
    }

    [IntegrationFact]
    public async Task UpdateQuantityAsync_NegativeChangeFloorsAtZero_NeverGoesNegative()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationId = await IntegrationDb.SeedLocationAsync(conn, companyId);

        var repo = new InventoryRepository();
        var created = await repo.CreateAsync(NewItem(companyId, locationId));

        (await repo.UpdateQuantityAsync(created.Id, -100, companyId)).Should().BeTrue();

        var fetched = await repo.GetByIdAsync(created.Id, companyId);
        fetched!.Quantity.Should().Be(0);
    }

    [IntegrationFact]
    public async Task UpdateQuantityAsync_NonExistentItem_ReturnsFalse()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new InventoryRepository();

        (await repo.UpdateQuantityAsync(999999, 1, companyId)).Should().BeFalse();
    }

    [IntegrationFact]
    public async Task GetLocationsForItemAsync_SameGameAtMultipleLocations_ReturnsAllLocations()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var locationA = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var locationB = await IntegrationDb.SeedLocationAsync(conn, companyId);
        var gameId = await IntegrationDb.SeedGameAsync(conn);

        var repo = new InventoryRepository();
        var itemA = await repo.CreateAsync(NewItem(companyId, locationA, gameId));
        await repo.CreateAsync(NewItem(companyId, locationB, gameId));

        var locations = await repo.GetLocationsForItemAsync(itemA.Id, companyId);

        locations.Should().HaveCount(2);
        locations.Select(l => l.LocationId).Should().Contain(new[] { locationA, locationB });
    }

    [IntegrationFact]
    public async Task GetLocationsForItemAsync_ItemNotFound_ReturnsEmptyList()
    {
        IntegrationDb.UseForRepositories();
        await using var conn = await IntegrationDb.OpenAsync();
        var companyId = await IntegrationDb.SeedCompanyAsync(conn);
        var repo = new InventoryRepository();

        var locations = await repo.GetLocationsForItemAsync(999999, companyId);

        locations.Should().BeEmpty();
    }
}
