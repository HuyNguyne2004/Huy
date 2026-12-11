using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public sealed class ChunkPlacementPlannerTests
{
    private static readonly ChunkPlacementPlanner _planner = new();

    private static readonly Guid _provA = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _provB = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid _id1   = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _id2   = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _id3   = new("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Plan_SingleLeafFits_OnePlan()
    {
        var leaf1 = new LeafAllocationInfo(_id1, _provA, 2L * 1024 * 1024 * 1024, true);
        long fileSize = 800L * 1024 * 1024;

        var plan = _planner.Plan([leaf1], fileSize);

        plan.Entries.Should().HaveCount(1);
        plan.Entries[0].SequenceNumber.Should().Be(0);
        plan.Entries[0].Offset.Should().Be(0);
        plan.Entries[0].SizeBytes.Should().Be(fileSize);
        plan.Entries[0].AllocationId.Should().Be(_id1);
    }

    [Fact]
    public void Plan_FileSpansTwoLeaves_TwoChunks()
    {
        // Same free — sort by AllocationId ASC, so _id1 < _id2 → _id1 first
        var leaf1 = new LeafAllocationInfo(_id1, _provA, 1L * 1024 * 1024 * 1024, true);
        var leaf2 = new LeafAllocationInfo(_id2, _provB, 1L * 1024 * 1024 * 1024, true);
        long fileSize = (long)(1.3 * 1024 * 1024 * 1024);
        long oneGiB   = 1L * 1024 * 1024 * 1024;

        var plan = _planner.Plan([leaf1, leaf2], fileSize);

        plan.Entries.Should().HaveCount(2);
        plan.Entries[0].Offset.Should().Be(0);
        plan.Entries[0].SizeBytes.Should().Be(oneGiB);
        plan.Entries[0].AllocationId.Should().Be(_id1);
        plan.Entries[1].Offset.Should().Be(oneGiB);
        plan.Entries[1].SizeBytes.Should().Be(fileSize - oneGiB);
        plan.Entries[1].AllocationId.Should().Be(_id2);
    }

    [Fact]
    public void Plan_FileTooLarge_Throws()
    {
        var leaf1 = new LeafAllocationInfo(_id1, _provA, 1L * 1024 * 1024 * 1024, true);
        var leaf2 = new LeafAllocationInfo(_id2, _provB, 1L * 1024 * 1024 * 1024, true);
        long fileSize = (long)(2.5 * 1024 * 1024 * 1024);

        var act = () => _planner.Plan([leaf1, leaf2], fileSize);

        act.Should().Throw<UploadQuotaExceededException>()
            .WithMessage("*Không đủ dung lượng*");
    }

    [Fact]
    public void Plan_IneligibleLeafSkipped_OnlyEligibleUsed()
    {
        // leaf2 has MORE free bytes — without IsEligible filter it would sort first
        var leaf1 = new LeafAllocationInfo(_id1, _provA, 1L * 1024 * 1024 * 1024, true);
        var leaf2 = new LeafAllocationInfo(_id2, _provB, 2L * 1024 * 1024 * 1024, false);
        long fileSize = 800L * 1024 * 1024;

        var plan = _planner.Plan([leaf1, leaf2], fileSize);

        plan.Entries.Should().HaveCount(1);
        plan.Entries[0].AllocationId.Should().Be(_id1);
    }

    [Fact]
    public void Plan_SortedByFreeDescending_MultiChunk_LargestSliceFirst()
    {
        // leaf1 has more free — sort DESC puts leaf1 first; file needs both leaves
        var leaf1 = new LeafAllocationInfo(_id1, _provA, 800L * 1024 * 1024, true);
        var leaf2 = new LeafAllocationInfo(_id2, _provB, 512L * 1024 * 1024, true);
        long fileSize = 1200L * 1024 * 1024;

        var plan = _planner.Plan([leaf1, leaf2], fileSize);

        plan.Entries.Should().HaveCount(2);
        plan.Entries[0].AllocationId.Should().Be(_id1);
        plan.Entries[0].SizeBytes.Should().Be(800L * 1024 * 1024);
        plan.Entries[1].AllocationId.Should().Be(_id2);
        plan.Entries[1].SizeBytes.Should().Be(400L * 1024 * 1024);
    }
}
