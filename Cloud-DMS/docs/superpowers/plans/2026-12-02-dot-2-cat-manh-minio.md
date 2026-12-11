# Cắt mảnh + Upload qua MinIO Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Route all file uploads through MinIO buffer, split files across multiple provider allocations per chunk plan, implement Staging/Persisted lifecycle, fix the core quota issue where a user with 1GB on Drive 1 and 1GB on Drive 2 cannot upload a 1.3GB file.

**Architecture:** BeginUpload always presigns to MinIO (system-level buffer); quota for all planned chunks reserved atomically; CompleteUpload marks StagingComplete and creates FileChunk rows; ChunkDistributionWorker scans virus on MinIO then pushes chunks to Drives; download/read goes through ChunkAggregateReader (implements IRangeObjectStorage), reading Drive → MinIO fallback per chunk.

**Tech Stack:** .NET 8, EF Core 8, MediatR, MySQL (InMemory for unit tests), Amazon.S3 SDK (MinIO), existing S3StorageService patterns, existing worker patterns (BackgroundService + checkpoint), existing UploadQuota conditional-update protocol.

**Spec:** `docs/superpowers/specs/2026-12-02-chunked-multi-provider-storage-design.md` sections A.2–A.5, B.1–B.7, 5.6.1–5.6.2

## Global Constraints

- Clean Architecture + CQRS: Application references no Infrastructure types. `LayerDependencyTests` must stay green.
- `EndpointAuthorizationCoverageTests` must stay green; every new non-anonymous endpoint in allowlist or under a policy.
- `NoLegacyAuthTests` must stay green.
- MySQL is source of truth; every quota change uses conditional UPDATE (`IsRelational()` branch) + InMemory fallback branch, following existing `UploadQuota` protocol.
- ZIP-only payload unchanged; `IRangeObjectStorage.OpenRangeAsync` semantics unchanged — callers pass a logical byte range and get a stream, regardless of chunk boundaries.
- All user-facing strings in Vietnamese.
- MinIO buffer is a system component (IOptions config, not a `StorageProvider` row). Object keys prefixed `{tenantId:N}/`.
- Quota reserved atomically for ALL planned chunks in one transaction at Begin; rollback all if any chunk reservation fails.
- Commits: tiếng Việt không dấu. No Co-Authored-By lines. Do not commit `dist/`.
- DB is test data, reset/seed on new setup — no migration of existing rows needed, only schema migration.
- `DbInitializer` must seed rows that are consistent with the new schema (new columns seeded with defaults).

## Review Focus

1. **Concurrent Begin:** two uploads competing for the same leaf allocation's remaining free bytes — only one may succeed if together they exceed the leaf capacity. The chunk plan reservation must use the same conditional-UPDATE protocol as `UploadQuota.ReserveStagingAsync`. Test explicitly with EF InMemory using ordered execution.
2. **Version-new-file delta (5.6.1):** existing chunks inherited; only the delta chunk plan is created; smaller new version releases quota to correct leaf allocations. Verifying via unit test that quota sum before-upload == quota sum after-delete across two versions.
3. **Chunk boundary at ZIP byte-range reads:** an `OpenRangeAsync(offset, length)` call that spans two chunks must read from both chunks and stitch without gaps. Test a 3-byte read straddling a chunk boundary.
4. **MinIO fallback in ChunkAggregateReader:** if chunk status is `Pending` (not yet on Drive), reader falls back to MinIO seamlessly. Drive reader should not be attempted for `Pending` chunks.
5. **Delete file not-yet-Persisted (B.6):** quota returned per chunk to its leaf allocation; MinIO object deleted; any partially-pushed Drive chunks cleaned up. No quota double-return if delete races with worker completing a chunk push.

---

## File Map

### New files
- `src/CleanArchCqrs.Domain/Entities/FileChunk.cs` — domain entity
- `src/CleanArchCqrs.Domain/Enums/ChunkStatus.cs` — enum: Pending, OnDrive, Failed
- `src/CleanArchCqrs.Domain/Enums/PersistStatus.cs` — enum: Staging, Persisted
- `src/CleanArchCqrs.Application/Common/Interfaces/IMinioBufferService.cs` — buffer interface
- `src/CleanArchCqrs.Application/Common/Interfaces/IChunkAggregateReaderFactory.cs` — factory for per-version reader
- `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/ChunkPlacementPlanner.cs` — `IChunkPlacementPlanner`, `ChunkPlacementPlanner`, `ChunkPlan`, `ChunkPlanEntry`
- `src/CleanArchCqrs.Infrastructure/Services/Storage/MinioBufferService.cs` — `IMinioBufferService` impl
- `src/CleanArchCqrs.Infrastructure/Services/Storage/ChunkAggregateReader.cs` — `IRangeObjectStorage` impl over multi-chunk
- `src/CleanArchCqrs.Infrastructure/Workers/ChunkDistributionWorker.cs` — distributes staged chunks to Drives
- `src/CleanArchCqrs.Infrastructure/Migrations/<timestamp>_AddFileChunks.cs` — EF migration
- `tests/CleanArchCqrs.Tests/Files/ChunkPlacementPlannerTests.cs`
- `tests/CleanArchCqrs.Tests/Files/ChunkAggregateReaderTests.cs`
- `tests/CleanArchCqrs.Tests/Files/ChunkDistributionWorkerTests.cs`

### Modified files
- `src/CleanArchCqrs.Domain/Entities/FileContentVersion.cs` — add `PersistStatus`, `MinioObjectKey`
- `src/CleanArchCqrs.Domain/Entities/FileUploadSession.cs` — add `MinioObjectKey`, `MinioUploadId`; `FileUploadSessionChunk` navigation (new DB table)
- `src/CleanArchCqrs.Domain/Entities/FileUploadSessionChunk.cs` — NEW entity (sibling file)
- `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs` — add `DbSet<FileChunk>`, `DbSet<FileUploadSessionChunk>`
- `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` — BeginAsync → MinIO presign + chunk plan; CompleteAsync → StagingComplete + FileChunk rows; AbortAsync → cleanup MinIO; ProxyUploadPartAsync → proxy to MinIO
- `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs` — `PickAsync` → returns `ChunkPlan`; `GetUploadableBytesAsync` → new formula (A.5); remove `IQuotaRehomeService`
- `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaPlacementService.cs` — update `PickAsync` return type
- `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs` — write to MinIO buffer (small file path)
- `src/CleanArchCqrs.Application/Features/Files/Commands/PermanentDeleteFile/PermanentDeleteFileCommand.cs` — per-chunk quota return
- `src/CleanArchCqrs.Application/Features/Files/Queries/DownloadFile/DownloadFileQuery.cs` — use `IChunkAggregateReaderFactory`
- `src/CleanArchCqrs.Application/Features/Files/Queries/DownloadFileVersion/DownloadFileVersionQueryHandler.cs` — use `IChunkAggregateReaderFactory`
- `src/CleanArchCqrs.Application/Features/SystemAdmin/StorageMigrations/StorageMigrationProcessing.cs` — use `IChunkAggregateReaderFactory`
- `src/CleanArchCqrs.Infrastructure/Persistence/ApplicationDbContext.cs` — add DbSets
- `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileChunkConfiguration.cs` — NEW
- `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileContentVersionConfiguration.cs` — add PersistStatus column
- `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileUploadSessionChunkConfiguration.cs` — NEW
- `src/CleanArchCqrs.Infrastructure/DependencyInjection/InfrastructureDependencyInjection.cs` — register MinioBufferService, ChunkAggregateReaderFactory, ChunkDistributionWorker
- `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs` — remove IQuotaRehomeService registration, register IChunkPlacementPlanner
- `src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs` — seed compatible with new schema
- `deploy/compose.local.yml` — add MinIO service
- `src/CleanArchCqrs.API/appsettings.json` — add `MinioBuffer` section (placeholder values)
- `Gateway/kong.yml.template` — add MinIO route with `read_timeout` 120s
- `Cloud-DMS-FE/src/features/*/` — remove direct-to-Google upload path (see T12)

---

## Task 1: Domain entities + EF migration

**Files:**
- Create: `src/CleanArchCqrs.Domain/Entities/FileChunk.cs`
- Create: `src/CleanArchCqrs.Domain/Enums/ChunkStatus.cs`
- Create: `src/CleanArchCqrs.Domain/Enums/PersistStatus.cs`
- Create: `src/CleanArchCqrs.Domain/Entities/FileUploadSessionChunk.cs`
- Modify: `src/CleanArchCqrs.Domain/Entities/FileContentVersion.cs`
- Modify: `src/CleanArchCqrs.Domain/Entities/FileUploadSession.cs`
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/ApplicationDbContext.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileChunkConfiguration.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileUploadSessionChunkConfiguration.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileContentVersionConfiguration.cs`
- Create: EF migration `<timestamp>_AddFileChunks.cs`
- Test: `tests/CleanArchCqrs.Tests/Architecture/LayerDependencyTests.cs` (existing — must stay green)

**Interfaces:**
- Produces:
  - `FileChunk` entity with properties: `Id (Guid)`, `FileContentVersionId (Guid)`, `SequenceNumber (int)`, `Offset (long)`, `SizeBytes (long)`, `ObjectKey (string)`, `StorageProviderId (Guid?)` (null = MinIO buffer), `AllocationId (Guid)`, `Status (ChunkStatus)`, `HashSha256 (string?)`, `CreatedAt (DateTimeOffset)`
  - `FileUploadSessionChunk` entity: `SessionId (Guid)`, `SequenceNumber (int)`, `AllocationId (Guid)`, `StorageProviderId (Guid?)`, `PlannedOffset (long)`, `PlannedSizeBytes (long)`
  - `PersistStatus` enum: `Staging = 0`, `Persisted = 1`
  - `ChunkStatus` enum: `Pending = 0`, `OnDrive = 1`, `Failed = 2`
  - `FileContentVersion.PersistStatus (PersistStatus)` default `Staging`; `MinioObjectKey (string?)` nullable
  - `FileUploadSession.MinioObjectKey (string?)`, `FileUploadSession.MinioUploadId (string?)`
  - `IApplicationDbContext.FileChunks DbSet<FileChunk>`, `IApplicationDbContext.FileUploadSessionChunks DbSet<FileUploadSessionChunk>`

- [ ] **Step 1: Add enums**

  Add `src/CleanArchCqrs.Domain/Enums/ChunkStatus.cs`:
  ```csharp
  namespace CleanArchCqrs.Domain.Enums;
  public enum ChunkStatus { Pending = 0, OnDrive = 1, Failed = 2 }
  ```

  Add `src/CleanArchCqrs.Domain/Enums/PersistStatus.cs`:
  ```csharp
  namespace CleanArchCqrs.Domain.Enums;
  public enum PersistStatus { Staging = 0, Persisted = 1 }
  ```

- [ ] **Step 2: Add `FileChunk` entity**

  `src/CleanArchCqrs.Domain/Entities/FileChunk.cs` — public properties: `Id`, `FileContentVersionId`, `SequenceNumber`, `Offset`, `SizeBytes`, `ObjectKey`, `StorageProviderId` (nullable Guid), `AllocationId`, `Status` (ChunkStatus), `HashSha256` (nullable string), `CreatedAt`. No navigation properties in Domain.

- [ ] **Step 3: Add `FileUploadSessionChunk` entity**

  `src/CleanArchCqrs.Domain/Entities/FileUploadSessionChunk.cs` — public properties: `SessionId`, `SequenceNumber`, `AllocationId`, `StorageProviderId` (nullable Guid), `PlannedOffset`, `PlannedSizeBytes`. Composite PK: `(SessionId, SequenceNumber)`.

- [ ] **Step 4: Extend existing entities**

  In `FileContentVersion.cs`: add `public PersistStatus PersistStatus { get; set; } = PersistStatus.Staging;` and `public string? MinioObjectKey { get; set; }`.

  In `FileUploadSession.cs`: add `public string? MinioObjectKey { get; set; }` and `public string? MinioUploadId { get; set; }`.

- [ ] **Step 5: Add DbSets and EF configurations**

  - `IApplicationDbContext`: add `DbSet<FileChunk> FileChunks`, `DbSet<FileUploadSessionChunk> FileUploadSessionChunks`
  - `ApplicationDbContext.cs`: add corresponding DbSets
  - `FileChunkConfiguration.cs`: table `FileChunks`, PK `Id`, index on `(FileContentVersionId, SequenceNumber)`, `StorageProviderId` nullable FK (no cascade delete — provider can be deleted while chunks exist), `AllocationId` no FK (allocation may be archived)
  - `FileUploadSessionChunkConfiguration.cs`: table `FileUploadSessionChunks`, composite PK `(SessionId, SequenceNumber)`, FK `SessionId → FileUploadSessions` cascade delete
  - `FileContentVersionConfiguration.cs`: add `PersistStatus` as int column default 0, `MinioObjectKey` varchar(1024) nullable

- [ ] **Step 6: Run EF migration**

  From `Cloud-DMS/`, using the connection string from `deploy/.local/dev/.env` for `CLOUD_DMS_MIGRATION_CONNECTION`:
  ```powershell
  dotnet ef migrations add AddFileChunks --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API -- --environment Development
  ```
  Inspect the generated migration: verify it adds `FileChunks`, `FileUploadSessionChunks` tables, and the two new columns on `FileContentVersions` and `FileUploadSessions`.

- [ ] **Step 7: Run LayerDependencyTests**

  ```powershell
  dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~LayerDependencyTests" -v n
  ```
  Expected: all pass (new enums and entities are in Domain, DbSets in Application interface).

- [ ] **Step 8: Build solution**

  ```powershell
  dotnet build dotnet-clean-architecture-cqrs-starter.sln
  ```
  Expected: 0 errors.

- [ ] **Step 9: Commit**
  ```
  feat: them domain FileChunk, enum ChunkStatus/PersistStatus, migration AddFileChunks
  ```

---

## Task 2: MinIO Buffer Service

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IMinioBufferService.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/MinioBufferService.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/MinioBufferOptions.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/DependencyInjection/InfrastructureDependencyInjection.cs`
- Modify: `src/CleanArchCqrs.API/appsettings.json`
- Modify: `deploy/compose.local.yml`

**Interfaces:**
- Consumes: `Amazon.S3` SDK (already in project — S3StorageService uses it)
- Produces:
  ```csharp
  // Application/Common/Interfaces/IMinioBufferService.cs
  public interface IMinioBufferService
  {
      Task<string> BeginMultipartAsync(string objectKey, string contentType, CancellationToken ct);
      Task<Uri> PresignPartAsync(string objectKey, string uploadId, int partNumber, TimeSpan ttl, CancellationToken ct);
      Task CompleteMultipartAsync(string objectKey, string uploadId, IReadOnlyList<MultipartPart> parts, CancellationToken ct);
      Task<Stream> OpenRangeAsync(string objectKey, long offset, long length, CancellationToken ct);
      Task<Stream> DownloadAsync(string objectKey, CancellationToken ct);
      Task DeleteAsync(string objectKey, CancellationToken ct);
      Task<long> GetUsedBytesAsync(CancellationToken ct); // sum SizeBytes from FileChunk/FileContentVersion staging
      bool ExceedsCapacity(long currentUsedBytes, long additionalBytes);
  }
  ```
  `MultipartPart` record is already defined in the existing codebase — reuse it.

- [ ] **Step 1: Write MinioBufferOptions**

  `src/CleanArchCqrs.Infrastructure/Services/Storage/MinioBufferOptions.cs`:
  ```csharp
  namespace CleanArchCqrs.Infrastructure.Services.Storage;
  public sealed class MinioBufferOptions
  {
      public string Endpoint { get; set; } = string.Empty;
      public string Bucket { get; set; } = string.Empty;
      public string Region { get; set; } = "us-east-1";
      public string AccessKey { get; set; } = string.Empty;
      public string SecretKey { get; set; } = string.Empty;
      public long CapacityBytes { get; set; } = 100L * 1024 * 1024 * 1024; // 100 GiB default
  }
  ```

- [ ] **Step 2: Write IMinioBufferService interface**

  As above. Place in `Application/Common/Interfaces/`. `MultipartPart` is defined in `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/` — use a using alias or move the record to a shared location. If `MultipartPart` is defined in the command namespace, reference it from there via its full namespace (Application layer is already a dependency of itself).

- [ ] **Step 3: Implement MinioBufferService**

  `src/CleanArchCqrs.Infrastructure/Services/Storage/MinioBufferService.cs` — constructor takes `IOptions<MinioBufferOptions>` and `IApplicationDbContext`. Implementation mirrors `S3StorageService` for the S3 calls:
  - `BeginMultipartAsync`: `InitiateMultipartUploadAsync` on MinIO client, return uploadId
  - `PresignPartAsync`: `GetPreSignedURLAsync` with `HttpVerb.PUT`, `partNumber`
  - `CompleteMultipartAsync`: `CompleteMultipartUploadAsync`
  - `OpenRangeAsync`: `GetObjectAsync` with `ByteRange` — mirrors `S3StorageService.OpenRangeAsync` exactly
  - `DownloadAsync`: `GetObjectAsync` without range
  - `DeleteAsync`: `DeleteObjectAsync`
  - `GetUsedBytesAsync`: query `db.FileContentVersions.IgnoreQueryFilters().Where(v => v.PersistStatus == PersistStatus.Staging).SumAsync(v => v.SizeBytes, ct)` — approximate but cheap
  - `ExceedsCapacity(long used, long additional)`: `used + additional > _options.CapacityBytes`

  Client construction mirrors `S3StorageService` constructor (ForcePathStyle = true, ServiceURL from options.Endpoint).

- [ ] **Step 4: Register in DI**

  In `InfrastructureDependencyInjection.cs`: `services.Configure<MinioBufferOptions>(config.GetSection("MinioBuffer"))` and `services.AddScoped<IMinioBufferService, MinioBufferService>()`.

- [ ] **Step 5: Add appsettings placeholder**

  In `appsettings.json` add section (actual secrets go in user-secrets, never in this file):
  ```json
  "MinioBuffer": {
    "Endpoint": "http://localhost:9000",
    "Bucket": "clouddms-buffer",
    "Region": "us-east-1",
    "CapacityBytes": 107374182400
  }
  ```
  AccessKey and SecretKey in user-secrets: `MinioBuffer:AccessKey` and `MinioBuffer:SecretKey`.

- [ ] **Step 6: Add MinIO to compose.local.yml**

  Add service `minio-buffer` using `minio/minio` image. Environment: `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD` read from `deploy/.local/dev/.env` or hardcoded dev-only values. Port `9000:9000`, volume `minio-buffer-data:/data`, command `server /data`. Add a `mc mb clouddms-buffer` init container (or one-time setup note in scripts/dev/README.md).

- [ ] **Step 7: Run LayerDependencyTests**

  ```powershell
  dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~LayerDependencyTests" -v n
  ```
  Expected: all pass.

- [ ] **Step 8: Commit**
  ```
  feat: them IMinioBufferService, MinioBufferService, them minio-buffer vao compose.local.yml
  ```

---

## Task 3: Chunk Placement Planner

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/ChunkPlacementPlanner.cs`
- Create: `tests/CleanArchCqrs.Tests/Files/ChunkPlacementPlannerTests.cs`

**Interfaces:**
- Consumes: `QuotaAllocation` entity with `Id`, `StorageProviderId`, `GrantedBytes`, `UsedBytes`; `ComputeChainFreeBytesAsync` helper already on `QuotaPlacementService` (the planner receives pre-computed `chainFreeBytes` per leaf — computed by the caller)
- Produces:
  ```csharp
  public sealed record ChunkPlanEntry(int SequenceNumber, long Offset, long SizeBytes, Guid AllocationId, Guid? StorageProviderId);
  public sealed record ChunkPlan(IReadOnlyList<ChunkPlanEntry> Entries);

  public interface IChunkPlacementPlanner
  {
      // leafAllocations: list of (AllocationId, StorageProviderId, ChainFreeBytes, IsEligible)
      // eligibility: IsActive && !MigrationReadOnly (DOWN state = eligible, treated same as ACTIVE for Đợt 2)
      ChunkPlan Plan(IReadOnlyList<LeafAllocationInfo> leafAllocations, long fileSizeBytes);
  }

  public sealed record LeafAllocationInfo(Guid AllocationId, Guid? StorageProviderId, long ChainFreeBytes, bool IsEligible);
  ```
  `Plan` is synchronous — all data passed in by caller. No DB access.

- [ ] **Step 1: Write failing tests**

  `tests/CleanArchCqrs.Tests/Files/ChunkPlacementPlannerTests.cs` with these cases:

  ```csharp
  // Case 1: single leaf fits entire file
  [Fact] Plan_SingleLeafFits_OnePlan()
  // Input: one leaf (Drive1, free=2GB, eligible), file=0.8GB
  // Assert: plan has 1 entry, Offset=0, Size=0.8GB, AllocationId=leaf1

  // Case 2: file spans two leaves
  [Fact] Plan_FileSpansTwoLeaves_TwoChunks()
  // Input: leaf1 (Drive1, free=1GB), leaf2 (Drive2, free=1GB), file=1.3GB
  // Sort by free DESC → both have same free, so FIFO order (leaf1 first by convention)
  // Assert: 2 entries, entry[0]={Offset=0,Size=1GB,Alloc=leaf1}, entry[1]={Offset=1GB,Size=0.3GB,Alloc=leaf2}

  // Case 3: file too large
  [Fact] Plan_FileTooLarge_Throws()
  // Input: leaf1 1GB, leaf2 1GB, file=2.5GB → throws UploadQuotaExceededException

  // Case 4: ineligible leaf skipped
  [Fact] Plan_IneligibleLeafSkipped_OnlyEligibleUsed()
  // Input: leaf1 1GB eligible, leaf2 1GB ineligible, file=0.8GB → 1 entry on leaf1

  // Case 5: leaf with most free picked first
  [Fact] Plan_SortedByFreeDescending_LargestFirst()
  // Input: leaf1 0.5GB free, leaf2 0.8GB free, file=0.6GB
  // Assert: 1 entry on leaf2 (0.8GB fits)
  ```

- [ ] **Step 2: Run tests to verify they fail**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~ChunkPlacementPlannerTests" -v n
  ```
  Expected: fail (type not found).

- [ ] **Step 3: Implement `ChunkPlacementPlanner`**

  `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/ChunkPlacementPlanner.cs`:
  - `Plan` method: sort eligible leaves by `ChainFreeBytes DESC`, then `AllocationId ASC` (for determinism / FIFO tiebreak).
  - Try to find a single leaf with `ChainFreeBytes >= fileSizeBytes`. If found, return 1-entry plan (spec A.3: prefer single Drive when possible; take the one with most free, which FIFO-first among equals follows since we sort DESC then by ID).
  - Otherwise: iterate sorted leaves, lapping off slices until all bytes assigned. If remaining > 0 after all leaves exhausted: throw `UploadQuotaExceededException("Không đủ dung lượng để lưu tệp này.")`.
  - `SequenceNumber` starts at 0.

- [ ] **Step 4: Run tests to verify they pass**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~ChunkPlacementPlannerTests" -v n
  ```
  Expected: 5/5 pass.

- [ ] **Step 5: Commit**
  ```
  feat: them ChunkPlacementPlanner va test
  ```

---

## Task 4: GetUploadableBytesAsync (A.5) + Remove Rehome (A.4)

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaPlacementService.cs`
- Modify: `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationFlowTests.cs` (existing) + new cases

**Interfaces:**
- Consumes: `ChunkPlacementPlanner` from T3; existing `ComputeChainFreeBytesAsync`
- Produces: updated `GetUploadableBytesAsync` returning `min(levelRoom, sumLeafFree)` where `sumLeafFree = sum of max(0, ChainFreeBytes) for all eligible active leaves`

- [ ] **Step 1: Write failing test for new formula**

  Add to existing `QuotaAllocationFlowTests.cs` or create a focused test class:
  ```csharp
  // GetUploadable_TwoLeaves_ReturnsSumOfLeafFree
  // User has leaf1 (free=1GB) and leaf2 (free=1GB), levelRoom=2GB
  // Expected: 2GB (sum of leaves, capped by levelRoom)

  // GetUploadable_LevelRoomSmallerThanLeafSum
  // User has leaf1 1GB + leaf2 1GB (sum=2GB), but dept quota only 1.5GB room
  // Expected: 1.5GB

  // GetUploadable_IneligibleLeafExcluded
  // leaf1 1GB eligible, leaf2 1GB MigrationReadOnly
  // Expected: 1GB (only leaf1 counted)
  ```

- [ ] **Step 2: Run tests to verify they fail** (they currently return `bestExisting + rehomePotential` logic)

- [ ] **Step 3: Modify `GetUploadableBytesAsync`**

  Replace the `bestExisting` / `rehomePotential` block at lines ~182–198 of `QuotaPlacementService.cs`:
  ```csharp
  // sumLeafFree = sum of chainFree for all eligible leaves (IsActive && !MigrationReadOnly)
  long sumLeafFree = 0L;
  foreach (var leaf in leafAllocs)
  {
      if (leaf.StorageProvider?.IsActive != true || leaf.StorageProvider.MigrationReadOnly) continue;
      var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
      sumLeafFree += Math.Max(0L, chainFree);
  }
  return Math.Min(levelRoom, sumLeafFree);
  ```
  Remove the `rehomePotential` lines entirely.

- [ ] **Step 4: Remove `IQuotaRehomeService` from `QuotaPlacementService`**

  - Remove constructor parameter `IQuotaRehomeService? rehomeService = null` from `QuotaPlacementService`
  - Remove all `rehomeService.*` calls and the `var rehomed = ...` block in `PickAsync`
  - Keep everything else in `PickAsync` unchanged (the method still picks a single best leaf; multi-chunk planning is done separately by `ChunkPlacementPlanner`)
  - Remove registration of `IQuotaRehomeService` in `ApplicationServiceExtensions.cs`

  > Note: `IQuotaRehomeService.cs` and `QuotaRehomeService.cs` files can be left in place (they just become unused) or deleted. Prefer deleting both to avoid confusion. Check no other callers remain with grep before deleting.

- [ ] **Step 5: Run tests**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj -v n
  dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj -v n
  ```
  Expected: all pass.

- [ ] **Step 6: Commit**
  ```
  refactor: doi cong thuc GetUploadableBytesAsync (A.5), bo rehome (A.4)
  ```

---

## Task 5: Modify BeginUpload → MinIO presigned + chunk plan reservation

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` (BeginAsync, PresignAsync, ProxyUploadPartAsync)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs` (PickAsync returns ChunkPlan + reserves per chunk)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaPlacementService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs` (small-file path → MinIO)
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/CompletedObjectVerifier.cs`

**Interfaces:**
- Consumes: `IMinioBufferService` (T2), `IChunkPlacementPlanner` (T3)
- Produces:
  - `IQuotaPlacementService.PickAsync` new signature: `Task<ChunkPlan> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct)` — returns the full chunk plan after reserving quota for all chunks
  - `MultipartUploadService.BeginAsync` returns `MultipartUploadSessionDto` with `Protocol = "S3Multipart"` always; `DirectUploadUrl` = null (direct-to-Google removed)
  - `FileUploadSession` rows now have `MinioObjectKey` and `MinioUploadId` populated

- [ ] **Step 1: Update `IQuotaPlacementService.PickAsync` signature**

  Change return type from `Task<QuotaAllocation>` to `Task<ChunkPlan>`. Update all callers — there is likely only `MultipartUploadService.BeginAsync` and `UploadFileCommandHandler`.

- [ ] **Step 2: Rewrite `QuotaPlacementService.PickAsync`**

  After the existing validation checks (IsUploadLockedAsync, IsExceedingWithSizeAsync — keep these), build the `LeafAllocationInfo` list (using `ComputeChainFreeBytesAsync`) and call `ChunkPlacementPlanner.Plan(...)`. Then reserve quota atomically for all chunks:

  For each chunk in the plan, call `UploadQuota.ReserveAllocationAsync(chunk.AllocationId, chunk.SizeBytes, ct)`. Wrap all reservations in a try/catch; if any fails, roll back already-reserved chunks with `UploadQuota.ReleaseAllocationAsync`.

  Return the `ChunkPlan`. (The alertMonitor calls for full providers stay — adapt them to report per-provider from the new candidate list.)

  > The `IChunkPlacementPlanner` must be injected into `QuotaPlacementService`. Add it as a constructor parameter. Register `ChunkPlacementPlanner` in `ApplicationServiceExtensions.cs`.

- [ ] **Step 3: Check MinIO capacity in BeginAsync**

  At the start of `MultipartUploadService.BeginAsync`, after quota validation, check MinIO capacity:
  ```csharp
  var minioUsed = await _minioBuffer.GetUsedBytesAsync(ct);
  if (_minioBuffer.ExceedsCapacity(minioUsed, command.SizeBytes))
      throw new UploadQuotaExceededException("Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo.");
  // TODO Đợt 2 alert: notify SystemAdmin (best-effort, same pattern as alertMonitor.ReportFullAsync)
  ```

- [ ] **Step 4: Rewrite BeginAsync to always use MinIO presigned**

  Replace the per-provider presign/direct-upload branching with:
  1. `chunkPlan = await quotaPlacement.PickAsync(drive, command.SizeBytes, ct)` (now returns ChunkPlan, already reserves quota)
  2. Generate MinIO object key: `$"{context.TenantId:N}/uploads/{sessionId:N}"`
  3. Call `IMinioBufferService.BeginMultipartAsync(objectKey, "application/zip", ct)` to get `minioUploadId`
  4. Create `FileUploadSession` with `MinioObjectKey = objectKey`, `MinioUploadId = minioUploadId`, `ProviderId = null`
  5. Create `FileUploadSessionChunk` rows from `chunkPlan.Entries`
  6. Return `MultipartUploadSessionDto` with `Protocol = "S3Multipart"` and `DirectUploadUrl = null`

  Remove all branches that create a `DirectUploadUrl` for Google Drive or other providers.

- [ ] **Step 5: Rewrite PresignAsync to use MinIO**

  `PresignAsync` currently calls the provider's presign. Replace with `IMinioBufferService.PresignPartAsync(session.MinioObjectKey, session.MinioUploadId, request.PartNumber, TimeSpan.FromMinutes(10), ct)`.

- [ ] **Step 6: Rewrite ProxyUploadPartAsync to proxy to MinIO**

  Currently proxies to Google Drive. Replace the Drive call with writing the stream to MinIO using the MinIO presigned part URL (or use `IMinioBufferService.PresignPartAsync` and PUT via `HttpClient`). Keep the existing heartbeat/progress tracking.

- [ ] **Step 7: Update small-file UploadFileCommandHandler**

  `UploadFileCommandHandler.cs` handles files below the multipart threshold. It currently calls `IStorageService.UploadFileAsync` to the chosen provider. Update it to write to MinIO buffer instead:
  1. `chunkPlan = await quotaPlacement.PickAsync(...)` (gets plan + reserves quota)
  2. upload stream to MinIO via `IMinioBufferService` (single PUT, not multipart)
  3. create `FileContentVersion` with `PersistStatus = Staging`, `MinioObjectKey` set, `ProviderId = null`
  4. create `FileChunk` rows from `chunkPlan`
  5. worker will distribute later

- [ ] **Step 8: Build solution**
  ```powershell
  dotnet build dotnet-clean-architecture-cqrs-starter.sln
  ```
  Expected: 0 errors.

- [ ] **Step 9: Run existing quota + architecture tests**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj -v n
  dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj -v n
  ```
  Expected: all pass.

- [ ] **Step 10: Commit**
  ```
  feat: begin upload luon presign vao MinIO buffer, luu ke hoach manh (B.1, B.5)
  ```

---

## Task 6: Modify CompleteUpload → StagingComplete + FileChunk rows

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` (CompleteAsync, AbortAsync)
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/CompletedObjectVerifier.cs`
- Test: add unit tests for CompleteAsync StagingComplete path

**Interfaces:**
- Consumes: `IMinioBufferService` (T2), `FileUploadSessionChunk` rows (T1), `FileChunk` entity (T1)
- Produces:
  - `FileContentVersion` with `PersistStatus = Staging`, `MinioObjectKey` set, `ProviderId = null` (or first chunk's provider for compatibility — set to null)
  - `FileChunk` rows created from `FileUploadSessionChunk` rows with `Status = Pending`
  - `FileUploadSessionChunk` rows deleted after promoting to `FileChunk`

- [ ] **Step 1: Rewrite CompleteAsync**

  `CompleteAsync` currently calls `IStorageService.CompleteAsync` or similar to finalize the multipart on the provider, then creates `FileContentVersion` with the Drive's `ObjectKey` and `ProviderId`.

  New flow:
  1. Load `FileUploadSession` including `FileUploadSessionChunk` rows
  2. Call `IMinioBufferService.CompleteMultipartAsync(session.MinioObjectKey, session.MinioUploadId, request.Parts, ct)` to finalize the MinIO multipart
  3. Create `FileContentVersion` with:
     - `PersistStatus = PersistStatus.Staging`
     - `MinioObjectKey = session.MinioObjectKey`
     - `ProviderId = null` (chunks hold individual provider IDs)
     - `ObjectKey = session.MinioObjectKey` (for backward compatibility with code reading ObjectKey — will be overridden once first chunk on Drive)
     - `SizeBytes`, `Hash`, `ScanStatus = ScanStatus.Pending` as usual
  4. Create `FileChunk` rows from `FileUploadSessionChunk`:
     ```
     FileChunk { Id = Guid.NewGuid(), FileContentVersionId = version.Id,
                 SequenceNumber = chunk.SequenceNumber, Offset = chunk.PlannedOffset,
                 SizeBytes = chunk.PlannedSizeBytes, ObjectKey = session.MinioObjectKey,
                 StorageProviderId = null, // null = still in MinIO buffer
                 AllocationId = chunk.AllocationId, Status = ChunkStatus.Pending }
     ```
  5. Delete `FileUploadSessionChunk` rows for this session
  6. Mark `FileUploadSession.CompletedAt = now`, `FileUploadSession.Status = Completed`
  7. Commit transaction
  8. Return `MultipartCompletionDto` as before

  Do NOT call virus scanner here (scanning moves to ChunkDistributionWorker per B.3).
  Do NOT create cloud folder or move file to Drive (that moves to ChunkDistributionWorker).

- [ ] **Step 2: Rewrite AbortAsync**

  Current flow aborts the provider multipart. New flow:
  1. Load session, call `IMinioBufferService.DeleteAsync(session.MinioObjectKey, ct)` (best-effort)
  2. Release quota for all `FileUploadSessionChunk` rows via `UploadQuota.ReleaseAllocationAsync`
  3. Delete session

- [ ] **Step 3: Run build + tests**
  ```powershell
  dotnet build dotnet-clean-architecture-cqrs-starter.sln
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj -v n
  ```

- [ ] **Step 4: Commit**
  ```
  feat: complete upload tao StagingComplete, FileChunk Pending (B.2)
  ```

---

## Task 7: ChunkAggregateReader + modify download/read

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IChunkAggregateReaderFactory.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/ChunkAggregateReader.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Queries/DownloadFile/DownloadFileQuery.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Queries/DownloadFileVersion/DownloadFileVersionQueryHandler.cs`
- Create: `tests/CleanArchCqrs.Tests/Files/ChunkAggregateReaderTests.cs`

**Interfaces:**
- Consumes: `IMinioBufferService` (T2), `IStorageServiceFactory` (existing), `FileChunk` rows (T1)
- Produces:
  ```csharp
  // Application/Common/Interfaces/IChunkAggregateReaderFactory.cs
  public interface IChunkAggregateReaderFactory
  {
      Task<IRangeObjectStorage> CreateAsync(Guid fileContentVersionId, CancellationToken ct);
  }
  ```
  `ChunkAggregateReader` implements `IRangeObjectStorage`. Its `OpenRangeAsync(key, offset, length)` parameter `key` is ignored (the reader already knows the version's chunks from construction).

- [ ] **Step 1: Write failing tests**

  `tests/CleanArchCqrs.Tests/Files/ChunkAggregateReaderTests.cs`:
  ```csharp
  // Test_SingleChunk_ReadRange: one chunk on MinIO, read offset 10..20 → reads from MinIO
  // Test_TwoChunks_ReadAcrossBoundary: chunk0 [0..1023], chunk1 [1024..2047]
  //   read offset 1000, length 100 → reads last 24 bytes of chunk0 + first 76 bytes of chunk1
  // Test_PendingChunk_ReadFromMinIO: chunk has Status=Pending → reads from MinIO regardless
  // Test_OnDriveChunk_ReadFromDrive: chunk has Status=OnDrive, StorageProviderId set → reads from Drive
  ```
  Use test doubles for `IMinioBufferService` and `IStorageServiceFactory`.

- [ ] **Step 2: Implement `ChunkAggregateReader`**

  `src/CleanArchCqrs.Infrastructure/Services/Storage/ChunkAggregateReader.cs`:
  - Constructor takes a list of `FileChunk` rows (sorted by SequenceNumber), `IMinioBufferService`, `IStorageServiceFactory`
  - `OpenRangeAsync(_, offset, length, ct)`:
    1. Find all chunks whose `[Offset, Offset+SizeBytes)` overlaps `[offset, offset+length)`
    2. For each overlapping chunk, compute the sub-range within that chunk
    3. For chunks with `Status == OnDrive && StorageProviderId != null`: use `IStorageServiceFactory.Create(providerId)` as `IRangeObjectStorage`, call `OpenRangeAsync(chunk.ObjectKey, chunkOffset, chunkLength, ct)`
    4. For chunks with `Status == Pending` (or `StorageProviderId == null`): use `IMinioBufferService.OpenRangeAsync(chunk.ObjectKey, chunkOffset, chunkLength, ct)` — chunk.ObjectKey is the MinIO key
    5. If multiple chunks: stitch streams together (concatenate). Use a simple `ConcatStream` that reads chunk streams in sequence.

- [ ] **Step 3: Implement `ChunkAggregateReaderFactory`**

  `src/CleanArchCqrs.Infrastructure/Services/Storage/ChunkAggregateReader.cs` (same file or separate):
  - Loads `FileChunk` rows for the given `fileContentVersionId` ordered by `SequenceNumber`
  - Constructs and returns a `ChunkAggregateReader`

- [ ] **Step 4: Register factory in DI**

  Add `services.AddScoped<IChunkAggregateReaderFactory, ChunkAggregateReaderFactory>()` in `InfrastructureDependencyInjection.cs`.

- [ ] **Step 5: Modify DownloadFileQuery + DownloadFileVersionQueryHandler**

  These handlers currently get the `FileContentVersion`, then call `IStorageServiceFactory.Create(version.ProviderId)` and cast to `IRangeObjectStorage`. Replace with `IChunkAggregateReaderFactory.CreateAsync(version.Id, ct)`.

  For single-chunk files from before the migration (`FileChunk` table is empty for old files): fall back to old `IStorageServiceFactory` path if `FileChunk` count == 0 AND `version.ObjectKey` is non-null and `version.ProviderId` is non-null. This ensures backward compatibility with any existing test data.

- [ ] **Step 6: Run tests**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~ChunkAggregateReader" -v n
  dotnet build dotnet-clean-architecture-cqrs-starter.sln
  ```

- [ ] **Step 7: Commit**
  ```
  feat: them ChunkAggregateReader va IChunkAggregateReaderFactory, dung cho download (B hieu ung doc)
  ```

---

## Task 8: ChunkDistributionWorker

**Files:**
- Create: `src/CleanArchCqrs.Infrastructure/Workers/ChunkDistributionWorker.cs`
- Create: `tests/CleanArchCqrs.Tests/Files/ChunkDistributionWorkerTests.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/DependencyInjection/InfrastructureDependencyInjection.cs`

**Interfaces:**
- Consumes: `IMinioBufferService`, `IStorageServiceFactory`, `IVirusScannerService` (existing), `IApplicationDbContext`, `FileChunk` and `FileContentVersion` entities
- Produces:
  - Each `FileChunk.Status` updated to `OnDrive` after successful Drive upload
  - `FileContentVersion.PersistStatus` set to `Persisted` when all chunks `OnDrive`
  - MinIO object deleted after `Persisted` (and when backup is done — backup is Đợt 3; for Đợt 2 delete immediately after Persisted)
  - Quota entry in `UploadQuota.ReleaseStagingAsync` called for the MinIO provider's staging (if tracked)

- [ ] **Step 1: Write unit tests (EF InMemory)**

  `tests/CleanArchCqrs.Tests/Files/ChunkDistributionWorkerTests.cs`:
  ```csharp
  // Worker_StagingClean_DistributesAllChunks_MarksPersisted
  // Worker_StagingInfected_DeletesFromMinIO_ReleasesQuota
  // Worker_DriveUploadFails_ChunkRemainsInPending_StagingNotPersisted
  // Worker_AllChunksOnDrive_DeletesMinioObject
  ```

- [ ] **Step 2: Implement ChunkDistributionWorker**

  Follow the existing worker pattern (e.g., `QuotaGrantExpiryWorker` or `StorageMigrationWorker`) — `BackgroundService`, delay between runs.

  Per-version processing loop:
  1. Query `FileContentVersions WHERE PersistStatus = Staging AND ScanStatus IN (Pending, TooLargeToScan) OR ScanStatus = Clean` (pick unscannd and unscanned separately)
  2. For each unscanned version: call `IVirusScannerService.ScanAsync` using `IMinioBufferService.DownloadAsync(version.MinioObjectKey, ct)`. Update `ScanStatus`. If `Infected`: mark `FileChunk` rows deleted (B.6 logic), delete MinIO object, return quota (per chunk to its `AllocationId`), mark version as deleted.
  3. For each `Clean` or `TooLargeToScan` version with `Pending` chunks: for each `Pending` chunk:
     a. Load `StorageProvider` for `chunk.StorageProviderId`
     b. Download chunk bytes from MinIO: `IMinioBufferService.OpenRangeAsync(version.MinioObjectKey, chunk.Offset, chunk.SizeBytes, ct)`
     c. Upload to Drive: `IStorageService.UploadFileAsync(stream, objectKeyName, "application/zip", folderId, ct)` — ensure external folder exists via `IExternalFolderService`
     d. Update `chunk.ObjectKey = driveObjectKey`, `chunk.StorageProviderId = providerId`, `chunk.Status = OnDrive`
     e. Save to DB
  4. After all chunks of a version are `OnDrive`:
     a. Set `version.PersistStatus = Persisted`
     b. Delete MinIO object: `IMinioBufferService.DeleteAsync(version.MinioObjectKey, ct)`
     c. Set `version.MinioObjectKey = null`
  5. Retry failed chunks with exponential backoff (track attempt count, alert SystemAdmin after N failures via `ISystemNotifier`).

  Chunk that belongs to a provider with `IsActive = false` or `MigrationReadOnly = true`: skip that chunk (leave it `Pending`), try next chunk of same version. The version stays `Staging`. Alert SystemAdmin if any chunk stuck > 24h.

- [ ] **Step 3: Register worker**

  `services.AddHostedService<ChunkDistributionWorker>()` in `InfrastructureDependencyInjection.cs`.

- [ ] **Step 4: Run tests**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~ChunkDistributionWorker" -v n
  dotnet build dotnet-clean-architecture-cqrs-starter.sln
  ```

- [ ] **Step 5: Commit**
  ```
  feat: them ChunkDistributionWorker (B.3), quet virus tren MinIO, day manh len Drive
  ```

---

## Task 9: Version new file (5.6.1)

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` (BeginAsync for `ReplaceFileId` path)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs` (new method `PickForVersionAsync`)
- Create: `tests/CleanArchCqrs.Tests/Files/FileVersionQuotaTests.cs`

**Interfaces:**
- Consumes: existing `FileChunk` rows of current version, `IChunkPlacementPlanner`
- Produces: `IQuotaPlacementService.PickForVersionAsync(DriveRef, long newSizeBytes, Guid currentVersionId, CancellationToken)` returns `ChunkPlan` for the delta

Spec 5.6.1 key rules:
- New version **inherits** leaf-level quota from current version's chunks (each chunk's AllocationId keeps its reservation)
- New version **larger**: plan only the DELTA additional bytes against the remaining leaf free space
- New version **smaller**: release delta bytes from leaves in reverse order (last chunk first)
- Chunks of new version: copy chunk records from current version → inherit, then add delta chunks

- [ ] **Step 1: Write failing tests**

  ```csharp
  // NewVersion_Larger_OnlyDeltaReserved: v1=0.8GB on Drive1; v2=1.1GB → delta=0.3GB on Drive1 (or Drive2 if Drive1 full)
  // NewVersion_Smaller_DeltaReleased: v1=1.3GB (Drive1=1GB, Drive2=0.3GB); v2=1.0GB → release 0.3GB from Drive2 leaf
  // NewVersion_DeleteAfterTwoVersions_QuotaReturnsToZero: upload v1, upload v2, permanent delete → all quota returned
  ```

- [ ] **Step 2: Add `PickForVersionAsync` to `IQuotaPlacementService` and implement**

  ```csharp
  Task<ChunkPlan> PickForVersionAsync(DriveRef drive, long newSizeBytes, 
      IReadOnlyList<FileChunk> currentChunks, CancellationToken ct);
  ```

  Implementation:
  - Compute `currentTotal = sum(currentChunks.SizeBytes)` and `delta = newSizeBytes - currentTotal`
  - If `delta > 0`: plan only delta bytes using `ChunkPlacementPlanner.Plan` with updated leaf frees (subtract already-reserved for inherited chunks). Reserve delta.
  - If `delta < 0`: release `|delta|` bytes from chunks in reverse sequence order. Update `GrantedBytes` down via `UploadQuota.ReleaseAllocationAsync`.
  - If `delta == 0`: return plan that is a copy of current chunks (no DB changes needed).
  - Return `ChunkPlan` for the new version (all chunks, both inherited and new).

- [ ] **Step 3: Use `PickForVersionAsync` in BeginAsync for `ReplaceFileId` path**

  When `command.ReplaceFileId` is set, load current version's chunks and call `PickForVersionAsync` instead of `PickAsync`. The returned `ChunkPlan` has entries that reflect the full new version.

- [ ] **Step 4: Run tests**

- [ ] **Step 5: Commit**
  ```
  feat: phien ban moi ke thua manh quota tu phien ban cu (5.6.1)
  ```

---

## Task 10: PermanentDelete per-chunk quota return + B.6

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/PermanentDeleteFile/PermanentDeleteFileCommand.cs`
- Test: existing PermanentDelete tests + new multi-chunk case

**Interfaces:**
- Consumes: `FileChunk` rows for the version being deleted

Spec B.6: delete before Persisted → abort chunks in MinIO, cancel any worker processing, release quota per chunk.
Spec 5.5 "Xoá hẳn": quota returned per chunk to exact leaf allocation. After delete and worker cleanup, all quota numbers return to pre-upload state.

- [ ] **Step 1: Write failing test**

  ```csharp
  // Delete_MultiChunkFile_QuotaReturnedPerLeaf
  // Setup: file with 2 chunks, chunk0 AllocationId=leaf1 (1GB reserved), chunk1 AllocationId=leaf2 (0.3GB reserved)
  // After delete: leaf1.UsedBytes decreased by 1GB, leaf2.UsedBytes decreased by 0.3GB
  
  // Delete_StagingFile_MinioDeleted
  // Setup: version.PersistStatus = Staging (MinioObjectKey set, chunks Pending)
  // After delete: MinIO delete called, quota released
  ```

- [ ] **Step 2: Modify `PermanentDeleteFileCommand` handler**

  After marking `FileEntry.IsDeleted = true` and scheduling cloud deletes, also:
  1. Load `FileChunk` rows for current `FileContentVersion`
  2. For each chunk: call `UploadQuota.ReleaseAllocationAsync(chunk.AllocationId, chunk.SizeBytes, ct)`
  3. If `version.PersistStatus == Staging`: call `IMinioBufferService.DeleteAsync(version.MinioObjectKey, ct)` best-effort

  The existing cloud-delete worker handles the Drive-side deletion; it should be updated to handle multi-chunk (delete each chunk's `ObjectKey` on its `StorageProviderId`). That worker is in Infrastructure — update it to load `FileChunk` rows and delete per chunk instead of using `version.ObjectKey`.

- [ ] **Step 3: Run tests**

- [ ] **Step 4: Commit**
  ```
  feat: xoa file tra quota theo tung manh (B.6, spec 5.5)
  ```

---

## Task 11: TransferOwner chunk re-pointer

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/` (wherever `TransferOwnerAsync` or offboarding merges allocations)
- Test: existing offboarding tests + chunk-pointer assertion

Spec 5.5: "Khi một phần nguồn được gộp vào phần đích, mọi mảnh đang trỏ vào phần nguồn phải được trỏ sang phần đích trong cùng giao dịch."

- [ ] **Step 1: Find TransferOwnerAsync**

  `grep -r "TransferOwner\|TransferStorage\|offboard" src --include="*.cs" -l` to locate the handler.

- [ ] **Step 2: Write failing test**

  After transferring ownership (source allocation gộp vào dest), assert that `FileChunk.AllocationId` for chunks that pointed to `sourceAllocationId` now point to `destAllocationId`.

- [ ] **Step 3: Modify handler**

  In the same DB transaction that merges allocations, add:
  ```csharp
  await db.FileChunks
      .Where(c => c.AllocationId == sourceAllocationId)
      .ExecuteUpdateAsync(s => s.SetProperty(c => c.AllocationId, destAllocationId), ct);
  ```
  InMemory fallback: load chunks, update in-memory, save.

- [ ] **Step 4: Run tests**

- [ ] **Step 5: Commit**
  ```
  fix: chuyen so huu cung cap nhat AllocationId cua FileChunk (5.5)
  ```

---

## Task 12: Kong MinIO route + Frontend cleanup

**Files (backend):**
- Modify: `Gateway/kong.yml.template` — add MinIO presigned route

**Files (frontend, `Cloud-DMS-FE/`):**
- Modify: `src/features/*/` — remove direct-to-Google / "Tải lên Cloud (Direct)" upload path
- Modify: upload components to only use `S3Multipart` protocol (all uploads now use MinIO presigned)

**Interfaces:**
- Frontend already supports `S3Multipart` protocol (presigned part URLs, PUT per part). The `DirectUploadUrl` path was for Google Drive direct upload. After this task, `DirectUploadUrl` is never returned.

- [ ] **Step 1: Add MinIO route to Kong**

  In `Gateway/kong.yml.template`, add a service and route for MinIO:
  ```yaml
  - name: minio-buffer
    url: http://minio-buffer:9000
    read_timeout: 120000
    write_timeout: 120000
  ```
  Route: match `/api/minio-buffer/` with strip path, forwarding to MinIO presigned URL path. OR: since MinIO presigned URLs are already absolute (they include the full MinIO endpoint), the frontend calls the presigned URL directly — no Kong route needed. Verify which approach the existing S3 presign test uses. If presigned URL points to `http://localhost:9000`, the browser calls MinIO directly in development (acceptable); in production, MinIO is behind a load balancer.

  > **Builder decision:** confirm whether the MinIO presigned URL in development needs to go through Kong or can be called directly. In development, `localhost:9000` is accessible directly, so no Kong route is strictly necessary for local dev. The spec B.1 says "Trình duyệt đẩy thẳng vào MinIO bằng presigned URL" — direct browser access is intended. Add a note in `Gateway/README.md` that production deployment of MinIO should expose it via HTTPS.

- [ ] **Step 2: Remove direct-to-Google upload from frontend**

  Find the `DirectUploadUrl` handling code in the frontend upload components. When the backend returned `DirectUploadUrl`, the frontend used it to PUT directly to Google. Now this is never returned — but the code may still try to handle it. Remove that branch.

  Search: `grep -r "DirectUploadUrl\|direct.*upload\|Tải lên Cloud" src --include="*.tsx" --include="*.ts"` in `Cloud-DMS-FE/`.

- [ ] **Step 3: Verify frontend upload flow**

  Confirm that after the backend change, the frontend upload flow (which uses `S3Multipart` protocol with presigned part URLs) works unchanged. The only change is the presigned URL now points to MinIO instead of S3/another provider. The frontend code for `S3Multipart` should be reusable as-is.

- [ ] **Step 4: Run frontend lint + tests**

  From `Cloud-DMS-FE/`:
  ```powershell
  npm.cmd run lint
  npm.cmd test
  ```
  Expected: 0 lint errors, all tests pass.

- [ ] **Step 5: Run backend architecture tests**
  ```powershell
  dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj -v n
  ```
  Expected: all pass including `EndpointAuthorizationCoverageTests`.

- [ ] **Step 6: Commit (both repos)**

  In `Cloud-DMS/`:
  ```
  feat: them ghi chu Kong route cho MinIO buffer (B.1)
  ```
  In `Cloud-DMS-FE/`:
  ```
  feat: bo duong direct-to-Google, chi dung MinIO presigned (B.1)
  ```

---

## Appendix: Key Test Cases from Spec

The following must be covered across T3–T9 (implementers should add them to the nearest owning task if not already listed):

| Spec test | Task | Notes |
|-----------|------|-------|
| User 1GB Drive1 + 1GB Drive2, file 1.3GB → thành công, 1GB Drive1 + 0.3GB Drive2 | T3, T5 | The core fix |
| Phòng ban còn 10GB chưa chia, user 2GB total, file 2.5GB → từ chối | T3 | "Không lấn phòng ban" |
| File 0.8GB, một mảnh duy nhất | T3 | Single-chunk optimization |
| Con số còn upload được khớp upload thật | T4 | Use `GetUploadableBytesAsync` = 2GB |
| Upload đồng thời tranh chỗ trống cuối → đúng một bên thắng | T5 | Concurrent reservation |
| Phiên bản mới lớn hơn → chỉ trừ thêm phần chênh lệch | T9 | 5.6.1 |
| Phiên bản mới nhỏ hơn → trả phần dư | T9 | 5.6.1 |
| Xoá hẳn sau nhiều phiên bản → mọi con số quay về như trước | T10 | 5.6.1 cleanup |
| Provider IsActive=false không nhận mảnh, không tính vào còn upload được | T3, T4 | 5.6.2 |
| MinIO chạm giới hạn → từ chối upload mới | T5 | B.5 |
| Xoá file chưa Persisted → không sót gì | T10 | B.6 |
| File Staging → tải về được (từ MinIO) | T7, T8 | B.2 |
| Sau Persisted: worker dọn MinIO, file vẫn đọc được từ Drive | T8 | B.3+B.5 |
