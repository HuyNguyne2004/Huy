using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CleanArchCqrs.Tests.UserLifecycle;

public partial class OffboardEmployeeCommandHandlerTests
{
    [Fact]
    public async Task SameKeyReturnsOriginalResultAcrossContexts_WithoutRepeatingEffects()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(db);
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id, IdempotencyKey: "receipt-1");
        var first = await CreateHandler(db).Handle(request, default);
        Assert.True(first.IsSuccess, first.Error);
        var files = await db.FileEntries.Select(f => new { f.Id, f.AuthorizationVersion, f.FolderId }).ToArrayAsync();
        var folders = await db.Folders.CountAsync(); var grants = await db.ResourceGrants.CountAsync();
        using var replayDb = new AppDbContext((DbContextOptions<AppDbContext>)db.GetService<IDbContextOptions>(),
            Mock.Of<IDateTimeProvider>(clock => clock.UtcNow == DateTime.UtcNow));
        var replay = await CreateHandler(replayDb).Handle(request, default);
        Assert.True(replay.IsSuccess, replay.Error); Assert.Equal(first.Value, replay.Value);
        Assert.Equal(folders, await db.Folders.CountAsync()); Assert.Equal(grants, await db.ResourceGrants.CountAsync());
        Assert.Equal(files, await db.FileEntries.Select(f => new { f.Id, f.AuthorizationVersion, f.FolderId }).ToArrayAsync());
        Assert.Single(db.EmployeeOffboardingOperations); Assert.Single(db.Notifications); Assert.Single(db.EmailDeliveries);
        Assert.Single(db.AuditLogs.Where(a => a.Action == "OFFBOARD_EMPLOYEE"));
        _quotaAllocationServiceMock.Verify(x => x.ReclaimEmployeeAsync(s.Employee.Id, s.Dept.Id, It.IsAny<CancellationToken>()), Times.Once);
        _emailServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ChangedPayloadConflicts_AndNewKeyDoesNotPretendDisabledEmployeeSucceeded()
    {
        using var db = TestDbContextFactory.Create(); var s = SeedEmployeeWithNestedDrive(db);
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id, IdempotencyKey: "receipt-2");
        Assert.True((await CreateHandler(db).Handle(request, default)).IsSuccess);
        var conflict = await CreateHandler(db).Handle(request with { HandoverReason = "different" }, default);
        Assert.Equal("OFFBOARD_IDEMPOTENCY_CONFLICT", conflict.Error);
        Assert.True((await CreateHandler(db).Handle(request with { IdempotencyKey = "different-key" }, default)).IsFailure);
        Assert.Single(db.EmployeeOffboardingOperations); Assert.Single(db.Notifications);
    }

    [Theory]
    [InlineData("inactive-caller")]
    [InlineData("role-revoked")]
    [InlineData("other-department")]
    [InlineData("other-tenant")]
    public async Task ReceiptDoesNotBypassCurrentCallerAuthorization(string change)
    {
        using var db = TestDbContextFactory.Create(); var s = SeedEmployeeWithNestedDrive(db);
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id, IdempotencyKey: "receipt-3");
        Assert.True((await CreateHandler(db).Handle(request, default)).IsSuccess);
        var actor = await db.Users.SingleAsync(u => u.Id == _currentUserServiceMock.Object.UserId);
        if (change == "inactive-caller") actor.IsActive = false;
        if (change == "role-revoked") db.UserRoles.RemoveRange(db.UserRoles.Where(r => r.UserId == actor.Id));
        if (change == "other-department") actor.DepartmentId = Guid.NewGuid();
        if (change == "other-tenant") _currentUserServiceMock.Setup(x => x.TenantId).Returns(Guid.NewGuid());
        await db.SaveChangesAsync();
        Assert.True((await CreateHandler(db).Handle(request, default)).IsFailure);
        Assert.Single(db.EmployeeOffboardingOperations);
    }

    [Fact]
    public async Task OldReceiptCannotOffboardAReactivatedEmployee()
    {
        using var db = TestDbContextFactory.Create(); var s = SeedEmployeeWithNestedDrive(db);
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id, IdempotencyKey: "receipt-4");
        Assert.True((await CreateHandler(db).Handle(request, default)).IsSuccess);
        s.Employee.IsActive = true; s.Employee.AuthorizationVersion++;
        await db.SaveChangesAsync();
        Assert.Equal("OFFBOARD_OPERATION_STATE_CHANGED", (await CreateHandler(db).Handle(request, default)).Error);
        Assert.True(s.Employee.IsActive);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SecurityFailureAfterCommitIsResumedWithoutRepeatingHandover(int failingCall)
    {
        using var db = TestDbContextFactory.Create(); var s = SeedEmployeeWithNestedDrive(db);
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id, IdempotencyKey: "receipt-5");
        var coordinator = new Mock<IAuthorizationMutationCoordinator>(); var calls = 0; var fail = true;
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
            It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest mutation, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                calls++;
                if (fail && calls == failingCall) throw new SecurityUnavailableException();
                await persist(ct); await db.SaveChangesAsync(ct);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Pending);
            });
        OffboardEmployeeCommandHandler Handler() => new(db, _currentUserServiceMock.Object, _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object, _physicalMoveServiceMock.Object, _storageServiceFactoryMock.Object,
            new DataHandoverEngine(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<DataHandoverEngine>.Instance),
            logger: _loggerMock.Object, coordinator: coordinator.Object);
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => Handler().Handle(request, default));
        Assert.False(s.Employee.IsActive); Assert.Null((await db.EmployeeOffboardingOperations.SingleAsync()).SecurityEnqueuedAt);
        var folders = await db.Folders.CountAsync(); fail = false;
        var resumed = await Handler().Handle(request, default);
        Assert.True(resumed.IsSuccess, resumed.Error);
        Assert.NotNull((await db.EmployeeOffboardingOperations.SingleAsync()).SecurityEnqueuedAt);
        Assert.Equal(folders, await db.Folders.CountAsync()); Assert.Single(db.Notifications); Assert.Single(db.EmailDeliveries);
        _quotaAllocationServiceMock.Verify(x => x.ReclaimEmployeeAsync(s.Employee.Id, s.Dept.Id, It.IsAny<CancellationToken>()), Times.Once);
    }
}
