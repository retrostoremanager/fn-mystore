using FluentAssertions;
using Moq;
using MyStore.Models;
using MyStore.Repositories;
using MyStore.Services;
using Xunit;

namespace MyStore.Tests.Services;

public class CustomerServiceTests
{
    private readonly Mock<ICustomerRepository> _repositoryMock = new();
    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly Mock<ICompanyRepository> _companyRepositoryMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly CustomerService _service;

    public CustomerServiceTests()
    {
        _service = new CustomerService(_repositoryMock.Object, _userRepositoryMock.Object, _companyRepositoryMock.Object, _emailServiceMock.Object);
    }

    private static Customer NewCustomer(int id = 1, int companyId = 1) => new()
    {
        Id = id,
        CompanyId = companyId,
        FirstName = "Jamie",
        LastName = "Tester",
        Email = "jamie@example.test",
    };

    [Fact]
    public async Task GetAllCustomersAsync_Success_ReturnsList()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1)).ReturnsAsync(new List<Customer> { NewCustomer() });

        var result = await _service.GetAllCustomersAsync(1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetAllCustomersAsync_RepositoryThrows_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1)).ThrowsAsync(new InvalidOperationException("boom"));

        var result = await _service.GetAllCustomersAsync(1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task GetCustomerByIdAsync_Found_ReturnsSuccess()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewCustomer());

        var result = await _service.GetCustomerByIdAsync(1, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task GetCustomerByIdAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((Customer?)null);

        var result = await _service.GetCustomerByIdAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task CreateCustomerAsync_BlankFirstName_ReturnsError()
    {
        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Name is required");
    }

    [Fact]
    public async Task CreateCustomerAsync_NoEmailOrPhone_ReturnsError()
    {
        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Email or phone is required");
    }

    [Fact]
    public async Task CreateCustomerAsync_EmailMatchesStoreOwnerContact_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(new Company { Email = "owner@example.test" });

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Email = "Owner@Example.Test" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("store owner contact");
    }

    [Fact]
    public async Task CreateCustomerAsync_EmailUsedByStaffLogin_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("staff@example.test", 1, default))
            .ReturnsAsync(new User { UserType = "employee" });

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Email = "staff@example.test" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("staff login");
    }

    [Fact]
    public async Task CreateCustomerAsync_DuplicateCustomerEmail_ReturnsError()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("dup@example.test", 1, default)).ReturnsAsync((User?)null);
        _repositoryMock.Setup(r => r.GetByEmailAsync("dup@example.test", 1)).ReturnsAsync(NewCustomer());

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Email = "dup@example.test" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already exists");
    }

    [Fact]
    public async Task CreateCustomerAsync_PhoneOnlyNoEmail_SkipsPortalInviteAndSucceeds()
    {
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<Customer>()))
            .ReturnsAsync((Customer c) => { c.Id = 5; return c; });

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Phone = "555-0100" }, 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("No customer portal invite was sent");
        _userRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<User>(), default), Times.Never);
    }

    [Fact]
    public async Task CreateCustomerAsync_EmailWithExistingPortalUser_SkipsNewPortalUserCreation()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);
        _userRepositoryMock.SetupSequence(r => r.GetByEmailAsync("new@example.test", 1, default))
            .ReturnsAsync((User?)null)
            .ReturnsAsync(new User { Id = 9 });
        _repositoryMock.Setup(r => r.GetByEmailAsync("new@example.test", 1)).ReturnsAsync((Customer?)null);
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<Customer>()))
            .ReturnsAsync((Customer c) => { c.Id = 5; return c; });

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Email = "new@example.test" }, 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("login account for this email already exists");
        _userRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<User>(), default), Times.Never);
    }

    [Fact]
    public async Task CreateCustomerAsync_NewEmail_CreatesPortalUserAndSucceeds()
    {
        _companyRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync((Company?)null);
        _userRepositoryMock.SetupSequence(r => r.GetByEmailAsync("brand-new@example.test", 1, default))
            .ReturnsAsync((User?)null)
            .ReturnsAsync((User?)null);
        _repositoryMock.Setup(r => r.GetByEmailAsync("brand-new@example.test", 1)).ReturnsAsync((Customer?)null);
        _repositoryMock.Setup(r => r.CreateAsync(It.IsAny<Customer>()))
            .ReturnsAsync((Customer c) => { c.Id = 5; return c; });

        var result = await _service.CreateCustomerAsync(new CreateCustomerRequest { FirstName = "Jamie", Email = "brand-new@example.test" }, 1);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("We emailed them a link");
        _userRepositoryMock.Verify(r => r.CreateAsync(It.Is<User>(u => u.UserType == "customer" && u.Status == "pending_invitation"), default), Times.Once);
    }

    [Fact]
    public async Task UpdateCustomerAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync((Customer?)null);

        var result = await _service.UpdateCustomerAsync(1, new UpdateCustomerRequest(), 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateCustomerAsync_EmailChangedToExistingOne_ReturnsError()
    {
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(NewCustomer(id: 1));
        _repositoryMock.Setup(r => r.GetByEmailAsync("taken@example.test", 1)).ReturnsAsync(NewCustomer(id: 2));

        var result = await _service.UpdateCustomerAsync(1, new UpdateCustomerRequest { Email = "taken@example.test" }, 1);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already exists");
    }

    [Fact]
    public async Task UpdateCustomerAsync_Valid_UpdatesAndReturnsSuccess()
    {
        var existing = NewCustomer(id: 1);
        _repositoryMock.Setup(r => r.GetByIdAsync(1, 1)).ReturnsAsync(existing);
        _repositoryMock.Setup(r => r.UpdateAsync(1, It.IsAny<Customer>(), 1)).ReturnsAsync(existing);

        var result = await _service.UpdateCustomerAsync(1, new UpdateCustomerRequest { City = "Decatur" }, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteCustomerAsync_Found_ReturnsSuccess()
    {
        _repositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(true);

        var result = await _service.DeleteCustomerAsync(1, 1);

        result.Success.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteCustomerAsync_NotFound_ReturnsError()
    {
        _repositoryMock.Setup(r => r.DeleteAsync(1, 1)).ReturnsAsync(false);

        var result = await _service.DeleteCustomerAsync(1, 1);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task SearchCustomersAsync_BlankTerm_DelegatesToGetAll()
    {
        _repositoryMock.Setup(r => r.GetAllAsync(1)).ReturnsAsync(new List<Customer> { NewCustomer() });

        var result = await _service.SearchCustomersAsync("  ", 1);

        result.Data.Should().HaveCount(1);
        _repositoryMock.Verify(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task SearchCustomersAsync_WithTerm_DelegatesToSearch()
    {
        _repositoryMock.Setup(r => r.SearchAsync("jamie", 1)).ReturnsAsync(new List<Customer> { NewCustomer() });

        var result = await _service.SearchCustomersAsync("jamie", 1);

        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
    }
}
