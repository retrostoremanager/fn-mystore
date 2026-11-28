using System.Reflection;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MyStore.Functions.Attributes;
using MyStore.Functions.Middleware;
using Xunit;

namespace MyStore.Tests.Middleware;

/// <summary>
/// Tests for <see cref="RbacMiddleware"/>.
///
/// GetRequiredPermission/GetTargetFunctionMethod are pure reflection over FunctionDefinition's
/// EntryPoint/PathToAssembly -- testable directly by pointing them at fixture methods in this
/// very test assembly. Once a permission IS required, Invoke() calls
/// context.GetHttpRequestDataAsync(), which (confirmed elsewhere in this project) throws
/// outside the real SDK pipeline, so only the "no permission required" fast path is reachable
/// through the public Invoke() method itself.
/// </summary>
public class RbacMiddlewareTests
{
    [RequirePermission("inventory.create")]
    private static class ClassLevelPermissionFixture
    {
        public static void SomeMethod() { }
    }

    private static class MethodLevelPermissionFixture
    {
        [RequirePermission("sales.refund")]
        public static void SomeMethod() { }

        public static void UnprotectedMethod() { }
    }

    private static FunctionContext MockContextForEntryPoint(string entryPoint)
    {
        var definitionMock = new Mock<FunctionDefinition>();
        definitionMock.Setup(d => d.EntryPoint).Returns(entryPoint);
        definitionMock.Setup(d => d.PathToAssembly).Returns(Assembly.GetExecutingAssembly().Location);

        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.FunctionDefinition).Returns(definitionMock.Object);
        return contextMock.Object;
    }

    private static string? GetRequiredPermission(FunctionContext context)
    {
        var method = typeof(RbacMiddleware).GetMethod("GetRequiredPermission", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string?)method.Invoke(null, new object[] { context });
    }

    [Fact]
    public void GetRequiredPermission_MethodLevelAttribute_ReturnsItsPermission()
    {
        var context = MockContextForEntryPoint(typeof(MethodLevelPermissionFixture).FullName + ".SomeMethod");

        GetRequiredPermission(context).Should().Be("sales.refund");
    }

    [Fact]
    public void GetRequiredPermission_ClassLevelAttribute_ReturnsItsPermission()
    {
        var context = MockContextForEntryPoint(typeof(ClassLevelPermissionFixture).FullName + ".SomeMethod");

        GetRequiredPermission(context).Should().Be("inventory.create");
    }

    [Fact]
    public void GetRequiredPermission_UnprotectedMethod_ReturnsNull()
    {
        var context = MockContextForEntryPoint(typeof(MethodLevelPermissionFixture).FullName + ".UnprotectedMethod");

        GetRequiredPermission(context).Should().BeNull();
    }

    [Fact]
    public void GetRequiredPermission_BlankEntryPoint_ReturnsNull()
    {
        var definitionMock = new Mock<FunctionDefinition>();
        definitionMock.Setup(d => d.EntryPoint).Returns(string.Empty);
        var contextMock = new Mock<FunctionContext>();
        contextMock.Setup(c => c.FunctionDefinition).Returns(definitionMock.Object);

        GetRequiredPermission(contextMock.Object).Should().BeNull();
    }

    [Fact]
    public async Task Invoke_NoPermissionRequired_CallsNextWithoutTouchingHttpRequest()
    {
        var context = MockContextForEntryPoint(typeof(MethodLevelPermissionFixture).FullName + ".UnprotectedMethod");
        var services = new ServiceCollection();
        var middleware = new RbacMiddleware(services.BuildServiceProvider(), NullLogger<RbacMiddleware>.Instance);
        var nextCalled = false;

        await middleware.Invoke(context, _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
    }
}
