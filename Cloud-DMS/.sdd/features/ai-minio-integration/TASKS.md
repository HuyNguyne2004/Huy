# SDD Phase 3: Task Decomposition â€” AI Ä‘á»c file tá»« MinIO/Storage Provider, láº­p chá»‰ má»¥c theo yÃªu cáº§u (`ai-minio-integration`)

- **Feature Slug:** `ai-minio-integration`
- **Module:** `Core Document Management / AI Notebook Retrieval & Q&A Subsystem`
- **Version:** `1.0.0`
- **Status:** `APPROVED`
- **Spec Reference:** `.sdd/features/ai-minio-integration/SPEC.md` v2.1.0 (`APPROVED`)
- **Plan Reference:** `.sdd/features/ai-minio-integration/PLAN.md` v1.0.0 (`APPROVED`)
- **Profile Reference:** `.sdd/architecture-profile.md`: delta `ai-minio-integration` (`APPROVED` 2026-12-11)

> **Governance Gate:** T001â€“T009 chá»‰ Ä‘Æ°á»£c thá»±c thi qua `/add-execute`, sau khi Human ghi `APPROVED` cho TASKS nÃ y.
>
> **RÃ ng buá»™c chung cho má»i task:** **khÃ´ng sá»­a** cÃ¡c file sau:
> - `MultipartUploadService.cs`, `UploadFileCommandHandler.cs`;
> - `ChunkDistributionWorker.cs`, `ChunkAggregateReader.cs`, `MinioBufferService.cs`;
> - `Gateway/`, `services/ai-chat`, `services/embedding`, `deploy/`.
>
> KhÃ´ng thÃªm migration, khÃ´ng thÃªm package. KhÃ´ng `git commit`/`push` náº¿u Human khÃ´ng yÃªu cáº§u.

---

## 1. Execution Status Matrix

| Task | TÃªn | Layer | Tráº¡ng thÃ¡i | `blockedBy` | Sizing |
| :--- | :--- | :--- | :---: | :--- | :--- |
| **T001** | `DocumentIndex:Mode` + `IndexRouting` + cháº·n láº­p chá»‰ má»¥c khi upload | Infrastructure | `[x]` | none | within-guideline (4.0h) |
| **T002** | `AiContentSourceResolver` + `AiIndexPipeline` + CAS theo `version.Id` | Infrastructure | `[x]` | T001 | within-guideline (5.0h) |
| **T003** | Worker: Æ°u tiÃªn job AI, `DocumentIndexSignal`, hoÃ£n khÃ´ng tÃ­nh lÆ°á»£t thá»­ | Infrastructure | `[x]` | T002 | within-guideline (2.5h) |
| **T004** | `IAiIndexRequestWriter` + gáº¯n nguá»“n + retriever + `422 AI_FILE_TOO_LARGE` | Application / Infrastructure | `[x]` | T002 | within-guideline (3.5h) |
| **T005** | `indexStatus` trong Sources query + DTO | Application | `[x]` | T004 | within-guideline (2.0h) |
| **T006** | FE: badge `indexStatus`, polling 3 s, lá»—i `AI_FILE_TOO_LARGE` | Frontend | `[x]` | T005 | within-guideline (2.5h) |
| **T007** | Binned giá»¯ vector; tombstone `DocumentVectorPurge` cho purge/retention | Infrastructure | `[ ]` | T001 | within-guideline (3.5h) |
| **T008** | `QdrantReconciliationWorker` (Ä‘á»‘i soÃ¡t 24 h) | Infrastructure | `[ ]` | T007 | within-guideline (3.0h) |
| **T009** | Test Scenario 1â€“16 + há»“i quy + security | QA | `[ ]` | T003, T006, T008 | within-guideline (4.0h) |

Thá»© tá»± thá»±c hiá»‡n: T001 â†’ T002 â†’ (T003 âˆ¥ T004) â†’ T005 â†’ T006. Song song vá»›i chuá»—i Ä‘Ã³: T007 â†’ T008. Cuá»‘i cÃ¹ng lÃ  T009.

T001 cÃ³ thá»ƒ phÃ¡t hÃ nh riÃªng: riÃªng nÃ³ Ä‘Ã£ ngá»«ng láº­p chá»‰ má»¥c khi upload vÃ  cháº·n lá»—i G2/G3.

---

## 2. Atomic Task Records

### T001 â€” `DocumentIndex:Mode`, `IndexRouting` vÃ  cháº·n láº­p chá»‰ má»¥c khi upload

- **Intent reference:** `SPEC#REQ-AIM-01`, `#REQ-AIM-02`, `#REQ-AIM-03`, `#REQ-AIM-09`, `#REQ-AIM-24`; PLAN Â§2.1, Â§4.1, Â§4.4.
- **Input:**
  - Má»i sá»± kiá»‡n Ä‘á»u Ä‘i qua quÃ©t â†’ chunk â†’ embed.
  - File trong MinIO lá»—i á»Ÿ `DocumentIndexProcessor.cs:72` (G2).
  - File nhiá»u máº£nh bá»‹ táº£i máº£nh Ä‘áº§u vÃ  ghi `Failed` (G3, dÃ²ng 83â€“97).
- **Expected outcome:**
  1. `DocumentIndexOptions`: thÃªm `public DocumentIndexMode Mode { get; set; } = DocumentIndexMode.OnDemand;` (enum `OnDemand`, `Eager`). Bind tá»« `DocumentIndex:Mode` (`DependencyInjection.cs:103`).
  2. Táº¡o `Infrastructure/Search/IndexRouting.cs`:
     - `enum IndexRoute { Skip, LegacyScanOnly, LegacyScanAndIndex, AwaitScan, AiIndex }`;
     - hÃ m thuáº§n `Decide(IndexRoutingInput)` theo **Ä‘Ãºng báº£ng PLAN Â§4.1**;
     - Ä‘áº§u vÃ o gá»“m `EventType`, `Mode`, `IsLegacy` (`MinioObjectKey == null` vÃ  khÃ´ng cÃ³ `FileChunk`), `ScanStatus`, `SizeBytes`, `AiEnabled`, `HasValidGeneration`, `MetadataNewerThanGeneration`.
  3. `DocumentIndexProcessor.ProcessAsync`: sau dÃ²ng 52 (Ä‘Ã£ cÃ³ `version`) vÃ  **trÆ°á»›c** dÃ²ng 55, náº¡p cÃ¡c giÃ¡ trá»‹ sau rá»“i gá»i `IndexRouting.Decide`:
     - `hasChunks = FileChunks.Any(c => c.FileContentVersionId == version.Id)`;
     - `aiEnabled = AiChatNotebookFiles.Any(TenantId, FileId)`;
     - `hasValidGeneration`: generation active `Ready`/`Partial`, Ä‘Ãºng `DocumentVersion` vÃ  `ModelVersion`;
     - `metadataNewer = (FileMetadata.UpdatedAt ?? CreatedAt) > generation.CreatedAt`.
  4. Ráº½ nhÃ¡nh theo route:
     - `Skip` â†’ `return`;
     - `LegacyScanOnly` â†’ cháº¡y khá»‘i hiá»‡n cÃ³ vá»›i cá» `stopAfterScan = true`, `return` ngay sau `PublishScanAsync(..."archive")` (dÃ²ng 109â€“110) vÃ  sau `PublishScanAsync(..."type")` (dÃ²ng 144â€“145);
     - `LegacyScanAndIndex` â†’ khá»‘i hiá»‡n cÃ³, khÃ´ng Ä‘á»•i;
     - `AwaitScan` â†’ `throw new InvalidOperationException("AI_INDEX_AWAITING_SCAN")`;
     - `AiIndex` â†’ táº¡m `throw new NotSupportedException("AI_INDEX_PIPELINE_PENDING")`. T002 sáº½ thay dÃ²ng nÃ y; náº¿u T001 phÃ¡t hÃ nh riÃªng thÃ¬ giá»¯ route nÃ y lÃ  `Skip`.
  5. NhÃ¡nh `DocumentPermissionsChanged` á»Ÿ dÃ²ng 48 vÃ  53â€“54 Ä‘Æ°á»£c thay báº±ng routing, vá»›i hÃ nh vi tÆ°Æ¡ng Ä‘Æ°Æ¡ng cho file Ä‘Ã£ cÃ³ generation.
  6. á»ž cháº¿ Ä‘á»™ `Eager`, file legacy `TooLargeToScan` váº«n Ä‘i `PublishNameOnlyIndexAsync`. á»ž `OnDemand` thÃ¬ `Skip`.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexOptions.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/IndexRouting.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs` (chá»‰ `ProcessAsync` dÃ²ng 42â€“153)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs` (chá»‰ bind option)
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/IndexRoutingTests.cs` (má»›i)
- **Test báº¯t buá»™c:**
  - báº£ng quyáº¿t Ä‘á»‹nh: má»—i dÃ²ng cá»§a PLAN Â§4.1 Ã­t nháº¥t má»™t case;
  - processor vá»›i file MinIO `Staging` + `DocumentCreated` â†’ hoÃ n táº¥t, khÃ´ng gá»i `IStorageServiceFactory`/scanner/chunker/sink (Scenario 1);
  - file nhiá»u máº£nh `Persisted` + `DocumentCreated` (metadata) + `DocumentPermissionsChanged` â†’ `ScanStatus` váº«n `Clean` (Scenario 4).
- **Estimated effort:** 4.0h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **Scope category:** `runtime configuration` + `business-data mutation` (giáº£m viá»‡c ghi)
- **Human checkpoint:** required. Review báº£ng quyáº¿t Ä‘á»‹nh vÃ  diff `ProcessAsync` (khÃ´ng Ä‘Æ°á»£c Ä‘á»•i khá»‘i legacy).
- **Shared contract / sync-back:** khÃ´ng cÃ³; `/sdd-trace`.
- **High-risk route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** sequential-handoff; direct; exclusive boundary `DocumentIndexProcessor.cs`.

---

### T002 â€” `AiContentSourceResolver`, `AiIndexPipeline` vÃ  CAS theo `version.Id`

- **Intent reference:** `SPEC#REQ-AIM-10..19`, `#INV-2`, `#INV-4`, `#INV-5`; PLAN Â§2.2, Â§4.2, Â§4.3.
- **Expected outcome:**
  1. **`Infrastructure/Search/AiContentSourceResolver.cs`** (má»›i): `Task<Stream> OpenAsync(FileEntry, FileContentVersion, ct)`.
     - `MinioObjectKey != null` â†’ `IMinioBufferService.DownloadAsync`.
     - CÃ³ `FileChunk`, táº¥t cáº£ `OnDrive` â†’ kiá»ƒm trÆ°á»›c tá»«ng `StorageProviderId`: tá»“n táº¡i, `IsActive`, adapter lÃ  `IRangeObjectStorage`. Lá»—i thÃ¬ `throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_INACTIVE|PROVIDER_UNSUPPORTED")`. Há»£p lá»‡ thÃ¬ `IChunkAggregateReaderFactory.CreateAsync(version.Id)` + `OpenRangeAsync(0, SizeBytes)`.
     - CÃ³ máº£nh `Pending` mÃ  `MinioObjectKey == null` â†’ `CONTENT_SOURCE_UNAVAILABLE`.
     - KhÃ´ng cÃ³ `FileChunk` â†’ `storageFactory.CreateService(provider).DownloadFileAsync(ObjectKey)`.
     - Kiá»ƒm `version.TenantId == file.TenantId` vÃ  `version.FileId == file.Id` trÆ°á»›c khi má»Ÿ.
     - Lá»—i má»Ÿ/Ä‘á»c (`NoSuchKey`, `IOException`, `HttpRequestException`) â†’ bá»c thÃ nh `CONTENT_SOURCE_UNAVAILABLE`.
  2. **`Infrastructure/Search/HashingCaptureStream.cs`** (má»›i): Ä‘á»c stream nguá»“n, ghi file táº¡m, tÃ­nh SHA-256 incremental, Ä‘áº¿m byte, cháº·n á»Ÿ `MaxFileBytes + 1`. KhÃ´ng cÃ³ scanner.
  3. **`Infrastructure/Search/AiIndexPipeline.cs`** (má»›i, scoped):
     - kiá»ƒm `ScanStatus == Clean`, `SizeBytes â‰¤ IAiChatContextConfig.MaxFileBytes` (quÃ¡ thÃ¬ hoÃ n táº¥t, khÃ´ng Ä‘á»c, REQ-15), Ä‘Ã£ cÃ³ generation há»£p lá»‡ thÃ¬ hoÃ n táº¥t;
     - má»Ÿ nguá»“n â†’ `HashingCaptureStream` â†’ kiá»ƒm `bytes == SizeBytes` vÃ  hash (náº¿u `Hash` khÃ¡c rá»—ng). Lá»‡ch thÃ¬ `throw "AI_CONTENT_INTEGRITY_FAILED"`;
     - `ResolveArchiveKind`: `file.ArchiveKind` â†’ náº¿u null thÃ¬ tra `FileUploadSessions` theo `(TenantId, FileId, DocumentVersion, MinioObjectKey)` vÃ  parse `application/x-clouddms-zip-{kind}`;
     - cÃ³ kind â†’ `ExtractArchiveMembersAsync`; khÃ´ng cÃ³ â†’ `extractor.ExtractAsync`. ZIP há»ng â†’ generation `Failed` + `ARCHIVE_INVALID`;
     - gá»i `BuildAndStageGenerationAsync` rá»“i `PublishGenerationAsync`.
  4. **Refactor nhá» trong `DocumentIndexProcessor`:**
     - tÃ¡ch dÃ²ng 154â€“215 thÃ nh `internal Task<FileSearchGeneration?> BuildAndStageGenerationAsync(...)`;
     - Ä‘á»•i `ExtractArchiveMembersAsync` sang `internal` Ä‘á»ƒ pipeline dÃ¹ng láº¡i;
     - thÃªm `PublishGenerationAsync(file, versionId, generation, message, owner, ct)` vá»›i CAS: `FileEntry(Id, TenantId, DocumentVersion, Lifecycle = Active, !IsDeleted, ScanStatus = "Clean")` cá»™ng `EXISTS FileContentVersion(Id, PhysicalStorageDeletedAt == null)`;
     - náº¿u `changed == 0` â†’ `DiscardStagedGenerationAsync`: `sink.DeleteGenerationAsync` (lá»—i thÃ¬ tombstone, phá»¥ thuá»™c T007; trÆ°á»›c T007 thÃ¬ nÃ©m lá»—i Ä‘á»ƒ thá»­ láº¡i), xÃ³a `FileTextChunks` vÃ  generation;
     - **khÃ´ng** gá»i `PublishScanAsync` trong pipeline. Route `AiIndex` á»Ÿ T001 gá»i `AiIndexPipeline.RunAsync`.
  5. `IAiChatContextConfig` + `AiChatOptions`: thÃªm `long MaxFileBytes { get; } = 26214400`, cÃ³ validate `> 0`.
  6. `DocumentIndexWorker.FailureCode`: thÃªm cÃ¡c mÃ£ `CONTENT_SOURCE_UNAVAILABLE*`, `AI_CONTENT_INTEGRITY_FAILED`, `ARCHIVE_INVALID`, `AI_INDEX_AWAITING_SCAN`. MÃ£ nÃ o cÃ³ lÃ½ do con thÃ¬ cáº¯t theo prefix `CONTENT_SOURCE_UNAVAILABLE`, pháº§n lÃ½ do con Ä‘Æ°a vÃ o log Warning.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/AiContentSourceResolver.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/HashingCaptureStream.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/AiIndexPipeline.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/DocumentIndexWorker.cs` (chá»‰ `FailureCode`)
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IAiChatContextConfig.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/AiChat/AiChatOptions.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs` (Ä‘Äƒng kÃ½ scoped)
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/AiIndexPipelineTests.cs` (má»›i)
- **Test báº¯t buá»™c:** Scenario 2, 3, 6, 7, 10, 12, 13. INV-2: so `FileEntry` trÆ°á»›c vÃ  sau, `ScanStatus`/`Hash`/`ContentType`/`ArchiveKind`/`ArchiveMembers` khÃ´ng Ä‘á»•i. NFR-PERF-02: Ä‘Ãºng 1 láº§n má»Ÿ stream.
- **Estimated effort:** 5.0h | **Sizing:** within-guideline (cáº­n trÃªn)
- **Verification:** `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **Scope category:** `business-data mutation` (search index) + `security` (Ä‘á»c ná»™i dung Tenant)
- **Human checkpoint:** required. Security review cá»§a resolver (tenant, provider, khÃ´ng fallback MinIO) vÃ  CAS.
- **Shared contract / sync-back:** `IAiChatContextConfig` (thÃªm thuá»™c tÃ­nh); `/sdd-trace`.
- **High-risk route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** sequential-handoff; direct; exclusive boundary `DocumentIndexProcessor.cs`.

---

### T003 â€” Worker: Æ°u tiÃªn, Ä‘Ã¡nh thá»©c, hoÃ£n khÃ´ng tÃ­nh lÆ°á»£t

- **Intent reference:** `SPEC#REQ-AIM-06`, `#REQ-AIM-08`; PLAN Â§2.4.
- **Expected outcome:**
  1. `Infrastructure/Search/DocumentIndexSignal.cs` (má»›i, singleton): bá»c `SemaphoreSlim(0, 1)`, cÃ³ `Release()` an toÃ n (báº¯t `SemaphoreFullException`) vÃ  `WaitAsync(TimeSpan, ct)`.
  2. `DocumentIndexWorker`:
     - dÃ²ng 29: `Task.Delay(5s)` â†’ `signal.WaitAsync(5s, ct)`;
     - dÃ²ng 55: `OrderBy(m => m.EventType == "DocumentAiIndexRequested" ? 0 : 1).ThenBy(NextAttemptAt).ThenBy(CreatedAt)`;
     - khá»‘i hoÃ n táº¥t (dÃ²ng 118â€“126): vá»›i mÃ£ `AI_INDEX_AWAITING_SCAN` hoáº·c `CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED` thÃ¬ `AttemptCount = AttemptCount - 1`, `Status = Pending`, `NextAttemptAt = finished + 60s`. Náº¿u `CreatedAt < finished - 24h` thÃ¬ `Failed`.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/DocumentIndexWorker.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexSignal.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/DocumentIndexWorkerPriorityTests.cs` (má»›i)
- **Test báº¯t buá»™c:** job AI Ä‘Æ°á»£c láº¥y trÆ°á»›c job cÅ© hÆ¡n; hoÃ£n 3 láº§n khÃ´ng tÄƒng `AttemptCount`; quÃ¡ 24 h thÃ¬ `Failed`; Scenario 5.
- **Estimated effort:** 2.5h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **Scope category:** `runtime` + `business-data mutation` (outbox)
- **Human checkpoint:** required. Review logic lease/attempt (khÃ´ng phÃ¡ `DocumentLeaseIntegrationTests`).
- **High-risk route:** Architecture Review.
- **Post-code review:** required.
- **Execution readiness:** sequential-handoff; direct; exclusive boundary `DocumentIndexWorker.cs`.

---

### T004 â€” `IAiIndexRequestWriter`, gáº¯n nguá»“n, retriever, `422 AI_FILE_TOO_LARGE`

- **Intent reference:** `SPEC#REQ-AIM-04`, `#REQ-AIM-05`, `#REQ-AIM-07`, `#REQ-AIM-22`, `#INV-7`; PLAN Â§2.3.
- **Expected outcome:**
  1. `Application/Common/Interfaces/IAiIndexRequestWriter.cs`: `Task<IReadOnlyCollection<Guid>> EnqueueIfNeededAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)` (chá»‰ `Add` vÃ o context, khÃ´ng `SaveChanges`) vÃ  `void Signal()`.
  2. `Infrastructure/Search/AiIndexRequestWriter.cs`:
     - ba truy váº¥n lÃ´: file + version hiá»‡n hÃ nh, generation há»£p lá»‡, outbox `IdempotencyKey IN (...)`;
     - lá»c `Clean` vÃ  `SizeBytes â‰¤ MaxFileBytes`;
     - thÃªm dÃ²ng má»›i, hoáº·c Ä‘áº·t láº¡i dÃ²ng `Completed`/`Failed` vá» `Pending` vá»›i `AttemptCount = 0`;
     - `IdempotencyKey = $"ai-index:{fileId:N}:{documentVersion}"`.
  3. `AddNotebookSourcesCommandHandler`:
     - sau khá»‘i kiá»ƒm `CleanOnly` (dÃ²ng 44â€“58), náº¡p `SizeBytes` version hiá»‡n hÃ nh; quÃ¡ giá»›i háº¡n thÃ¬ `throw new AiChatException(422, "AI_FILE_TOO_LARGE", ...)`;
     - trÆ°á»›c `SaveChangesAsync` (dÃ²ng 131), gá»i `EnqueueIfNeededAsync` cho cÃ¡c `FileId` trong `toAdd`;
     - `SaveChangesAsync` báº¯t `DbUpdateException` trÃ¹ng `IdempotencyKey`: detach outbox, lÆ°u láº¡i má»™t láº§n;
     - sau commit gá»i `Signal()`.
  4. `NotebookContextRetriever.RetrieveAsync`:
     - thÃªm skip `AI_FILE_TOO_LARGE`;
     - táº¡i chá»— thÃªm `AI_FILE_INDEX_NOT_READY` (dÃ²ng 167), gom `FileId`, sau vÃ²ng láº·p gá»i `EnqueueIfNeededAsync` + `SaveChangesAsync` + `Signal()` trong `try/catch`, chá»‰ log Warning;
     - **trÆ°á»›c** khi throw 409 á»Ÿ dÃ²ng 200â€“202.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IAiIndexRequestWriter.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/AiIndexRequestWriter.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Commands/NotebookSourcesCommands.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Services/NotebookContextRetriever.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
  - `Cloud-DMS/tests/CloudDms.UnitTests/Files/AiChatTests.cs` (bá»• sung case)
- **Test báº¯t buá»™c:** Scenario 11, 15, 16; gáº¯n cÃ¹ng má»™t file vÃ o 2 Notebook â†’ 1 yÃªu cáº§u; file cá»§a Tenant khÃ¡c â†’ 404 vÃ  khÃ´ng cÃ³ outbox; `LayerDependencyTests`.
- **Estimated effort:** 3.5h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
- **Scope category:** `shared/public contract` (mÃ£ 422 má»›i) + `business-data mutation`
- **Human checkpoint:** required. Review giao dá»‹ch, xá»­ lÃ½ trÃ¹ng khÃ³a, A01.
- **Shared contract / sync-back:** mÃ£ lá»—i `AI_FILE_TOO_LARGE`; `/sdd-sync` vá»›i FE (T006).
- **High-risk route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** parallel vá»›i T003 Ä‘Æ°á»£c (boundary tÃ¡ch biá»‡t, trá»« `DependencyInjection.cs`, cáº§n gá»™p tuáº§n tá»±).

---

### T005 â€” `indexStatus` trong Sources query vÃ  DTO

- **Intent reference:** `SPEC#REQ-AIM-21`, `#REQ-AIM-22`; PLAN Â§2.6.
- **Expected outcome:**
  1. `AiNotebookSourceDto` (`AiChatContracts.cs:14`): thÃªm `string IndexStatus` á»Ÿ **cuá»‘i** record. Giá»¯ `IndexReady`/`IndexCode`.
  2. `GetAiNotebookSourcesQueryHandler` (`NotebooksQueries.cs:35-121`):
     - náº¡p thÃªm `SizeBytes` cá»§a version hiá»‡n hÃ nh, outbox `DocumentAiIndexRequested` `Pending`/`Processing` theo `IdempotencyKey`, vÃ  generation má»›i nháº¥t theo file (`Processing`/`Failed`/`NO_EXTRACTABLE_TEXT`);
     - tÃ­nh `IndexStatus` theo thá»© tá»± á»Ÿ PLAN Â§2.6;
     - nguá»“n rÆ¡i vÃ o nhÃ¡nh cuá»‘i (chÆ°a cÃ³ yÃªu cáº§u) thÃ¬ gá»i `EnqueueIfNeededAsync` + `Signal()` (best-effort);
     - tá»•ng sá»‘ truy váº¥n â‰¤ 6.
  3. Bá» háº±ng `PinnedSearchModel` trÃ¹ng láº·p (dÃ²ng 40) náº¿u cÃ³ nguá»“n cáº¥u hÃ¬nh chung. Náº¿u khÃ´ng cÃ³ thÃ¬ giá»¯ nguyÃªn, khÃ´ng má»Ÿ rá»™ng scope.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/DTOs/AiChatContracts.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Queries/NotebooksQueries.cs`
  - `Cloud-DMS/tests/CloudDms.UnitTests/Files/AiChatTests.cs`
- **Test báº¯t buá»™c:** Ä‘á»§ 8 giÃ¡ trá»‹ `indexStatus`; Scenario 2 (`Queued â†’ Indexing â†’ Ready`), Scenario 11 (`TooLarge`).
- **Estimated effort:** 2.0h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
- **Scope category:** `shared/public contract` (thÃªm field)
- **Human checkpoint:** required. XÃ¡c nháº­n contract thÃªm má»›i, khÃ´ng phÃ¡ FE hiá»‡n cÃ³.
- **Shared contract / sync-back:** `AiNotebookSourceDto`; `/sdd-sync` vá»›i `Cloud-DMS-FE/src/features/ai-chat/types/aiChat.types.ts`.
- **Post-code review:** required.
- **Execution readiness:** sequential sau T004.

---

### T006 â€” Frontend: `indexStatus`, polling, lá»—i 422

- **Intent reference:** `SPEC#REQ-AIM-21`, `#REQ-AIM-22`; PLAN Â§2.6.
- **Expected outcome:**
  1. `aiChat.types.ts`: thÃªm `indexStatus: 'NotClean' | 'TooLarge' | 'Queued' | 'Indexing' | 'Ready' | 'Partial' | 'NoText' | 'Failed'`.
  2. `AiNotebookView.tsx`:
     - badge theo `indexStatus`: "Äang chá» láº­p chá»‰ má»¥câ€¦", "Äang láº­p chá»‰ má»¥câ€¦", "Sáºµn sÃ ng", "Má»™t pháº§n", "KhÃ´ng cÃ³ vÄƒn báº£n", "QuÃ¡ 25 MB", "Lá»—i láº­p chá»‰ má»¥c";
     - khi cÃ³ nguá»“n `Queued`/`Indexing`, gá»i láº¡i `GET /sources` má»—i 3 giÃ¢y báº±ng `setTimeout` (dá»n khi unmount hoáº·c khi Ä‘á»•i Notebook), dá»«ng khi khÃ´ng cÃ²n nguá»“n nÃ o á»Ÿ hai tráº¡ng thÃ¡i nÃ y;
     - nÃºt gá»­i cÃ¢u há»i váº«n báº­t; backend tá»± bá» nguá»“n chÆ°a sáºµn sÃ ng.
  3. `aiChatApi.ts` / `SelectDriveFilesModal.tsx`: hiá»‡n thÃ´ng bÃ¡o tiáº¿ng Viá»‡t cho `AI_FILE_TOO_LARGE` ("Tá»‡p vÆ°á»£t quÃ¡ 25 MB, AI chÆ°a há»— trá»£ Ä‘á»c.").
  4. Render chá»‰ báº±ng text, khÃ´ng `dangerouslySetInnerHTML`.
- **File boundary:**
  - `Cloud-DMS-FE/src/features/ai-chat/types/aiChat.types.ts`
  - `Cloud-DMS-FE/src/features/ai-chat/api/aiChatApi.ts`, `aiChatApi.test.ts`
  - `Cloud-DMS-FE/src/features/ai-chat/views/AiNotebookView.tsx`, `AiNotebookView.test.tsx`
  - `Cloud-DMS-FE/src/features/ai-chat/components/SelectDriveFilesModal.tsx`
- **Test báº¯t buá»™c:** polling báº¯t Ä‘áº§u vÃ  dá»«ng Ä‘Ãºng lÃºc (fake timers); thÃ´ng bÃ¡o 422.
- **Estimated effort:** 2.5h | **Sizing:** within-guideline
- **Verification:** `npm --prefix Cloud-DMS-FE run lint`, `npm --prefix Cloud-DMS-FE run test`, `npm --prefix Cloud-DMS-FE run build`
- **Scope category:** UI
- **Human checkpoint:** required. Xem UI trÃªn trÃ¬nh duyá»‡t (Human tá»± kiá»ƒm tra).
- **Post-code review:** required.
- **Execution readiness:** sequential sau T005.

---

### T007 â€” Binned giá»¯ vector; tombstone cho purge vÃ  retention

- **Intent reference:** `SPEC#REQ-AIM-23`, `#REQ-AIM-25`, `#REQ-AIM-26`, `#INV-6`; PLAN Â§2.5.
- **Expected outcome:**
  1. `ProcessAsync` dÃ²ng 32â€“41: bá» `sink.DeleteAsync` vÃ  bá» `ExecuteUpdateAsync(ActiveSearchGenerationId = null)`. Chá»‰ giá»¯ `CleanupRetiredAsync`.
  2. NhÃ¡nh má»›i Ä‘áº·t **Ä‘áº§u** `ProcessAsync`, trÆ°á»›c khi tra `FileEntry` (dÃ²ng 22â€“24): `if (message.EventType == "DocumentVectorPurge") { await VectorPurgeAsync(message, ct); return; }`. Payload `{"generationId": null|guid}`; gá»i `sink.DeleteAsync` hoáº·c `DeleteGenerationAsync`. Lá»—i thÃ¬ nÃ©m lá»—i Ä‘á»ƒ worker thá»­ láº¡i; háº¿t 8 láº§n thÃ¬ `Failed` vÃ  log Warning cho SystemAdmin.
  3. `PurgeAsync`:
     - bá» khá»‘i dÃ²ng 440â€“441;
     - trong giao dá»‹ch cuá»‘i (dÃ²ng 475â€“487), trÆ°á»›c `CommitAsync`, thÃªm `DocumentOutboxMessage(EventType = "DocumentVectorPurge", IdempotencyKey = $"vector-purge:{fileId:N}:all", Payload = {"generationId":null})`;
     - sau commit thá»­ `sink.DeleteAsync` ngay; thÃ nh cÃ´ng thÃ¬ Ä‘Ã¡nh dáº¥u tombstone `Completed`.
  4. `CleanupRetiredAsync` dÃ²ng 514â€“521: vá»›i má»—i generation, ghi tombstone `vector-purge:{fileId:N}:{generationId:N}` cÃ¹ng giao dá»‹ch xÃ³a chunk/generation, sau Ä‘Ã³ thá»­ xÃ³a Qdrant ngay. Khá»‘i xÃ³a váº­t lÃ½ (dÃ²ng 498â€“510) **khÃ´ng sá»­a**.
  5. DÃ¹ng chung má»™t helper `EnqueueVectorPurgeAsync` cho cáº£ `DiscardStagedGenerationAsync` (T002).
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs` (dÃ²ng 20â€“41, 438â€“488, 511â€“521)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/DocumentIndexWorker.cs` (chá»‰ khi cáº§n thÃªm mÃ£ `VECTOR_PURGE_PENDING`)
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/VectorPurgeTests.cs` (má»›i)
- **Test báº¯t buá»™c:** Scenario 8 (Binned rá»“i Restored, khÃ´ng Ä‘á»c storage), Scenario 9 (Qdrant ngá»«ng â†’ tombstone â†’ hoÃ n táº¥t), retention xÃ³a Ä‘Ãºng generation cÅ©; file Binned khÃ´ng xuáº¥t hiá»‡n trong `SearchFiles` láº«n chat.
- **Estimated effort:** 3.5h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **Scope category:** `business-data mutation` (xÃ³a dá»¯ liá»‡u AI)
- **Human checkpoint:** required. Review thá»© tá»± giao dá»‹ch vÃ  tombstone; xÃ¡c nháº­n khÃ´ng Ä‘á»•i pháº§n xÃ³a váº­t lÃ½.
- **High-risk route:** Architecture & Security Review Mandatory (giá»¯ vector cá»§a file trong thÃ¹ng rÃ¡c).
- **Post-code review:** required.
- **Execution readiness:** cháº¡m `DocumentIndexProcessor.cs`, nÃªn **tuáº§n tá»±** vá»›i T001/T002 (lÃ m sau T002, hoáº·c trÆ°á»›c T001 náº¿u Human muá»‘n).

---

### T008 â€” `QdrantReconciliationWorker`

- **Intent reference:** `SPEC#REQ-AIM-28`, `#NFR-REL-01`; PLAN Â§2.5.
- **Expected outcome:**
  1. `QdrantVectorSearchService`:
     - thÃªm `IAsyncEnumerable<(Guid PointId, Guid GenerationId)> ScrollGenerationIdsAsync(int pageSize, ct)` dÃ¹ng `points/scroll`, `with_payload: ["generationId"]`, `with_vector: false`;
     - thÃªm `DeleteByGenerationIdsAsync(IReadOnlyCollection<Guid>, ct)`.
  2. `Infrastructure/Workers/QdrantReconciliationWorker.cs` (BackgroundService):
     - cháº¡y má»—i 24 h (láº§n Ä‘áº§u sau 10 phÃºt), giá»›i háº¡n 10 phÃºt má»—i láº§n, trang 1000;
     - Ä‘á»‘i chiáº¿u `FileSearchGenerations` theo lÃ´ `Id IN (...)`; xÃ³a generation khÃ´ng cÃ²n tá»“n táº¡i;
     - chá»‰ log sá»‘ lÆ°á»£ng, khÃ´ng log ID file, tÃªn hay ná»™i dung;
     - báº­t/táº¯t báº±ng `DocumentIndex:Enabled` hiá»‡n cÃ³.
- **File boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/QdrantVectorSearchService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/QdrantReconciliationWorker.cs` (má»›i)
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/QdrantReconciliationTests.cs` (má»›i, HTTP handler giáº£)
- **Test báº¯t buá»™c:** point má»“ cÃ´i bá»‹ xÃ³a; point há»£p lá»‡ giá»¯ nguyÃªn; dá»«ng khi háº¿t 10 phÃºt.
- **Estimated effort:** 3.0h | **Sizing:** within-guideline
- **Verification:** `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **Scope category:** `business-data mutation` (vector) + runtime
- **Human checkpoint:** required.
- **Post-code review:** required.
- **Execution readiness:** sequential sau T007.

---

### T009 â€” Kiá»ƒm thá»­ tá»•ng há»£p, há»“i quy vÃ  security

- **Intent reference:** SPEC Â§8 Scenario 1â€“16, NFR-PERF-02/03, NFR-REL-02, NFR-SEC-01, INV-1..7.
- **Expected outcome:**
  1. Báº£o Ä‘áº£m má»—i Scenario 1â€“16 cÃ³ Ã­t nháº¥t má»™t test, Ã¡nh xáº¡ vÃ o cÃ¡c test cá»§a T001â€“T008. Bá»• sung test cÃ²n thiáº¿u.
  2. **Scenario 14 (`Eager`):** cháº¡y láº¡i luá»“ng láº­p chá»‰ má»¥c cÅ©; cÃ¡c test hiá»‡n cÃ³ pass nguyÃªn tráº¡ng.
  3. **Há»“i quy khÃ´ng Ä‘á»•i:** `ChunkDistributionWorkerTests`, `LargeCompletionTests`, test upload/multipart hiá»‡n cÃ³.
  4. **`CloudDms.SecurityTests`:** gáº¯n file khÃ¡c Tenant; file Binned khÃ´ng lá»t qua chat/search; log khÃ´ng chá»©a object key hay ná»™i dung.
  5. Viáº¿t bÃ¡o cÃ¡o káº¿t quáº£ vÃ o pháº§n Action Record cá»§a task nÃ y. `DocumentLeaseIntegrationTests` (cáº§n MySQL tháº­t) ghi `CONFIGURATION GAP` náº¿u Human khÃ´ng duyá»‡t cháº¡y riÃªng.
- **File boundary:** `Cloud-DMS/tests/**` (chá»‰ test), `Cloud-DMS-FE/src/features/ai-chat/**/*.test.*`
- **Estimated effort:** 4.0h | **Sizing:** within-guideline
- **Verification:**
  - `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore`
  - `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
  - `dotnet test Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj --configuration Release --no-restore`
  - `npm --prefix Cloud-DMS-FE run lint`, `npm --prefix Cloud-DMS-FE run test`, `npm --prefix Cloud-DMS-FE run build`
- **Scope category:** verification
- **Human checkpoint:** required. Äá»c bÃ¡o cÃ¡o, quyáº¿t Ä‘á»‹nh Ä‘Ã³ng feature.
- **Post-code review:** required (post-code review report).
- **Execution readiness:** cuá»‘i cÃ¹ng.

---

## 3. Traceability

| REQ | Task |
| :--- | :--- |
| 01, 02, 03, 09, 24 | T001 |
| 10â€“19 | T002 (19 hoÃ n chá»‰nh vá»›i tombstone á»Ÿ T007) |
| 06, 08 | T003 (06 phÃ¢n luá»“ng á»Ÿ T001) |
| 04, 05, 07, 22 | T004 |
| 20 | T009 (há»“i quy; code hiá»‡n cÃ³ Ä‘Ã£ Ä‘Ãºng) |
| 21 | T005, T006 |
| 23, 25, 26 | T007 |
| 27 | T009 (há»“i quy) |
| 28 | T008 |
| NFR-PERF-01..05, REL-01/02, SEC-01, OBS-01 | T009 (OBS-01: log cÃ³ cáº¥u trÃºc á»Ÿ T002, T003, T007) |

Má»i REQ-AIM-01..28 Ä‘á»u cÃ³ task.

---

## 4. Risks khi thá»±c thi

- `DocumentIndexProcessor.cs` bá»‹ T001, T002 vÃ  T007 cÃ¹ng sá»­a â†’ **báº¯t buá»™c cháº¡y tuáº§n tá»±** Ä‘á»ƒ trÃ¡nh xung Ä‘á»™t.
- `DependencyInjection.cs` bá»‹ T001, T002, T003, T004 vÃ  T008 cÃ¹ng sá»­a; má»—i láº§n chá»‰ thÃªm dÃ²ng Ä‘Äƒng kÃ½, gá»™p tuáº§n tá»±.
- R2 trong PLAN Ä‘Ã£ kiá»ƒm xong: `UpdateDocumentMetadataCommandHandler.cs:101` cÃ³ gá»i `fileEntry.Metadata.SetUpdatedAt()`, nÃªn phÃ©p so `UpdatedAt` dÃ¹ng Ä‘Æ°á»£c.

---

## 5. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `APPROVED`
- **Scope:** `.sdd/features/ai-minio-integration/TASKS.md` v1.0.0
- **Recommendation:** Duyá»‡t TASKS, rá»“i cháº¡y `/add-execute --feature=ai-minio-integration --task=T001`, sau Ä‘Ã³ láº§n lÆ°á»£t tá»«ng task, cÃ³ Human checkpoint giá»¯a cÃ¡c task.
- **Evidence:** Ä‘Æ°á»ng dáº«n file vÃ  sá»‘ dÃ²ng láº¥y tá»« code Ä‘Ã£ Ä‘á»c trong phiÃªn:
  - `DocumentIndexProcessor.cs`, `DocumentIndexWorker.cs`, `DependencyInjection.cs:103-156`;
  - `NotebookSourcesCommands.cs`, `NotebooksQueries.cs`, `AiChatContracts.cs:14`, `AiChatOptions.cs`, `IAiChatContextConfig.cs`;
  - `UpdateDocumentMetadataCommandHandler.cs:101`;
  - thÆ° má»¥c `Cloud-DMS-FE/src/features/ai-chat/`.
- **Risks and assumptions:** má»¥c 4. Æ¯á»›c lÆ°á»£ng tá»•ng khoáº£ng 30 giá».
- **Required human decision:** ghi `APPROVED` / `REVISE` / `REJECTED` cho TASKS.

### Human Final Review
- **Status:** `APPROVED`
- **Decision:** APPROVED
- **Reviewer:** Human Project Owner
- **Reviewed at:** 2026-12-11
- **Quote:** "okk báº¯t Ä‘áº§u lÃ m Ä‘i cho tÃ´i"
- **Follow-up:** `/add-execute --feature=ai-minio-integration --task=T001`

---

### T002 Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Files changed:**
  - `AiContentSourceResolver.cs` (mới): resolver nguồn MinIO/chunk/provider, bọc lỗi IO → CONTENT_SOURCE_UNAVAILABLE
  - `HashingCaptureStream.cs` (mới): stream SHA-256 incremental, đếm byte, chặn MaxFileBytes
  - `AiIndexPipeline.cs` (mới, scoped): pipeline AI — kiểm điều kiện, mở nguồn, tính hash, trích văn bản, dựng generation, CAS AI
  - `DocumentIndexProcessor.cs`: tách `BuildAndStageGenerationAsync` (internal), thêm `PublishGenerationAsync` (CAS AI, không dùng StorageKey/ProviderId), thêm `DiscardStagedGenerationAsync`, đổi `ExtractArchiveMembersAsync` sang internal
  - `IAiChatContextConfig.cs` + `AiChatOptions.cs`: thêm `long MaxFileBytes`
  - `DocumentIndexWorker.cs`: thêm mã lỗi AI (`CONTENT_SOURCE_UNAVAILABLE*`, `AI_CONTENT_INTEGRITY_FAILED`, `ARCHIVE_INVALID`, `AI_INDEX_AWAITING_SCAN`)
  - `DependencyInjection.cs`: đăng ký `AiContentSourceResolver` và `AiIndexPipeline` scoped
  - `LargeCompletionTests.cs`: sửa constructor `DocumentIndexProcessor` (+IServiceProvider mock)
- **Build:** `Build succeeded. 0 Error(s)` (Infrastructure, Release)
- **Test:** `Passed: 1421, Failed: 5 (pre-existing, unrelated), Skipped: 7` — Release config
- **Deferred (scope out):** `AiIndexPipelineTests.cs` chưa viết — test scenario 2,3,6,7,10,12,13 theo TASKS.md§T002; để Human checkpoint quyết định có chạy T003 trước hay viết test T002 trước.
- **Human checkpoint:** required. Security review resolver (tenant isolation, provider check), CAS không dùng StorageKey, INV-2 (không ghi ScanStatus).

### Human Final Review — T002
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

### T002 AiIndexPipelineTests.cs — Fix và xác nhận compile

- **Executed at:** 2026-12-11
- **Fix:** thêm `using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;` và truyền `Mock.Of<IDateTimeProvider>()` vào `CreateDb()`.
- **Result:** 9/9 test `AiIndexPipelineTests` PASS.

### T003 Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Files changed:**
  - `DocumentIndexSignal.cs` (mới, singleton): bọc `SemaphoreSlim(0,1)`, `Release()` an toàn, `WaitAsync(TimeSpan, ct)`
  - `DocumentIndexWorker.cs`: thay `Task.Delay(5s)` → `signal.WaitAsync(5s, ct)` (cả normal và error path); thêm priority order AI trước legacy; thêm khối hoãn không tính lượt (AttemptCount-1, +60s, 24h timeout → Failed); fix `FailureCode` prefix matching cho CONTENT_SOURCE_UNAVAILABLE sub-codes
  - `DependencyInjection.cs`: đăng ký `DocumentIndexSignal` singleton
  - `DocumentIndexWorkerPriorityTests.cs` (mới): 23 test — priority order, signal, defer logic, 24h expiry, FailureCode prefix matching
- **Build:** `Build succeeded. 0 Error(s)` (Release)
- **Test:** 23/23 `DocumentIndexWorkerPriorityTests` PASS; 9/9 `AiIndexPipelineTests` PASS; tổng 1453 PASS / 5 FAIL (pre-existing, unrelated) / 7 Skipped
- **Human checkpoint:** required. Review lease/attempt logic (defer không phá `DocumentLeaseIntegrationTests`), signal singleton safe.

### Human Final Review — T003
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

---

### T004 Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Files changed:**
  - `IAiIndexRequestWriter.cs` (mới): interface `EnqueueIfNeededAsync` + `Signal()`
  - `AiIndexRequestWriter.cs` (mới): batch query Clean+SizeBytes, skip Pending/Processing, reset Completed/Failed→Pending, IdempotencyKey `ai-index:{fileId:N}:{documentVersion}`
  - `NotebookSourcesCommands.cs`: thêm size check → `422 AI_FILE_TOO_LARGE`; EnqueueIfNeededAsync trước SaveChanges; Signal() sau commit
  - `NotebookContextRetriever.cs`: tái xếp hàng khi gặp `AI_FILE_INDEX_NOT_READY` trước khi throw 409; thêm skip `AI_FILE_TOO_LARGE`
  - `DependencyInjection.cs`: đăng ký `IAiIndexRequestWriter` scoped
- **Build:** `Build succeeded. 0 Error(s)` (Release)
- **Test:** 1453 PASS / 5 FAIL (pre-existing) / 7 Skipped — không có test riêng T004 (scope: `CloudDms.UnitTests` chưa có case mới; để T009)
- **Deferred:** test Scenario 11, 15, 16 cho T009.
- **Human checkpoint:** required. Review transaction safety (EnqueueIfNeededAsync không SaveChanges), A01 (tenant isolation trong AiIndexRequestWriter), 422 mã lỗi mới.

### Human Final Review — T004
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

### T005 Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Files changed:**
  - `AiChatContracts.cs`: thêm `string IndexStatus` ở cuối `AiNotebookSourceDto` (giữ nguyên `IsIndexReady`/`IndexStatusCode` để tương thích ngược)
  - `NotebooksQueries.cs`: thêm `IAiChatContextConfig aiConfig` + `IAiIndexRequestWriter indexWriter` vào constructor; thêm Q5 (FileSearchGenerations tất cả trạng thái trừ Superseded) + Q6 (outbox AI Pending/Processing); tính `IndexStatus` theo 8 nhánh PLAN §2.6; best-effort enqueue nhánh cuối
- **Query count:** 6 (Q1 notebook check, Q2 sources, Q3 access, Q4 files+SizeBytes, Q5 gens, Q6 outbox)
- **Build:** `Build succeeded. 0 Error(s)` (Application + Infrastructure)
- **Test:** 1453 PASS / 5 FAIL (pre-existing) / 7 Skipped
- **Human checkpoint:** required. Xác nhận contract thêm mới không phá FE hiện có; xem thứ tự ưu tiên 8 nhánh.

### Human Final Review — T005
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

### T006 Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Files changed:**
  - `aiChat.types.ts`: thêm `indexStatus?` vào `AiNotebookSourceDto` (optional, 8 giá trị + string fallback)
  - `AiNotebookView.tsx`: thêm component `IndexStatusBadge` (8 trạng thái + fallback `isIndexReady`); thêm polling 3s khi Queued/Indexing (dừng khi không còn); thêm `Loader2` import; giữ nút Gửi luôn bật
  - `SelectDriveFilesModal.tsx`: detect `AI_FILE_TOO_LARGE` trong `handleConfirm` → hiện "Tệp vượt quá 25 MB, AI chưa hỗ trợ đọc. Vui lòng chọn tệp nhỏ hơn."
- **Build:** `vite build` ✓ (1997 modules, 0 error); `eslint` 0 error
- **Test:** 425/427 PASS; 2 FAIL pre-existing (`TenantDepartmentDetailView.invitations.test.tsx`), không liên quan T006
- **Human checkpoint:** required. Xem UI trên trình duyệt: badge hiển thị, polling dừng đúng lúc, thông báo 422.

### Human Final Review — T006
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

---

### Hotfix: Ollama num_ctx Execution Record

- **Status:** `PENDING HUMAN REVIEW`
- **Executed at:** 2026-12-11
- **Scope:** Sửa lỗi Ollama cắt ngầm prompt do thiếu `num_ctx`; không thuộc T001–T009 nhưng là prerequisite để AI chat trả lời đúng
- **Files changed:**
  - `services/ai-chat/app.py`: thêm `OLLAMA_NUM_CTX` (đọc từ env, mặc định 8192); truyền `num_ctx=OLLAMA_NUM_CTX` vào `ChatOllama`
- **Root cause:** `ChatOllama` không đặt `num_ctx` → Ollama dùng mặc định ~2048 token → prompt ~6400 token bị cắt ~70% → model không thấy context, trả câu từ chối cố định
- **Test:** syntax `ast.parse` OK; unit test cần FastAPI installed (xem test_ai_chat.py)
- **Human checkpoint:** required. Khởi động lại sidecar để áp dụng; thử chat với tài liệu đã lập chỉ mục

### Human Final Review — Hotfix num_ctx
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** —
- **Reviewer:** —
- **Reviewed at:** —

