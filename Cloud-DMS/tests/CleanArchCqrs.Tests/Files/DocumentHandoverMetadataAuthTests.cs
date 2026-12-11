using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.Queries.GetDocumentDetails;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public sealed class DocumentHandoverMetadataAuthTests
{
    private static Mock<ICurrentUserService> MockUser(Guid userId, Guid tenantId, string role = "DepartmentAdmin")
    {
        var mock = new Mock<ICurrentUserService>();
        mock.SetupGet(u => u.UserId).Returns(userId);
        mock.SetupGet(u => u.TenantId).Returns(tenantId);
        mock.SetupGet(u => u.Role).Returns(role);
        mock.SetupGet(u => u.Roles).Returns(new HashSet<string> { role });
        mock.SetupGet(u => u.Email).Returns("newlead@example.com");
        mock.SetupGet(u => u.IsAuthenticated).Returns(true);
        return mock;
    }

    private static (Tenant tenant, User oldAdmin, User newAdmin, User outsider, FileEntry handedOverFile)
        SeedHandedOverFile(Infrastructure.Persistence.AppDbContext db)
    {
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme", Code = "ACME", StorageQuotaBytes = 1_000_000 };
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "DE", Code = "DE", QuotaBytes = 500_000, IsActive = true };
        var oldAdmin = new User(tenant.Id, dept.Id, "old@acme.com", "Huy", "Nguyen", null);
        var newAdmin = new User(tenant.Id, dept.Id, "new@acme.com", "New", "Lead", null);
        var outsider = new User(tenant.Id, dept.Id, "outsider@acme.com", "Other", "User", null);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = newAdmin.Id,
            Name = "handover-guide.docx",
            StorageKey = "drive-key",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            SizeBytes = 1024,
            ScanStatus = "Clean"
        };

        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.AddRange(oldAdmin, newAdmin, outsider);
        db.FileEntries.Add(file);
        db.SaveChanges();

        return (tenant, oldAdmin, newAdmin, outsider, file);
    }

    [Fact]
    public async Task GetDocumentDetails_AllowsNewPersonalDriveOwnerAfterHandover()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, _, newAdmin, _, file) = SeedHandedOverFile(db);

        var handler = new GetDocumentDetailsQueryHandler(db, MockUser(newAdmin.Id, tenant.Id).Object);
        var result = await handler.Handle(new GetDocumentDetailsQuery(file.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.FileId.Should().Be(file.Id);
        result.Value.Name.Should().Be("handover-guide.docx");
    }

    [Fact]
    public async Task GetDocumentDetails_DeniesUnrelatedUserWithoutShare()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, _, _, outsider, file) = SeedHandedOverFile(db);

        var handler = new GetDocumentDetailsQueryHandler(db, MockUser(outsider.Id, tenant.Id, "Employee").Object);
        var result = await handler.Handle(new GetDocumentDetailsQuery(file.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không có quyền");
    }

    [Fact]
    public async Task UpdateDocumentMetadata_AllowsNewPersonalDriveOwnerAfterHandover()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, _, newAdmin, _, file) = SeedHandedOverFile(db);

        var handler = new UpdateDocumentMetadataCommandHandler(
            db, MockUser(newAdmin.Id, tenant.Id).Object, NullLogger<UpdateDocumentMetadataCommandHandler>.Instance);

        var result = await handler.Handle(new UpdateDocumentMetadataCommand(
            FileId: file.Id,
            Title: "Tai lieu ban giao da cap nhat",
            OtherTitle: null,
            IssueYear: 2026,
            IssueMonth: 12,
            IssueDay: 8,
            Keywords: "handover",
            Abstract: "Tom tat",
            Description: "Mo ta"
        ), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var savedMeta = db.FileMetadatas.SingleOrDefault(m => m.FileEntryId == file.Id);
        savedMeta.Should().NotBeNull();
        savedMeta!.Title.Should().Be("Tai lieu ban giao da cap nhat");
    }

    [Fact]
    public async Task UpdateDocumentMetadata_DeniesUnrelatedUserTenantAdminAndCrossTenant()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, _, newAdmin, outsider, file) = SeedHandedOverFile(db);

        var outsiderHandler = new UpdateDocumentMetadataCommandHandler(
            db, MockUser(outsider.Id, tenant.Id, "Employee").Object, NullLogger<UpdateDocumentMetadataCommandHandler>.Instance);
        var outsiderResult = await outsiderHandler.Handle(new UpdateDocumentMetadataCommand(
            file.Id, "Denied", null, 2026, null, null, null, null, null), CancellationToken.None);
        outsiderResult.IsSuccess.Should().BeFalse();

        var tenantAdminHandler = new UpdateDocumentMetadataCommandHandler(
            db, MockUser(Guid.NewGuid(), tenant.Id, "TenantAdmin").Object, NullLogger<UpdateDocumentMetadataCommandHandler>.Instance);
        var tenantAdminResult = await tenantAdminHandler.Handle(new UpdateDocumentMetadataCommand(
            file.Id, "Denied", null, 2026, null, null, null, null, null), CancellationToken.None);
        tenantAdminResult.IsSuccess.Should().BeFalse();

        var crossTenantHandler = new UpdateDocumentMetadataCommandHandler(
            db, MockUser(newAdmin.Id, Guid.NewGuid(), "DepartmentAdmin").Object, NullLogger<UpdateDocumentMetadataCommandHandler>.Instance);
        var crossTenantResult = await crossTenantHandler.Handle(new UpdateDocumentMetadataCommand(
            file.Id, "Denied", null, 2026, null, null, null, null, null), CancellationToken.None);
        crossTenantResult.IsSuccess.Should().BeFalse();
    }
}
