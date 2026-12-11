using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Commands.RollbackFileVersion;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileVersions;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public class FileConflictAndVersioningTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly Mock<ILogger<RollbackFileVersionCommandHandler>> _rollbackLoggerMock = new();

    [Fact]
    public async Task Rollback_WhenCallerIsNotOwner_FailsWithStrictOwnership()
    {
        // Arrange: File do user1 tạo, nhưng user2 gọi rollback
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var user1Id = Guid.NewGuid();
        var user2Id = Guid.NewGuid();

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = user1Id,
            Name = "contract.docx",
            SizeBytes = 1024,
            StorageKey = "key-v2",
            DocumentVersion = 2,
            IsDeleted = false
        };
        context.FileEntries.Add(file);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(user2Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenantId);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        var quota = new UploadQuota(context);

        var handler = new RollbackFileVersionCommandHandler(
            context,
            _currentUserMock.Object,
            coordinatorMock.Object,
            quota,
            _rollbackLoggerMock.Object
        );

        // Act
        var result = await handler.Handle(new RollbackFileVersionCommand(file.Id, 1), CancellationToken.None);

        // Assert: Chặn theo mô hình Strict Ownership
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn chỉ có quyền khôi phục phiên bản cho tệp tin do chính mình tải lên.");
    }

    [Fact]
    public async Task Rollback_WhenVersionAlreadyDeletedPhysically_Fails()
    {
        // Arrange: File của user1, nhưng version 1 đã bị dọn dẹp vật lý (PhysicalStorageDeletedAt != null sau 60 phút)
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "GDrive",
            Type = StorageProviderType.GoogleDrive,
            IsActive = true
        };
        context.StorageProviders.Add(provider);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            Name = "report.xlsx",
            SizeBytes = 2048,
            StorageKey = "key-v2",
            DocumentVersion = 2,
            StorageProviderId = provider.Id,
            IsDeleted = false
        };
        context.FileEntries.Add(file);

        var oldVersion = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 1,
            SizeBytes = 1500,
            ObjectKey = "key-v1",
            ProviderId = provider.Id,
            PhysicalStorageDeletedAt = DateTimeOffset.UtcNow.AddMinutes(-10), // Đã xóa vật lý
            ScanStatus = FileScanStatus.Clean
        };
        context.FileContentVersions.Add(oldVersion);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(userId);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenantId);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        var quota = new UploadQuota(context);

        var handler = new RollbackFileVersionCommandHandler(
            context,
            _currentUserMock.Object,
            coordinatorMock.Object,
            quota,
            _rollbackLoggerMock.Object
        );

        // Act
        var result = await handler.Handle(new RollbackFileVersionCommand(file.Id, 1), CancellationToken.None);

        // Assert: Không thể rollback bản đã giải phóng vật lý
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("giải phóng dung lượng vật lý");
    }

    [Fact]
    public async Task Rollback_WhenValid_IncrementsDocumentVersion_AndCreatesSnapshot()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var user = new User(tenantId, null, "owner@acme.com", "John", "Doe", null) { Id = userId };
        context.Users.Add(user);

        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Google Drive",
            Type = StorageProviderType.GoogleDrive,
            IsActive = true
        };
        context.StorageProviders.Add(provider);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            Name = "design.fig",
            SizeBytes = 5000,
            StorageKey = "key-v2",
            DocumentVersion = 2,
            StorageProviderId = provider.Id,
            IsDeleted = false
        };
        context.FileEntries.Add(file);

        var v1Content = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 1,
            SizeBytes = 3000,
            ObjectKey = "key-v1",
            ProviderId = provider.Id,
            PhysicalStorageDeletedAt = null,
            ScanStatus = FileScanStatus.Clean
        };
        context.FileContentVersions.Add(v1Content);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(userId);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenantId);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    await work(ct);
                    await context.SaveChangesAsync(ct);
                    return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
                });

        var quota = new UploadQuota(context);

        var handler = new RollbackFileVersionCommandHandler(
            context,
            _currentUserMock.Object,
            coordinatorMock.Object,
            quota,
            _rollbackLoggerMock.Object
        );

        // Act
        var result = await handler.Handle(new RollbackFileVersionCommand(file.Id, 1), CancellationToken.None);

        // Assert: Nâng lên version 3 (newVersion = currentVersion + 1) và nội dung trỏ về key-v1
        result.IsSuccess.Should().BeTrue();
        file.DocumentVersion.Should().Be(3);
        file.StorageKey.Should().Be("key-v1");
        file.SizeBytes.Should().Be(3000);

        // Snapshot của version 3 được tạo trong CSDL
        var v3 = context.FileContentVersions.FirstOrDefault(v => v.FileId == file.Id && v.DocumentVersion == 3);
        v3.Should().NotBeNull();
        v3!.ObjectKey.Should().Be("key-v1");
        v3.SizeBytes.Should().Be(3000);
    }

    [Fact]
    public async Task GetFileVersions_ReturnsSortedVersions_AndCorrectCanRollbackFlag()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            Name = "specs.pdf",
            DocumentVersion = 2,
            SizeBytes = 4000,
            IsDeleted = false
        };
        context.FileEntries.Add(file);

        var v1 = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 1,
            SizeBytes = 2000,
            ObjectKey = "key-v1",
            ProviderId = Guid.NewGuid(),
            PhysicalStorageDeletedAt = null,
            CreatedAt = DateTime.UtcNow.AddHours(-1)
        };
        var v2 = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 2,
            SizeBytes = 4000,
            ObjectKey = "key-v2",
            ProviderId = Guid.NewGuid(),
            PhysicalStorageDeletedAt = null,
            CreatedAt = DateTime.UtcNow
        };
        context.FileContentVersions.AddRange(v1, v2);
        await context.SaveChangesAsync();

        var contextAccess = new FileAccessContext(new(userId, Guid.NewGuid()), tenantId);
        var resolverMock = new Mock<IFileAccessContextResolver>();
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(contextAccess);

        var stamp = new AuthorizationStamp("gen", PermissionNames.FileRead, contextAccess.Actor.SessionId, 1, 1,
            Array.Empty<ScopeVersionStamp>(), new("file", file.Id), 1);
        var grant = new FileAccessGrant(file.Id, 2, 1, stamp);

        var accessMock = new Mock<IFileAccessService>();
        accessMock.Setup(a => a.CheckAsync(It.IsAny<FileAccessContext>(), file.Id, PermissionNames.FileRead, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grant);

        var handler = new GetFileVersionsQueryHandler(context, resolverMock.Object, accessMock.Object);

        // Act
        var result = await handler.Handle(new GetFileVersionsQuery(file.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);

        // Bản đầu tiên là v2 (DocumentVersion DESC)
        var first = result.Value![0];
        first.DocumentVersion.Should().Be(2);
        first.IsCurrentVersion.Should().BeTrue();
        first.CanRollback.Should().BeFalse(); // Bản hiện tại không cần rollback

        // Bản thứ hai là v1
        var second = result.Value![1];
        second.DocumentVersion.Should().Be(1);
        second.IsCurrentVersion.Should().BeFalse();
        second.CanRollback.Should().BeTrue(); // Bản cũ còn lưu trữ và người gọi là owner -> CanRollback = true
    }
}
