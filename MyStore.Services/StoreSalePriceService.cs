using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyStore.Models;
using MyStore.Repositories;

namespace MyStore.Services;

/// <summary>
/// Daily store-sale price job (RSM-2): aggregates game sale prices across all stores and sends the
/// anonymous figures to GameDB's store-sale ingest endpoint.
///
/// <para><b>Aggregation rule.</b></para>
/// <list type="bullet">
/// <item>Input: every <c>sale_item</c> line of a sale whose <c>sale_date</c> is on or after
/// <c>now(UTC) - WindowDays days</c> and whose <c>game_inventory</c> item has a <c>gamedb_game_id</c>.</item>
/// <item>Bucket from (has_game, has_box, has_instructions): game only = <c>cart_disc_only</c>;
/// game + manual = <c>cart_disc_and_manual</c>; game + box = <c>cart_disc_and_case</c>;
/// game + box + manual = <c>complete</c>; box only = <c>case_only</c>; manual only = <c>manual_only</c>.
/// Any other combination (no flags, or box + manual without the game) is skipped.</item>
/// <item>Price: <c>cents = round(unit_price * 100, MidpointRounding.AwayFromZero)</c>. <c>unit_price</c> is the
/// price before promotions (discounts sit in <c>sale_item.discount_amount</c> and are not subtracted).
/// Lines with <c>unit_price &lt;= 0</c> are skipped.</item>
/// <item>Each <c>sale_item</c> line is one sample whatever its <c>quantity</c>.</item>
/// <item>Samples are grouped by (gamedb_game_id, bucket).</item>
/// <item>p25, median and p75 use linear interpolation over the sorted cents: rank <c>h = (n-1)*p</c>,
/// value <c>x[floor h] + (h - floor h)*(x[ceil h] - x[floor h])</c> (as Postgres <c>percentile_cont</c> and
/// Excel <c>PERCENTILE.INC</c>), each rounded to whole cents with <c>MidpointRounding.AwayFromZero</c>.</item>
/// <item><c>sampleSize</c> is the number of samples; <c>distinctStoreCount</c> is the number of distinct
/// companies that contributed (a store is a company).</item>
/// <item>A row qualifies only when <c>sampleSize &gt;= MinSampleSize</c> and
/// <c>distinctStoreCount &gt;= MinDistinctStores</c>. MinSampleSize has a floor of 1 sale; MinDistinctStores
/// has a hard floor of 3 stores (<see cref="StoreSalePriceOptions.MinDistinctStoresFloor"/>), and a lower
/// configured value logs a warning each run. Rows that do not qualify are never stored or sent.</item>
/// </list>
///
/// <para><b>Cross-tenant read.</b> This is the one intended cross-tenant read. <c>sale</c> and
/// <c>game_inventory</c> are under forced RLS, so the job lists company ids and reads each company
/// through its own <see cref="TenantConnection"/>. The company id is used only to open that read;
/// distinct stores are counted with the loop index, an opaque per-run counter. Company ids never
/// reach the aggregate rows, the stored table, the payload or the logs. If any company's read fails
/// the run stops before anything is stored, sent or withdrawn.</para>
///
/// <para>Unlike AGENTS.md's usual guidance, no log message here includes a companyId: logging which
/// stores fed the cross-store figures would undo the anonymity the job exists to keep.</para>
/// </summary>
public class StoreSalePriceService : IStoreSalePriceService
{
    public const int MaxRowsPerRequest = 1000;
    public const string FunctionKeyHeader = "x-functions-key";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly ICompanyRepository _companyRepository;
    private readonly IStoreSalePriceRepository _storeSalePriceRepository;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly StoreSalePriceOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StoreSalePriceService> _logger;

    public StoreSalePriceService(
        ICompanyRepository companyRepository,
        IStoreSalePriceRepository storeSalePriceRepository,
        IHttpClientFactory httpClientFactory,
        IOptions<StoreSalePriceOptions> options,
        TimeProvider timeProvider,
        ILogger<StoreSalePriceService> logger)
    {
        _companyRepository = companyRepository;
        _storeSalePriceRepository = storeSalePriceRepository;
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<StoreSalePriceRunResult> RunAsync()
    {
        var result = new StoreSalePriceRunResult();
        if (!_options.IsConfigured)
        {
            _logger.LogWarning("GameDB store-sale price settings not configured. Skipping.");
            result.Skipped = true;
            return result;
        }

        if (_options.MinDistinctStores < StoreSalePriceOptions.MinDistinctStoresFloor)
        {
            _logger.LogWarning(
                "GameDB store-sale MinDistinctStores {Configured} is below the floor of {Floor}; using the floor.",
                _options.MinDistinctStores,
                StoreSalePriceOptions.MinDistinctStoresFloor);
        }

        var windowDays = _options.EffectiveWindowDays;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var sinceUtc = now.AddDays(-windowDays);

        var companyIds = await _companyRepository.GetAllIdsAsync();
        var samples = new List<(int StoreIndex, StoreSaleSample Sample)>();
        for (var storeIndex = 0; storeIndex < companyIds.Count; storeIndex++)
        {
            IReadOnlyList<StoreSaleSample> companySamples;
            try
            {
                companySamples = await _storeSalePriceRepository.GetSaleSamplesAsync(companyIds[storeIndex], sinceUtc);
            }
            catch (Exception ex)
            {
                // Only the exception type is logged: the message could carry tenant details.
                _logger.LogError(
                    "Store-sale price job aborted: a store's sales read failed ({ExceptionType}). Nothing was stored, sent or withdrawn.",
                    ex.GetType().Name);
                result.Aborted = true;
                return result;
            }

            foreach (var sample in companySamples)
            {
                samples.Add((storeIndex, sample));
            }
        }

        result.CompaniesRead = companyIds.Count;
        result.Samples = samples.Count;

        var rows = Aggregate(samples, windowDays, now);
        result.QualifyingRows = rows.Count;

        if (rows.Count > 0)
        {
            await _storeSalePriceRepository.UpsertAggregatesAsync(rows);
        }

        var baseUrl = _options.BaseUrl.TrimEnd('/');
        await SendAsync(baseUrl, rows, result);
        await WithdrawAsync(baseUrl, rows, windowDays, result);

        return result;
    }

    /// <summary>
    /// Maps the inventory completeness flags to a GameDB game bucket code, or null when the
    /// combination has no bucket ("manual" is RSM's has_instructions).
    /// </summary>
    public static string? MapBucket(bool hasGame, bool hasBox, bool hasInstructions) =>
        (hasGame, hasBox, hasInstructions) switch
        {
            (true, false, false) => "cart_disc_only",
            (true, false, true) => "cart_disc_and_manual",
            (true, true, false) => "cart_disc_and_case",
            (true, true, true) => "complete",
            (false, true, false) => "case_only",
            (false, false, true) => "manual_only",
            _ => null
        };

    private List<StoreSalePriceAggregate> Aggregate(
        List<(int StoreIndex, StoreSaleSample Sample)> samples, int windowDays, DateTime computedAt)
    {
        var minSampleSize = _options.EffectiveMinSampleSize;
        var minDistinctStores = _options.EffectiveMinDistinctStores;

        return samples
            .Where(s => s.Sample.UnitPrice > 0)
            .Select(s => new
            {
                s.StoreIndex,
                s.Sample.GamedbGameId,
                Bucket = MapBucket(s.Sample.HasGame, s.Sample.HasBox, s.Sample.HasInstructions),
                Cents = (int)Math.Round(s.Sample.UnitPrice * 100m, MidpointRounding.AwayFromZero)
            })
            .Where(s => s.Bucket != null)
            .GroupBy(s => (s.GamedbGameId, Bucket: s.Bucket!))
            .Select(g =>
            {
                var sorted = g.Select(s => s.Cents).OrderBy(c => c).ToList();
                return new StoreSalePriceAggregate
                {
                    GamedbGameId = g.Key.GamedbGameId,
                    BucketCode = g.Key.Bucket,
                    WindowDays = windowDays,
                    P25Cents = Percentile(sorted, 0.25m),
                    MedianCents = Percentile(sorted, 0.5m),
                    P75Cents = Percentile(sorted, 0.75m),
                    SampleSize = sorted.Count,
                    DistinctStoreCount = g.Select(s => s.StoreIndex).Distinct().Count(),
                    ComputedAt = computedAt
                };
            })
            .Where(r => r.SampleSize >= minSampleSize && r.DistinctStoreCount >= minDistinctStores)
            .OrderBy(r => r.GamedbGameId)
            .ThenBy(r => r.BucketCode, StringComparer.Ordinal)
            .ToList();
    }

    private static int Percentile(List<int> sorted, decimal p)
    {
        var h = (sorted.Count - 1) * p;
        var lower = (int)Math.Floor(h);
        var upper = (int)Math.Ceiling(h);
        var value = sorted[lower] + (h - lower) * (sorted[upper] - sorted[lower]);
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private async Task SendAsync(string baseUrl, List<StoreSalePriceAggregate> rows, StoreSalePriceRunResult result)
    {
        var client = _httpClientFactory.CreateClient();
        foreach (var batch in rows.Chunk(MaxRowsPerRequest))
        {
            var body = new StoreSalePriceIngestRequest
            {
                Rows = batch.Select(r => new StoreSalePriceIngestRow
                {
                    GameId = r.GamedbGameId,
                    Bucket = r.BucketCode,
                    MedianCents = r.MedianCents,
                    P25Cents = r.P25Cents,
                    P75Cents = r.P75Cents,
                    SampleSize = r.SampleSize,
                    DistinctStoreCount = r.DistinctStoreCount,
                    WindowDays = r.WindowDays,
                    ComputedAt = DateTime.SpecifyKind(r.ComputedAt, DateTimeKind.Utc)
                }).ToList()
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/pricing/store-sales")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            request.Headers.Add(FunctionKeyHeader, _options.FunctionKey);

            try
            {
                using var response = await client.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    _logger.LogWarning("GameDB store-sale ingest batch failed with status {StatusCode}.", (int)response.StatusCode);
                    continue;
                }

                var json = await response.Content.ReadAsStringAsync();
                var ingest = JsonSerializer.Deserialize<StoreSalePriceIngestResponse>(json, JsonOptions);
                result.Accepted += ingest?.Accepted?.Count ?? 0;
                result.Rejected += ingest?.Rejected?.Count ?? 0;
            }
            catch (Exception ex)
            {
                // Status only: no URL, headers or body, so the key and payload never reach the logs.
                _logger.LogWarning("GameDB store-sale ingest batch failed ({ExceptionType}).", ex.GetType().Name);
            }
        }
    }

    private async Task WithdrawAsync(
        string baseUrl, List<StoreSalePriceAggregate> qualifyingRows, int windowDays, StoreSalePriceRunResult result)
    {
        var qualifying = qualifyingRows.Select(r => (r.GamedbGameId, r.BucketCode)).ToHashSet();
        var localRows = await _storeSalePriceRepository.GetAggregatesAsync();
        var client = _httpClientFactory.CreateClient();

        foreach (var row in localRows)
        {
            if (qualifying.Contains((row.GamedbGameId, row.BucketCode)))
            {
                if (row.WindowDays != windowDays)
                {
                    // This run's send already overwrote GameDB's one row for the (game, bucket).
                    await _storeSalePriceRepository.DeleteAggregateAsync(row.GamedbGameId, row.BucketCode, row.WindowDays);
                }
                continue;
            }

            var url = $"{baseUrl}/games/{row.GamedbGameId}/pricing/store-sales/{Uri.EscapeDataString(row.BucketCode)}";
            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            request.Headers.Add(FunctionKeyHeader, _options.FunctionKey);

            try
            {
                using var response = await client.SendAsync(request);
                if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
                {
                    await _storeSalePriceRepository.DeleteAggregateAsync(row.GamedbGameId, row.BucketCode, row.WindowDays);
                    result.Withdrawn++;
                }
                else
                {
                    // The local row stays so the next run retries the withdrawal.
                    _logger.LogWarning("GameDB store-sale withdrawal failed with status {StatusCode}.", (int)response.StatusCode);
                    result.WithdrawalsFailed++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("GameDB store-sale withdrawal failed ({ExceptionType}).", ex.GetType().Name);
                result.WithdrawalsFailed++;
            }
        }
    }

    private sealed class StoreSalePriceIngestRequest
    {
        [JsonPropertyName("rows")]
        public List<StoreSalePriceIngestRow> Rows { get; set; } = new();
    }

    private sealed class StoreSalePriceIngestRow
    {
        [JsonPropertyName("gameId")] public int GameId { get; set; }
        [JsonPropertyName("bucket")] public string Bucket { get; set; } = string.Empty;
        [JsonPropertyName("medianCents")] public int MedianCents { get; set; }
        [JsonPropertyName("p25Cents")] public int P25Cents { get; set; }
        [JsonPropertyName("p75Cents")] public int P75Cents { get; set; }
        [JsonPropertyName("sampleSize")] public int SampleSize { get; set; }
        [JsonPropertyName("distinctStoreCount")] public int DistinctStoreCount { get; set; }
        [JsonPropertyName("windowDays")] public int WindowDays { get; set; }
        [JsonPropertyName("computedAt")] public DateTime ComputedAt { get; set; }
    }

    private sealed class StoreSalePriceIngestResponse
    {
        public List<JsonElement>? Accepted { get; set; }
        public List<JsonElement>? Rejected { get; set; }
    }
}
