using System.Linq.Expressions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Persistence;

/// <summary>
/// Entity Framework Core DbContext for the application.
/// </summary>
public class AppDbContext : DbContext, IApplicationDbContext
{
    public DbSet<EmployeeOffboardingOperation> EmployeeOffboardingOperations => Set<EmployeeOffboardingOperation>();
    public DbSet<EmailDelivery> EmailDeliveries => Set<EmailDelivery>();
    public DbSet<StorageMoveOperation> StorageMoveOperations => Set<StorageMoveOperation>();
    public Guid? MigrationActorTenantId => _currentUserService?.TenantId;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICurrentUserService? _currentUserService;

    // EF parameterizes DbContext properties per query. Never bake the first request's
    // role/tenant into the cached model. Preserve unrestricted system/background scopes.
    private Guid? TenantScopeId => _currentUserService?.TenantId;
    private bool TenantScopeBypassed => !TenantScopeId.HasValue
        || string.Equals(_currentUserService?.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase);

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        IDateTimeProvider dateTimeProvider,
        ICurrentUserService? currentUserService = null)
        : base(options)
    {
        _dateTimeProvider = dateTimeProvider;
        _currentUserService = currentUserService;
    }

    public DbSet<FileContentVersion> FileContentVersions => Set<FileContentVersion>();
    public DbSet<ArchiveMember> ArchiveMembers => Set<ArchiveMember>();
    public DbSet<ArchiveUpdateOperation> ArchiveUpdateOperations => Set<ArchiveUpdateOperation>();
    public DbSet<FileSearchGeneration> FileSearchGenerations => Set<FileSearchGeneration>();
    public DbSet<FileTextChunk> FileTextChunks => Set<FileTextChunk>();
    public DbSet<FilePreviewArtifact> FilePreviewArtifacts => Set<FilePreviewArtifact>();
    public DbSet<DocumentOutboxMessage> DocumentOutboxMessages => Set<DocumentOutboxMessage>();
    public DbSet<FileUploadSession> FileUploadSessions => Set<FileUploadSession>();
    public DbSet<LegacyUploadIntent> LegacyUploadIntents => Set<LegacyUploadIntent>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<ResourceGrant> ResourceGrants => Set<ResourceGrant>();

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FileEntry> FileEntries => Set<FileEntry>();
    public DbSet<FileMetadata> FileMetadatas => Set<FileMetadata>();
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<CleanArchCqrs.Domain.Entities.FileShare> FileShares => Set<CleanArchCqrs.Domain.Entities.FileShare>();
    public DbSet<UserStorageQuota> UserStorageQuotas => Set<UserStorageQuota>();
    public DbSet<AuthorizationOperation> AuthorizationOperations => Set<AuthorizationOperation>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<AuthorizationScope> AuthorizationScopes => Set<AuthorizationScope>();
    public DbSet<QuotaReservation> QuotaReservations => Set<QuotaReservation>();
    public DbSet<StorageProvider> StorageProviders => Set<StorageProvider>();
    public DbSet<QuotaRequest> QuotaRequests => Set<QuotaRequest>();
    public DbSet<QuotaGrant> QuotaGrants => Set<QuotaGrant>();
    public DbSet<QuotaHistory> QuotaHistories => Set<QuotaHistory>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<QuotaAllocation> QuotaAllocations => Set<QuotaAllocation>();
    public DbSet<ExternalFolder> ExternalFolders => Set<ExternalFolder>();
    public DbSet<QuotaLockNotice> QuotaLockNotices => Set<QuotaLockNotice>();
    public DbSet<DelegationAssignment> DelegationAssignments => Set<DelegationAssignment>();
    public DbSet<AiChatNotebook> AiChatNotebooks => Set<AiChatNotebook>();
    public DbSet<AiChatNotebookFile> AiChatNotebookFiles => Set<AiChatNotebookFile>();
    public DbSet<AiChatThread> AiChatThreads => Set<AiChatThread>();
    public DbSet<AiChatMessage> AiChatMessages => Set<AiChatMessage>();
    public DbSet<FileChunk> FileChunks => Set<FileChunk>();
    public DbSet<FileUploadSessionChunk> FileUploadSessionChunks => Set<FileUploadSessionChunk>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        UpdateAuditableEntities();

        return await base.SaveChangesAsync(cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);

        configurationBuilder
            .Properties<DateTime>()
            .HaveConversion<CleanArchCqrs.Infrastructure.Persistence.Converters.UtcDateTimeConverter>();

        configurationBuilder
            .Properties<DateTime?>()
            .HaveConversion<CleanArchCqrs.Infrastructure.Persistence.Converters.NullableUtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        ApplyTenantScope(modelBuilder);
    }

    private void ApplyTenantScope(ModelBuilder modelBuilder)
    {
        // Bind private properties on the base type even when a derived context builds the model.
        var context = Expression.Constant(this, typeof(AppDbContext));
        var tenantId = Expression.Property(context, nameof(TenantScopeId));
        var bypass = Expression.Property(context, nameof(TenantScopeBypassed));

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var tenantProperty = entityType.FindProperty("TenantId");
            if (tenantProperty == null || tenantProperty.PropertyInfo == null)
            {
                continue;
            }

            var parameter = Expression.Parameter(entityType.ClrType, "entity");
            var property = Expression.Property(parameter, tenantProperty.PropertyInfo);
            Expression predicate;

            if (tenantProperty.ClrType == typeof(Guid?))
            {
                var nullCheck = Expression.Equal(property, Expression.Constant(null, typeof(Guid?)));
                var matchCheck = Expression.Equal(property, tenantId);
                predicate = Expression.OrElse(nullCheck, matchCheck);
            }
            else
            {
                predicate = Expression.Equal(Expression.Convert(property, typeof(Guid?)), tenantId);
            }

            predicate = Expression.OrElse(bypass, predicate);

            if (entityType.GetQueryFilter() is { } filter)
                predicate = Expression.AndAlso(predicate, new ReplaceParameter(filter.Parameters[0], parameter).Visit(filter.Body)!);
            var lambda = Expression.Lambda(predicate, parameter);
            entityType.SetQueryFilter(lambda);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression original, ParameterExpression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == original ? replacement : node;
    }

    private void UpdateAuditableEntities()
    {
        var entries = ChangeTracker
            .Entries<BaseEntity>()
            .Where(entry =>
                entry.State == EntityState.Added ||
                entry.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                var prop = entry.Property(nameof(BaseEntity.CreatedAt));
                // FileChunk.CreatedAt shadows BaseEntity.CreatedAt with DateTimeOffset; coerce accordingly
                prop.CurrentValue = prop.Metadata.ClrType == typeof(DateTimeOffset)
                    ? (object)(DateTimeOffset)_dateTimeProvider.UtcNow
                    : _dateTimeProvider.UtcNow;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Property(nameof(BaseEntity.UpdatedAt)).CurrentValue =
                    _dateTimeProvider.UtcNow;
            }
        }
    }
}
