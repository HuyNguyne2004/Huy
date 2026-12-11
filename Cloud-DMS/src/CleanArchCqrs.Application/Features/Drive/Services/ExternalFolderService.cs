using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using CleanArchCqrs.Application.Common.Exceptions;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <inheritdoc cref="IExternalFolderService"/>
public sealed class ExternalFolderService : IExternalFolderService
{
    private readonly IApplicationDbContext _context;
    private readonly HashSet<StorageNode> _resolving = [];

    public ExternalFolderService(IApplicationDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc/>
    public async Task<string?> FindAsync(Guid storageProviderId, StorageNode node, CancellationToken ct)
    {
        var row = await _context.ExternalFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f =>
                f.StorageProviderId == storageProviderId &&
                f.NodeKind == node.Kind &&
                f.NodeId == node.Id,
                ct);
        return row?.ExternalFolderId;
    }

    /// <inheritdoc/>
    public async Task<string> EnsureFolderAsync(
        StorageProvider provider,
        IStorageService storage,
        StorageNode node,
        CancellationToken ct)
    {
        if (!_resolving.Add(node) || _resolving.Count > 128)
            throw new BusinessRuleException("STORAGE_TREE_CYCLE");
        try { return await EnsureCoreAsync(provider, storage, node, ct); }
        finally { _resolving.Remove(node); }
    }

    private async Task<string> EnsureCoreAsync(StorageProvider provider, IStorageService storage, StorageNode node, CancellationToken ct)
    {
        // Check cache first
        var existing = await _context.ExternalFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f =>
                f.StorageProviderId == provider.Id &&
                f.NodeKind == node.Kind &&
                f.NodeId == node.Id,
                ct);
        if (existing != null && storage is not IStorageTreeOperations) return existing.ExternalFolderId;
        // Resolve parent physical ID and this node's folder name
        var (parentPhysicalId, folderName, tenantId) = await ResolveParentAndNameAsync(provider, storage, node, ct);
        if (existing != null)
        {
            if (existing.TenantId != tenantId) throw new BusinessRuleException("STORAGE_TREE_OWNERSHIP_MISMATCH");
            if (storage is IStorageTreeOperations tree)
            {
                var actual = await tree.InspectTreeItemAsync(existing.ExternalFolderId, ct);
                if (!actual.IsFolder || parentPhysicalId is not null && actual.ParentId != parentPhysicalId)
                    throw new BusinessRuleException("STORAGE_PATH_MISMATCH");
            }
            return existing.ExternalFolderId;
        }

        // Create on provider
        var physicalId = await storage.CreateFolderAsync(folderName, parentPhysicalId, ct);

        // Persist immediately (one row at a time)
        var row = new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StorageProviderId = provider.Id,
            NodeKind = node.Kind,
            NodeId = node.Id,
            ExternalFolderId = physicalId
        };
        _context.ExternalFolders.Add(row);
        await _context.SaveChangesAsync(ct);

        return physicalId;
    }

    // Returns (parentPhysicalId, folderName, tenantId)
    private async Task<(string? parentPhysicalId, string folderName, Guid tenantId)> ResolveParentAndNameAsync(
        StorageProvider provider,
        IStorageService storage,
        StorageNode node,
        CancellationToken ct)
    {
        switch (node.Kind)
        {
            case ExternalFolderNodeKind.TenantAdminRoot:
            {
                var tenant = await _context.Tenants.AsNoTracking().SingleAsync(t => t.Id == node.Id, ct);
                var parent = await EnsureFolderAsync(provider, storage, new(ExternalFolderNodeKind.Tenant, tenant.Id), ct);
                return (parent, $"{tenant.Code}-tenant-admin", tenant.Id);
            }
            case ExternalFolderNodeKind.Tenant:
            {
                var tenant = await _context.Tenants
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Tenant {node.Id} not found.");
                // Tenant folder lives directly under provider root
                var root = provider.RootFolderId;
                if (storage is IStorageTreeOperations rootTree && (string.IsNullOrEmpty(root) || root == "root"))
                {
                    var physicalRoot = await rootTree.InspectTreeItemAsync("root", ct);
                    if (!physicalRoot.IsFolder) throw new BusinessRuleException("STORAGE_PATH_MISMATCH");
                    root = physicalRoot.Id;
                }
                return (root, tenant.Code, tenant.Id);
            }

            case ExternalFolderNodeKind.Department:
            {
                var dept = await _context.Departments
                    .AsNoTracking()
                    .Include(d => d.Tenant)
                    .FirstOrDefaultAsync(d => d.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Department {node.Id} not found.");
                var tenant = dept.Tenant;
                var tenantParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Tenant, tenant.Id), ct);
                return (tenantParentId, $"{tenant.Code}-{dept.Code}", tenant.Id);
            }

            case ExternalFolderNodeKind.UserRoot:
            {
                var user = await _context.Users
                    .AsNoTracking()
                    .Include(u => u.Department).ThenInclude(d => d!.Tenant)
                    .FirstOrDefaultAsync(u => u.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"User {node.Id} not found.");
                var dept = user.Department
                    ?? throw new InvalidOperationException($"User {node.Id} has no department.");
                var tenant = dept.Tenant;
                var deptParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Department, dept.Id), ct);
                var deptFolderName = $"{tenant.Code}-{dept.Code}";
                return (deptParentId, $"{deptFolderName}-{node.Id:N}", tenant.Id);
            }

            case ExternalFolderNodeKind.DepartmentSharedRoot:
            {
                var dept = await _context.Departments
                    .AsNoTracking()
                    .Include(d => d.Tenant)
                    .FirstOrDefaultAsync(d => d.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Department {node.Id} not found.");
                var tenant = dept.Tenant;
                var deptParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Department, dept.Id), ct);
                var deptFolderName = $"{tenant.Code}-{dept.Code}";
                return (deptParentId, $"{deptFolderName}-shared", tenant.Id);
            }

            case ExternalFolderNodeKind.Folder:
            {
                var folder = await _context.Folders.IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Folder {node.Id} not found.");

                string parentPhysicalId;
                if (folder.ParentFolderId.HasValue)
                {
                    parentPhysicalId = await EnsureFolderAsync(provider, storage,
                        StorageNode.ForFolder(folder.ParentFolderId.Value), ct);
                }
                else
                {
                    // Drive root
                    var driveRoot = StorageNode.DriveRoot(folder.DriveKind, folder.DriveOwnerId);
                    parentPhysicalId = await EnsureFolderAsync(provider, storage, driveRoot, ct);
                }
                return (parentPhysicalId, folder.Id.ToString("N"), folder.TenantId);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(node), node.Kind, "Unknown node kind.");
        }
    }
}
