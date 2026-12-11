namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed record StorageTreeItem(string Id, string? ParentId, string Name, bool IsFolder);

/// <summary>Stable-ID provider operations used by recoverable physical-first moves.</summary>
public interface IStorageTreeOperations
{
    Task<StorageTreeItem> InspectTreeItemAsync(string id, CancellationToken ct);
    Task<IReadOnlyList<StorageTreeItem>> ListTreeChildrenAsync(string folderId, CancellationToken ct);
    Task RelocateTreeItemAsync(string id, string parentId, string name, CancellationToken ct);
}
