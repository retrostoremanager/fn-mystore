using MyStore.Models;

namespace MyStore.Services;

/// <summary>
/// Aggregates store sale prices across all companies and sends them to GameDB (RSM-2).
/// </summary>
public interface IStoreSalePriceService
{
    /// <summary>
    /// Runs the job once: reads, aggregates, stores, sends and withdraws. Returns counts only.
    /// </summary>
    Task<StoreSalePriceRunResult> RunAsync();
}
