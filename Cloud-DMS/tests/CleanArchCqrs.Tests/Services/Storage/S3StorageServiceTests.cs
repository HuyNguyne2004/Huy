using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Services.Storage;

public sealed class S3StorageServiceTests
{
    private static string Config(string endpoint, bool? forcePathStyle = null) =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["endpoint"] = endpoint,
            ["bucket"] = "clouddms-test",
            ["region"] = "ap-southeast-2",
            ["accessKey"] = "AKIAEXAMPLE",
            ["secretKey"] = "secret-example",
            ["capacityBytes"] = 53687091200L,
            ["forcePathStyle"] = forcePathStyle,
        });

    [Theory]
    [InlineData("https://s3.ap-southeast-2.amazonaws.com")]
    [InlineData("https://S3.AP-SOUTHEAST-2.AMAZONAWS.COM")]
    public void EndpointAws_ThiForcePathStyleLaFalse(string endpoint)
    {
        using var sut = new S3StorageService(Config(endpoint));
        Assert.False(sut.ForcePathStyle);
    }

    [Fact]
    public void EndpointKhongPhaiAws_ThiForcePathStyleLaTrue()
    {
        using var sut = new S3StorageService(Config("http://localhost:9000"));
        Assert.True(sut.ForcePathStyle);
    }

    [Fact]
    public void CoTruongForcePathStyle_ThiDungGiaTriDoChuKhongSuyRa()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com", forcePathStyle: true));
        Assert.True(sut.ForcePathStyle);
    }

    [Fact]
    public async Task MoveItemAsync_KhongNem()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
        await sut.MoveItemAsync("objects/abc", "objects", CancellationToken.None);
    }

    [Fact]
    public async Task DeleteFolderAsync_KhongNem()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
        await sut.DeleteFolderAsync("objects", CancellationToken.None);
    }

    [Fact]
    public async Task CreateFolderAsync_KhongCoParent_TraVeTenFolder()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
        var result = await sut.CreateFolderAsync("ACME", null, CancellationToken.None);
        Assert.Equal("ACME", result);
    }

    [Fact]
    public async Task CreateFolderAsync_CoParent_GhepPathTichLuy()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
        var tenant = await sut.CreateFolderAsync("ACME", null, CancellationToken.None);
        var dept = await sut.CreateFolderAsync("ACME-SALES", tenant, CancellationToken.None);
        Assert.Equal("ACME/ACME-SALES", dept);
    }

    [Fact]
    public async Task CreateFolderAsync_TenCoKyTuGachCheo_DuocThayBangGachNgang()
    {
        using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
        var result = await sut.CreateFolderAsync("a/b\\c", "parent", CancellationToken.None);
        Assert.Equal("parent/a-b-c", result);
    }
}
