using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.RequestFreeUpSpace;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

public class RequestFreeUpSpaceTests
{
    private static (Infrastructure.Persistence.AppDbContext db, Guid tenantId, Guid deptId, Guid adminId, Guid userId) Seed()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACME", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "admin@test.example", "Admin", "User", null) { Id = adminId });
        db.Users.Add(new User(tenantId, deptId, "employee@test.example", "Employee", "User", null) { Id = userId });
        db.SaveChanges();
        return (db, tenantId, deptId, adminId, userId);
    }

    [Fact]
    public async Task Request_SendsOneNotificationToUser_ListingTop10LargestChargedFiles()
    {
        var (db, tenantId, deptId, adminId, userId) = Seed();

        // Tạo QuotaAllocation cho user
        var allocationId = Guid.NewGuid();
        var provId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider
            { Id = provId, Name = "S3", TotalCapacityBytes = 100L * 1024 * 1024 * 1024, IsActive = true, ConfigEncrypted = string.Empty });
        db.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = allocationId,
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = userId,
            StorageProviderId = provId,
            RootAllocationId = allocationId,
            GrantedBytes = 10L * 1024 * 1024 * 1024
        });
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DepartmentId = deptId,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 7L * 1024 * 1024 * 1024
        });

        // 12 files tính quota: file 1–12 với SizeBytes khác nhau (MB để dễ kiểm)
        // File 11: IsDeleted = true (thùng rác)
        // File 12: QuotaReleasedAt != null (không được liệt kê)
        for (int i = 1; i <= 12; i++)
        {
            db.FileEntries.Add(new FileEntry
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OwnerId = userId,
                QuotaAllocationId = allocationId,
                Name = $"file{i:D2}.pdf",
                StorageKey = $"key{i}",
                ContentType = "application/pdf",
                SizeBytes = i * 1024L * 1024, // i MB
                QuotaReleasedAt = i == 12 ? DateTimeOffset.UtcNow : null,
                IsDeleted = i == 11
            });
        }
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);
        currentUser.Setup(x => x.Role).Returns("DepartmentAdmin");
        currentUser.Setup(x => x.DepartmentId).Returns(deptId);

        IReadOnlyCollection<User>? capturedRecipients = null;
        string? capturedTitle = null;
        string? capturedContent = null;
        NotificationType? capturedType = null;

        var notifier = new Mock<ISystemNotifier>();
        notifier.Setup(x => x.NotifyAsync(
                It.IsAny<IReadOnlyCollection<User>>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<NotificationType>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<User>, string, string, NotificationType, CancellationToken>(
                (r, t, c, tp, _) => { capturedRecipients = r; capturedTitle = t; capturedContent = c; capturedType = tp; })
            .Returns(Task.CompletedTask);

        var handler = new RequestFreeUpSpaceCommandHandler(db, currentUser.Object, notifier.Object);
        var result = await handler.Handle(new RequestFreeUpSpaceCommand(deptId, userId), default);

        Assert.True(result.IsSuccess);

        // Notifier được gọi đúng 1 lần
        notifier.Verify(x => x.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<NotificationType>(),
            It.IsAny<CancellationToken>()), Times.Once);

        Assert.NotNull(capturedRecipients);
        Assert.Single(capturedRecipients!);
        Assert.Equal(userId, capturedRecipients!.First().Id);
        Assert.Equal("Yêu cầu giải phóng dung lượng", capturedTitle);
        Assert.Equal(NotificationType.General, capturedType);

        // Top 10 theo SizeBytes giảm dần: file10–file01 (file12 bị loại vì QuotaReleasedAt, file11 vẫn vào vì chỉ IsDeleted)
        // Files 1–11 đều tính quota; top 10 = file11,file10,...file02
        Assert.Contains("file11.pdf", capturedContent!);
        Assert.Contains("file10.pdf", capturedContent!);
        Assert.Contains("file02.pdf", capturedContent!);
        Assert.DoesNotContain("file12.pdf", capturedContent!); // QuotaReleasedAt != null
        Assert.Contains("(trong thùng rác)", capturedContent!); // file11 là IsDeleted
        Assert.Contains("Tệp trong thùng rác vẫn được tính", capturedContent!);
    }

    [Fact]
    public async Task Request_DepartmentAdminOfOtherDepartment_Fails()
    {
        var (db, tenantId, deptId, adminId, userId) = Seed();
        var otherDeptId = Guid.NewGuid();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);
        currentUser.Setup(x => x.Role).Returns("DepartmentAdmin");
        currentUser.Setup(x => x.DepartmentId).Returns(otherDeptId); // khác deptId

        var notifier = new Mock<ISystemNotifier>();

        var handler = new RequestFreeUpSpaceCommandHandler(db, currentUser.Object, notifier.Object);
        var result = await handler.Handle(new RequestFreeUpSpaceCommand(deptId, userId), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("Bạn không có quyền quản lý hạn mức của phòng ban khác.", result.Errors.Single());

        notifier.Verify(x => x.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<NotificationType>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Request_UserNotInDepartment_Fails()
    {
        var (db, tenantId, deptId, adminId, userId) = Seed();

        // Chuyển user sang phòng ban khác
        var otherDeptId = Guid.NewGuid();
        db.Departments.Add(new Department(otherDeptId, tenantId, "HR", "HR"));
        var outsideUser = new User(tenantId, otherDeptId, "other@test.example", "Other", "User", null);
        db.Users.Add(outsideUser);
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);
        currentUser.Setup(x => x.Role).Returns("DepartmentAdmin");
        currentUser.Setup(x => x.DepartmentId).Returns(deptId);

        var notifier = new Mock<ISystemNotifier>();

        var handler = new RequestFreeUpSpaceCommandHandler(db, currentUser.Object, notifier.Object);
        var result = await handler.Handle(new RequestFreeUpSpaceCommand(deptId, outsideUser.Id), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("Người dùng không thuộc phòng ban được chỉ định.", result.Errors.Single());

        notifier.Verify(x => x.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<NotificationType>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }
}
