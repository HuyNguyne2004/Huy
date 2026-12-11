using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Infrastructure.Workers;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CloudDms.IntegrationTests.Quota;

[Collection("Multipart recovery quota MySQL")]
public sealed class OffboardingReplayIntegrationTests(MySqlFixture mysql)
{
    private async Task<(Guid Tenant, Guid Department, Guid Actor, Guid Employee)> Seed()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Offboard replay", Guid.NewGuid().ToString("N")[..8], 1000);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Department", "REPLAY");
        var actor = new User(tenant.Id, dept.Id, $"{Guid.NewGuid():N}@test.example", "Lead", "User", null);
        var employee = new User(tenant.Id, dept.Id, $"{Guid.NewGuid():N}@test.example", "Employee", "User", null);
        var managerRole = await db.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin") ?? new Role(Guid.NewGuid(), "DepartmentAdmin", "Manager");
        var employeeRole = await db.Roles.FirstOrDefaultAsync(r => r.Name == "Employee") ?? new Role(Guid.NewGuid(), "Employee", "Employee");
        if (db.Entry(managerRole).State == EntityState.Detached) db.Roles.Add(managerRole);
        if (db.Entry(employeeRole).State == EntityState.Detached) db.Roles.Add(employeeRole);
        db.Tenants.Add(tenant); db.Departments.Add(dept); db.Users.AddRange(actor, employee);
        db.UserRoles.AddRange(new UserRole(Guid.NewGuid(), actor.Id, managerRole.Id), new UserRole(Guid.NewGuid(), employee.Id, employeeRole.Id));
        await db.SaveChangesAsync(); return (tenant.Id, dept.Id, actor.Id, employee.Id);
    }

    private static OffboardEmployeeCommandHandler Handler(AppDbContext db, Guid actorId, Guid tenantId, IQuotaAllocationService quota)
    {
        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.IsAuthenticated).Returns(true); current.Setup(x => x.UserId).Returns(actorId);
        current.Setup(x => x.TenantId).Returns(tenantId);
        return new(db, current.Object, Mock.Of<IEmailService>(), quota, Mock.Of<IPhysicalMoveService>(), Mock.Of<IStorageServiceFactory>(),
            new DataHandoverEngine(db, NullLogger<DataHandoverEngine>.Instance), logger: NullLogger<OffboardEmployeeCommandHandler>.Instance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentRequestsCommitOneHandover_AndOnlyMatchingKeyReplays(bool sameKey)
    {
        var s = await Seed();
        await using var first = mysql.CreateDbContext(enableRetryOnFailure: true);
        await using var second = mysql.CreateDbContext(enableRetryOnFailure: true);
        var quota = new Mock<IQuotaAllocationService>();
        quota.Setup(x => x.ReclaimEmployeeAsync(s.Employee, s.Department, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmployeeQuotaReclamation(0, 0, 0));
        var request = new OffboardEmployeeCommand(s.Tenant, s.Employee, s.Actor, IdempotencyKey: "same-operation");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var results = await Task.WhenAll(Handler(first, s.Actor, s.Tenant, quota.Object).Handle(request, deadline.Token),
            Handler(second, s.Actor, s.Tenant, quota.Object).Handle(request with { IdempotencyKey = sameKey ? request.IdempotencyKey : "another-operation" }, deadline.Token));
        Assert.Equal(sameKey ? 2 : 1, results.Count(r => r.IsSuccess));
        if (sameKey) Assert.Equal(results[0].Value, results[1].Value);
        await using var verify = mysql.CreateDbContext();
        Assert.Single(await verify.EmployeeOffboardingOperations.Where(x => x.TenantId == s.Tenant).ToArrayAsync());
        Assert.Single(await verify.Folders.Where(x => x.TenantId == s.Tenant).ToArrayAsync());
        Assert.Single(await verify.AuditLogs.Where(x => x.TenantId == s.Tenant && x.Action == "OFFBOARD_EMPLOYEE").ToArrayAsync());
        Assert.Single(await verify.EmailDeliveries.Where(x => x.TenantId == s.Tenant).ToArrayAsync());
        quota.Verify(x => x.ReclaimEmployeeAsync(s.Employee, s.Department, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PreCommitFailureRollsBackDeactivationAndDoesNotWriteReceiptOrEmail()
    {
        var s = await Seed(); await using var db = mysql.CreateDbContext(enableRetryOnFailure: true);
        var quota = new Mock<IQuotaAllocationService>();
        quota.Setup(x => x.ReclaimEmployeeAsync(s.Employee, s.Department, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessRuleException("Injected quota failure"));
        var result = await Handler(db, s.Actor, s.Tenant, quota.Object)
            .Handle(new(s.Tenant, s.Employee, s.Actor, IdempotencyKey: "rollback"), default);
        Assert.True(result.IsFailure);
        await using var verify = mysql.CreateDbContext();
        Assert.True((await verify.Users.SingleAsync(u => u.Id == s.Employee)).IsActive);
        Assert.Empty(await verify.EmployeeOffboardingOperations.Where(o => o.TenantId == s.Tenant).ToArrayAsync());
        Assert.Empty(await verify.EmailDeliveries.Where(o => o.TenantId == s.Tenant).ToArrayAsync());
    }

    [Fact]
    public async Task MultipleEmailWorkersCannotSendAnActivelyLeasedDeliveryTwice()
    {
        var s = await Seed(); Guid deliveryId;
        await using (var db = mysql.CreateDbContext())
        {
            var row = new EmailDelivery { TenantId = s.Tenant, RecipientUserId = s.Actor };
            deliveryId = row.Id; db.EmailDeliveries.Add(row); await db.SaveChangesAsync();
        }
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var email = new Mock<IEmailService>();
        email.Setup(x => x.SendSystemNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string to, string name, string title, string content, CancellationToken ct) =>
            { started.TrySetResult(); await finish.Task.WaitAsync(ct); });
        using var provider = new ServiceCollection().AddScoped(_ => mysql.CreateDbContext()).AddSingleton(email.Object).BuildServiceProvider();
        var worker = new EmailDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailDeliveryWorker>.Instance);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var first = worker.ProcessBatchAsync(deadline.Token); await started.Task.WaitAsync(deadline.Token);
        try
        {
            await worker.ProcessBatchAsync(deadline.Token);
            email.Verify(x => x.SendSystemNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        finally { finish.TrySetResult(); await first; }
        await using var verify = mysql.CreateDbContext();
        Assert.NotNull((await verify.EmailDeliveries.SingleAsync(x => x.Id == deliveryId)).SentAt);
    }
}
