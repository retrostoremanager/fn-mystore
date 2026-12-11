using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using MyStore.Services;

namespace MyStore.Functions;

/// <summary>
/// Timer-triggered function for the store-sale price aggregation sent to GameDB (RSM-2).
/// This is the one intended cross-tenant read; see <see cref="StoreSalePriceService"/>.
/// It logs counts only, never a companyId: naming the stores behind cross-store figures would
/// undo the anonymity the job exists to keep.
/// </summary>
public class StoreSalePriceFunctions
{
    private readonly IStoreSalePriceService _storeSalePriceService;
    private readonly ILogger _logger;

    public StoreSalePriceFunctions(
        IStoreSalePriceService storeSalePriceService,
        ILoggerFactory loggerFactory)
    {
        _storeSalePriceService = storeSalePriceService;
        _logger = loggerFactory.CreateLogger<StoreSalePriceFunctions>();
    }

    /// <summary>
    /// Runs daily at 6:00 AM UTC, clear of the 9:00-10:00 trial jobs.
    /// </summary>
    [Function("StoreSalePriceAggregation")]
    public async Task Run(
        [TimerTrigger("0 0 6 * * *")] TimerInfo timerInfo)
    {
        _logger.LogInformation("Store-sale price aggregation job started at {Time}", DateTime.UtcNow);

        var result = await _storeSalePriceService.RunAsync();

        _logger.LogInformation(
            "Store-sale price aggregation job completed. Skipped {Skipped}, aborted {Aborted}, companies read {CompaniesRead}, samples {Samples}, qualifying rows {QualifyingRows}, accepted {Accepted}, rejected {Rejected}, withdrawn {Withdrawn}, withdrawals failed {WithdrawalsFailed}.",
            result.Skipped, result.Aborted, result.CompaniesRead, result.Samples, result.QualifyingRows,
            result.Accepted, result.Rejected, result.Withdrawn, result.WithdrawalsFailed);
    }
}
