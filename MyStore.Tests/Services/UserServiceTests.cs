using FluentAssertions;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class UserServiceTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<ICompanyRepository> _companyRepositoryMock;
    private readonly Mock<IEmailService> _emailServiceMock;
    private readonly UserService _service;

    public UserServiceTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _companyRepositoryMock = new Mock<ICompanyRepository>();
        _emailServiceMock = new Mock<IEmailService>();
        _service = new UserService(_userRepositoryMock.Object, _companyRepositoryMock.Object, _emailServiceMock.Object);
    }

    private static User NewUser(int id = 1, int companyId = 1, string status = "active") => new()
    {
        Id = id,
        CompanyId = companyId,
        Email = "jordan@example.test",
        FirstName = "Jordan",
        LastName = "Lee",
        Status = status,
    };

    [Fact]
    public async Task GetAllUsersAsync_Success_ExpiresInvitesFirstThenReturnsUsers()
    {
        _userRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User> { NewUser() });

        var result = await _service.GetAllUsersAsync(1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
        _userRepositoryMock.Verify(r => r.UpdateExpiredInvitesToInvitationExpiredAsync(1, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAllUsersAsync_RepositoryThrows_ReturnsErrorResponse()
    {
        _userRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        var result = await _service.GetAllUsersAsync(1);

        result.Success.Should().BeFalse();
        result.Errors.Should().Contain("db down");
    }

    [Fact]
    public async Task GetUserByIdAsync_Found_ReturnsSuccess()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser());

        var result = await _service.GetUserByIdAsync(1, 1);

        result.Success.Should().BeTrue();
        result.Data!.Email.Should().Be("jordan@example.test");
    }

    [Fact]
    public async Task GetUserByIdAsync_NotFound_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        var result = await _service.GetUserByIdAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Theory]
    [InlineData("", "Last", "a@example.test", "First name is required")]
    [InlineData("First", "", "a@example.test", "Last name is required")]
    [InlineData("First", "Last", "", "Email is required")]
    public async Task CreateUserAsync_MissingRequiredField_ReturnsValidationError(string first, string last, string email, string expectedMessage)
    {
        var request = new CreateUserRequest { FirstName = first, LastName = last, Email = email };

        var result = await _service.CreateUserAsync(request, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be(expectedMessage);
    }

    [Fact]
    public async Task CreateUserAsync_DuplicateEmail_ReturnsError()
    {
        var request = new CreateUserRequest { FirstName = "Jordan", LastName = "Lee", Email = "dup@example.test" };
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("dup@example.test", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewUser());

        var result = await _service.CreateUserAsync(request, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already exists");
    }

    [Fact]
    public async Task CreateUserAsync_Valid_CreatesPendingUserAndAssignsRoles()
    {
        var request = new CreateUserRequest { FirstName = "Jordan", LastName = "Lee", Email = "new@example.test", RoleIds = new List<int> { 5 } };
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("new@example.test", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        User? captured = null;
        _userRepositoryMock.Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User u, CancellationToken _) => { u.Id = 42; captured = u; return u; });
        _userRepositoryMock.Setup(r => r.GetRoleNamesForUserAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string> { "Cashier" });

        var result = await _service.CreateUserAsync(request, 1);

        result.Success.Should().BeTrue();
        result.Data!.Status.Should().Be("pending_invitation");
        result.Data.Roles.Should().Contain("Cashier");
        captured!.PasswordInviteToken.Should().NotBeNullOrEmpty();
        _userRepositoryMock.Verify(r => r.AssignRolesAsync(42, request.RoleIds, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateUserAsync_NoRoleIds_DoesNotCallAssignRoles()
    {
        var request = new CreateUserRequest { FirstName = "Jordan", LastName = "Lee", Email = "new2@example.test" };
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("new2@example.test", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _userRepositoryMock.Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User u, CancellationToken _) => { u.Id = 7; return u; });
        _userRepositoryMock.Setup(r => r.GetRoleNamesForUserAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());

        await _service.CreateUserAsync(request, 1);

        _userRepositoryMock.Verify(r => r.AssignRolesAsync(It.IsAny<int>(), It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetPasswordFromInviteAsync_BlankToken_ReturnsError()
    {
        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "", Password = "Valid1Password" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Invalid or expired");
    }

    [Fact]
    public async Task SetPasswordFromInviteAsync_BlankPassword_ReturnsError()
    {
        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "tok", Password = "" });

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Password is required.");
    }

    [Theory]
    [InlineData("short1A")]
    [InlineData("alllowercase1")]
    [InlineData("ALLUPPERCASE1")]
    [InlineData("NoDigitsHere")]
    public async Task SetPasswordFromInviteAsync_WeakPassword_ReturnsValidationError(string weakPassword)
    {
        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "tok", Password = weakPassword });

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task SetPasswordFromInviteAsync_InvalidToken_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByInviteTokenAsync("bad-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "bad-token", Password = "ValidPass1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Invalid or expired invite link");
    }

    [Fact]
    public async Task SetPasswordFromInviteAsync_ValidToken_ActivatesAndReturnsSlug()
    {
        var user = NewUser(status: "pending_invitation");
        _userRepositoryMock.Setup(r => r.GetByInviteTokenAsync("good-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _userRepositoryMock.Setup(r => r.UpdatePasswordFromInviteAsync(user.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(user.CompanyId)).ReturnsAsync(new Company { Slug = "acme-co" });

        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "good-token", Password = "ValidPass1" });

        result.Success.Should().BeTrue();
        result.Data!.Slug.Should().Be("acme-co");
        result.Data.UserType.Should().Be("employee");
    }

    [Fact]
    public async Task SetPasswordFromInviteAsync_UpdateFails_ReturnsExpiredMessage()
    {
        var user = NewUser(status: "pending_invitation");
        _userRepositoryMock.Setup(r => r.GetByInviteTokenAsync("tok", It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _userRepositoryMock.Setup(r => r.UpdatePasswordFromInviteAsync(user.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _service.SetPasswordFromInviteAsync(new SetPasswordFromInviteRequest { Token = "tok", Password = "ValidPass1" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("expired");
    }

    [Fact]
    public async Task ResendInviteAsync_UserNotFound_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        var result = await _service.ResendInviteAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("User not found");
    }

    [Fact]
    public async Task ResendInviteAsync_UserAlreadyActive_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(status: "active"));

        var result = await _service.ResendInviteAsync(1, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already set up their password");
    }

    [Theory]
    [InlineData("pending_invitation")]
    [InlineData("invitation_expired")]
    public async Task ResendInviteAsync_PendingOrExpired_UpdatesTokenAndSendsEmail(string status)
    {
        var user = NewUser(status: status);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _userRepositoryMock.Setup(r => r.UpdateInviteTokenAsync(1, 1, It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { CompanyName = "Acme Co" });

        var result = await _service.ResendInviteAsync(1, 1);

        result.Success.Should().BeTrue();
        _emailServiceMock.Verify(e => e.SendUserInviteEmailAsync(user.Email, It.IsAny<string>(), "Acme Co", user.FirstName), Times.Once);
    }

    [Fact]
    public async Task ResendInviteAsync_UpdateTokenFails_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(status: "pending_invitation"));
        _userRepositoryMock.Setup(r => r.UpdateInviteTokenAsync(1, 1, It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _service.ResendInviteAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateUserAsync_NotFound_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        var result = await _service.UpdateUserAsync(1, new UpdateUserRequest(), 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateUserAsync_EmailChangedToExistingOne_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(id: 1));
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("taken@example.test", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewUser(id: 2));

        var result = await _service.UpdateUserAsync(1, new UpdateUserRequest { Email = "taken@example.test" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already exists");
    }

    [Fact]
    public async Task UpdateUserAsync_EmailUnchanged_SameUserId_Succeeds()
    {
        var existing = NewUser(id: 1);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(existing.Email, 1, It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        _userRepositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<User>(), 1, It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        _userRepositoryMock.Setup(r => r.GetRoleNamesForUserAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        var result = await _service.UpdateUserAsync(1, new UpdateUserRequest { Email = existing.Email }, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateUserAsync_IsActiveFalse_SetsStatusRemoved()
    {
        var existing = NewUser(id: 1, status: "active");
        User? updatedArg = null;
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        _userRepositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<User>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((int updateId, User u, int updateCompanyId, CancellationToken ct) => { updatedArg = u; return u; });
        _userRepositoryMock.Setup(r => r.GetRoleNamesForUserAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        await _service.UpdateUserAsync(1, new UpdateUserRequest { IsActive = false }, 1);

        updatedArg!.Status.Should().Be("removed");
    }

    [Fact]
    public async Task UpdateUserAsync_RoleIdsProvided_ReassignsRoles()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(id: 1));
        _userRepositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<User>(), 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(id: 1));
        _userRepositoryMock.Setup(r => r.GetRoleNamesForUserAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        await _service.UpdateUserAsync(1, new UpdateUserRequest { RoleIds = new List<int> { 9 } }, 1);

        _userRepositoryMock.Verify(r => r.AssignRolesAsync(1, It.Is<IEnumerable<int>>(ids => ids.Contains(9)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateUserAsync_UpdateReturnsNull_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(NewUser(id: 1));
        _userRepositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<User>(), 1, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        var result = await _service.UpdateUserAsync(1, new UpdateUserRequest(), 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteUserAsync_Found_ReturnsSuccess()
    {
        _userRepositoryMock.Setup(r => r.DeleteAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _service.DeleteUserAsync(1, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteUserAsync_NotFound_ReturnsError()
    {
        _userRepositoryMock.Setup(r => r.DeleteAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _service.DeleteUserAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task SearchUsersAsync_BlankTerm_ReturnsAllUsers()
    {
        _userRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User> { NewUser() });

        var result = await _service.SearchUsersAsync("  ", 1);

        result.Data.Should().HaveCount(1);
    }

    [Fact]
    public async Task SearchUsersAsync_MatchesByRoleName()
    {
        var withRole = NewUser(id: 1);
        withRole.Roles = new List<string> { "Cashier" };
        var withoutRole = NewUser(id: 2);
        withoutRole.Email = "other@example.test";
        _userRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User> { withRole, withoutRole });

        var result = await _service.SearchUsersAsync("cashier", 1);

        result.Data.Should().ContainSingle(u => u.Id == 1);
    }

    [Fact]
    public async Task SearchUsersAsync_RepositoryThrows_ReturnsErrorResponse()
    {
        _userRepositoryMock.Setup(r => r.GetByCompanyIdAsync(1, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        var result = await _service.SearchUsersAsync("x", 1);

        result.Success.Should().BeFalse();
    }
}
