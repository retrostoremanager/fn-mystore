using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FluentAssertions;
using Moq;
using MyStore.Functions.Services;
using Xunit;

namespace MyStore.Tests.Services;

/// <summary>
/// LogoStorageService already exposes a `protected` constructor taking a BlobContainerClient
/// (added for CompanyProfileFunctionsTests' FakeLogoStorageService, which overrides the public
/// methods entirely to bypass blob storage). This file instead exercises the REAL
/// UploadAsync/DeleteAsync logic -- validation branches and the blob calls themselves -- against
/// a mocked BlobContainerClient/BlobClient. Azure.Storage.Blobs clients have virtual methods and
/// a protected parameterless constructor specifically so they can be mocked (e.g. with Moq); model
/// return types are built via BlobsModelFactory and Response.FromValue with a minimal fake
/// Response, the standard Azure SDK unit-testing pattern.
/// </summary>
public class LogoStorageServiceTests
{
    private readonly Mock<BlobClient> _blobClientMock = new();
    private readonly Mock<BlobContainerClient> _containerClientMock = new();

    public LogoStorageServiceTests()
    {
        _containerClientMock.Setup(c => c.GetBlobClient(It.IsAny<string>())).Returns(_blobClientMock.Object);
        _containerClientMock
            .Setup(c => c.CreateIfNotExistsAsync(It.IsAny<PublicAccessType>(), null, null, default))
            .ReturnsAsync(Response.FromValue(
                BlobsModelFactory.BlobContainerInfo(new ETag("etag"), DateTimeOffset.UtcNow),
                new FakeAzureResponse()));
        _blobClientMock.Setup(b => b.Uri).Returns(new Uri("https://fake.blob.core.windows.net/company-logos/1/logo.png"));
    }

    private TestableLogoStorageService NewService() => new(_containerClientMock.Object);

    [Fact]
    public async Task UploadAsync_FileTooLarge_ThrowsArgumentException()
    {
        var bytes = new byte[5 * 1024 * 1024 + 1];

        var act = () => NewService().UploadAsync(1, bytes, "logo.png", "image/png");

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*5MB limit*");
    }

    [Theory]
    [InlineData("logo.exe")]
    [InlineData("logo")]
    public async Task UploadAsync_DisallowedExtension_ThrowsArgumentException(string fileName)
    {
        var act = () => NewService().UploadAsync(1, new byte[] { 1, 2, 3 }, fileName, "image/png");

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*Invalid file format*");
    }

    [Fact]
    public async Task UploadAsync_DisallowedContentType_ThrowsArgumentException()
    {
        var act = () => NewService().UploadAsync(1, new byte[] { 1, 2, 3 }, "logo.png", "application/octet-stream");

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*Invalid content type*");
    }

    [Fact]
    public async Task UploadAsync_ValidPng_CreatesContainerAndUploadsAndReturnsUri()
    {
        _blobClientMock
            .Setup(b => b.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(
                BlobsModelFactory.BlobContentInfo(new ETag("etag"), DateTimeOffset.UtcNow, Array.Empty<byte>(), "", "", "", 0),
                new FakeAzureResponse()));

        var url = await NewService().UploadAsync(1, new byte[] { 1, 2, 3 }, "logo.png", "image/png");

        url.Should().Be("https://fake.blob.core.windows.net/company-logos/1/logo.png");
        _containerClientMock.Verify(c => c.CreateIfNotExistsAsync(PublicAccessType.Blob, null, null, default), Times.Once);
        _containerClientMock.Verify(c => c.GetBlobClient("1/logo.png"), Times.Once);
        _blobClientMock.Verify(b => b.UploadAsync(
            It.IsAny<Stream>(),
            It.Is<BlobUploadOptions>(o => o.HttpHeaders!.ContentType == "image/png"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UploadAsync_ValidSvg_UsesSvgExtensionAndContentType()
    {
        _blobClientMock
            .Setup(b => b.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(
                BlobsModelFactory.BlobContentInfo(new ETag("etag"), DateTimeOffset.UtcNow, Array.Empty<byte>(), "", "", "", 0),
                new FakeAzureResponse()));

        await NewService().UploadAsync(1, new byte[] { 1, 2, 3 }, "brand.svg", "image/svg+xml");

        _containerClientMock.Verify(c => c.GetBlobClient("1/logo.svg"), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_DeletesBlobForEveryAllowedExtension()
    {
        _blobClientMock
            .Setup(b => b.DeleteIfExistsAsync(It.IsAny<DeleteSnapshotsOption>(), It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(true, new FakeAzureResponse()));

        await NewService().DeleteAsync(1);

        _containerClientMock.Verify(c => c.GetBlobClient(It.IsAny<string>()), Times.Exactly(4));
        _blobClientMock.Verify(b => b.DeleteIfExistsAsync(
            It.IsAny<DeleteSnapshotsOption>(), It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()), Times.Exactly(4));
    }
}

/// <summary>Exposes LogoStorageService's protected test constructor without overriding any behavior.</summary>
internal class TestableLogoStorageService : LogoStorageService
{
    public TestableLogoStorageService(BlobContainerClient containerClient) : base(containerClient)
    {
    }
}

/// <summary>Minimal fake Response for wrapping values via Response.FromValue in Azure SDK unit tests.</summary>
internal sealed class FakeAzureResponse : Response
{
    public override int Status => 200;
    public override string ReasonPhrase => "OK";
    public override Stream? ContentStream { get => null; set { } }
    public override string ClientRequestId { get => ""; set { } }
    public override void Dispose() { }
    protected override bool TryGetHeader(string name, out string? value) { value = null; return false; }
    protected override bool TryGetHeaderValues(string name, out IEnumerable<string>? values) { values = null; return false; }
    protected override bool ContainsHeader(string name) => false;
    protected override IEnumerable<HttpHeader> EnumerateHeaders() => Array.Empty<HttpHeader>();
}
