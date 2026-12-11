using CleanArchCqrs.Infrastructure.Search;

namespace CleanArchCqrs.Tests.Files;

public sealed class IndexRoutingTests
{
    private static IndexRoutingInput MakeInput(
        string eventType = "DocumentCreated",
        DocumentIndexMode mode = DocumentIndexMode.OnDemand,
        bool isLegacy = false,
        string scanStatus = "Clean",
        long sizeBytes = 1024,
        bool aiEnabled = false,
        bool hasValidGeneration = false,
        bool metadataNewerThanGeneration = false)
        => new(eventType, mode, isLegacy, scanStatus, sizeBytes, aiEnabled,
            hasValidGeneration, metadataNewerThanGeneration);

    // Row 1: AI index request with valid generation → Skip
    [Fact]
    public void AiIndexRequested_ValidGeneration_Skip()
    {
        var input = MakeInput("DocumentAiIndexRequested", aiEnabled: true,
            hasValidGeneration: true, scanStatus: "Clean");
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 2: AI index request, Clean, no generation → AiIndex
    [Fact]
    public void AiIndexRequested_Clean_NoGeneration_AiIndex()
    {
        var input = MakeInput("DocumentAiIndexRequested", scanStatus: "Clean");
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }

    // Row 2: AI index request, Pending → AwaitScan
    [Fact]
    public void AiIndexRequested_Pending_AwaitScan()
    {
        var input = MakeInput("DocumentAiIndexRequested", scanStatus: "Pending");
        Assert.Equal(IndexRoute.AwaitScan, IndexRouting.Decide(input));
    }

    // Row 3: Eager + legacy → LegacyScanAndIndex
    [Fact]
    public void Eager_Legacy_LegacyScanAndIndex()
    {
        var input = MakeInput(mode: DocumentIndexMode.Eager, isLegacy: true, scanStatus: "Pending");
        Assert.Equal(IndexRoute.LegacyScanAndIndex, IndexRouting.Decide(input));
    }

    // Row 4: Eager + MinIO, Clean, no generation → AiIndex
    [Fact]
    public void Eager_MinIO_Clean_NoGeneration_AiIndex()
    {
        var input = MakeInput(mode: DocumentIndexMode.Eager, isLegacy: false, scanStatus: "Clean");
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }

    // Row 4: Eager + MinIO, Clean, has generation → falls to row 5+ → Skip (PermissionsChanged)
    [Fact]
    public void Eager_MinIO_Clean_HasGeneration_Skip()
    {
        var input = MakeInput("DocumentPermissionsChanged", mode: DocumentIndexMode.Eager,
            isLegacy: false, scanStatus: "Clean", hasValidGeneration: true);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 5: DocumentPermissionsChanged with valid generation → Skip
    [Fact]
    public void PermissionsChanged_ValidGeneration_Skip()
    {
        var input = MakeInput("DocumentPermissionsChanged", hasValidGeneration: true);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 5: DocumentRestored with valid generation → Skip
    [Fact]
    public void Restored_ValidGeneration_Skip()
    {
        var input = MakeInput("DocumentRestored", hasValidGeneration: true);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 6: Legacy + Pending + aiEnabled → LegacyScanAndIndex
    [Fact]
    public void Legacy_Pending_AiEnabled_LegacyScanAndIndex()
    {
        var input = MakeInput(isLegacy: true, scanStatus: "Pending", aiEnabled: true);
        Assert.Equal(IndexRoute.LegacyScanAndIndex, IndexRouting.Decide(input));
    }

    // Row 6: Legacy + Pending + NOT aiEnabled → LegacyScanOnly
    [Fact]
    public void Legacy_Pending_NotAiEnabled_LegacyScanOnly()
    {
        var input = MakeInput(isLegacy: true, scanStatus: "Pending", aiEnabled: false);
        Assert.Equal(IndexRoute.LegacyScanOnly, IndexRouting.Decide(input));
    }

    // Row 7: AiEnabled + DocumentCreated + Clean + no generation → AiIndex
    [Fact]
    public void AiEnabled_DocumentCreated_Clean_NoGeneration_AiIndex()
    {
        var input = MakeInput("DocumentCreated", aiEnabled: true, scanStatus: "Clean");
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }

    // Row 7: AiEnabled + DocumentCreated + Pending → AwaitScan
    [Fact]
    public void AiEnabled_DocumentCreated_Pending_AwaitScan()
    {
        var input = MakeInput("DocumentCreated", aiEnabled: true, scanStatus: "Pending");
        Assert.Equal(IndexRoute.AwaitScan, IndexRouting.Decide(input));
    }

    // Row 7: AiEnabled + DocumentCreated + Clean + valid generation + no metadata change → Skip
    [Fact]
    public void AiEnabled_DocumentCreated_ValidGeneration_NoMetadataChange_Skip()
    {
        var input = MakeInput("DocumentCreated", aiEnabled: true, scanStatus: "Clean",
            hasValidGeneration: true, metadataNewerThanGeneration: false);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 7: AiEnabled + DocumentCreated + Clean + valid generation + metadata newer → AiIndex (D10 re-index)
    [Fact]
    public void AiEnabled_DocumentCreated_ValidGeneration_MetadataNewer_AiIndex()
    {
        var input = MakeInput("DocumentCreated", aiEnabled: true, scanStatus: "Clean",
            hasValidGeneration: true, metadataNewerThanGeneration: true);
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }

    // Row 7: AiEnabled + Infected → Skip
    [Fact]
    public void AiEnabled_DocumentCreated_Infected_Skip()
    {
        var input = MakeInput("DocumentCreated", aiEnabled: true, scanStatus: "Infected");
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 8: OnDemand + MinIO + DocumentCreated + NOT aiEnabled → Skip
    [Fact]
    public void OnDemand_MinIO_DocumentCreated_NotAiEnabled_Skip()
    {
        var input = MakeInput("DocumentCreated", isLegacy: false, aiEnabled: false, scanStatus: "Clean");
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Row 8: Unknown event type → Skip
    [Fact]
    public void UnknownEvent_Skip()
    {
        var input = MakeInput("SomeOtherEvent");
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Scenario 1: MinIO Staging + DocumentCreated + OnDemand + not AI-enabled → Skip (no scan, no index)
    [Fact]
    public void Scenario1_MinioStaging_DocumentCreated_OnDemand_Skip()
    {
        var input = MakeInput("DocumentCreated", mode: DocumentIndexMode.OnDemand,
            isLegacy: false, scanStatus: "Pending", aiEnabled: false);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // Scenario 4: Chunked Persisted + DocumentPermissionsChanged + already indexed → Skip
    [Fact]
    public void Scenario4_ChunkedPersisted_PermissionsChanged_HasGeneration_Skip()
    {
        var input = MakeInput("DocumentPermissionsChanged", isLegacy: false,
            scanStatus: "Clean", hasValidGeneration: true);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // TooLargeToScan at Eager mode, legacy → LegacyScanAndIndex (handled by PublishNameOnlyIndex in processor)
    [Fact]
    public void Eager_Legacy_TooLargeToScan_LegacyScanAndIndex()
    {
        var input = MakeInput(mode: DocumentIndexMode.Eager, isLegacy: true,
            scanStatus: "TooLargeToScan");
        Assert.Equal(IndexRoute.LegacyScanAndIndex, IndexRouting.Decide(input));
    }

    // OnDemand + TooLargeToScan + not legacy + not aiEnabled → Skip
    [Fact]
    public void OnDemand_TooLargeToScan_NotLegacy_Skip()
    {
        var input = MakeInput(isLegacy: false, scanStatus: "TooLargeToScan", aiEnabled: false);
        Assert.Equal(IndexRoute.Skip, IndexRouting.Decide(input));
    }

    // DocumentMetadataChanged + aiEnabled + Clean + no generation → AiIndex
    [Fact]
    public void MetadataChanged_AiEnabled_Clean_AiIndex()
    {
        var input = MakeInput("DocumentMetadataChanged", aiEnabled: true, scanStatus: "Clean");
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }

    // DocumentRollback + aiEnabled + Clean → AiIndex
    [Fact]
    public void Rollback_AiEnabled_Clean_AiIndex()
    {
        var input = MakeInput("DocumentRollback", aiEnabled: true, scanStatus: "Clean");
        Assert.Equal(IndexRoute.AiIndex, IndexRouting.Decide(input));
    }
}
