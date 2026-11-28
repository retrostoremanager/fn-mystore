using FluentAssertions;
using MyStore.Models;
using MyStore.Repositories;
using Xunit;

namespace MyStore.Tests.Repositories;

/// <summary>
/// Tests for <see cref="GameRepository"/>. Real integration tests against an ephemeral
/// Postgres -- see <see cref="CompanyRepositoryTests"/> for the pattern.
/// </summary>
[Collection("ConnectionStringEnv")]
public class GameRepositoryTests
{
    private static Game NewGame(string id) => new()
    {
        Id = id,
        Title = $"Test Game {id}",
        Console = "SNES",
        ReleaseDate = new DateTime(1995, 3, 11),
        Publisher = "Square",
        Genre = "RPG",
        ImageUrl = "https://example.test/box.jpg",
    };

    [IntegrationFact]
    public async Task UpsertAsync_NewGame_InsertsRow()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();
        var id = $"game-{Guid.NewGuid():N}";

        await repo.UpsertAsync(NewGame(id));

        var found = await repo.SearchAsync(id);
        found.Should().ContainSingle(g => g.Id == id);
    }

    [IntegrationFact]
    public async Task UpsertAsync_ExistingGame_UpdatesFields()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();
        var id = $"game-{Guid.NewGuid():N}";
        await repo.UpsertAsync(NewGame(id));

        var updated = NewGame(id);
        updated.Publisher = "Nintendo";
        updated.Genre = "Action-Adventure";
        await repo.UpsertAsync(updated);

        var found = (await repo.SearchAsync(id)).Should().ContainSingle().Subject;
        found.Publisher.Should().Be("Nintendo");
        found.Genre.Should().Be("Action-Adventure");
    }

    [IntegrationFact]
    public async Task UpsertAsync_MissingRequiredField_ThrowsArgumentException()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();
        var game = NewGame($"game-{Guid.NewGuid():N}");
        game.Title = "";

        var act = async () => await repo.UpsertAsync(game);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [IntegrationFact]
    public async Task SearchAsync_MatchesTitleConsolePublisherOrGenre()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var game = NewGame($"game-{suffix}");
        game.Title = $"Chrono Trigger {suffix}";
        await repo.UpsertAsync(game);

        (await repo.SearchAsync($"Chrono Trigger {suffix}")).Should().ContainSingle();
        (await repo.SearchAsync("snes")).Should().Contain(g => g.Id == game.Id);
        (await repo.SearchAsync("square")).Should().Contain(g => g.Id == game.Id);
        (await repo.SearchAsync("rpg")).Should().Contain(g => g.Id == game.Id);
    }

    [IntegrationFact]
    public async Task SearchAsync_BlankQuery_ReturnsEmptyList()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();

        (await repo.SearchAsync("   ")).Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task SearchAsync_NoMatch_ReturnsEmptyList()
    {
        IntegrationDb.UseForRepositories();
        var repo = new GameRepository();

        (await repo.SearchAsync($"nonexistent-{Guid.NewGuid():N}")).Should().BeEmpty();
    }
}
