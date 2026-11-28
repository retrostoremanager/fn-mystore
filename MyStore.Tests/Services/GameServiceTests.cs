using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class GameServiceTests
{
    private readonly Mock<IGameRepository> _repositoryMock = new();
    private readonly GameService _service;

    public GameServiceTests()
    {
        _service = new GameService(_repositoryMock.Object, NullLogger<GameService>.Instance);
    }

    [Fact]
    public async Task SearchGamesAsync_Success_ReturnsResults()
    {
        _repositoryMock.Setup(r => r.SearchAsync("mario")).ReturnsAsync(new List<Game> { new() { Title = "Super Mario Bros." } });

        var result = await _service.SearchGamesAsync("mario");

        result.Success.Should().BeTrue();
        result.Data.Should().ContainSingle();
    }

    [Fact]
    public async Task SearchGamesAsync_NullQuery_TreatedAsEmptyString()
    {
        _repositoryMock.Setup(r => r.SearchAsync("")).ReturnsAsync(new List<Game>());

        var result = await _service.SearchGamesAsync(null!);

        result.Success.Should().BeTrue();
        _repositoryMock.Verify(r => r.SearchAsync(""), Times.Once);
    }

    [Fact]
    public async Task SearchGamesAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.SearchAsync("mario")).ThrowsAsync(new InvalidOperationException("db error"));

        var result = await _service.SearchGamesAsync("mario");

        result.Success.Should().BeFalse();
        result.Errors.Should().Contain("db error");
    }
}
