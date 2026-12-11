using FluentAssertions;
using Moq;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class PermissionServiceTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly PermissionService _service;

    public PermissionServiceTests()
    {
        _service = new PermissionService(_userRepositoryMock.Object);
    }

    [Fact]
    public async Task HasPermissionAsync_UserHasPermission_ReturnsTrue()
    {
        _userRepositoryMock.Setup(r => r.GetPermissionsAsync(1, "jamie@example.test", default))
            .ReturnsAsync(new HashSet<string> { "inventory.view" });

        var result = await _service.HasPermissionAsync(1, "jamie@example.test", "inventory.view");

        result.Should().BeTrue();
    }

    [Fact]
    public async Task HasPermissionAsync_UserLacksPermission_ReturnsFalse()
    {
        _userRepositoryMock.Setup(r => r.GetPermissionsAsync(1, "jamie@example.test", default))
            .ReturnsAsync(new HashSet<string> { "inventory.view" });

        var result = await _service.HasPermissionAsync(1, "jamie@example.test", "sales.delete");

        result.Should().BeFalse();
    }

    [Theory]
    [InlineData("", "inventory.view")]
    [InlineData("jamie@example.test", "")]
    [InlineData(null, "inventory.view")]
    public async Task HasPermissionAsync_BlankEmailOrPermission_ReturnsFalseWithoutRepositoryCall(string? email, string permission)
    {
        var result = await _service.HasPermissionAsync(1, email!, permission);

        result.Should().BeFalse();
        _userRepositoryMock.Verify(r => r.GetPermissionsAsync(It.IsAny<int>(), It.IsAny<string>(), default), Times.Never);
    }

    [Fact]
    public async Task GetPermissionsAsync_ValidEmail_ReturnsRepositoryResult()
    {
        var expected = new HashSet<string> { "sales.view", "sales.create" };
        _userRepositoryMock.Setup(r => r.GetPermissionsAsync(1, "jamie@example.test", default)).ReturnsAsync(expected);

        var result = await _service.GetPermissionsAsync(1, "jamie@example.test");

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetPermissionsAsync_BlankEmail_ReturnsEmptySetWithoutRepositoryCall()
    {
        var result = await _service.GetPermissionsAsync(1, "");

        result.Should().BeEmpty();
        _userRepositoryMock.Verify(r => r.GetPermissionsAsync(It.IsAny<int>(), It.IsAny<string>(), default), Times.Never);
    }
}
