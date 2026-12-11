using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateFileRetention;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public sealed class ExtendDocumentRetentionCommandHandlerTests
{
    private static ICurrentUserService User(Guid userId, Guid tenantId, Guid? departmentId = null, params string[] roles)
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(x => x.UserId).Returns(userId);
        m.Setup(x => x.TenantId).Returns(tenantId);
        m.Setup(x => x.DepartmentId).Returns(departmentId);
        m.Setup(x => x.Roles).Returns(new HashSet<string>(roles));
        m.Setup(x => x.Role).Returns(roles.FirstOrDefault() ?? "Employee");
        return m.Object;
    }

    private static ICurrentUserService User(Guid userId, Guid tenantId, params string[] roles)
        => User(userId, tenantId, null, roles);

    private static FileEntry SeedFile(AppDbContext ctx, Guid tenantId, Guid ownerId,
        FileLifecycle lifecycle = FileLifecycle.Active, bool isDeleted = false, int daysToExpiry = 3,
        DriveKind driveKind = DriveKind.Personal, Guid? driveOwnerId = null)
    {
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = ownerId,
            DriveKind = driveKind,
            DriveOwnerId = driveOwnerId ?? ownerId,
            Name = "tai-lieu.pdf",
            StorageKey = Guid.NewGuid().ToString("N"),
            Lifecycle = lifecycle,
            IsDeleted = isDeleted,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(daysToExpiry),
            ExpiryReminderStage = 3,
            ExpiryWarningSentAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        ctx.FileEntries.Add(file);
        ctx.SaveChanges();
        return file;
    }

    private static ExtendDocumentRetentionCommandHandler Handler(AppDbContext ctx, ICurrentUserService user)
        => new(ctx, user, NullLogger<ExtendDocumentRetentionCommandHandler>.Instance);

    private static UpdateFileRetentionCommandHandler UpdateHandler(AppDbContext ctx, ICurrentUserService user)
        => new(ctx, user, NullLogger<UpdateFileRetentionCommandHandler>.Instance);

    [Fact]
    public async Task Owner_CanExtend_AndResetsReminderStage()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var file = SeedFile(ctx, tenantId, ownerId, daysToExpiry: 2);

        var result = await Handler(ctx, User(ownerId, tenantId))
            .Handle(new ExtendDocumentRetentionCommand(file.Id, 30), default);

        Assert.True(result.IsSuccess);
        var updated = await ctx.FileEntries.FindAsync(file.Id);
        Assert.Null(updated!.ExpiryReminderStage);
        Assert.Null(updated.ExpiryWarningSentAt);
        Assert.True(updated.ExpiresAt > DateTimeOffset.UtcNow.AddDays(29));
    }

    [Fact]
    public async Task CrossTenant_File_IsNotFound()
    {
        using var ctx = TestDbContextFactory.Create();
        var ownerId = Guid.NewGuid();
        var file = SeedFile(ctx, Guid.NewGuid(), ownerId);

        var result = await Handler(ctx, User(ownerId, Guid.NewGuid()))
            .Handle(new ExtendDocumentRetentionCommand(file.Id, 30), default);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task NonOwner_NonAdmin_IsForbidden()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var file = SeedFile(ctx, tenantId, Guid.NewGuid());

        var result = await Handler(ctx, User(Guid.NewGuid(), tenantId))
            .Handle(new ExtendDocumentRetentionCommand(file.Id, 30), default);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task TenantAdmin_SameTenant_IsForbidden()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var file = SeedFile(ctx, tenantId, Guid.NewGuid());

        var result = await Handler(ctx, User(Guid.NewGuid(), tenantId, "TenantAdmin"))
            .Handle(new ExtendDocumentRetentionCommand(file.Id, 10), default);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task BinnedFile_CannotBeExtended()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var file = SeedFile(ctx, tenantId, ownerId, FileLifecycle.Binned, isDeleted: true);

        var result = await Handler(ctx, User(ownerId, tenantId))
            .Handle(new ExtendDocumentRetentionCommand(file.Id, 30), default);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task DepartmentAdmin_SameDept_CanManageDepartmentSharedFile_ButNotOtherDeptOrPersonal()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var otherDeptId = Guid.NewGuid();
        var uploaderId = Guid.NewGuid();
        var deptAdminId = Guid.NewGuid();

        var sharedFile = SeedFile(ctx, tenantId, uploaderId, driveKind: DriveKind.DepartmentShared, driveOwnerId: deptId);
        var otherDeptSharedFile = SeedFile(ctx, tenantId, uploaderId, driveKind: DriveKind.DepartmentShared, driveOwnerId: otherDeptId);
        var personalFile = SeedFile(ctx, tenantId, uploaderId, driveKind: DriveKind.Personal, driveOwnerId: uploaderId);

        var deptAdmin = User(deptAdminId, tenantId, deptId, "DepartmentAdmin");

        Assert.True((await Handler(ctx, deptAdmin).Handle(new ExtendDocumentRetentionCommand(sharedFile.Id, 15), default)).IsSuccess);
        Assert.True((await UpdateHandler(ctx, deptAdmin).Handle(new UpdateFileRetentionCommand(sharedFile.Id, RetentionDays: 60), default)).IsSuccess);

        Assert.True((await Handler(ctx, deptAdmin).Handle(new ExtendDocumentRetentionCommand(otherDeptSharedFile.Id, 15), default)).IsFailure);
        Assert.True((await UpdateHandler(ctx, deptAdmin).Handle(new UpdateFileRetentionCommand(personalFile.Id, RetentionDays: 60), default)).IsFailure);
    }

    [Fact]
    public async Task UpdateRetention_OwnerCanShortenOrSetExactDate_AndResetsReminderStage()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var file = SeedFile(ctx, tenantId, ownerId, daysToExpiry: 90);

        var shortenResult = await UpdateHandler(ctx, User(ownerId, tenantId))
            .Handle(new UpdateFileRetentionCommand(file.Id, RetentionDays: 10), default);

        Assert.True(shortenResult.IsSuccess);
        var afterShorten = await ctx.FileEntries.FindAsync(file.Id);
        Assert.Null(afterShorten!.ExpiryReminderStage);
        Assert.Null(afterShorten.ExpiryWarningSentAt);
        Assert.True(afterShorten.ExpiresAt < DateTimeOffset.UtcNow.AddDays(11));

        var exactDate = DateTimeOffset.UtcNow.AddDays(45);
        var exactResult = await UpdateHandler(ctx, User(ownerId, tenantId))
            .Handle(new UpdateFileRetentionCommand(file.Id, NewExpiresAt: exactDate), default);

        Assert.True(exactResult.IsSuccess);
        var afterExact = await ctx.FileEntries.FindAsync(file.Id);
        Assert.Equal(exactDate, afterExact!.ExpiresAt);
    }
}
