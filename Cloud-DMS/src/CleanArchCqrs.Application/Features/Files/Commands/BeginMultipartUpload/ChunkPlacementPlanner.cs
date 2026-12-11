using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

public sealed record LeafAllocationInfo(Guid AllocationId, Guid? StorageProviderId, long ChainFreeBytes, bool IsEligible);
public sealed record ChunkPlanEntry(int SequenceNumber, long Offset, long SizeBytes, Guid AllocationId, Guid? StorageProviderId);
public sealed record ChunkPlan(IReadOnlyList<ChunkPlanEntry> Entries);

public interface IChunkPlacementPlanner
{
    ChunkPlan Plan(IReadOnlyList<LeafAllocationInfo> leafAllocations, long fileSizeBytes);
}

public sealed class ChunkPlacementPlanner : IChunkPlacementPlanner
{
    public ChunkPlan Plan(IReadOnlyList<LeafAllocationInfo> leafAllocations, long fileSizeBytes)
    {
        var eligible = leafAllocations
            .Where(l => l.IsEligible)
            .OrderByDescending(l => l.ChainFreeBytes)
            .ThenBy(l => l.AllocationId)
            .ToList();

        // Prefer single-leaf placement when possible (spec A.3)
        var single = eligible.FirstOrDefault(l => l.ChainFreeBytes >= fileSizeBytes);
        if (single is not null)
            return new ChunkPlan([new ChunkPlanEntry(0, 0, fileSizeBytes, single.AllocationId, single.StorageProviderId)]);

        var entries = new List<ChunkPlanEntry>();
        long remaining = fileSizeBytes;
        int seq = 0;
        long offset = 0;

        foreach (var leaf in eligible)
        {
            if (remaining <= 0) break;
            long slice = Math.Min(leaf.ChainFreeBytes, remaining);
            if (slice <= 0) continue;
            entries.Add(new ChunkPlanEntry(seq++, offset, slice, leaf.AllocationId, leaf.StorageProviderId));
            offset += slice;
            remaining -= slice;
        }

        if (remaining > 0)
            throw new UploadQuotaExceededException("Không đủ dung lượng để lưu tệp này.");

        return new ChunkPlan(entries);
    }
}
