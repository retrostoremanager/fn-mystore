using MyStore.Models;

namespace MyStore.Repositories;

/// <summary>
/// Data access for the daily store-sale price job (RSM-2).
/// </summary>
public interface IStoreSalePriceRepository
{
    /// <summary>
    /// Reads one company's sold lines since <paramref name="sinceUtc"/> whose inventory item has a
    /// GameDB id, through a tenant connection for that company. Returns anonymous samples only.
    /// </summary>
    Task<IReadOnlyList<StoreSaleSample>> GetSaleSamplesAsync(int companyId, DateTime sinceUtc);

    /// <summary>Gets every row of <c>store_sale_price_aggregate</c>.</summary>
    Task<IReadOnlyList<StoreSalePriceAggregate>> GetAggregatesAsync();

    /// <summary>Inserts or updates rows keyed by (gamedb_game_id, bucket_code, window_days).</summary>
    Task UpsertAggregatesAsync(IReadOnlyList<StoreSalePriceAggregate> rows);

    /// <summary>Deletes one row of <c>store_sale_price_aggregate</c>.</summary>
    Task DeleteAggregateAsync(int gameDbGameId, string bucketCode, int windowDays);
}
