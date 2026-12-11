using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using MyStore.Functions;
using MyStore.Models;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Functions;

public class StoreSalePriceFunctionsTests
{
    private readonly Mock<IStoreSalePriceService> _storeSalePriceServiceMock;
    private readonly Mock<ILogger<StoreSalePriceFunctions>> _loggerMock;
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly StoreSalePriceFunctions _functions;

    public StoreSalePriceFunctionsTests()
    {
        _storeSalePriceServiceMock = new Mock<IStoreSalePriceService>();
        _loggerMock = new Mock<ILogger<StoreSalePriceFunctions>>();
        _loggerFactoryMock = new Mock<ILoggerFactory>();
        _loggerFactoryMock
            .Setup(f => f.CreateLogger(It.IsAny<string>()))
            .Returns(_loggerMock.Object);

        _functions = new StoreSalePriceFunctions(
            _storeSalePriceServiceMock.Object,
            _loggerFactoryMock.Object);
    }

    [Fact]
    public async Task Run_CallsRunAsyncOnce()
    {
        _storeSalePriceServiceMock
            .Setup(s => s.RunAsync())
            .ReturnsAsync(new StoreSalePriceRunResult { CompaniesRead = 3, Samples = 9, QualifyingRows = 1, Accepted = 1 });

        var timerInfo = new Microsoft.Azure.Functions.Worker.TimerInfo { ScheduleStatus = null, IsPastDue = false };

        await _functions.Run(timerInfo);

        _storeSalePriceServiceMock.Verify(s => s.RunAsync(), Times.Once);
    }

    [Fact]
    public async Task Run_Skipped_DoesNotThrow()
    {
        _storeSalePriceServiceMock
            .Setup(s => s.RunAsync())
            .ReturnsAsync(new StoreSalePriceRunResult { Skipped = true });

        var timerInfo = new Microsoft.Azure.Functions.Worker.TimerInfo { ScheduleStatus = null, IsPastDue = false };

        var act = () => _functions.Run(timerInfo);
        await act.Should().NotThrowAsync();
    }
}
