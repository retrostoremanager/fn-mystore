using Dapper;
using Npgsql;
using MyStore.Models;

namespace MyStore.Repositories;

public class StoreSalePriceRepository : IStoreSalePriceRepository
{
    private readonly string _connectionString;

    static StoreSalePriceRepository()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public StoreSalePriceRepository()
    {
        _connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? Environment.GetEnvironmentVariable("PostgresConnectionString")
            ?? throw new InvalidOperationException("Connection string environment variable is not set");
    }

    public async Task<IReadOnlyList<StoreSaleSample>> GetSaleSamplesAsync(int companyId, DateTime sinceUtc)
    {
        // sale and game_inventory are under forced RLS, so the read goes through a tenant
        // connection for this one company. sale_item has no company_id and is reached via sale.
        await using var connection = await TenantConnection.OpenAsync(_connectionString, companyId);
        const string sql = @"SELECT gi.gamedb_game_id, gi.has_game, gi.has_box, gi.has_instructions, si.unit_price
            FROM sale s
            JOIN sale_item si ON si.sale_id = s.id
            JOIN game_inventory gi ON gi.id = si.inventory_item_id AND gi.company_id = s.company_id
            WHERE s.company_id = @p_company_id
              AND s.sale_date >= @p_since
              AND gi.gamedb_game_id IS NOT NULL";
        // sale.sale_date is a TIMESTAMP (no time zone) written as UTC, so compare it to an
        // unspecified-kind value rather than a timestamptz.
        var rows = await connection.QueryAsync<StoreSaleSample>(sql, new
        {
            p_company_id = companyId,
            p_since = DateTime.SpecifyKind(sinceUtc, DateTimeKind.Unspecified)
        });
        return rows.ToList();
    }

    // store_sale_price_aggregate holds only anonymous cross-store figures, has no company_id and
    // is not under RLS (dbproj-mystore 073), so the methods below use a plain connection.
    public async Task<IReadOnlyList<StoreSalePriceAggregate>> GetAggregatesAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        var rows = await connection.QueryAsync<StoreSalePriceAggregate>(
            @"SELECT gamedb_game_id, bucket_code, window_days, median_cents, p25_cents, p75_cents,
                     sample_size, distinct_store_count, computed_at
              FROM store_sale_price_aggregate");
        return rows.ToList();
    }

    public async Task UpsertAggregatesAsync(IReadOnlyList<StoreSalePriceAggregate> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            @"INSERT INTO store_sale_price_aggregate (gamedb_game_id, bucket_code, window_days, median_cents,
                     p25_cents, p75_cents, sample_size, distinct_store_count, computed_at)
              VALUES (@GamedbGameId, @BucketCode, @WindowDays, @MedianCents,
                     @P25Cents, @P75Cents, @SampleSize, @DistinctStoreCount, @ComputedAt)
              ON CONFLICT (gamedb_game_id, bucket_code, window_days) DO UPDATE SET
                     median_cents = EXCLUDED.median_cents,
                     p25_cents = EXCLUDED.p25_cents,
                     p75_cents = EXCLUDED.p75_cents,
                     sample_size = EXCLUDED.sample_size,
                     distinct_store_count = EXCLUDED.distinct_store_count,
                     computed_at = EXCLUDED.computed_at",
            rows,
            transaction);
        await transaction.CommitAsync();
    }

    public async Task DeleteAggregateAsync(int gameDbGameId, string bucketCode, int windowDays)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(
            @"DELETE FROM store_sale_price_aggregate
              WHERE gamedb_game_id = @p_gamedb_game_id AND bucket_code = @p_bucket_code AND window_days = @p_window_days",
            new { p_gamedb_game_id = gameDbGameId, p_bucket_code = bucketCode, p_window_days = windowDays });
    }
}
