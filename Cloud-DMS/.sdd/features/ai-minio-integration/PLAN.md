# SDD Phase 2: Architecture Planning — AI đọc file từ MinIO/Storage Provider, lập chỉ mục theo yêu cầu (`ai-minio-integration`)

- **Feature Slug:** `ai-minio-integration`
- **Module:** `Core Document Management / AI Notebook Retrieval & Q&A Subsystem`
- **Version:** `1.0.0`
- **Status:** `APPROVED`
- **Spec Reference:** `.sdd/features/ai-minio-integration/SPEC.md` v2.1.0 (`APPROVED`, 2026-12-11)
- **Methodology Profile:** `FORMAL` | **Risk Posture:** `HIGH` | **Review Route:** `Architecture & Security Review Mandatory`

---

## 1. Architecture Profile Reference & Bindings

Tham chiếu `.sdd/architecture-profile.md`. Plan này giữ nguyên toàn bộ binding đã có: .NET 8, Clean Architecture, CQRS/MediatR, EF Core + Pomelo MySQL, Qdrant, `embedding` e5-small, `ai-chat` + Ollama `qwen2.5:3b`. Plan **không thêm package, service, route Kong hay bảng mới**.

### 1.1 Profile delta cần Human duyệt (`PENDING HUMAN REVIEW`)

Profile mục `ai-chat-integration` đang ghi:

> Extraction & Chunking Policy: **Strict Index-First (No On-Demand Fallback).** ... occur strictly inside `Cloud-DMS`'s existing `DocumentIndexWorker` pipeline before AI querying is permitted.

D8 đổi **thời điểm** lập chỉ mục nhưng giữ **nơi** lập chỉ mục. Đề xuất sửa dòng này thành:

> Extraction & Chunking Policy: **Index-on-Attach (`ai-minio-integration` D8).** Việc đọc file (MinIO hoặc ghép mảnh từ provider), trích văn bản, `/chunk` và `/embed` vẫn chỉ chạy trong `DocumentIndexWorker`, và chỉ khi file được gắn vào Notebook (`DocumentAiIndexRequested`) hoặc khi `DocumentIndex:Mode = Eager`. Câu hỏi AI vẫn chỉ đọc chunk đã lập chỉ mục; không có đường đọc file "nóng" lúc chat.

Cấu hình mới cần ghi vào profile:
- `DocumentIndex__Mode` (`OnDemand` | `Eager`, mặc định `OnDemand`);
- `AiChat__MaxFileBytes` (mặc định `26214400`).

> **Gate:** Delta 1.1 đã `APPROVED` (2026-12-11, PQ1). Không được thực thi task nào cho tới khi PLAN này và TASKS được ghi `APPROVED`.

### 1.2 Bất biến kiến trúc giữ nguyên

- `ai-chat` không truy cập MinIO, Drive hay MySQL. Credential provider chỉ nằm trong .NET (`StorageServiceFactory`).
- SQL quyết định quyền (`CheckManyCleanOnlyAsync`, `ReadScopeAsync`); Qdrant chỉ gợi ý.
- **Không sửa** các file sau: `MultipartUploadService.cs`, `UploadFileCommandHandler.cs`, `ChunkDistributionWorker.cs`, `ChunkAggregateReader.cs`, `MinioBufferService.cs`.

---

## 2. Architectural Approach

### 2.1 Tách processor thành "luồng hiện có" và "luồng AI"

`DocumentIndexProcessor.ProcessAsync` hiện là một khối: mọi sự kiện đều đi qua quét → trích → chunk → embed → công bố. Plan tách ra ba nhánh, chọn **trước khi** chạm vào storage:

```text
ProcessAsync(message)
 ├─ Purging/Purged            → PurgeAsync (giữ) + xóa vector có tombstone       [REQ-25]
 ├─ Binned / IsDeleted        → [ĐỔI] chỉ CleanupRetiredAsync, KHÔNG xóa vector   [REQ-23]
 ├─ DocumentVectorPurge       → [MỚI] VectorPurgeHandler                           [REQ-25]
 ├─ DocumentRetention         → CleanupRetiredAsync (giữ; thêm tombstone)          [REQ-26]
 └─ còn lại: route = IndexRouting.Decide(message, file, version, aiEnabled, mode)
      ├─ Skip                 → return (hoàn tất job, không đọc gì)                [REQ-02, 09, 24]
      ├─ LegacyScanOnly       → luồng quét hiện có, dừng trước chunk/embed         [REQ-03]
      ├─ LegacyScanAndIndex   → luồng hiện có nguyên vẹn (Mode=Eager, hoặc AI-enabled + file legacy Pending)
      ├─ AwaitScan            → throw AI_INDEX_AWAITING_SCAN                       [REQ-06]
      └─ AiIndex              → AiIndexPipeline (mới)                              [REQ-10..19]
```

`IndexRouting.Decide` là **hàm thuần** (không I/O), nên test được bằng bảng quyết định (mục 4.1). Mọi nhánh `Skip` đều trả về **trước** dòng `StorageProviders.SingleAsync` (G2) và trước lần tải mảnh đầu (G3).

### 2.2 `AiIndexPipeline`: đường đọc AI mới, chỉ đọc, không ghi trạng thái file

Đây là một class mới trong `Infrastructure/Search/`. Nó dùng lại các thành phần sẵn có: `ExtractArchiveMembersAsync`, `IFileTextExtractor`, `ITextChunker`, `IDocumentIndexSink`, cùng phần dựng section metadata. Các bước:

1. **Kiểm tra trước khi đọc:**
   - version hiện hành phải `Clean`;
   - `SizeBytes ≤ AiChat:MaxFileBytes`;
   - `TenantId`/`FileId` khớp;
   - đã có generation hợp lệ thì hoàn tất luôn (idempotent).
2. **`AiContentSourceResolver`** (mới) trả về `Stream` theo REQ-AIM-10:
   - `MinioObjectKey != null` → `IMinioBufferService.DownloadAsync`;
   - có `FileChunk`, tất cả `OnDrive` → kiểm tra trước mọi provider của mảnh (tồn tại, `IsActive`, adapter là `IRangeObjectStorage`), rồi `IChunkAggregateReaderFactory.CreateAsync(version.Id)` + `OpenRangeAsync(0, SizeBytes)`;
   - có mảnh `Pending` nhưng `MinioObjectKey == null` → trạng thái bất thường, trả `CONTENT_SOURCE_UNAVAILABLE`;
   - không có `FileChunk` → `storageFactory.CreateService(provider).DownloadFileAsync(ObjectKey)`.
3. **`HashingCaptureStream`** (mới, nhỏ): bọc stream nguồn, ghi vào file tạm `DeleteOnClose`, tính SHA-256 và đếm byte. **Không** gọi ClamAV. Có thể tách lớp này từ `ScanCaptureStream` nếu lớp đó cho phép bỏ phần scanner; nếu không thì viết lớp riêng, khoảng 60 dòng.
4. **Kiểm toàn vẹn:** `bytes == SizeBytes`, và `hash == version.Hash` khi `Hash` khác rỗng. Lệch thì throw `AI_CONTENT_INTEGRITY_FAILED` (worker thử lại tối đa 8 lần).
5. **Xác định loại gói** (REQ-AIM-14):
   - `file.ArchiveKind`;
   - nếu null thì tra `FileUploadSessions` theo `(TenantId, FileId, DocumentVersion, MinioObjectKey)`, rồi parse `ContentType` theo `application/x-clouddms-zip-{kind}`.

   Có loại gói → `ExtractArchiveMembersAsync`; không có → `extractor.ExtractAsync`.
6. **Trích → chunk → `StageAsync`:** dùng lại nguyên code hiện có (dòng 154–215), chuyển thành phương thức `BuildAndStageGenerationAsync` dùng chung với luồng legacy.
7. **Công bố bằng CAS mới** (`PublishGenerationAsync`, REQ-AIM-17). Điều kiện:
   - `FileEntry`: `Id`, `TenantId`, `DocumentVersion`, `Lifecycle = Active`, `!IsDeleted`, `ScanStatus = "Clean"`;
   - `EXISTS FileContentVersion`: `Id = version.Id`, `PhysicalStorageDeletedAt IS NULL`.

   Không so `StorageKey`/`StorageProviderId`. Nếu `changed == 0` thì gọi `DiscardStagedGenerationAsync` (REQ-AIM-19): xóa point của generation (lỗi thì ghi tombstone), xóa `FileTextChunks`, xóa generation.

Pipeline **không gọi** `PublishScanAsync`. Lý do: hàm đó ghi `ScanStatus`/`Hash`/`ContentType` và đặt `ActiveSearchGenerationId = null` (dòng 390–397). Điều này bảo đảm INV-2.

### 2.3 Yêu cầu lập chỉ mục: điểm nối phía Application

Thêm port mới `IAiIndexRequestWriter` trong `Application/Common/Interfaces`, triển khai `AiIndexRequestWriter` ở Infrastructure. Port làm hai việc:

- `EnqueueIfNeededAsync(tenantId, fileIds, ct)`: chạy trong **cùng `DbContext`/giao dịch** với handler gọi nó, không tự `SaveChanges`.
  1. Lọc file `Clean`, `SizeBytes` ≤ giới hạn, chưa có generation hợp lệ (cùng điều kiện với `GetAiNotebookSourcesQuery`, dòng 84–93).
  2. Tìm outbox có `IdempotencyKey = "ai-index:{FileId:N}:{DocumentVersion}"`:
     - chưa có → `Add` dòng mới;
     - có nhưng `Completed`/`Failed` và chỉ mục vẫn không hợp lệ → đặt lại `Status = Pending`, `AttemptCount = 0`, `NextAttemptAt = now`. Lý do: bảng có unique index `(TenantId, IdempotencyKey)` (`SearchReadConfiguration.cs:74`) nên không chèn lại được;
     - đang `Pending`/`Processing` → bỏ qua.
  3. Hai request gắn cùng một file song song có thể đụng unique index. Bắt `DbUpdateException` trùng khóa và coi là thành công (REQ-AIM-04, INV-7).
- `Signal()`: đánh thức worker (2.4). Chỉ gọi **sau** khi commit.

Nơi gọi:

| Handler | Lúc gọi |
| :--- | :--- |
| `AddNotebookSourcesCommandHandler` | Trước `SaveChangesAsync` (dòng 131), với các `FileId` trong `toAdd`. Kiểm `MaxFileBytes` → `422 AI_FILE_TOO_LARGE` đặt ngay sau khối `CheckManyCleanOnlyAsync` (dòng 44–58). |
| `CreateAiNotebookCommandHandler` | Đi qua `AddNotebookSourcesCommand` sẵn có, không cần sửa thêm. |
| `NotebookContextRetriever.RetrieveAsync` | Tại chỗ thêm `AI_FILE_INDEX_NOT_READY` (dòng 167): gom `FileId`, gọi `EnqueueIfNeededAsync` rồi `SaveChangesAsync` riêng, nuốt lỗi (best-effort, REQ-AIM-07). Thêm skip `AI_FILE_TOO_LARGE` cùng chỗ kiểm skip hiện có. |

### 2.4 Worker: ưu tiên và đánh thức

Sửa `DocumentIndexWorker.RunOneAsync` (dòng 52–55):

- **Ưu tiên:** sắp thứ tự `OrderBy(m => m.EventType == "DocumentAiIndexRequested" ? 0 : 1).ThenBy(NextAttemptAt).ThenBy(CreatedAt)`. Bộ lọc giữ nguyên.
- **Đánh thức:** thêm singleton `DocumentIndexSignal` (một `SemaphoreSlim(0)`). Thay `Task.Delay(5s)` ở dòng 29 bằng `signal.WaitAsync(5s, ct)`. `AiIndexRequestWriter.Signal()` gọi `Release()`. Cơ chế này chỉ có tác dụng trong cùng tiến trình; nếu API và worker chạy khác container thì chu kỳ 5 giây vẫn là dự phòng (rủi ro R3).
- **Hoãn không tính lượt thử** (`AI_INDEX_AWAITING_SCAN`, `CONTENT_SOURCE_UNAVAILABLE/PROVIDER_RATE_LIMITED`):
  - thêm mã vào `FailureCode()`;
  - nhánh hoàn tất (dòng 118–126) với các mã này: `AttemptCount - 1`, `NextAttemptAt = now + 60s`, `Status = Pending`;
  - nếu `CreatedAt < now - 24h` thì `Failed`.

### 2.5 Xóa dữ liệu AI

- **Binned** (dòng 32–41): bỏ `sink.DeleteAsync` và bỏ dòng `ActiveSearchGenerationId = null`. Chỉ giữ `CleanupRetiredAsync` (REQ-AIM-23).
- **Purge** (dòng 440–441 và 475–487):
  - chuyển việc xóa Qdrant vào cuối, sau giao dịch MySQL;
  - nếu Qdrant lỗi thì ghi `DocumentVectorPurge(Payload = {"generationId": null})` trong **cùng giao dịch** xóa `FileTextChunks`/generation (đặt trước `CommitAsync` ở dòng 486). Cách khả thi nhất: luôn ghi tombstone trong giao dịch, rồi gọi Qdrant ngay sau commit; thành công thì đánh dấu tombstone `Completed`. Như vậy không bao giờ thiếu tombstone (INV-6);
  - `IdempotencyKey = "vector-purge:{FileId:N}:{generationId|all}"`.
- **Retention** (dòng 511–521): cùng mẫu tombstone cho từng generation cũ (REQ-AIM-26). Phần xóa object vật lý (dòng 498–510) **không sửa**.
- **`VectorPurgeHandler`:** gọi `sink.DeleteAsync` hoặc `DeleteGenerationAsync`. Vì `FileEntry` có thể đã `Purged`, handler phải chạy **trước** nhánh `Purging/Purged` trong `ProcessAsync`, và không cần `FileEntry` còn tồn tại.
- **Đối soát 24 giờ** (REQ-AIM-28): thêm `QdrantReconciliationWorker` (BackgroundService mới). Nó dùng Qdrant `points/scroll` (`with_payload: [generationId, tenantId]`, `limit 1000`), đối chiếu `FileSearchGenerations` theo lô, rồi xóa theo filter `generationId`. Cần thêm `ScrollGenerationIdsAsync` và `DeleteByGenerationIdsAsync` vào `QdrantVectorSearchService`.
- **Gỡ nguồn / xóa Notebook:** không đổi code (REQ-AIM-27). Hiện tại các handler này không xóa chỉ mục; chỉ cần test hồi quy.

### 2.6 `indexStatus` (REQ-AIM-21)

Mở rộng `GetAiNotebookSourcesQueryHandler`:

- thêm đọc `FileContentVersion.SizeBytes` của version hiện hành;
- thêm đọc outbox `DocumentAiIndexRequested` đang `Pending`/`Processing` theo `fileIds` (dùng index `(TenantId, IdempotencyKey)` hoặc `TenantId + FileId`);
- thêm đọc generation `Processing`/`Failed` mới nhất.

Thêm field `IndexStatus` vào **cuối** record `AiNotebookSourceDto`, để không phá các field `IndexReady`/`IndexCode` hiện có. Thứ tự ưu tiên khi tính:
1. `NotClean` (không có grant);
2. `TooLarge`;
3. `Ready`/`Partial` (generation active);
4. `NoText` (`NO_EXTRACTABLE_TEXT`);
5. `Indexing` (outbox đang `Processing`, hoặc generation `Processing`);
6. `Queued` (outbox đang `Pending`);
7. `Failed`;
8. còn lại `Queued`, và handler gọi `EnqueueIfNeededAsync` như retriever.

**Frontend** (`Cloud-DMS-FE/src/features/ai-chat/`): hiện badge theo `indexStatus`. Khi có nguồn `Queued`/`Indexing` thì gọi lại `GET /sources` mỗi 3 giây và dừng khi không còn nguồn nào ở hai trạng thái đó. Thêm thông báo cho mã `AI_FILE_TOO_LARGE`.

---

## 3. REQ-to-Component Mapping

| REQ | Layer | Component / File | State-change category | Checkpoint |
| :--- | :--- | :--- | :--- | :--- |
| 01 | Infrastructure | `DocumentIndexOptions.Mode`, `IndexRouting` | runtime configuration | Profile delta 1.1 |
| 02, 03, 09, 24 | Infrastructure | `IndexRouting.Decide`, `DocumentIndexProcessor.ProcessAsync` | none (bỏ bớt việc) | Bảng quyết định 4.1 |
| 04, 05, 22 | Application | `AddNotebookSourcesCommandHandler`, `IAiIndexRequestWriter` | business-data mutation (outbox) | Review giao dịch + unique key |
| 06 | Infrastructure | `IndexRouting` (AwaitScan), `DocumentIndexWorker` (hoãn không tính lượt) | business-data mutation (outbox) | Test 24 giờ |
| 07 | Application | `NotebookContextRetriever` | business-data mutation (outbox, best-effort) | Review không lộ lỗi |
| 08 | Infrastructure | `DocumentIndexWorker`, `DocumentIndexSignal` | runtime | Test thứ tự lấy job |
| 10, 11, 12 | Infrastructure | `AiContentSourceResolver` | none (đọc) | Security review: tenant, provider |
| 13, 15, 16 | Infrastructure | `AiIndexPipeline`, `HashingCaptureStream` | none trên `FileEntry` | INV-2 test |
| 14 | Infrastructure | `AiIndexPipeline.ResolveArchiveKind` | none | Test multipart MinIO |
| 17, 18, 19 | Infrastructure | `PublishGenerationAsync`, `DiscardStagedGenerationAsync` | business-data mutation (search) | Test race purge/persisted |
| 20 | Application | `NotebookContextRetriever` (đã đúng, không phụ thuộc `PersistStatus`) | none | Test hồi quy |
| 21 | Application / FE | `GetAiNotebookSourcesQueryHandler`, `AiNotebookSourceDto`, FE ai-chat | shared/public contract (thêm field) | `/sdd-sync` FE |
| 23, 25, 26 | Infrastructure | `DocumentIndexProcessor` (Binned/Purge/Retention), `VectorPurgeHandler` | business-data mutation (search) | Test Qdrant down |
| 27 | Application | Không đổi | none | Test hồi quy |
| 28 | Infrastructure | `QdrantReconciliationWorker`, `QdrantVectorSearchService` | business-data mutation (vector) | Review không log nội dung |

---

## 4. Thiết kế chi tiết các điểm rủi ro

### 4.1 Bảng quyết định `IndexRouting.Decide`

Đầu vào: `eventType`, `mode`, `lifecycle` (đã lọc Active), `version` (`MinioObjectKey`, `hasChunks`, `ScanStatus`, `SizeBytes`), `aiEnabled` (có `AiChatNotebookFiles` theo index `(TenantId, FileId)`, `AiChatConfiguration.cs:35`), `hasValidGeneration`.

| # | Điều kiện (xét theo thứ tự) | Route |
| :--- | :--- | :--- |
| 1 | `eventType = DocumentAiIndexRequested` và `hasValidGeneration` | Skip |
| 2 | `eventType = DocumentAiIndexRequested` | Bước 7 (bỏ điều kiện aiEnabled) |
| 3 | `mode = Eager` và version legacy (không chunk, không MinIO) | LegacyScanAndIndex (hành vi cũ) |
| 4 | `mode = Eager` và version MinIO/chunk, `ScanStatus = Clean` và chưa có generation hợp lệ | AiIndex |
| 5 | `eventType = DocumentPermissionsChanged`/`DocumentRestored` và `hasValidGeneration` | Skip |
| 6 | version legacy và `ScanStatus = Pending` | `aiEnabled` ? LegacyScanAndIndex : LegacyScanOnly |
| 7 | `aiEnabled` và (`DocumentContentChanged`/`DocumentCreated`/rollback/metadata) | theo `ScanStatus`: `Clean` → AiIndex (nếu `hasValidGeneration` và không phải đổi metadata thì Skip); `Pending` → AwaitScan; khác → Skip |
| 8 | còn lại | Skip |

Ghi chú:
- **TooLargeToScan:** ở `Eager`, version legacy giữ `PublishNameOnlyIndexAsync`. Ở `OnDemand` thì Skip. Tìm theo tên vẫn chạy bằng SQL nên không mất gì.
- **Đổi metadata:** `UpdateDocumentMetadataCommandHandler.cs:114` sinh `DocumentCreated` cùng `DocumentVersion`. Với file `aiEnabled` đã `Ready`, route 7 phải **lập lại** để section metadata mới vào chỉ mục (D10). Phân biệt bằng cách đánh dấu `IdempotencyKey` của sự kiện metadata (đọc prefix khi lập TASKS), hoặc so `FileMetadata.UpdatedAt` > `generation.CreatedAt`. Plan chọn cách so thời gian, vì không phải sửa handler metadata.

### 4.2 Hai đường cùng ghi một generation

AI và Eager có thể cùng chạy trên một file. `GET_LOCK dms-index:{FileId}` (worker dòng 64–77) bảo đảm một file chỉ có một job tại một thời điểm. Job thứ hai thấy `hasValidGeneration` và Skip. Không cần khóa thêm.

### 4.3 Race "Persisted giữa chừng"

`ChunkDistributionWorker` đổi `FileEntry.StorageKey`/`StorageProviderId` và `version.ObjectKey`/`ProviderId` (dòng 157–168). Nó không đổi `FileContentVersion.Id`, `DocumentVersion` hay `ScanStatus`. CAS mới không dùng các cột bị đổi, nên công bố vẫn thành công (Scenario 7). Nếu stream MinIO bị đứt vì object vừa bị xóa thì `NoSuchKey`/`IOException` → `CONTENT_SOURCE_UNAVAILABLE`, lần sau đọc theo `ChunkAggregate` (Scenario 6).

### 4.4 Luồng legacy cần chạm tối thiểu

Luồng scan legacy (dòng 49–233) giữ nguyên. Chỉ thêm một cờ `stopAfterScan` cho route `LegacyScanOnly`, để `return` ngay sau `PublishScanAsync(... "type")` (dòng 144–145) hoặc sau `PublishScanAsync(... "archive")` (dòng 109–110). Nhánh gói ZIP lúc đó chưa trích văn bản.

---

## 5. Data Flow

```mermaid
sequenceDiagram
    autonumber
    actor U as User (FE Notebook)
    participant API as AddNotebookSourcesCommandHandler
    participant OB as DocumentOutboxMessages
    participant W as DocumentIndexWorker
    participant P as AiIndexPipeline
    participant M as MinIO
    participant D as Drive/S3 (ChunkAggregateReader)
    participant E as embedding
    participant Q as Qdrant

    U->>API: POST /api/ai/notebooks/{id}/sources
    API->>API: CheckManyCleanOnlyAsync + SizeBytes ≤ 25 MiB
    API->>OB: AiChatNotebookFile + DocumentAiIndexRequested (1 giao dịch)
    API-->>U: 200 sources[indexStatus=Queued]
    API-)W: Signal()
    W->>OB: claim (ưu tiên AI) + GET_LOCK file
    W->>P: Route = AiIndex
    alt version Staging
        P->>M: DownloadAsync(MinioObjectKey)
    else version Persisted
        P->>D: OpenRangeAsync(0, SizeBytes) — ghép mảnh
    end
    P->>P: đếm byte + SHA-256 + file tạm (không ClamAV)
    P->>E: /chunk, /embed
    P->>Q: upsert points
    P->>OB: CAS publish ActiveSearchGenerationId (theo version.Id)
    loop mỗi 3s khi Queued/Indexing
        U->>API: GET /sources
    end
    API-->>U: indexStatus=Ready
```

---

## 6. State-Change Classification & Shared-Contract Impact

- **Persistence schema:** không đổi, không có migration. Các cột và index dùng đều đã có: `AiChatNotebookFiles(TenantId, FileId)`, `DocumentOutboxMessages(TenantId, IdempotencyKey)`, `FileUploadSessions.ContentType`.
- **Business-data mutation:** thêm `EventType` `DocumentAiIndexRequested` và `DocumentVectorPurge`. Đổi hành vi Binned (không xóa vector).
- **Shared/public contract:** chỉ thêm mới:
  - `AiNotebookSourceDto.IndexStatus`;
  - lỗi `422 AI_FILE_TOO_LARGE` ở `POST /sources` và trong `skippedSources` của chat.
- **Runtime configuration:** `DocumentIndex:Mode`, `AiChat:MaxFileBytes`.
- **Không đổi:** API upload/download, Kong, `ai-chat`, `embedding`, compose.

---

## 7. Consistency Map

Các lệnh verify đã được `APPROVED` cho scope này trong `architecture-profile.md`, mục "Approved verification commands for `ai-minio-integration`" (PQ2, 2026-12-11).

| REQ | Plan component | Expected task | Exact verification command | Trace / Post-code |
| :--- | :--- | :--- | :--- | :--- |
| 01, 02, 03, 09, 24 | `IndexRouting`, nhánh processor | T001 | `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` | `/sdd-trace`, review |
| 10–17, 19 | `AiContentSourceResolver`, `AiIndexPipeline`, CAS | T002 | như trên | Security review |
| 06, 08 | `DocumentIndexWorker`, `DocumentIndexSignal` | T003 | như trên | review |
| 04, 05, 07, 22 | `IAiIndexRequestWriter`, `AddNotebookSources`, retriever | T004 | `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore` | `LayerDependencyTests` |
| 21 | Sources query + DTO | T005 | như trên | `/sdd-sync` |
| 21 (FE) | `Cloud-DMS-FE/src/features/ai-chat/` | T006 | `npm --prefix Cloud-DMS-FE run lint` && `npm --prefix Cloud-DMS-FE run test` && `npm --prefix Cloud-DMS-FE run build` | review |
| 23, 25, 26 | Binned/Purge/Retention + tombstone | T007 | `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` | review |
| 28 | `QdrantReconciliationWorker` | T008 | như trên | review |
| Tất cả + hồi quy | Scenario 1–16, `ChunkDistributionWorkerTests`, `LargeCompletionTests`, `DocumentLeaseIntegrationTests` | T009 | `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore` + ba lệnh `dotnet test` ở trên + `CloudDms.SecurityTests` | Post-code review report |

`CloudDms.IntegrationTests` (`DocumentLeaseIntegrationTests`) cần MySQL thật. Lệnh chạy bộ test này **chưa** có trong profile, nên ghi là `CONFIGURATION GAP`; chỉ chạy khi Human duyệt riêng.

---

## 8. Performance & Security Assessment

### 8.1 EF Core / SQL

| Rule | Component | Risk | Mitigation | Spec |
| :--- | :--- | :--- | :--- | :--- |
| [N+1] | `IAiIndexRequestWriter` | Mỗi file một truy vấn generation, một truy vấn outbox. | Ba truy vấn lô cho cả danh sách `fileIds` (≤ `MaxFilesPerNotebook` = 20): `FileEntries` + versions, generations, outbox theo `IdempotencyKey IN (...)`. | NFR-PERF-01 |
| [INDEX] | `aiEnabled` trong processor | Quét `AiChatNotebookFiles`. | Dùng index `(TenantId, FileId)` đã có; `AnyAsync`. | — |
| [POLL] | FE gọi `GET /sources` mỗi 3 giây | Tải DB khi nhiều người mở Notebook. | Chỉ gọi khi có nguồn `Queued`/`Indexing`; query đã giới hạn ≤ 20 nguồn; tối đa 5 truy vấn. | NFR-PERF-01 |
| [ORDER] | Worker sắp ưu tiên theo `EventType` | `ORDER BY CASE` không dùng index. | Bảng outbox nhỏ (đã lọc `Pending`/hết hạn), chấp nhận. Nếu chậm thì tách thành hai truy vấn: AI trước, còn lại sau. | — |

### 8.2 Security (OWASP + trust boundary)

| Risk | Mitigation | Spec |
| :--- | :--- | :--- |
| [A01] Gắn file của Tenant khác hoặc không có quyền để ép đọc nội dung | `CheckManyCleanOnlyAsync` chạy **trước** writer. Writer lọc lại `TenantId` từ access context. Processor khớp `version.TenantId == file.TenantId == message.TenantId`. | REQ-04, 10 |
| [A01] Point của file trong thùng rác lọt vào kết quả | Retriever và search chỉ dùng `fileIds` sau ACL SQL; Qdrant filter có `tenantId`. Thêm test: file Binned không xuất hiện trong chat và search. | REQ-23 |
| [A04] Gắn và gỡ liên tục để ép worker | Idempotent theo `(FileId, DocumentVersion)`; gỡ không xóa chỉ mục. Rate limit `ai-chat` hiện có không áp cho `/sources`; dùng policy chung của API. | REQ-04, 27 |
| [A09] Log lộ key/URL/nội dung | Mã lỗi mới chỉ log `providerId`, `versionId`. Giữ quy tắc "không log exception storage" ở worker dòng 32. | NFR-SEC-01 |
| Đọc nhầm object (provider tắt → reader đọc MinIO bằng key Drive) | Kiểm provider trước trong `AiContentSourceResolver`, không đi vào nhánh fallback của reader. | REQ-11, INV-5 |
| Nội dung chưa quét lọt vào AI | Pipeline chỉ chạy khi `ScanStatus = Clean` (đọc lại trong giao dịch CAS: `f.ScanStatus == "Clean"`). | REQ-13 |

> **Gate Decision:** `PASSED`, với điều kiện Human duyệt delta profile 1.1 và các lệnh verify ở mục 7.

---

## 9. Dependencies & Execution Sequence

```mermaid
flowchart TD
    G0["Gate: APPROVED PLAN + TASKS + Profile delta 1.1"]
    T001["T001 IndexRouting + chặn lập chỉ mục khi upload (REQ 01-03, 09, 24)"]
    T002["T002 AiContentSourceResolver + AiIndexPipeline + CAS mới (REQ 10-19)"]
    T003["T003 Worker: ưu tiên, Signal, hoãn không tính lượt (REQ 06, 08)"]
    T004["T004 IAiIndexRequestWriter + AddNotebookSources + retriever (REQ 04, 05, 07, 22)"]
    T005["T005 indexStatus trong Sources query + DTO (REQ 21)"]
    T006["T006 FE badge + polling + lỗi 422 (REQ 21, 22)"]
    T007["T007 Binned giữ vector, tombstone purge/retention (REQ 23, 25, 26)"]
    T008["T008 QdrantReconciliationWorker (REQ 28)"]
    T009["T009 Test Scenario 1-16 + hồi quy + security"]
    G0 --> T001 --> T002 --> T003
    T002 --> T004 --> T005 --> T006
    G0 --> T007 --> T008
    T003 --> T009
    T006 --> T009
    T008 --> T009
```

T001 nên làm **đầu tiên** và có thể phát hành riêng. Chỉ riêng nó đã cắt việc lập chỉ mục khi upload và chặn lỗi G2/G3 (file nhiều mảnh bị `Failed` khi đổi metadata).

---

## 10. Technical Risks & Mitigations

1. **R1: Hồi quy luồng legacy.** Tách processor dễ làm vỡ đường quét của file không qua MinIO. *Mitigation:* giữ nguyên khối dòng 49–233, chỉ thêm cờ `stopAfterScan`; chạy lại `LargeCompletionTests`, `DocumentLeaseIntegrationTests`; Scenario 14 (`Eager`).
2. **R2: Đổi metadata trên file đã `Ready`.** `FileMetadata` kế thừa `BaseEntity`, có `CreatedAt` và `UpdatedAt?` (`BaseEntity.cs:9-10`). So `(UpdatedAt ?? CreatedAt)` > `generation.CreatedAt` (4.1). *Đã kiểm khi viết TASKS:* `UpdateDocumentMetadataCommandHandler.cs:101` có gọi `fileEntry.Metadata.SetUpdatedAt()`, nên dùng được cách so `UpdatedAt`.
3. **R3: API và worker chạy khác tiến trình.** Khi đó `Signal()` không tới được worker và độ trễ tối đa thêm 5 giây. Vẫn đạt NFR-PERF-01 (≤ 60 s).
4. **R4: Hoãn không tính lượt có thể lặp vô hạn.** *Mitigation:* chặn 24 giờ theo `CreatedAt` rồi `Failed`.
5. **R5: Dữ liệu cũ.** File đã có generation từ chế độ Eager trước đây vẫn dùng được (`hasValidGeneration`). File chưa từng có chỉ mục sẽ tự tạo yêu cầu khi người dùng mở Notebook hoặc hỏi (REQ-07). Không cần backfill.
6. **R6: `PDF` trên Windows không có `bwrap`.** Giữ quy tắc chạy worker bằng Docker Linux (spec AI §9.3).

---

## 11. Questions for Human Reviewer

- **PQ1: `RESOLVED BY HUMAN` (2026-12-11).** Đồng ý đổi profile sang Index-on-Attach và thêm `DocumentIndex__Mode`, `AiChat__MaxFileBytes`. Đã ghi vào `.sdd/architecture-profile.md`, có review record riêng.
- **PQ2: `RESOLVED BY HUMAN` (2026-12-11).** Đồng ý bộ lệnh ở §7 cho scope `ai-minio-integration`. Đã ghi `APPROVED` trong profile. `CloudDms.IntegrationTests` vẫn là `CONFIGURATION GAP`.
- **PQ3 (thông tin):** T001 có thể làm và kiểm trước như một bước độc lập. Đề xuất làm vậy để sớm chặn lỗi G3.

---

## 12. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** `.sdd/features/ai-minio-integration/PLAN.md` v1.0.0
- **Recommendation:** Duyệt PLAN (PQ1, PQ2 đã giải quyết), rồi chạy `/sdd-tasks --feature=ai-minio-integration` để tách T001–T009.
- **Evidence:** đọc trực tiếp các file sau:
  - `DocumentIndexProcessor.cs` (1–545), `DocumentIndexWorker.cs` (toàn bộ), `DocumentIndexOptions.cs`;
  - `ChunkDistributionWorker.cs` (80–170), `MultipartUploadService.cs` (1290–1356);
  - `NotebookSourcesCommands.cs`, `NotebooksQueries.cs`, `NotebookContextRetriever.cs` (60–228);
  - `QdrantDocumentIndexSink.cs`, `AiChatConfiguration.cs`, `SearchReadConfiguration.cs:74`, `MySqlKeywordSearchService.cs`;
  - `.sdd/architecture-profile.md`.

  Chưa chạy build hay test.
- **Risks and assumptions:** R1–R6. Giả định `FileUploadSessions` không bị dọn (không tìm thấy code xóa).
- **Alternatives considered:**
  - Viết processor AI hoàn toàn riêng: loại, vì trùng code trích văn bản, chunk và công bố.
  - Sửa `ChunkDistributionWorker` để tự gửi yêu cầu AI sau khi quét: loại, vì trái ràng buộc không sửa luồng storage.
  - Thêm bảng `AiIndexRequests`: loại, vì outbox đã có lease, backoff và idempotency.
- **Required human decision:** ghi `APPROVED` / `REVISE` / `REJECTED` cho PLAN v1.0.0.

### Human Final Review
- **Status:** `APPROVED`
- **Decision:** Phê duyệt PLAN v1.0.0 (PQ1, PQ2 đã chốt) theo chỉ đạo trực tiếp của Project Owner: "tôi duyệt plan lên task đi".
- **Reviewer:** Human Project Owner
- **Reviewed at:** 2026-12-11
- **Follow-up:** `/sdd-tasks --feature=ai-minio-integration`
