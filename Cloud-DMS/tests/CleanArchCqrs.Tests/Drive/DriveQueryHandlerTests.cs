using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;
using CleanArchCqrs.Application.Features.Drive.Queries.GetDriveChildren;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Queries.GetTenantFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Handler-level tests for GetDepartmentFiles and GetTenantFiles drive ACL rules.
/// </summary>
public class DriveQueryHandlerTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static (Tenant, Department, User) SeedTenantDeptAdmin(AppDbContext db)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Tenant X", "TX", 100L * 1024 * 1024 * 1024);
        db.Tenants.Add(tenant);

        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "IT Dept",
            Code = "IT",
            StorageQuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        db.Departments.Add(dept);

        var adminUser = new User(tenant.Id, dept.Id, "admin@x.com", "Admin", "User", null);
        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", null);
        db.Roles.Add(deptAdminRole);
        var userRole = new UserRole(Guid.NewGuid(), adminUser.Id, deptAdminRole.Id) { Role = deptAdminRole };
        adminUser.UserRoles = new List<UserRole> { userRole };
        db.Users.Add(adminUser);

        db.SaveChanges();
        return (tenant, dept, adminUser);
    }

    // -----------------------------------------------------------------------
    //  Test 1: GetDepartmentFiles_ExcludesEmployeesPersonalFiles
    // -----------------------------------------------------------------------

    [Fact]
    public async Task GetDepartmentFiles_ExcludesEmployeesPersonalFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        // Seed an employee (personal drive)
        var employee = new User(tenant.Id, dept.Id, "emp@x.com", "Emp", "User", null);
        db.Users.Add(employee);

        // Personal file — should NOT be returned
        var personalFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = employee.Id,
            Name = "personal.docx",
            StorageKey = "k1",
            ContentType = "application/octet-stream",
            Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
            // Production luon set hai field nay cho file kho rieng cua nhan vien.
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id
        };

        // Shared file — SHOULD be returned
        var sharedFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = adminUser.Id,
            Name = "shared.docx",
            StorageKey = "k2",
            ContentType = "application/octet-stream",
            Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id
        };
        db.FileEntries.AddRange(personalFile, sharedFile);
        db.SaveChanges();

        // Mock IDriveAccessService — EnsureCanManageAsync succeeds for the admin
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);

        var handler = new GetDepartmentFilesQueryHandler(db, driveAccessMock.Object);
        var query = new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 };

        var result = await handler.Handle(query, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Files.Should().HaveCount(1);
        result.Value.Files[0].Id.Should().Be(sharedFile.Id);
    }

    // -----------------------------------------------------------------------
    //  Listing cap phong ban khong duoc ro kho rieng cua nhan vien
    // -----------------------------------------------------------------------

    /// <summary>Dung lai mock IDriveAccessService cho phep admin quan ly kho chung cua phong.</summary>
    private static GetDepartmentFilesQueryHandler DeptFilesHandler(AppDbContext db, Tenant tenant, Department dept)
    {
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        return new GetDepartmentFilesQueryHandler(db, driveAccessMock.Object);
    }

    private static FileEntry PersonalFile(Tenant tenant, Department dept, User owner, string name) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant.Id,
        OwnerId = owner.Id,
        Name = name,
        StorageKey = "k-" + name,
        ContentType = "application/octet-stream",
        Lifecycle = FileLifecycle.Active,
        DriveKind = DriveKind.Personal,
        DriveOwnerId = owner.Id,
        DepartmentId = dept.Id,
        OwningDepartmentId = dept.Id
    };

    [Fact]
    public async Task GetDepartmentFiles_ExcludesEmployeesPersonalFolders()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        var employee = new User(tenant.Id, dept.Id, "emp@x.com", "Emp", "User", null);
        db.Users.Add(employee);

        var personalFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "rieng-cua-nv",
            OwnerId = employee.Id, DepartmentId = dept.Id, ParentFolderId = null,
            DriveKind = DriveKind.Personal, DriveOwnerId = employee.Id
        };
        var sharedFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "kho-chung",
            OwnerId = adminUser.Id, DepartmentId = dept.Id, ParentFolderId = null,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id
        };
        db.Folders.AddRange(personalFolder, sharedFolder);
        db.SaveChanges();

        var result = await DeptFilesHandler(db, tenant, dept)
            .Handle(new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Folders!.Should().HaveCount(1);
        result.Value.Folders![0].Id.Should().Be(sharedFolder.Id);
    }



    [Fact]
    public async Task GetDepartmentFiles_KeepsHandoverFileInSharedDrive()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);

        var employee = new User(tenant.Id, dept.Id, "emp@x.com", "Emp", "User", null);
        db.Users.Add(employee);

        // File ban giao: tac gia la nhan vien nhung da chuyen vao kho chung cua phong.
        var handoverFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = employee.Id,
            Name = "ban-giao.docx",
            StorageKey = "k-handover",
            ContentType = "application/octet-stream",
            Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id
        };
        db.FileEntries.Add(handoverFile);
        db.SaveChanges();

        var result = await DeptFilesHandler(db, tenant, dept)
            .Handle(new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Files.Should().ContainSingle(f => f.Id == handoverFile.Id);
    }

    // -----------------------------------------------------------------------
    //  Chi DepartmentAdmin cua phong va interim TenantAdmin doc duoc listing
    // -----------------------------------------------------------------------

    private static Mock<ICurrentUserService> CurrentUser(Guid userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(s => s.IsAuthenticated).Returns(true);
        mock.Setup(s => s.UserId).Returns(userId);
        return mock;
    }

    /// <summary>Them mot user co role chi dinh vao phong, kem UserRoles de QuotaAccountRoles.Resolve doc duoc.</summary>
    private static User SeedUserWithRole(AppDbContext db, Tenant tenant, Guid? deptId, string email, string roleName)
    {
        var user = new User(tenant.Id, deptId, email, "Test", "User", null);
        var role = new Role(Guid.NewGuid(), roleName, null);
        db.Roles.Add(role);
        var userRole = new UserRole(Guid.NewGuid(), user.Id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    [Fact]
    public async Task GetDepartmentFiles_Employee_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);
        var employee = SeedUserWithRole(db, tenant, dept.Id, "emp@x.com", "Employee");

        var driveAccessMock = new Mock<IDriveAccessService>();
        var handler = new GetDepartmentFilesQueryHandler(
            db, driveAccessMock.Object, CurrentUser(employee.Id).Object);

        var result = await handler.Handle(
            new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task GetDepartmentFiles_DepartmentAdminOfOtherDepartment_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);

        var otherDept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Other Dept",
            Code = "OD", StorageQuotaBytes = 1024, IsActive = true
        };
        db.Departments.Add(otherDept);
        db.SaveChanges();
        var otherAdmin = SeedUserWithRole(db, tenant, otherDept.Id, "other-admin@x.com", "DepartmentAdmin");

        var driveAccessMock = new Mock<IDriveAccessService>();
        var handler = new GetDepartmentFilesQueryHandler(
            db, driveAccessMock.Object, CurrentUser(otherAdmin.Id).Object);

        var result = await handler.Handle(
            new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task GetDepartmentFiles_InterimTenantAdmin_IsAllowed()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);
        var tenantAdmin = SeedUserWithRole(db, tenant, null, "ta@x.com", "TenantAdmin");

        // Interim: DriveAccessService cho phep quan ly kho chung cua phong khuyet.
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);

        var handler = new GetDepartmentFilesQueryHandler(
            db, driveAccessMock.Object, CurrentUser(tenantAdmin.Id).Object);

        var result = await handler.Handle(
            new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// IsAuthenticated duoc quyet dinh boi snapshot trong Redis do Auth service phat,
    /// khong phai boi bang Users cua DMS. Mot principal co token hop le nhung thieu hang
    /// Users khong duoc phep di qua tang kiem quyen.
    /// </summary>
    [Fact]
    public async Task GetDepartmentFiles_AuthenticatedUserWithoutDbRow_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);

        var sharedFile = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = Guid.NewGuid(),
            Name = "kho-chung.docx", StorageKey = "k-shared",
            ContentType = "application/octet-stream", Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id
        };
        db.FileEntries.Add(sharedFile);
        db.SaveChanges();

        var driveAccessMock = new Mock<IDriveAccessService>();
        var handler = new GetDepartmentFilesQueryHandler(
            db, driveAccessMock.Object, CurrentUser(Guid.NewGuid()).Object);

        var result = await handler.Handle(
            new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task GetDepartmentFiles_TenantAdminWithoutInterimAuthority_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, _) = SeedTenantDeptAdmin(db);
        var tenantAdmin = SeedUserWithRole(db, tenant, null, "ta@x.com", "TenantAdmin");

        // Khong tam quan ly phong nay: DriveAccessService tu choi.
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException("Bạn không có quyền truy cập Drive này."));

        var handler = new GetDepartmentFilesQueryHandler(
            db, driveAccessMock.Object, CurrentUser(tenantAdmin.Id).Object);

        var result = await handler.Handle(
            new GetDepartmentFilesQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeFalse();
    }

    /// <summary>
    /// Ten folder vat ly tren storage (vi du ACMER1-ITR1-shared, ACMER1-ITR1-{userId:N})
    /// khong duoc ro ra API: UI tung dung chung lam ten node folder gia.
    /// </summary>
    [Fact]
    public void GetDepartmentFiles_DoesNotExposePhysicalFolderNames()
    {
        typeof(DepartmentStorageSummaryDto).GetProperty("SharedFolderName").Should().BeNull();
        typeof(DepartmentStorageSummaryDto).GetProperty("PersonalFolderName").Should().BeNull();
    }

    // -----------------------------------------------------------------------
    //  Test 2: GetTenantFiles_TenantAdmin_ReturnsNoFileItems
    // -----------------------------------------------------------------------

    [Fact]
    public async Task GetTenantFiles_TenantAdmin_ReturnsNoFileItems()
    {
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "Tenant Y", "TY", 100L * 1024 * 1024 * 1024)
        {
            StorageUsedBytes = 12345L
        };
        db.Tenants.Add(tenant);

        // Seed a file so the storage totals would be non-zero, but file list must be empty
        var anyFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = Guid.NewGuid(),
            Name = "file.docx",
            StorageKey = "k3",
            ContentType = "application/octet-stream",
            Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = Guid.NewGuid()
        };
        db.FileEntries.Add(anyFile);
        db.SaveChanges();

        // Seed a TenantAdmin user with DB roles so the handler can load callerRoles
        var tenantAdminId = Guid.NewGuid();
        var tenantAdminUser = new User(tenantId, null, "ta@x.com", "TA", "User", null) { Id = tenantAdminId };
        var taRole = new Role(Guid.NewGuid(), "TenantAdmin", null);
        db.Roles.Add(taRole);
        var taUserRole = new UserRole(Guid.NewGuid(), tenantAdminId, taRole.Id);
        db.Users.Add(tenantAdminUser);
        db.UserRoles.Add(taUserRole);
        db.SaveChanges();

        // Simulate TenantAdmin: not SystemAdmin, so resolver is called
        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.Role).Returns("TenantAdmin");
        currentUserMock.Setup(s => s.UserId).Returns(tenantAdminId);

        // Resolver returns a context for the tenant
        var actorId = tenantAdminId;
        var fileContext = new FileAccessContext(new(actorId, Guid.NewGuid()), tenantId);
        var resolverMock = new Mock<IFileAccessContextResolver>();
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(fileContext);

        var aclMock = new Mock<IFileAclQuery>();
        var accessMock = new Mock<IFileAccessService>();

        var handler = new GetTenantFilesQueryHandler(db, resolverMock.Object, aclMock.Object, accessMock.Object, currentUserMock.Object);
        var query = new GetTenantFilesQuery { TenantId = tenantId, PageNumber = 1, PageSize = 20 };

        var result = await handler.Handle(query, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Files.Should().BeEmpty();
        // Storage totals remain
        result.Value.UsedBytes.Should().BeGreaterThanOrEqualTo(0);
    }

    // -----------------------------------------------------------------------
    //  Test 3: GetDriveChildren_InsidePendingHandover_ReturnsReadOnlyAndFlag
    // -----------------------------------------------------------------------

    [Fact]
    public async Task GetDriveChildren_InsidePendingHandover_ReturnsReadOnlyAndFlag()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        // Root: folder H (IsPendingHandover=true) and folder N (normal)
        var folderH = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "H",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = adminUser.Id,
            IsPendingHandover = true
        };
        var folderN = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "N",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = adminUser.Id,
            IsPendingHandover = false
        };
        // Child of H
        var folderHChild = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "H-Child",
            ParentFolderId = folderH.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = adminUser.Id,
            IsPendingHandover = false
        };
        db.Folders.AddRange(folderH, folderN, folderHChild);
        db.SaveChanges();

        var driveRef = new DriveRef(DriveKind.Personal, adminUser.Id, tenant.Id, null);
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.ResolveAsync(DriveKind.Personal, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        driveAccessMock
            .Setup(s => s.ResolveForReadAsync(DriveKind.Personal, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(It.IsAny<DriveKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);

        var handler = new GetDriveChildrenQueryHandler(driveAccessMock.Object, new DriveChildrenReader(db));

        // --- Call root (no FolderId) ---
        var rootResult = await handler.Handle(new GetDriveChildrenQuery(DriveKind.Personal, null, null), default);

        rootResult.IsSuccess.Should().BeTrue();
        rootResult.Value!.IsReadOnly.Should().BeFalse("root is not inside a pending handover folder");
        var hDto = rootResult.Value.Folders.FirstOrDefault(f => f.Id == folderH.Id);
        var nDto = rootResult.Value.Folders.FirstOrDefault(f => f.Id == folderN.Id);
        hDto.Should().NotBeNull();
        hDto!.IsPendingHandover.Should().BeTrue();
        nDto.Should().NotBeNull();
        nDto!.IsPendingHandover.Should().BeFalse();

        // --- Call with FolderId = child of H (should be read-only) ---
        var childResult = await handler.Handle(new GetDriveChildrenQuery(DriveKind.Personal, null, folderHChild.Id), default);

        childResult.IsSuccess.Should().BeTrue();
        childResult.Value!.IsReadOnly.Should().BeTrue("H-Child is inside a pending-handover ancestor (H)");
    }

    // -----------------------------------------------------------------------
    //  @ears EARS-28: Nhãn nhận biết thư mục bàn giao tại Kho chung
    // -----------------------------------------------------------------------

    private static Mock<IDriveAccessService> DeptSharedAccess(DriveRef driveRef)
    {
        var mock = new Mock<IDriveAccessService>();
        mock.Setup(s => s.ResolveAsync(DriveKind.DepartmentShared, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        mock.Setup(s => s.ResolveForReadAsync(DriveKind.DepartmentShared, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        mock.Setup(s => s.EnsureCanManageAsync(It.IsAny<DriveKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);
        return mock;
    }

    [Fact]
    public async Task GetDriveChildren_DepartmentSharedHandover_LabelsPerViewer()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        // B: người tiếp nhận (có grant Viewer). C: nhân viên khác (không grant).
        var userB = new User(tenant.Id, dept.Id, "b@x.com", "Dev", "B", null);
        var userC = new User(tenant.Id, dept.Id, "c@x.com", "Dev", "C", null);
        db.Users.AddRange(userB, userC);

        var handover = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "[Bàn giao] Dev A",
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, DepartmentId = dept.Id,
            IsPendingHandover = true, ParentFolderId = null
        };
        db.Folders.Add(handover);

        db.ResourceGrants.Add(new ResourceGrant
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id,
            ResourceKind = ResourceKind.Folder, ResourceId = handover.Id,
            PrincipalKind = PrincipalKind.User, PrincipalId = userB.Id,
            Role = ResourceRole.Viewer, ExpiresAt = null
        });
        db.SaveChanges();

        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var query = new GetDriveChildrenQuery(DriveKind.DepartmentShared, dept.Id, null);

        // --- B (người tiếp nhận) ---
        var handlerB = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(userB.Id).Object));
        var resB = await handlerB.Handle(query, default);
        resB.IsSuccess.Should().BeTrue();
        var fB = resB.Value!.Folders.FirstOrDefault(f => f.Id == handover.Id);
        fB.Should().NotBeNull("người tiếp nhận phải thấy thư mục bàn giao");
        fB!.IsHandoverRecipient.Should().BeTrue();
        fB.HandoverRecipientName.Should().BeNull();

        // --- C (nhân viên khác) không thấy ---
        var handlerC = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(userC.Id).Object));
        var resC = await handlerC.Handle(query, default);
        resC.IsSuccess.Should().BeTrue();
        resC.Value!.Folders.Should().NotContain(f => f.Id == handover.Id);

        // --- Trưởng phòng thấy tên người tiếp nhận ---
        var handlerAdmin = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(adminUser.Id).Object));
        var resAdmin = await handlerAdmin.Handle(query, default);
        resAdmin.IsSuccess.Should().BeTrue();
        var fAdmin = resAdmin.Value!.Folders.FirstOrDefault(f => f.Id == handover.Id);
        fAdmin.Should().NotBeNull();
        fAdmin!.HandoverRecipientName.Should().Be("Dev B");
        fAdmin.IsHandoverRecipient.Should().BeFalse();
    }

    [Fact]
    public async Task GetDriveChildren_DepartmentSharedCustody_NoRecipient_NameIsNull()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        // Custody: thư mục bàn giao không có grant Viewer nào
        var handover = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "[Bàn giao] Tester",
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, DepartmentId = dept.Id,
            IsPendingHandover = true, ParentFolderId = null
        };
        db.Folders.Add(handover);
        db.SaveChanges();

        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var handlerAdmin = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(adminUser.Id).Object));

        var res = await handlerAdmin.Handle(new GetDriveChildrenQuery(DriveKind.DepartmentShared, dept.Id, null), default);
        res.IsSuccess.Should().BeTrue();
        var f = res.Value!.Folders.FirstOrDefault(x => x.Id == handover.Id);
        f.Should().NotBeNull();
        f!.HandoverRecipientName.Should().BeNull();
        f.IsHandoverRecipient.Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    //  @ears EARS-25: Vào TRONG thư mục bàn giao — quản lý được ghi (không read-only),
    //  người tiếp nhận vẫn chỉ đọc.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task GetDriveChildren_InsideHandover_ManagerNotReadOnly_RecipientReadOnly()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept, adminUser) = SeedTenantDeptAdmin(db);

        var userB = new User(tenant.Id, dept.Id, "b@x.com", "Dev", "B", null);
        db.Users.Add(userB);

        var handover = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "[Bàn giao] Dev A",
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, DepartmentId = dept.Id,
            IsPendingHandover = true, ParentFolderId = null
        };
        var child = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Dự án X",
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, DepartmentId = dept.Id,
            IsPendingHandover = false, ParentFolderId = handover.Id
        };
        db.Folders.AddRange(handover, child);

        // B có grant Viewer để được phép mở thư mục bàn giao
        db.ResourceGrants.Add(new ResourceGrant
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id,
            ResourceKind = ResourceKind.Folder, ResourceId = handover.Id,
            PrincipalKind = PrincipalKind.User, PrincipalId = userB.Id,
            Role = ResourceRole.Viewer, ExpiresAt = null
        });
        db.SaveChanges();

        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);
        var queryInside = new GetDriveChildrenQuery(DriveKind.DepartmentShared, dept.Id, handover.Id);

        // Trưởng phòng vào trong → KHÔNG read-only (được thao tác)
        var handlerAdmin = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(adminUser.Id).Object));
        var resAdmin = await handlerAdmin.Handle(queryInside, default);
        resAdmin.IsSuccess.Should().BeTrue(resAdmin.Error);
        resAdmin.Value!.IsReadOnly.Should().BeFalse("Trưởng phòng được miễn khóa ghi theo EARS-25");

        // Người tiếp nhận B vào trong → read-only (chỉ xem)
        var handlerB = new GetDriveChildrenQueryHandler(
            DeptSharedAccess(driveRef).Object, new DriveChildrenReader(db, CurrentUser(userB.Id).Object));
        var resB = await handlerB.Handle(queryInside, default);
        resB.IsSuccess.Should().BeTrue(resB.Error);
        resB.Value!.IsReadOnly.Should().BeTrue("người tiếp nhận chỉ có quyền xem");
    }
}
