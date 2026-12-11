namespace MyStore.Models;

/// <summary>
/// One sold line read by the daily store-sale price job (RSM-2). Deliberately anonymous: it holds
/// only the GameDB id, the completeness flags and the unit price, and has no company, sale,
/// customer, user, location or item id, so nothing that identifies a store leaves the per-company read.
/// </summary>
public class StoreSaleSample
{
    public int GamedbGameId { get; set; }
    public bool HasGame { get; set; }
    public bool HasBox { get; set; }
    public bool HasInstructions { get; set; }
    public decimal UnitPrice { get; set; }
}

/// <summary>
/// A row of <c>store_sale_price_aggregate</c>: cross-store price statistics for one GameDB game,
/// bucket and look-back window. Contains no store identity.
/// </summary>
public class StoreSalePriceAggregate
{
    public int GamedbGameId { get; set; }
    public string BucketCode { get; set; } = string.Empty;
    public int WindowDays { get; set; }
    public int MedianCents { get; set; }
    public int P25Cents { get; set; }
    public int P75Cents { get; set; }
    public int SampleSize { get; set; }
    public int DistinctStoreCount { get; set; }
    public DateTime ComputedAt { get; set; }
}

/// <summary>
/// Counts from one run of the store-sale price job. Counts only, safe to log.
/// </summary>
public class StoreSalePriceRunResult
{
    public bool Skipped { get; set; }
    public bool Aborted { get; set; }
    public int CompaniesRead { get; set; }
    public int Samples { get; set; }
    public int QualifyingRows { get; set; }
    public int Accepted { get; set; }
    public int Rejected { get; set; }
    public int Withdrawn { get; set; }
    public int WithdrawalsFailed { get; set; }
}
