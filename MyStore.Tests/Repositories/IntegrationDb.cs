using Dapper;
using Npgsql;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Helpers for the DB-integration tests, which run only inside the integration-tests workflow
/// (it provisions an ephemeral Postgres, applies the dbproj-mystore migrations, and exports
/// <c>MYSTORE_TEST_DB</c> + <c>RUN_DB_INTEGRATION_TESTS</c>).
///
/// The connection string is read from <c>MYSTORE_TEST_DB</c> rather than
/// <c>ConnectionStrings__DefaultConnection</c> because the repository test classes null the latter
/// in their constructors to exercise the "no connection string" contract. Each integration test
/// calls <see cref="UseForRepositories"/> to point the repository under test at the test DB before
/// constructing it.
///
/// Seed rows use fresh companies per test (SERIAL ids), so tests are isolated by tenant id without
/// needing truncation between runs.
/// </summary>
internal static class IntegrationDb
{
    public static string ConnectionString =>
        System.Environment.GetEnvironmentVariable("MYSTORE_TEST_DB")
        ?? throw new System.InvalidOperationException(
            "MYSTORE_TEST_DB is not set — DB integration tests must run via the integration-tests workflow.");

    /// <summary>Point the repositories (which read ConnectionStrings__DefaultConnection) at the test DB.</summary>
    public static void UseForRepositories() =>
        System.Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", ConnectionString);

    public static async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>Insert a company and return its id. slug is NOT NULL + UNIQUE (migration 035).</summary>
    public static Task<int> SeedCompanyAsync(NpgsqlConnection conn)
    {
        var key = System.Guid.NewGuid().ToString("N");
        return conn.ExecuteScalarAsync<int>(
            @"INSERT INTO company (email, status, trial_start_date, trial_end_date, subscription_tier, created_date, slug)
              VALUES (@email, 'active', NOW(), NOW() + INTERVAL '14 days', 'trial', NOW(), @slug)
              RETURNING id",
            new { email = $"co-{key}@example.test", slug = $"co-{key}" });
    }

    /// <summary>Insert a user for the company and return its id (used as trade_in.created_by).</summary>
    public static Task<int> SeedUserAsync(NpgsqlConnection conn, int companyId) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO ""user"" (company_id, email, first_name, last_name)
              VALUES (@companyId, @email, 'Test', 'User')
              RETURNING id",
            new { companyId, email = $"user-{System.Guid.NewGuid():N}@example.test" });

    /// <summary>Insert a customer for the company and return its id.</summary>
    public static Task<int> SeedCustomerAsync(NpgsqlConnection conn, int companyId) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO customer (company_id, first_name, last_name, email, created_date)
              VALUES (@companyId, 'Cust', 'Omer', @email, NOW())
              RETURNING id",
            new { companyId, email = $"cust-{System.Guid.NewGuid():N}@example.test" });

    /// <summary>Insert a location for the company and return its id. Required FK for game_inventory.</summary>
    public static Task<int> SeedLocationAsync(NpgsqlConnection conn, int companyId) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO location (company_id, name, is_primary, created_date)
              VALUES (@companyId, @name, true, NOW())
              RETURNING id",
            new { companyId, name = $"loc-{System.Guid.NewGuid():N}" });

    /// <summary>
    /// Insert a game_encyclopedia row and return its id (string PK). Pass <paramref name="releaseDate"/>
    /// to reproduce the Npgsql 6+ behavior of mapping a non-null `date` column to System.DateOnly --
    /// Dapper can't auto-convert that into a DateTime?-typed row property without an explicit SQL cast
    /// (see InventoryRepository's release_date::timestamp casts), and a null release_date here never
    /// exercises that path.
    /// </summary>
    public static async Task<string> SeedGameAsync(NpgsqlConnection conn, DateTime? releaseDate = null)
    {
        var id = $"game-{System.Guid.NewGuid():N}";
        await conn.ExecuteAsync(
            @"INSERT INTO game_encyclopedia (id, title, console, genre, release_date)
              VALUES (@id, @title, 'Test Console', 'Test Genre', @releaseDate)",
            new { id, title = $"Test Game {id}", releaseDate });
        return id;
    }

    /// <summary>Insert a game_inventory row at the given location and return its id.</summary>
    public static Task<int> SeedInventoryItemAsync(NpgsqlConnection conn, int companyId, int locationId, decimal sellPrice = 19.99m) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO game_inventory (company_id, location_id, quantity, sell_price, buy_price, condition, added_date)
              VALUES (@companyId, @locationId, 5, @sellPrice, 10.00, 'Good', NOW())
              RETURNING id",
            new { companyId, locationId, sellPrice });

    /// <summary>Insert an active percentage promotion for the company and return its id.</summary>
    public static Task<int> SeedPromotionAsync(NpgsqlConnection conn, int companyId, int createdByUserId) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO promotion (company_id, name, type, discount_percent, scope, start_date, is_active, created_by)
              VALUES (@companyId, '10% Off', 'percentage', 10, 'store_wide', NOW() - INTERVAL '1 day', true, @createdByUserId)
              RETURNING id",
            new { companyId, createdByUserId });

    /// <summary>Insert a subscription for the company and return its id. Required FK for subscription_addon.</summary>
    public static Task<int> SeedSubscriptionAsync(NpgsqlConnection conn, int companyId) =>
        conn.ExecuteScalarAsync<int>(
            @"INSERT INTO subscription (company_id, stripe_subscription_id, stripe_customer_id, status, created_date)
              VALUES (@companyId, @stripeSubscriptionId, @stripeCustomerId, 'active', NOW())
              RETURNING id",
            new
            {
                companyId,
                stripeSubscriptionId = $"sub_{System.Guid.NewGuid():N}",
                stripeCustomerId = $"cus_{System.Guid.NewGuid():N}",
            });
}
