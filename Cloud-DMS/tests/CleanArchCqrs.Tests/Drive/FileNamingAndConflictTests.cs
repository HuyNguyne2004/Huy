using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFile;
using CleanArchCqrs.Application.Features.Drive.Queries.CheckFileConflicts;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Drive;

public class FileNamingAndConflictTests
{
    private static User MakeUser(Guid id, Guid tenantId, Guid? deptId, string roleName)
    {
        var user = new User(tenantId, deptId, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    [Fact]
    public void AutoRenameCandidate_NoCollision_ReturnsSameName()
    {
        var result = FileNameRules.AutoRenameCandidate("file.txt", new[] { "other.txt", "doc.pdf" });
        result.Should().Be("file.txt");
    }

    [Fact]
    public void AutoRenameCandidate_Collision_AppendsCounter()
    {
        var result = FileNameRules.AutoRenameCandidate("file.txt", new[] { "file.txt" });
        result.Should().Be("file (1).txt");
    }

    [Fact]
    public void AutoRenameCandidate_CollisionCaseInsensitive_AppendsCounter()
    {
        var result = FileNameRules.AutoRenameCandidate("FILE.TXT", new[] { "file.txt" });
        result.Should().Be("FILE (1).TXT");
    }

    [Fact]
    public void AutoRenameCandidate_MultipleCollisions_IncrementsCounter()
    {
        var result = FileNameRules.AutoRenameCandidate("file.txt", new[] { "file.txt", "file (1).txt", "file (2).txt" });
        result.Should().Be("file (3).txt");
    }

    [Fact]
    public void AutoRenameCandidate_AlreadyHasCounterSuffix_IncrementsFromCurrent()
    {
        var result = FileNameRules.AutoRenameCandidate("file (1).txt", new[] { "file (1).txt" });
        result.Should().Be("file (2).txt");
    }

    [Fact]
    public async Task RenameFile_SiblingCollision_FailsWithDuplicateMessage()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var folderId = Guid.NewGuid();
        var file1Id = Guid.NewGuid();
        var file2Id = Guid.NewGuid();

        db.Folders.Add(new Folder
        {
            Id = folderId, TenantId = tenantId, Name = "Folder",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId
        });

        db.FileEntries.AddRange(
            new FileEntry
            {
                Id = file1Id, TenantId = tenantId, Name = "target.txt", FolderId = folderId,
                OwnerId = userId, StorageKey = "k1", ContentType = "text/plain",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
            },
            new FileEntry
            {
                Id = file2Id, TenantId = tenantId, Name = "other.txt", FolderId = folderId,
                OwnerId = userId, StorageKey = "k2", ContentType = "text/plain",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
            }
        );
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db);
        var handler = new RenameFileCommandHandler(
            db, driveAccessService,
            new Mock<IHandoverLockGuard>().Object, new Mock<IStorageServiceFactory>().Object,
            NullLogger<RenameFileCommandHandler>.Instance);

        // Attempt to rename other.txt to target.txt
        var result = await handler.Handle(new RenameFileCommand(file2Id, "target.txt"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Đã có tệp cùng tên trong thư mục này.");
    }

    [Fact]
    public async Task RenameFile_SameNameAsSelf_Succeeds()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var folderId = Guid.NewGuid();
        var file1Id = Guid.NewGuid();

        db.Folders.Add(new Folder
        {
            Id = folderId, TenantId = tenantId, Name = "Folder",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId
        });

        db.FileEntries.Add(new FileEntry
        {
            Id = file1Id, TenantId = tenantId, Name = "target.txt", FolderId = folderId,
            OwnerId = userId, StorageKey = "k1", ContentType = "text/plain",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
        });
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db);
        var handler = new RenameFileCommandHandler(
            db, driveAccessService,
            new Mock<IHandoverLockGuard>().Object, new Mock<IStorageServiceFactory>().Object,
            NullLogger<RenameFileCommandHandler>.Instance);

        var result = await handler.Handle(new RenameFileCommand(file1Id, "target.txt"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("target.txt");
    }

    [Fact]
    public async Task MoveFile_DestinationHasNameClash_AutoRenames()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var destFolderId = Guid.NewGuid();
        var srcFileId = Guid.NewGuid();
        var existingFileId = Guid.NewGuid();

        db.Folders.Add(new Folder
        {
            Id = destFolderId, TenantId = tenantId, Name = "DestFolder",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId
        });

        db.FileEntries.AddRange(
            new FileEntry
            {
                Id = srcFileId, TenantId = tenantId, Name = "report.docx", FolderId = null,
                OwnerId = userId, StorageKey = "k1", ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
            },
            new FileEntry
            {
                Id = existingFileId, TenantId = tenantId, Name = "report.docx", FolderId = destFolderId,
                OwnerId = userId, StorageKey = "k2", ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
            }
        );
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db);
        var handler = new MoveFileCommandHandler(
            db, driveAccessService,
            new Mock<IHandoverLockGuard>().Object, new CleanArchCqrs.Tests.Common.TestPhysicalFirstMoveService(db));

        var result = await handler.Handle(new MoveFileCommand(srcFileId, destFolderId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("report (1).docx");
        result.Value.FolderId.Should().Be(destFolderId);

        var movedFile = await db.FileEntries.FindAsync(srcFileId);
        movedFile!.Name.Should().Be("report (1).docx");
        movedFile.FolderId.Should().Be(destFolderId);
    }

    [Fact]
    public void AutoRenameCandidate_NfdInputCollidesWithNfcExisting_AppendsCounter()
    {
        var nfc = "Báo cáo.pdf".Normalize(System.Text.NormalizationForm.FormC);
        var nfd = "Báo cáo.pdf".Normalize(System.Text.NormalizationForm.FormD);

        var result = FileNameRules.AutoRenameCandidate(nfd, new[] { nfc });
        result.Should().Be("Báo cáo (1).pdf");
    }

    [Fact]
    public async Task CheckFileConflicts_DetectsCaseInsensitiveAndNfdDuplicates_IgnoresDeletedAndOtherUsersRoot()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();

        db.Users.AddRange(
            MakeUser(userId, tenantId, null, "Employee"),
            MakeUser(otherUserId, tenantId, null, "Employee"));

        var existingId = Guid.NewGuid();
        db.FileEntries.AddRange(
            new FileEntry
            {
                Id = existingId, TenantId = tenantId, Name = "Báo cáo.pdf", FolderId = null,
                OwnerId = userId, StorageKey = "k1", ContentType = "application/pdf",
                SizeBytes = 1024, OriginalSizeBytes = 2048, DocumentVersion = 3,
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false
            },
            new FileEntry
            {
                Id = Guid.NewGuid(), TenantId = tenantId, Name = "deleted.txt", FolderId = null,
                OwnerId = userId, StorageKey = "k2", ContentType = "text/plain",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = true
            },
            new FileEntry
            {
                Id = Guid.NewGuid(), TenantId = tenantId, Name = "other-user.txt", FolderId = null,
                OwnerId = otherUserId, StorageKey = "k3", ContentType = "text/plain",
                DriveKind = DriveKind.Personal, DriveOwnerId = otherUserId, IsDeleted = false
            }
        );
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var handler = new CheckFileConflictsQueryHandler(db, new DriveAccessService(currentUserMock.Object, db));
        var nfdDuplicate = "báo cáo.pdf".Normalize(System.Text.NormalizationForm.FormD);

        var result = await handler.Handle(
            new CheckFileConflictsQuery(
                DriveKind.Personal,
                null,
                null,
                new[] { nfdDuplicate, "Báo cáo.pdf", "deleted.txt", "other-user.txt", "fresh.txt" }),
            default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Conflicts.Should().HaveCount(2);

        result.Value.Conflicts[0].ExistingFileId.Should().Be(existingId);
        result.Value.Conflicts[0].SizeBytes.Should().Be(2048);
        result.Value.Conflicts[0].DocumentVersion.Should().Be(3);
        result.Value.Conflicts[0].SuggestedKeepBothName.Should().Be("báo cáo (1).pdf");

        result.Value.Conflicts[1].ExistingFileId.Should().Be(existingId);
        result.Value.Conflicts[1].SuggestedKeepBothName.Should().Be("Báo cáo (2).pdf");
    }

    [Fact]
    public async Task CheckFileConflicts_OtherUsersPersonalFolder_FailsWithAccessDenied()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        db.Users.AddRange(
            MakeUser(userId, tenantId, null, "Employee"),
            MakeUser(ownerId, tenantId, null, "Employee"));

        var folderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = folderId, TenantId = tenantId, Name = "Private",
            DriveKind = DriveKind.Personal, DriveOwnerId = ownerId, OwnerId = ownerId
        });
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var handler = new CheckFileConflictsQueryHandler(db, new DriveAccessService(currentUserMock.Object, db));
        var result = await handler.Handle(
            new CheckFileConflictsQuery(DriveKind.Personal, null, folderId, new[] { "test.txt" }),
            default);

        result.IsSuccess.Should().BeFalse();
    }
}
