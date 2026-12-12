using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class StoreSalePriceServiceTests
{
    private const string BaseUrl = "https://gamedb.example.test/api";
    private const string FunctionKey = "test-fn-key-5d1c";
    private static readonly int[] CompanyIds = { 777001, 777002, 777003 };
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 6, 0, 0, TimeSpan.Zero);

    private static readonly string[] PayloadProperties =
    {
        "gameId", "bucket", "medianCents", "p25Cents", "p75Cents",
        "sampleSize", "distinctStoreCount", "windowDays", "computedAt"
    };

    private readonly Mock<ICompanyRepository> _companyRepositoryMock = new();
    private readonly Mock<IStoreSalePriceRepository> _repositoryMock = new();
    private readonly Mock<IHttpClientFactory> _httpClientFactoryMock = new();
    private readonly CapturingLogger _logger = new();
    private readonly StoreSalePriceOptions _options = new() { BaseUrl = BaseUrl, FunctionKey = FunctionKey };
    private readonly Dictionary<int, List<StoreSaleSample>> _samplesByCompany = new();
    private readonly Dictionary<(int, string, int), StoreSalePriceAggregate> _table = new();
    private readonly List<IReadOnlyList<StoreSalePriceAggregate>> _upserts = new();
    private readonly List<(int GameId, string Bucket, int WindowDays)> _localDeletes = new();
    private readonly List<DateTime> _sinceValues = new();
    private readonly StubHttpMessageHandler _handler;
    private HttpStatusCode _postStatus = HttpStatusCode.OK;
    private HttpStatusCode _deleteStatus = HttpStatusCode.NoContent;

    public StoreSalePriceServiceTests()
    {
        _companyRepositoryMock
            .Setup(r => r.GetAllIdsAsync())
            .ReturnsAsync(CompanyIds);

        _repositoryMock
            .Setup(r => r.GetSaleSamplesAsync(It.IsAny<int>(), It.IsAny<DateTime>()))
            .Returns((int companyId, DateTime since) =>
            {
                _sinceValues.Add(since);
                IReadOnlyList<StoreSaleSample> samples = _samplesByCompany.GetValueOrDefault(companyId) ?? new List<StoreSaleSample>();
                return Task.FromResult(samples);
            });

        // The aggregate table is simulated in memory so withdraw and retry behave like the real one.
        _repositoryMock
            .Setup(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()))
            .Returns((IReadOnlyList<StoreSalePriceAggregate> rows) =>
            {
                _upserts.Add(rows.ToList());
                foreach (var row in rows)
                {
                    _table[(row.GamedbGameId, row.BucketCode, row.WindowDays)] = row;
                }
                return Task.CompletedTask;
            });
        _repositoryMock
            .Setup(r => r.GetAggregatesAsync())
            .ReturnsAsync(() => _table.Values.ToList());
        _repositoryMock
            .Setup(r => r.DeleteAggregateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns((int gameId, string bucket, int windowDays) =>
            {
                _localDeletes.Add((gameId, bucket, windowDays));
                _table.Remove((gameId, bucket, windowDays));
                return Task.CompletedTask;
            });

        _handler = new StubHttpMessageHandler(Respond);
        _httpClientFactoryMock
            .Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(_handler, disposeHandler: false));
    }

    private StoreSalePriceService CreateService() => new(
        _companyRepositoryMock.Object,
        _repositoryMock.Object,
        _httpClientFactoryMock.Object,
        Options.Create(_options),
        new FixedTimeProvider(Now),
        _logger);

    private HttpResponseMessage Respond(CapturedRequest request)
    {
        if (request.Method == HttpMethod.Delete)
        {
            return new HttpResponseMessage(_deleteStatus);
        }

        if (_postStatus != HttpStatusCode.OK)
        {
            return new HttpResponseMessage(_postStatus) { Content = new StringContent("{\"error\":\"boom\"}") };
        }

        using var doc = JsonDocument.Parse(request.Body!);
        var accepted = doc.RootElement.GetProperty("rows").EnumerateArray()
            .Select((row, index) => new { index, gameId = row.GetProperty("gameId").GetInt32(), bucket = row.GetProperty("bucket").GetString() })
            .ToList();
        var json = JsonSerializer.Serialize(new { accepted, rejected = Array.Empty<object>() });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    /// <summary>Adds one sale line per price, spread round-robin over the given companies.</summary>
    private void AddSales(int gameId, decimal[] prices, int companyCount, bool hasGame = true, bool hasBox = false, bool hasInstructions = false)
    {
        for (var i = 0; i < prices.Length; i++)
        {
            var companyId = CompanyIds[i % companyCount];
            if (!_samplesByCompany.TryGetValue(companyId, out var list))
            {
                list = new List<StoreSaleSample>();
                _samplesByCompany[companyId] = list;
            }
            list.Add(new StoreSaleSample
            {
                GamedbGameId = gameId,
                HasGame = hasGame,
                HasBox = hasBox,
                HasInstructions = hasInstructions,
                UnitPrice = prices[i]
            });
        }
    }

    private static readonly decimal[] FivePrices = { 10m, 20m, 30m, 40m, 50m };

    private void SeedLocalRow(int gameId, string bucket, int windowDays = 180) =>
        _table[(gameId, bucket, windowDays)] = new StoreSalePriceAggregate
        {
            GamedbGameId = gameId,
            BucketCode = bucket,
            WindowDays = windowDays,
            MedianCents = 1000,
            P25Cents = 1000,
            P75Cents = 1000,
            SampleSize = 5,
            DistinctStoreCount = 3,
            ComputedAt = Now.UtcDateTime.AddDays(-1)
        };

    private List<StoreSalePriceAggregate> AllUpserted => _upserts.SelectMany(u => u).ToList();

    private List<CapturedRequest> Posts => _handler.Captured.Where(r => r.Method == HttpMethod.Post).ToList();

    private List<CapturedRequest> Deletes => _handler.Captured.Where(r => r.Method == HttpMethod.Delete).ToList();

    private static List<JsonElement> PostedRows(CapturedRequest post)
    {
        using var doc = JsonDocument.Parse(post.Body!);
        return doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [Fact]
    public async Task RunAsync_PostsOnlyQualifyingAnonymousRowsAndWithdrawsRowsThatFellBelowMinimums()
    {
        AddSales(101, FivePrices, companyCount: 3);
        AddSales(202, new[] { 10m, 20m, 30m, 40m }, companyCount: 3);
        SeedLocalRow(303, "complete");

        var result = await CreateService().RunAsync();

        // Qualifying (game, bucket) is upserted with the right bucket and percentiles.
        var row = AllUpserted.Should().ContainSingle().Subject;
        row.GamedbGameId.Should().Be(101);
        row.BucketCode.Should().Be("cart_disc_only");
        row.P25Cents.Should().Be(2000);
        row.MedianCents.Should().Be(3000);
        row.P75Cents.Should().Be(4000);
        row.SampleSize.Should().Be(5);
        row.DistinctStoreCount.Should().Be(3);

        // Only it is posted; the below-minimum game 202 is neither stored nor sent.
        var post = Posts.Should().ContainSingle().Subject;
        var posted = PostedRows(post).Should().ContainSingle().Subject;
        posted.GetProperty("gameId").GetInt32().Should().Be(101);
        posted.GetProperty("bucket").GetString().Should().Be("cart_disc_only");
        posted.GetProperty("medianCents").GetInt32().Should().Be(3000);
        posted.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(PayloadProperties);
        _table.Keys.Should().NotContain(k => k.Item1 == 202);

        // No company id anywhere in the request; key only in the header.
        foreach (var companyId in CompanyIds)
        {
            post.Body.Should().NotContain(companyId.ToString());
        }
        post.Uri.ToString().Should().Be($"{BaseUrl}/pricing/store-sales");
        post.Uri.Query.Should().NotContain("code=");
        post.FunctionKeyHeader.Should().Be(FunctionKey);

        // The stored row that no longer qualifies is withdrawn at GameDB and removed locally.
        var delete = Deletes.Should().ContainSingle().Subject;
        delete.Uri.ToString().Should().Be($"{BaseUrl}/games/303/pricing/store-sales/complete");
        delete.FunctionKeyHeader.Should().Be(FunctionKey);
        _localDeletes.Should().ContainSingle().Which.Should().Be((303, "complete", 180));
        _table.Keys.Should().BeEquivalentTo(new[] { (101, "cart_disc_only", 180) });

        result.CompaniesRead.Should().Be(3);
        result.Samples.Should().Be(9);
        result.QualifyingRows.Should().Be(1);
        result.Accepted.Should().Be(1);
        result.Rejected.Should().Be(0);
        result.Withdrawn.Should().Be(1);
        result.WithdrawalsFailed.Should().Be(0);
    }

    [Theory]
    [InlineData(true, false, false, "cart_disc_only")]
    [InlineData(true, false, true, "cart_disc_and_manual")]
    [InlineData(true, true, false, "cart_disc_and_case")]
    [InlineData(true, true, true, "complete")]
    [InlineData(false, true, false, "case_only")]
    [InlineData(false, false, true, "manual_only")]
    public async Task RunAsync_MapsCompletenessFlagsToBucket(bool hasGame, bool hasBox, bool hasInstructions, string expected)
    {
        StoreSalePriceService.MapBucket(hasGame, hasBox, hasInstructions).Should().Be(expected);

        AddSales(101, FivePrices, companyCount: 3, hasGame, hasBox, hasInstructions);

        await CreateService().RunAsync();

        AllUpserted.Should().ContainSingle().Which.BucketCode.Should().Be(expected);
        PostedRows(Posts.Single()).Single().GetProperty("bucket").GetString().Should().Be(expected);
    }

    [Fact]
    public async Task RunAsync_SkipsSamplesWithNoBucket()
    {
        StoreSalePriceService.MapBucket(false, false, false).Should().BeNull();
        StoreSalePriceService.MapBucket(false, true, true).Should().BeNull();

        AddSales(101, FivePrices, companyCount: 3);
        AddSales(101, FivePrices, companyCount: 3, hasGame: false, hasBox: false, hasInstructions: false);
        AddSales(101, FivePrices, companyCount: 3, hasGame: false, hasBox: true, hasInstructions: true);

        await CreateService().RunAsync();

        var row = AllUpserted.Should().ContainSingle().Subject;
        row.BucketCode.Should().Be("cart_disc_only");
        row.SampleSize.Should().Be(5);
        PostedRows(Posts.Single()).Should().ContainSingle();
    }

    [Fact]
    public async Task RunAsync_SkipsZeroAndNegativePrices()
    {
        AddSales(101, new[] { 10m, 20m, 30m, 40m, 50m, 0m, -5m }, companyCount: 3);

        await CreateService().RunAsync();

        var row = AllUpserted.Should().ContainSingle().Subject;
        row.SampleSize.Should().Be(5);
        row.P25Cents.Should().Be(2000);
    }

    [Fact]
    public async Task RunAsync_FourSamples_InterpolatesPercentiles()
    {
        _options.MinSampleSize = 4;
        AddSales(101, new[] { 10m, 20m, 30m, 40m }, companyCount: 3);

        await CreateService().RunAsync();

        var row = AllUpserted.Should().ContainSingle().Subject;
        row.P25Cents.Should().Be(1750);
        row.MedianCents.Should().Be(2500);
        row.P75Cents.Should().Be(3250);
        row.SampleSize.Should().Be(4);
        row.DistinctStoreCount.Should().Be(3);
    }

    [Fact]
    public async Task RunAsync_RoundsPercentilesHalfAwayFromZero()
    {
        // Sorted cents 1000, 1001, 1002, 1003, 1004, 1005: p25 rank 1.25 -> 1001.25 -> 1001,
        // median rank 2.5 -> 1002.5 -> 1003, p75 rank 3.75 -> 1003.75 -> 1004.
        AddSales(101, new[] { 10.00m, 10.01m, 10.02m, 10.03m, 10.04m, 10.05m }, companyCount: 3);

        await CreateService().RunAsync();

        var row = AllUpserted.Should().ContainSingle().Subject;
        row.P25Cents.Should().Be(1001);
        row.MedianCents.Should().Be(1003);
        row.P75Cents.Should().Be(1004);
    }

    [Fact]
    public async Task RunAsync_FourSalesFromThreeCompanies_ProducesNoRow()
    {
        AddSales(101, new[] { 10m, 20m, 30m, 40m }, companyCount: 3);

        var result = await CreateService().RunAsync();

        result.QualifyingRows.Should().Be(0);
        _repositoryMock.Verify(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()), Times.Never);
        Posts.Should().BeEmpty();
        _table.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_FiveSalesFromTwoCompanies_ProducesNoRow()
    {
        AddSales(101, FivePrices, companyCount: 2);

        var result = await CreateService().RunAsync();

        result.QualifyingRows.Should().Be(0);
        _repositoryMock.Verify(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()), Times.Never);
        Posts.Should().BeEmpty();
        _table.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_FiveSalesFromThreeCompanies_ProducesOneRow()
    {
        AddSales(101, FivePrices, companyCount: 3);

        var result = await CreateService().RunAsync();

        result.QualifyingRows.Should().Be(1);
        AllUpserted.Should().ContainSingle();
        PostedRows(Posts.Single()).Should().ContainSingle();
    }

    [Fact]
    public async Task RunAsync_LowerConfiguredMinimums_ChangeTheOutcome()
    {
        AddSales(101, new[] { 10m, 20m, 30m, 40m }, companyCount: 3);

        var defaultResult = await CreateService().RunAsync();
        defaultResult.QualifyingRows.Should().Be(0);

        _options.MinSampleSize = 4;
        var loweredResult = await CreateService().RunAsync();

        loweredResult.QualifyingRows.Should().Be(1);
        var row = AllUpserted.Should().ContainSingle().Subject;
        row.SampleSize.Should().Be(4);
        row.DistinctStoreCount.Should().Be(3);
    }

    [Fact]
    public async Task RunAsync_ZeroMinimums_SampleSizeBehavesAsOneAndStoresAsFloor()
    {
        _options.MinSampleSize = 0;
        _options.MinDistinctStores = 0;
        _options.EffectiveMinSampleSize.Should().Be(1);
        _options.EffectiveMinDistinctStores.Should().Be(3);

        AddSales(101, new[] { 10m }, companyCount: 1);
        AddSales(102, new[] { 10m, 20m, 30m }, companyCount: 3);

        await CreateService().RunAsync();

        var row = AllUpserted.Should().ContainSingle().Subject;
        row.GamedbGameId.Should().Be(102);
        row.SampleSize.Should().Be(3);
        row.DistinctStoreCount.Should().Be(3);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RunAsync_MinDistinctStoresBelowFloor_BehavesAsThreeAndWarnsOnce(int configured)
    {
        _options.MinDistinctStores = configured;
        _options.EffectiveMinDistinctStores.Should().Be(3);

        AddSales(101, FivePrices, companyCount: 2);
        AddSales(102, FivePrices, companyCount: 1);
        AddSales(103, FivePrices, companyCount: 3);

        var result = await CreateService().RunAsync();

        // Only the 3-store row is stored and sent; the 2-store and 1-store rows are not.
        result.QualifyingRows.Should().Be(1);
        AllUpserted.Should().ContainSingle().Which.GamedbGameId.Should().Be(103);
        PostedRows(Posts.Single()).Should().ContainSingle()
            .Which.GetProperty("gameId").GetInt32().Should().Be(103);
        _table.Keys.Should().BeEquivalentTo(new[] { (103, "cart_disc_only", 180) });

        var warning = _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject;
        warning.Message.Should().Be($"GameDB store-sale MinDistinctStores {configured} is below the floor of 3; using the floor.");
        warning.Values.Should().Contain($"Configured={configured}").And.Contain("Floor=3");
        AssertNoSecretsLogged();
    }

    [Fact]
    public async Task RunAsync_MinDistinctStoresAboveFloor_UsedAsConfigured()
    {
        _options.MinDistinctStores = 4;
        _options.EffectiveMinDistinctStores.Should().Be(4);
        AddSales(101, FivePrices, companyCount: 3);

        var result = await CreateService().RunAsync();

        result.QualifyingRows.Should().Be(0);
        _repositoryMock.Verify(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()), Times.Never);
        Posts.Should().BeEmpty();
        _logger.Entries.Should().NotContain(e => e.Message.Contains("floor"));
    }

    [Fact]
    public async Task RunAsync_MinDistinctStoresAtFloor_UsedAsConfigured()
    {
        _options.MinDistinctStores = 3;
        _options.EffectiveMinDistinctStores.Should().Be(3);
        AddSales(101, FivePrices, companyCount: 3);

        var result = await CreateService().RunAsync();

        result.QualifyingRows.Should().Be(1);
        AllUpserted.Should().ContainSingle().Which.DistinctStoreCount.Should().Be(3);
        PostedRows(Posts.Single()).Should().ContainSingle();
        _logger.Entries.Should().NotContain(e => e.Message.Contains("floor"));
    }

    [Fact]
    public async Task RunAsync_MinDistinctStoresBelowFloor_WithdrawsPreviouslySentRow()
    {
        _options.MinDistinctStores = 1;
        SeedLocalRow(101, "cart_disc_only");
        AddSales(101, FivePrices, companyCount: 1);

        var result = await CreateService().RunAsync();

        Posts.Should().BeEmpty();
        _repositoryMock.Verify(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()), Times.Never);
        Deletes.Should().ContainSingle().Which.Uri.ToString().Should().Be($"{BaseUrl}/games/101/pricing/store-sales/cart_disc_only");
        _localDeletes.Should().ContainSingle().Which.Should().Be((101, "cart_disc_only", 180));
        _table.Should().BeEmpty();
        result.Withdrawn.Should().Be(1);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(180, 180)]
    [InlineData(0, 180)]
    [InlineData(-7, 180)]
    public async Task RunAsync_PassesWindowCutoffAndStampsWindowDays(int configured, int expected)
    {
        _options.WindowDays = configured;
        AddSales(101, FivePrices, companyCount: 3);

        await CreateService().RunAsync();

        _sinceValues.Should().HaveCount(3).And.OnlyContain(s => s == Now.UtcDateTime.AddDays(-expected));
        AllUpserted.Single().WindowDays.Should().Be(expected);
        PostedRows(Posts.Single()).Single().GetProperty("windowDays").GetInt32().Should().Be(expected);
    }

    [Fact]
    public async Task RunAsync_DefaultOptions_UsesOneHundredEightyDayWindow()
    {
        var defaults = new StoreSalePriceOptions();
        defaults.WindowDays.Should().Be(180);
        defaults.MinSampleSize.Should().Be(5);
        defaults.MinDistinctStores.Should().Be(3);

        await CreateService().RunAsync();

        _sinceValues.Should().OnlyContain(s => s == Now.UtcDateTime.AddDays(-180));
    }

    [Fact]
    public async Task RunAsync_Payload_HasOnlyDocumentedFieldsAndNoCompanyIds()
    {
        _options.BaseUrl = BaseUrl + "/";
        AddSales(101, FivePrices, companyCount: 3);
        AddSales(102, FivePrices, companyCount: 3, hasGame: true, hasBox: true, hasInstructions: true);

        await CreateService().RunAsync();

        var post = Posts.Should().ContainSingle().Subject;
        using (var doc = JsonDocument.Parse(post.Body!))
        {
            doc.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("rows");
        }
        var rows = PostedRows(post);
        rows.Should().HaveCount(2);
        foreach (var row in rows)
        {
            row.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(PayloadProperties);
            row.GetProperty("computedAt").GetString().Should().Be("2026-12-11T06:00:00Z");
        }
        foreach (var companyId in CompanyIds)
        {
            post.Body.Should().NotContain(companyId.ToString());
        }
        post.Uri.ToString().Should().Be($"{BaseUrl}/pricing/store-sales");
        post.Uri.Query.Should().BeEmpty();
        post.FunctionKeyHeader.Should().Be(FunctionKey);
        post.Body.Should().NotContain(FunctionKey);
    }

    [Fact]
    public async Task RunAsync_MoreThanOneThousandRows_PostsInBatches()
    {
        for (var gameId = 1; gameId <= 1001; gameId++)
        {
            AddSales(gameId, FivePrices, companyCount: 3);
        }

        var result = await CreateService().RunAsync();

        Posts.Should().HaveCount(2);
        PostedRows(Posts[0]).Should().HaveCount(1000);
        PostedRows(Posts[1]).Should().HaveCount(1);
        result.QualifyingRows.Should().Be(1001);
        result.Accepted.Should().Be(1001);
    }

    [Fact]
    public async Task RunAsync_CountsRejectedRows()
    {
        AddSales(101, FivePrices, companyCount: 3);
        AddSales(102, FivePrices, companyCount: 3);
        _handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{\"accepted\":[{\"index\":0,\"gameId\":101,\"bucket\":\"cart_disc_only\"}],\"rejected\":[{\"index\":1,\"gameId\":102,\"bucket\":\"cart_disc_only\",\"reason\":\"unknown game\"}]}",
                Encoding.UTF8, "application/json")
        };

        var result = await CreateService().RunAsync();

        result.Accepted.Should().Be(1);
        result.Rejected.Should().Be(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task RunAsync_WithdrawalSucceeds_DeletesLocalRow(HttpStatusCode status)
    {
        _deleteStatus = status;
        SeedLocalRow(303, "case_only");

        var result = await CreateService().RunAsync();

        Deletes.Should().ContainSingle().Which.Uri.ToString().Should().Be($"{BaseUrl}/games/303/pricing/store-sales/case_only");
        _localDeletes.Should().ContainSingle().Which.Should().Be((303, "case_only", 180));
        _table.Should().BeEmpty();
        result.Withdrawn.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_WithdrawalFails_KeepsLocalRowAndRetriesNextRun()
    {
        _deleteStatus = HttpStatusCode.InternalServerError;
        SeedLocalRow(303, "complete");

        var first = await CreateService().RunAsync();

        Deletes.Should().ContainSingle();
        _repositoryMock.Verify(r => r.DeleteAggregateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        _table.Should().ContainKey((303, "complete", 180));
        first.WithdrawalsFailed.Should().Be(1);

        _deleteStatus = HttpStatusCode.NoContent;
        var second = await CreateService().RunAsync();

        Deletes.Should().HaveCount(2);
        _repositoryMock.Verify(r => r.DeleteAggregateAsync(303, "complete", 180), Times.Once);
        _table.Should().BeEmpty();
        second.Withdrawn.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_WithdrawalThrows_KeepsLocalRow()
    {
        SeedLocalRow(303, "complete");
        _handler.Responder = request => request.Method == HttpMethod.Delete
            ? throw new HttpRequestException("network down")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"accepted\":[],\"rejected\":[]}") };

        var result = await CreateService().RunAsync();

        _repositoryMock.Verify(r => r.DeleteAggregateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        result.WithdrawalsFailed.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_QualifyingRow_IsNeverDeleted()
    {
        AddSales(101, FivePrices, companyCount: 3);
        SeedLocalRow(101, "cart_disc_only");

        await CreateService().RunAsync();

        Deletes.Should().BeEmpty();
        _localDeletes.Should().BeEmpty();
        _table.Should().ContainKey((101, "cart_disc_only", 180));
    }

    [Fact]
    public async Task RunAsync_QualifyingRowAtOldWindow_IsDeletedLocallyOnly()
    {
        AddSales(101, FivePrices, companyCount: 3);
        SeedLocalRow(101, "cart_disc_only", windowDays: 90);

        await CreateService().RunAsync();

        Deletes.Should().BeEmpty();
        _localDeletes.Should().ContainSingle().Which.Should().Be((101, "cart_disc_only", 90));
        _table.Keys.Should().BeEquivalentTo(new[] { (101, "cart_disc_only", 180) });
    }

    [Theory]
    [InlineData("", FunctionKey)]
    [InlineData("   ", FunctionKey)]
    [InlineData(BaseUrl, "")]
    [InlineData(BaseUrl, " ")]
    public async Task RunAsync_NotConfigured_SkipsWithoutDatabaseOrHttp(string baseUrl, string key)
    {
        _options.BaseUrl = baseUrl;
        _options.FunctionKey = key;
        AddSales(101, FivePrices, companyCount: 3);

        var result = await CreateService().RunAsync();

        result.Skipped.Should().BeTrue();
        _companyRepositoryMock.VerifyNoOtherCalls();
        _repositoryMock.VerifyNoOtherCalls();
        _handler.Captured.Should().BeEmpty();
        _logger.Entries.Should().ContainSingle()
            .Which.Should().Match<LogEntry>(e => e.Level == LogLevel.Warning
                && e.Message == "GameDB store-sale price settings not configured. Skipping.");
    }

    [Fact]
    public async Task RunAsync_FullRunWithFailures_NeverLogsKeyOrCompanyIds()
    {
        // Two batches: the first POST fails, the second succeeds; one withdrawal fails, one succeeds.
        for (var gameId = 1; gameId <= 1001; gameId++)
        {
            AddSales(gameId, FivePrices, companyCount: 3);
        }
        SeedLocalRow(5001, "complete");
        SeedLocalRow(5002, "complete");
        var postCount = 0;
        _handler.Responder = request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                return new HttpResponseMessage(request.Uri.ToString().Contains("/5001/")
                    ? HttpStatusCode.InternalServerError
                    : HttpStatusCode.NoContent);
            }
            postCount++;
            return postCount == 1
                ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent(FunctionKey) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"accepted\":[{\"index\":0}],\"rejected\":[]}") };
        };

        var result = await CreateService().RunAsync();

        Posts.Should().HaveCount(2);
        result.Accepted.Should().Be(1);
        result.Withdrawn.Should().Be(1);
        result.WithdrawalsFailed.Should().Be(1);
        _logger.Entries.Should().Contain(e => e.Message.Contains("502"));
        _logger.Entries.Should().Contain(e => e.Message.Contains("500"));
        AssertNoSecretsLogged();
    }

    [Fact]
    public async Task RunAsync_CompanyReadFails_AbortsBeforeStoringSendingOrWithdrawing()
    {
        AddSales(101, FivePrices, companyCount: 3);
        SeedLocalRow(303, "complete");
        _repositoryMock
            .Setup(r => r.GetSaleSamplesAsync(777002, It.IsAny<DateTime>()))
            .ThrowsAsync(new InvalidOperationException("read failed for company 777002 with key " + FunctionKey));

        var result = await CreateService().RunAsync();

        result.Aborted.Should().BeTrue();
        _repositoryMock.Verify(r => r.UpsertAggregatesAsync(It.IsAny<IReadOnlyList<StoreSalePriceAggregate>>()), Times.Never);
        _repositoryMock.Verify(r => r.GetAggregatesAsync(), Times.Never);
        _repositoryMock.Verify(r => r.DeleteAggregateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        _handler.Captured.Should().BeEmpty();
        _table.Should().ContainKey((303, "complete", 180));
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error);
        AssertNoSecretsLogged();
    }

    private void AssertNoSecretsLogged()
    {
        _logger.Entries.Should().NotBeEmpty();
        foreach (var entry in _logger.Entries)
        {
            var texts = entry.Values.Append(entry.Message).Append(entry.Exception?.ToString() ?? string.Empty);
            foreach (var text in texts)
            {
                text.Should().NotContain(FunctionKey);
                foreach (var companyId in CompanyIds)
                {
                    text.Should().NotContain(companyId.ToString());
                }
            }
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed record CapturedRequest(HttpMethod Method, Uri Uri, string? FunctionKeyHeader, string? Body);

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public Func<CapturedRequest, HttpResponseMessage> Responder { get; set; }
        public List<CapturedRequest> Captured { get; } = new();

        public StubHttpMessageHandler(Func<CapturedRequest, HttpResponseMessage> responder)
        {
            Responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The service disposes the request, so the body is read here while it is still available.
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var key = request.Headers.TryGetValues("x-functions-key", out var values) ? values.Single() : null;
            var captured = new CapturedRequest(request.Method, request.RequestUri!, key, body);
            Captured.Add(captured);
            return Responder(captured);
        }
    }

    private sealed record LogEntry(LogLevel Level, string Message, List<string> Values, Exception? Exception);

    private sealed class CapturingLogger : ILogger<StoreSalePriceService>
    {
        public List<LogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(p => $"{p.Key}={p.Value}").ToList()
                : new List<string>();
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), values, exception));
        }
    }
}
