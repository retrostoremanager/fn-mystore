namespace MyStore.Services;

/// <summary>
/// Configuration for the daily store-sale price job that sends aggregates to GameDB (RSM-2).
/// Read from configuration (GameDbStoreSales__BaseUrl, GameDbStoreSales__FunctionKey, ...).
/// </summary>
public class StoreSalePriceOptions
{
    public const string SectionName = "GameDbStoreSales";

    public const int DefaultWindowDays = 180;

    /// <summary>
    /// Hard floor for <see cref="MinDistinctStores"/>: no row backed by fewer stores is ever stored or sent,
    /// so configuration cannot publish one tenant's prices.
    /// </summary>
    public const int MinDistinctStoresFloor = 3;

    /// <summary>
    /// GameDB API base URL, ending in /api (e.g. https://gamedb-func-dev.azurewebsites.net/api).
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// GameDB function key for writes. Sent only in the x-functions-key header; never logged.
    /// </summary>
    public string FunctionKey { get; set; } = string.Empty;

    /// <summary>Minimum number of sales for a (game, bucket) to qualify. Values below 1 count as 1.</summary>
    public int MinSampleSize { get; set; } = 5;

    /// <summary>Minimum number of distinct stores (companies) for a (game, bucket) to qualify. Values below 3 count as 3 and a warning is logged each run.</summary>
    public int MinDistinctStores { get; set; } = 3;

    /// <summary>Look-back window in days. Values below 1 count as 180.</summary>
    public int WindowDays { get; set; } = DefaultWindowDays;

    /// <summary>
    /// Whether the job can run: both the base URL and the function key are set.
    /// </summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(FunctionKey);

    public int EffectiveMinSampleSize => Math.Max(1, MinSampleSize);

    public int EffectiveMinDistinctStores => Math.Max(MinDistinctStoresFloor, MinDistinctStores);

    public int EffectiveWindowDays => WindowDays < 1 ? DefaultWindowDays : WindowDays;
}
