using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Functions;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Functions;

public class TrialSuspensionFunctionsTests
{
    [Fact]
    public async Task Run_CallsSuspendExpiredTrialsAsync()
    {
        var serviceMock = new Mock<ITrialSuspensionService>();
        serviceMock.Setup(s => s.SuspendExpiredTrialsAsync()).ReturnsAsync(3);
        var functions = new TrialSuspensionFunctions(serviceMock.Object, NullLoggerFactory.Instance);
        var timerInfo = new TimerInfo { ScheduleStatus = null, IsPastDue = false };

        await functions.Run(timerInfo);

        serviceMock.Verify(s => s.SuspendExpiredTrialsAsync(), Times.Once);
    }

    [Fact]
    public async Task Run_ServiceThrows_PropagatesException()
    {
        var serviceMock = new Mock<ITrialSuspensionService>();
        serviceMock.Setup(s => s.SuspendExpiredTrialsAsync()).ThrowsAsync(new InvalidOperationException("db down"));
        var functions = new TrialSuspensionFunctions(serviceMock.Object, NullLoggerFactory.Instance);
        var timerInfo = new TimerInfo { ScheduleStatus = null, IsPastDue = false };

        var act = () => functions.Run(timerInfo);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
