using FluentAssertions;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class InventoryServiceTests
{
    private readonly Mock<IInventoryRepository> _repositoryMock;
    private readonly Mock<IGameRepository> _gameRepositoryMock;
    private readonly InventoryService _service;

    public InventoryServiceTests()
    {
        _repositoryMock = new Mock<IInventoryRepository>();
        _gameRepositoryMock = new Mock<IGameRepository>();
        _service = new InventoryService(_repositoryMock.Object, _gameRepositoryMock.Object);
    }

    [Fact]
    public async Task CreateInventoryItemAsync_MissingLocationId_ReturnsError()
    {
        // Arrange - LocationId is 0 (not provided)
        var request = new CreateInventoryItemRequest
        {
            LocationId = 0,
            Name = "Test Item",
            Category = "Games",
            Quantity = 1,
            SellPrice = 29.99m,
            Condition = "Good",
            Completeness = new Completeness()
        };

        // Act
        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        // Assert
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Location");
        _repositoryMock.Verify(r => r.CreateAsync(It.IsAny<InventoryItem>()), Times.Never);
    }

    [Fact]
    public async Task CreateInventoryItemAsync_ValidRequestWithLocationId_CreatesItem()
    {
        // Arrange
        var request = new CreateInventoryItemRequest
        {
            LocationId = 1,
            Name = "Test Item",
            Category = "Games",
            Quantity = 1,
            SellPrice = 29.99m,
            Condition = "Good",
            Completeness = new Completeness()
        };

        InventoryItem? capturedItem = null;
        _repositoryMock
            .Setup(r => r.CreateAsync(It.IsAny<InventoryItem>()))
            .Callback<InventoryItem>(i => capturedItem = i)
            .ReturnsAsync((InventoryItem i) => { i.Id = 1; return i; });

        // Act
        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.LocationId.Should().Be(1);
        capturedItem.Should().NotBeNull();
        capturedItem!.LocationId.Should().Be(1);
        capturedItem.CompanyId.Should().Be(1);
    }

    private static CreateInventoryItemRequest ValidCreateRequest() => new()
    {
        LocationId = 1,
        Name = "Test Item",
        Category = "Games",
        Quantity = 1,
        SellPrice = 29.99m,
        Condition = "Good",
        Completeness = new Completeness()
    };

    #region CreateInventoryItemAsync remaining branches

    [Fact]
    public async Task CreateInventoryItemAsync_MissingName_ReturnsError()
    {
        var request = ValidCreateRequest();
        request.Name = "";

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Name");
    }

    [Fact]
    public async Task CreateInventoryItemAsync_NegativeQuantity_ReturnsError()
    {
        var request = ValidCreateRequest();
        request.Quantity = -1;

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Quantity");
    }

    [Fact]
    public async Task CreateInventoryItemAsync_NegativeSellPrice_ReturnsError()
    {
        var request = ValidCreateRequest();
        request.SellPrice = -5m;

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Sell price");
    }

    [Fact]
    public async Task CreateInventoryItemAsync_GameIdWithFullGameDetails_UpsertsProvidedGame()
    {
        var request = ValidCreateRequest();
        request.GameId = "g1";
        request.Game = new Game { Id = "g1", Title = "Chrono Trigger", Console = "SNES" };
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<InventoryItem>())).ReturnsAsync((InventoryItem i) => { i.Id = 1; return i; });

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeTrue();
        _gameRepositoryMock.Verify(r => r.UpsertAsync(It.Is<Game>(g => g.Id == "g1" && g.Title == "Chrono Trigger" && g.Console == "SNES")), Times.Once);
    }

    [Fact]
    public async Task CreateInventoryItemAsync_GameIdWithoutFullGameDetails_UpsertsSyntheticGame()
    {
        var request = ValidCreateRequest();
        request.GameId = "g1";
        request.Game = null;
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<InventoryItem>())).ReturnsAsync((InventoryItem i) => { i.Id = 1; return i; });

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeTrue();
        _gameRepositoryMock.Verify(r => r.UpsertAsync(It.Is<Game>(g => g.Id == "g1" && g.Title == "Test Item" && g.Console == "Games")), Times.Once);
    }

    [Fact]
    public async Task CreateInventoryItemAsync_RepositoryThrows_ReturnsError()
    {
        var request = ValidCreateRequest();
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<InventoryItem>())).ThrowsAsync(new Exception("db down"));

        var result = await _service.CreateInventoryItemAsync(request, companyId: 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to create");
    }

    #endregion

    #region GetAllInventoryAsync Tests

    [Fact]
    public async Task GetAllInventoryAsync_Success_ReturnsItems()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1, null)).ReturnsAsync(new List<InventoryItem> { new() { Id = 1 } });

        var result = await _service.GetAllInventoryAsync(1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetAllInventoryAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1, null)).ThrowsAsync(new Exception("db down"));

        var result = await _service.GetAllInventoryAsync(1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to retrieve");
    }

    #endregion

    #region GetInventoryByIdAsync Tests

    [Fact]
    public async Task GetInventoryByIdAsync_Found_ReturnsItem()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(new InventoryItem { Id = 1 });

        var result = await _service.GetInventoryByIdAsync(1, 1);

        result.Success.Should().BeTrue();
        result.Data!.Id.Should().Be(1);
    }

    [Fact]
    public async Task GetInventoryByIdAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((InventoryItem?)null);

        var result = await _service.GetInventoryByIdAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task GetInventoryByIdAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ThrowsAsync(new Exception("db down"));

        var result = await _service.GetInventoryByIdAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to retrieve");
    }

    #endregion

    #region UpdateInventoryItemAsync Tests

    private static InventoryItem ExistingItem() => new() { Id = 1, CompanyId = 1, Name = "Old", Category = "Old", Quantity = 1, SellPrice = 10m };

    [Fact]
    public async Task UpdateInventoryItemAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((InventoryItem?)null);

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest(), 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_NegativeQuantity_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(ExistingItem());

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest { Quantity = -1 }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Quantity");
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_NegativeSellPrice_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(ExistingItem());

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest { SellPrice = -1m }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Sell price");
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_AllFieldsProvided_UpdatesEveryField()
    {
        var existing = ExistingItem();
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(existing);
        InventoryItem? updatedArg = null;
        _repositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<InventoryItem>(), 1))
            .Callback<int, InventoryItem, int>((_, item, _) => updatedArg = item)
            .ReturnsAsync((int _, InventoryItem item, int _) => item);

        var request = new UpdateInventoryItemRequest
        {
            Name = "New Name",
            Category = "New Category",
            Quantity = 5,
            SellPrice = 50m,
            BuyPrice = 20m,
            Condition = "Mint",
            Completeness = new Completeness { Box = true },
            Notes = "updated notes",
            LocationId = 2
        };

        var result = await _service.UpdateInventoryItemAsync(1, request, 1);

        result.Success.Should().BeTrue();
        updatedArg!.Name.Should().Be("New Name");
        updatedArg.Category.Should().Be("New Category");
        updatedArg.Quantity.Should().Be(5);
        updatedArg.SellPrice.Should().Be(50m);
        updatedArg.BuyPrice.Should().Be(20m);
        updatedArg.Condition.Should().Be("Mint");
        updatedArg.Completeness.Box.Should().BeTrue();
        updatedArg.Notes.Should().Be("updated notes");
        updatedArg.LocationId.Should().Be(2);
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_NoFieldsProvided_LeavesExistingValuesUnchanged()
    {
        var existing = ExistingItem();
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(existing);
        _repositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<InventoryItem>(), 1))
            .ReturnsAsync((int _, InventoryItem item, int _) => item);

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest(), 1);

        result.Success.Should().BeTrue();
        result.Data!.Name.Should().Be("Old");
        result.Data.Quantity.Should().Be(1);
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_RepositoryUpdateReturnsNull_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(ExistingItem());
        _repositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<InventoryItem>(), 1)).ReturnsAsync((InventoryItem?)null);

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest { Name = "New" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to update");
    }

    [Fact]
    public async Task UpdateInventoryItemAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ThrowsAsync(new Exception("db down"));

        var result = await _service.UpdateInventoryItemAsync(1, new UpdateInventoryItemRequest(), 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to update");
    }

    #endregion

    #region DeleteInventoryItemAsync Tests

    [Fact]
    public async Task DeleteInventoryItemAsync_Found_ReturnsSuccess()
    {
        _repositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(true);

        var result = await _service.DeleteInventoryItemAsync(1, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteInventoryItemAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(false);

        var result = await _service.DeleteInventoryItemAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task DeleteInventoryItemAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.DeleteAsync(1, 1)).ThrowsAsync(new Exception("db down"));

        var result = await _service.DeleteInventoryItemAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to delete");
    }

    #endregion

    #region SearchInventoryAsync Tests

    [Fact]
    public async Task SearchInventoryAsync_BlankTerm_DelegatesToGetAll()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1, null)).ReturnsAsync(new List<InventoryItem> { new() { Id = 1 } });

        var result = await _service.SearchInventoryAsync("  ", 1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
        _repositoryMock.Verify(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task SearchInventoryAsync_WithTerm_DelegatesToSearch()
    {
        _repositoryMock.Setup(r => r.SearchAsync("zelda", 1, null)).ReturnsAsync(new List<InventoryItem> { new() { Id = 1 } });

        var result = await _service.SearchInventoryAsync("zelda", 1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
    }

    [Fact]
    public async Task SearchInventoryAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.SearchAsync("zelda", 1, null)).ThrowsAsync(new Exception("db down"));

        var result = await _service.SearchInventoryAsync("zelda", 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to search");
    }

    #endregion

    #region GetLocationsForItemAsync Tests

    [Fact]
    public async Task GetLocationsForItemAsync_Success_ReturnsLocations()
    {
        _repositoryMock.Setup(r => r.GetLocationsForItemAsync(1, 1))
            .ReturnsAsync(new List<ItemLocationInfo> { new() { LocationId = 1, LocationName = "Main" } });

        var result = await _service.GetLocationsForItemAsync(1, 1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetLocationsForItemAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetLocationsForItemAsync(1, 1)).ThrowsAsync(new Exception("db down"));

        var result = await _service.GetLocationsForItemAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to get locations");
    }

    #endregion

    #region UpdateInventoryQuantityAsync Tests

    [Fact]
    public async Task UpdateInventoryQuantityAsync_Found_ReturnsSuccess()
    {
        _repositoryMock.Setup(r => r.UpdateQuantityAsync(1, -2, 1)).ReturnsAsync(true);

        var result = await _service.UpdateInventoryQuantityAsync(1, -2, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateInventoryQuantityAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.UpdateQuantityAsync(1, -2, 1)).ReturnsAsync(false);

        var result = await _service.UpdateInventoryQuantityAsync(1, -2, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task UpdateInventoryQuantityAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.UpdateQuantityAsync(1, -2, 1)).ThrowsAsync(new Exception("db down"));

        var result = await _service.UpdateInventoryQuantityAsync(1, -2, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Failed to update");
    }

    #endregion
}
