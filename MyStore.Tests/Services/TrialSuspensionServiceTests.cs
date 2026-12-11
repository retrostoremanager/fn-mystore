using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class TrialSuspensionServiceTests
{
    private readonly Mock<ICompanyRepository> _companyRepositoryMock = new();
    private readonly TrialSuspensionService _service;

    public TrialSuspensionServiceTests()
    {
        _service = new TrialSuspensionService(_companyRepositoryMock.Object, NullLogger<TrialSuspensionService>.Instance);
    }

    [Fact]
    public async Task SuspendExpiredTrialsAsync_NoCandidates_ReturnsZero()
    {
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForSuspensionAsync()).ReturnsAsync(new List<Company>());

        var result = await _service.SuspendExpiredTrialsAsync();

        result.Should().Be(0);
        _companyRepositoryMock.Verify(r => r.UpdateStatusAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task SuspendExpiredTrialsAsync_MultipleCandidates_SuspendsAllAndReturnsCount()
    {
        var candidates = new List<Company>
        {
            new() { Id = 1, Email = "a@example.test", TrialEndDate = DateTime.UtcNow.AddDays(-10) },
            new() { Id = 2, Email = "b@example.test", TrialEndDate = DateTime.UtcNow.AddDays(-14) },
        };
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForSuspensionAsync()).ReturnsAsync(candidates);

        var result = await _service.SuspendExpiredTrialsAsync();

        result.Should().Be(2);
        _companyRepositoryMock.Verify(r => r.UpdateStatusAsync(1, "Suspended"), Times.Once);
        _companyRepositoryMock.Verify(r => r.UpdateStatusAsync(2, "Suspended"), Times.Once);
    }

    [Fact]
    public async Task SuspendExpiredTrialsAsync_OneUpdateFails_SkipsItButSuspendsTheRest()
    {
        var candidates = new List<Company>
        {
            new() { Id = 1, Email = "a@example.test", TrialEndDate = DateTime.UtcNow.AddDays(-10) },
            new() { Id = 2, Email = "b@example.test", TrialEndDate = DateTime.UtcNow.AddDays(-14) },
        };
        _companyRepositoryMock.Setup(r => r.GetExpiredTrialsForSuspensionAsync()).ReturnsAsync(candidates);
        _companyRepositoryMock.Setup(r => r.UpdateStatusAsync(1, "Suspended")).ThrowsAsync(new InvalidOperationException("db error"));

        var result = await _service.SuspendExpiredTrialsAsync();

        result.Should().Be(1);
        _companyRepositoryMock.Verify(r => r.UpdateStatusAsync(2, "Suspended"), Times.Once);
    }
}
