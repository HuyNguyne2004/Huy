# SDD Phase 2: Architecture Planning — Designated-Files AI Notebook Assistant (`ai-chat-integration`)

- **Feature Slug:** `ai-chat-integration`
- **Module:** `Core Document Management / AI Notebook Retrieval & Q&A Subsystem`
- **Version:** `1.1.0`
- **Status:** `APPROVED`
- **Spec Reference:** `.sdd/features/ai-chat-integration/SPEC.md` (`v1.1.0` — `DRAFT`, chờ Human review)
- **Methodology Profile:** `DETAILED` | **Risk Posture:** `HIGH` | **Review Route:** `Architecture & Security Review Mandatory`

---

## 1. Architecture Profile Reference & Bindings

Tham chiếu `.sdd/architecture-profile.md` (cập nhật `ai-chat-integration` v1.0.0 — **`PENDING HUMAN REVIEW`**):

- **Backend Core:** `.NET 8`, C# 12, Clean Architecture 4 tầng (`Domain` -> `Application` -> `Infrastructure` -> `API`), CQRS/MediatR, EF Core 8 + Pomelo MySQL (`AppDbContext`), Redis Security Snapshot (`IAccessSnapshotStore`, `IFileAccessService`).
- **Existing Retrieval & Storage Primitives:**
  - `IStorageServiceFactory` / `GoogleDriveStorageService` / `IZipRangeExtractor` (đọc ZIP theo `ArchiveKind` từ Google Drive).
  - `DocumentIndexWorker` + `DocumentIndexProcessor` + `FileTextExtractor` + `FileTextChunks` (MySQL) + `QdrantVectorSearchService` + `InternalEmbeddingService` (`intfloat/multilingual-e5-small`).
- **New Proposed Bindings (chờ Human `APPROVED` trước `/add-execute`):**
  - **Sidecar `ai-chat`:** Python 3.11+ / FastAPI / Uvicorn + LangChain (`langchain-core`, `langchain-ollama`), chạy container nội bộ (`Cloud-DMS/services/ai-chat/`), giao tiếp qua mạng Docker `internal: true`.
  - **LLM Engine:** Local **Ollama** (`qwen2.5:3b`, `temperature <= 0.1`).
  - **Environment Variables:** `AiChat__Endpoint`, `AiChat__SharedSecret`, `AiChat__TimeoutSeconds`, `AiChat__OllamaModel`, `AiChat__MaxContextChunks`, `AiChat__MaxFilesPerNotebook`, `RateLimiting__AiChatPerMinute`.
  - **Gateway:** `Gateway/kong.yml.template` — bổ sung service/route `dms-ai-stream` (`~/api/ai/notebooks/[0-9a-fA-F-]{36}/chat/stream$`, `read_timeout: 300000`, `jwt` plugin).
  - **Frontend:** `Cloud-DMS-FE/` (React 19, TypeScript, Vite, Tailwind CSS, `fetch` SSE + `AbortController`).

> **Gate Note:** Theo `architecture-profile-protocol.md`, mọi task implementation bị chặn cho tới khi Human Reviewer ghi `APPROVED` lên `.sdd/architecture-profile.md`, `SPEC.md`, `PLAN.md`, và `TASKS.md`.

---

## 2. Architectural Approach

### 2.1 Nguyên lý "RAG-over-DMS Notebook" (Single Authority in `Cloud-DMS`)
1. **Giữ mô hình Sổ tay của `AI_chat` (`1 Notebook : M FileIds chỉ định : N Threads`) nhưng đặt toàn bộ quyền kiểm soát ở `Cloud-DMS`:**
   - Người dùng có thể thả/chọn nhiều tệp (tối đa `MaxFilesPerNotebook = 20`) vào một Sổ tay, hoặc kéo-thả tệp mới từ máy tính (FE upload qua luồng ZIP chuẩn `Cloud-DMS` lên Google Drive, đợi `ScanStatus == Clean` rồi tự động gắn vào Sổ tay).
   - **Lưu ý quan trọng về cổng quét virus (`FileAccessService.cs`):** Phương thức `CheckManyAsync` hiện hữu của `Cloud-DMS` dùng `FileScanGate.CleanOrTooLargeToScan`. Vì tính năng AI bắt buộc chặn `TooLargeToScan`, ta bổ sung `IFileAccessService.CheckManyCleanOnlyAsync` gọi `CheckBatchAsync(..., FileScanGate.CleanOnly, ct)` để kiểm tra đồng loạt toàn bộ tệp trong Notebook bằng 1 lượt truy vấn SQL + Redis.
2. **Không để `ai-chat` chạm trực tiếp Google Drive, MySQL hay Redis — Bắt buộc cắt chunk xong mới hỏi:**
   - `Cloud-DMS` giữ độc quyền Google Drive (`GoogleDriveStorageService`), ClamAV, giải nén ZIP (`ArchiveKind`), bóc văn bản (`FileTextExtractor`) và cắt chunk (`services/embedding/server.py` `/chunk` + `/embed`).
   - `ai-chat` chỉ là **Stateless Generation Sidecar** nhận context chunks đã được `DocumentIndexWorker` lưu sẵn trong `FileTextChunks` + `Qdrant` thông qua `X-Internal-Secret`. Tuyệt đối không có đường tắt đọc trực tiếp Google Drive khi file chưa cắt chunk.
3. **Tái sử dụng `FileTextChunks` + Qdrant với bộ lọc `FileIds` & `ArchiveMemberId` (Q3):**
   - Với file đơn (`ArchiveKind == "file"` hoặc `null`): truy xuất trên toàn bộ chunk thuộc `ActiveSearchGenerationId` của `FileId` đó.
   - Với file con trong gói `folder`/`batch` (`ArchiveMemberId != null`): xác thực `ArchiveMember` thuộc `DocumentVersion` hiện hành, sau đó lọc `FileTextChunks` theo `Location == member.Path || Location.StartsWith(member.Path + "#")`. Nếu số chunk của member $> \text{MaxContextChunks}$, gọi Qdrant (`limit = 200` trên `fileId`) rồi giao với tập chunk của `member.Path` trong SQL + MySQL keyword search — hoạt động ngay trên dữ liệu Qdrant hiện tại mà không cần sửa schema payload Qdrant.
4. **Lưu Sổ tay & Lịch sử hội thoại trong MySQL (`AppDbContext` — Q1 RESOLVED):**
   - Lưu `AiChatNotebook`, `AiChatNotebookFile` (kèm `ArchiveMemberId?` + `TargetMemberKey` non-null để unique index MySQL chính xác), `AiChatThread`, `AiChatMessage` trong MySQL giúp `ai-chat` hoàn toàn stateless (`read_only: true`).
5. **Lộ trình triển khai Ollama theo 2 giai đoạn (Q4 RESOLVED):**
   - **Giai đoạn 1 (Dev Windows):** `deploy/compose.local.yml` trỏ `OLLAMA_BASE_URL=http://host.docker.internal:11434` tới Ollama trên Windows cho nhẹ máy khi dev và kiểm thử ổn định toàn bộ hệ thống; song song `deploy/compose.search-read.yml` (deploy server) đã định nghĩa service container `ollama` nội bộ (`http://ollama:11434`).
   - **Giai đoạn 2 (Sau khi hệ thống Giai đoạn 1 ổn định):** Chuyển `compose.local.yml` sang chạy container `ollama` nội bộ đồng bộ 100% với production.

---

## 3. REQ-to-Component Mapping & Clean Architecture Layering

| REQ Code | Yêu cầu cốt lõi | Layer | Component / File Path | State-Change Category | Checkpoint |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **REQ-AI-01..04** | Auth JWT, Rate Limit, cô lập Notebook `(TenantId, UserId)` & `CheckManyCleanOnlyAsync` | API / Application | `AiChatController.cs`<br/>`IFileAccessService.cs` / `FileAccessService.cs`<br/>`NotebookSourceService.cs` | `permission, security, dependency or runtime configuration` | Audit A01 & `EndpointAuthorizationCoverageTests` |
| **REQ-AI-05..07** | Chỉ truy xuất chunks đã hoàn tất (`FileSearchGeneration` + `FileTextChunks` + `Qdrant`) giới hạn trong tập `FileIds` của Notebook; chặn `409 AI_FILE_INDEX_NOT_READY` / `422 AI_NO_EXTRACTABLE_TEXT` nếu chưa có chunk | Application / Infrastructure | `FileContracts.cs` (`FileIds`)<br/>`QdrantVectorSearchService.cs` (`match.any`)<br/>`NotebookContextRetriever.cs` | `none (read-only query)` | Review SQL/Qdrant filter, index check & token budget |
| **REQ-AI-08..10** | Prompt ràng buộc 4 điều luật, gọi `ai-chat` qua `X-Internal-Secret`, SSE stream + Kong timeout | Application / Infrastructure / Sidecar / Gateway | `IAiChatService.cs`, `HttpAiChatService.cs`<br/>`services/ai-chat/app.py`<br/>`Gateway/kong.yml.template` | `shared/public contract` + `runtime configuration` | Review `KongTemplateTests`, secret & `AI-AND-LLM.md` |
| **REQ-AI-11, 12** | Lưu Notebook/Sources/Threads/Messages, ghi `AuditLog`, giữ `ZIP-05` | Domain / Infrastructure / API / FE | `AiChatNotebook.cs`, `AiChatNotebookFile.cs`, `AiChatThread.cs`, `AiChatMessage.cs`<br/>`Cloud-DMS-FE/src/features/ai-chat/` | `persistence schema or business-data mutation` | Review EF Migration, PII-free `AuditLog`, `ZIP-05` |

---

## 4. Data Flow (Luồng dữ liệu End-to-End)

```mermaid
sequenceDiagram
    autonumber
    actor User as User (Cloud-DMS-FE Notebook UI)
    participant Kong as Kong Gateway (JWT + Timeout 300s)
    participant API as Cloud-DMS.API (.NET 8)
    participant Auth as FileAccessService (CheckManyCleanOnlyAsync)
    participant Store as FileTextChunks + Qdrant (Đã cắt chunk)
    participant AI as ai-chat Sidecar (FastAPI + X-Internal-Secret)
    participant Ollama as Ollama (qwen2.5:3b)

    User->>Kong: POST /api/ai/notebooks/{notebookId}/chat/stream {threadId, query}
    Kong->>API: mTLS + verified JWT
    API->>Auth: Verify Notebook owner (TenantId, UserId) + CheckManyCleanOnlyAsync(fileIds)
    alt Notebook không tồn tại / khác User/Tenant
        API-->>User: 404 FILE_NOT_FOUND_OR_ACCESS_DENIED
    else Không còn file Clean nào hợp lệ
        API-->>User: 403 AI_FILE_NOT_CLEAN / 422 AI_NOTEBOOK_EMPTY_SOURCES
    else Có >= 1 file Clean hợp lệ
        API->>Store: Kiểm tra ActiveSearchGenerationId (Ready/Partial) + Retrieval trong allowedFileIds<br/>(nếu chưa cắt chunk -> 409 AI_FILE_INDEX_NOT_READY, không có ngoại lệ)
        API->>Auth: AssertStillValidAsync (TOCTOU Check tất cả grants)
        API->>AI: POST /internal/chat/stream (X-Internal-Secret, chunks, history, query)
        AI->>Ollama: ChatOllama(model="qwen2.5:3b", temp=0.1) stream
        AI-->>API: SSE chunks
        API-->>User: SSE (thread, warnings, citations, chunk*, done)
        API->>Store: Persist AiChatMessage + AuditLog(AiNotebookQueried)
    end
```

---

## 5. State-Change Classification & Shared-Contract Impact

- **State-Change Categories:**
  1. `persistence schema or business-data mutation`: thêm 4 bảng `AiChatNotebooks`, `AiChatNotebookFiles`, `AiChatThreads`, `AiChatMessages` và ghi `AuditLog`.
  2. `shared/public contract`: bổ sung endpoint `/api/ai/notebooks/...` (BE <-> FE) và `/internal/chat/stream` (`Cloud-DMS` <-> `ai-chat`), thêm `CheckManyCleanOnlyAsync` vào `IFileAccessService`.
  3. `permission, security, dependency or runtime configuration`: thêm `AiChatOptions`, route Kong `dms-ai-stream`, Docker service `ai-chat` & Ollama, Python dependencies (`fastapi`, `uvicorn`, `langchain-ollama`, `httpx`).
- **Shared-Contract Compatibility:**
  - Mở rộng `SearchRequest` bằng optional parameter ở cuối (`IReadOnlyCollection<Guid>? FileIds = null`) để **không làm vỡ** các caller hiện hữu.
  - Không thay đổi bất kỳ route upload, download, archive, hay `410 CONTENT_VIEWER_REMOVED` nào.

---

## 6. Consistency Map

| REQ Code | Plan Component | Expected Task | Exact Verification Command | Trace / Sync / Post-Code |
| :--- | :--- | :--- | :--- | :--- |
| **REQ-AI-11** | `AiChatNotebook*` Entities, EF Migration | `T001` | `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore` | `/sdd-trace`, Schema review |
| **REQ-AI-01..07** | `CheckManyCleanOnlyAsync`, `NotebookContextRetriever`, `QdrantVectorSearchService` | `T002`, `T005` | `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore` | Post-code review mandatory |
| **REQ-AI-08, 10** | `services/ai-chat/` FastAPI + Ollama `qwen2.5:3b` | `T003` | Python unit test (`CONFIGURATION GAP` chờ duyệt lệnh trong Profile) | Post-code review mandatory |
| **REQ-AI-08, 10** | `HttpAiChatService`, DI `ValidateOnStart` | `T004` | `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore` | Post-code review mandatory |
| **REQ-AI-01, 08, 09, 12** | `AiChatController`, `RateLimiting`, `kong.yml.template`, Docker Compose | `T006`, `T007` | `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj` (`EndpointAuthorizationCoverageTests`, `KongTemplateTests`) | `/sdd-sync` + Post-code review |
| **REQ-AI-01, 08, 11** | `Cloud-DMS-FE/src/features/ai-chat/` (Notebook 3-column UI + Quick Drawer) | `T008`, `T009` | `npm --prefix Cloud-DMS-FE run lint && npm --prefix Cloud-DMS-FE run test && npm --prefix Cloud-DMS-FE run build` | Post-code review mandatory |
| **Tất cả REQ & NFR** | Security/IDOR/CleanOnly/Multi-file/ZIP E2E tests | `T010` | `dotnet test Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj` & `CleanArchCqrs.Tests` | Post-code review report |

---

## 7. Performance & Security Assessment (Mandatory Gate)

### 7.1 EF Core Performance Risks ([`/efcore-performance-reviewer`](../../.agents/skills/efcore-performance-reviewer/SKILL.md))
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[N+1]** | `NotebookContextRetriever` & `CheckManyCleanOnlyAsync` | Loop gọi `CheckAsync` từng `FileId` trong Notebook (20 files = 20 lượt query Redis/SQL). | Dùng **1 lần gọi batch** `CheckManyCleanOnlyAsync(context, fileIds, ct)` và **1 câu LINQ JOIN** (`ids.Contains(f.Id)`) nạp toàn bộ `FileEntry` + `FileContentVersion` + `FileSearchGeneration` + `FileMetadata`. | `NFR-PERF-01` |
| **[ROUNDTRIP]** | `StreamNotebookAiChatCommandHandler` | Query lại bảng `Users`/`UserRoles` để kiểm tra quyền sở hữu Notebook. | Lấy `TenantId`, `UserId` trực tiếp từ `IFileAccessContextResolver`. | `REQ-AI-01` |
| **[PAGE]** | `GetAiMessagesQueryHandler` | Load toàn bộ lịch sử tin nhắn cũ không giới hạn. | Dùng `AsNoTracking()`, lấy theo index `(TenantId, ThreadId, CreatedAt)` giới hạn 50 tin nhắn mới nhất cho UI và tối đa 6 lượt gần nhất cho LLM context. | `NFR-PERF-01` |
| **[IO]** | `NotebookContextRetriever` | Tải nhầm cả file ZIP về API lúc người dùng hỏi AI. | Bắt buộc chỉ đọc `FileTextChunks` đã được `DocumentIndexWorker` cắt sẵn trong MySQL; không tải file từ Google Drive lúc đang chat (`REQ-AI-06`). | `REQ-AI-05`, `REQ-AI-06` |

### 7.2 API Security Risks — OWASP ([`/api-security-auditor`](../../.agents/skills/api-security-auditor/SKILL.md))
| OWASP | Endpoint / Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[A01]** | `AiChatController` / Handlers | IDOR đọc Notebook/Thread của user khác; dùng `CheckManyAsync` mặc định gây lọt file `TooLargeToScan`; thu hồi quyền share trên 1 file giữa chừng. | Mọi endpoint Notebook bắt buộc lọc `(TenantId, UserId)`; dùng `CheckManyCleanOnlyAsync` (`FileScanGate.CleanOnly`) cả lúc gắn nguồn lẫn lúc chat + `AssertStillValidAsync` trước khi gọi `ai-chat`. | `REQ-AI-01..04`, `NFR-SEC-02` |
| **[A03]** | `StreamNotebookAiChatCommand` / `ai-chat` | Input quá dài gây DoS token; JSON/SSE injection; lỗi SQL LIKE. | FluentValidation (`query` `1..1000` chars, `fileIds.Count <= MaxFilesPerNotebook`); EF Core parameterized queries; escape LIKE theo `MySqlKeywordSearchService.EscapeLike`. | `REQ-AI-09` |
| **[A04]** | `POST /api/ai/notebooks/{id}/chat/stream` | Spam mở nhiều kết nối SSE đồng thời làm treo CPU Ollama (`qwen2.5:3b`). | Áp dụng `RateLimiting` policy `"ai-chat"` + `CancellationToken` hủy HTTP stream xuống `ai-chat` khi user abort + `asyncio.Semaphore` giới hạn concurrency trên `ai-chat`. | `NFR-PERF-02` |
| **[A05]** | `services/ai-chat` + `kong.yml.template` | Sidecar `ai-chat` bị gọi trực tiếp bỏ qua Kong/DMS ACL, hoặc Kong không xóa header nội bộ giả mạo. | Đặt `ai-chat` trên Docker network `internal: true`, bắt buộc `X-Internal-Secret` (>= 32 chars, constant-time verify), không mở route `/internal` trên Kong (`KongTemplateTests`). | `NFR-SEC-01` |
| **[A09]** | `HttpAiChatService` / `AuditLog` | Ghi nội dung tài liệu bí mật, câu hỏi người dùng, hoặc `StorageKey` Google Drive vào log/AuditLog. | Tắt logging HTTP body, không nhúng nội dung file/prompt vào exception message hoặc `AuditLog.Details` (chỉ lưu `NotebookId`, `FileIds`, `DocumentVersions`). | `NFR-SEC-01`, `REQ-AI-11` |

### 7.3 Persistence Performance Risks ([`/sql-performance-tuner`](../../.agents/skills/sql-performance-tuner/SKILL.md))
| Rule | Adapter / Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[ARCH-01]** | Application vs Infrastructure | Handler gọi trực tiếp `DbSet` không qua `IApplicationDbContext`, hoặc `Domain` phụ thuộc EF Core. | Entities ở `Domain` thuần; `IApplicationDbContext` expose các `DbSet`; cấu hình mapping đặt tại `Infrastructure/Persistence/Configurations/`. | `ARCH-01` |
| **[INDEX]** | `AiChatNotebooks`, `AiChatNotebookFiles`, `AiChatThreads`, `AiChatMessages` | Quét toàn bảng khi liệt kê Notebook, nguồn file, hoặc tin nhắn; hoặc trùng lặp bản ghi do `NULL != NULL` trên Unique Index MySQL khi `ArchiveMemberId` là `NULL`. | Composite Index `(TenantId, UserId, UpdatedAt)` cho Notebooks; Unique `(TenantId, NotebookId, FileId, TargetMemberKey)` dùng cột không-null `TargetMemberKey` (`ArchiveMemberId ?? Guid.Empty`); `(TenantId, ThreadId, CreatedAt)` cho Messages. | `NFR-PERF-01` |
| **[PROJECTION]** | `NotebookContextRetriever` | Nạp toàn bộ `Text` của tất cả chunks trong 20 file vào RAM. | Chỉ lấy danh sách `(GenerationId, Ordinal)` từ Qdrant/Keyword trước, sau đó query `FileTextChunks` theo đúng cặp `(GenerationId, Ordinal)` được chọn (tối đa `MaxContextChunks` dòng). | `NFR-PERF-01` |

### 7.4 Trust Boundary & Security Findings ([`/security-audit`](../../.agents/skills/security-audit/SKILL.md) & [`AI-AND-LLM.md`](../../.agents/skills/security-audit/AI-AND-LLM.md))
| Boundary | Data Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **Untrusted Document Content -> LLM -> Output** | `FileTextChunks` (nhiều file trong Notebook) -> `ai-chat` -> `qwen2.5:3b` -> Browser | **Indirect Prompt Injection & Cross-File Spoofing:** Một file được share chứa text độc hại giả làm chỉ dẫn hệ thống hoặc giả mạo nội dung của file khác trong cùng Notebook, hoặc sinh link XSS. | 1) Cô lập chỉ trong `allowedFileIds` của Notebook; `ai-chat` có **0 tool / 0 DB access**.<br/>2) Phân tách `SystemMessage` và đánh dấu ranh giới từng chunk kèm `fileName` rõ ràng.<br/>3) **Client-side output encoding (`AI-AND-LLM.md`):** Frontend render plain text hoặc Markdown sanitizer an toàn (cấm `dangerouslySetInnerHTML`, cấm HTML thô, chặn `javascript:` URI). | `NFR-SEC-03` |
| **DMS API -> `ai-chat` Sidecar** | HTTP nội bộ `/internal/chat/stream` | Giả mạo request nội bộ hoặc đọc ngược `AiChat__SharedSecret`. | Secret >= 32 ký tự từ env/secret store (`AiChat__SharedSecret`), `ValidateOnStart`, constant-time verify, `AllowAutoRedirect = false`, `UseProxy = false`. | `NFR-SEC-01`, `REQ-AI-10` |
| **Document Ingestion -> AI Query** | `DocumentIndexWorker` -> `FileTextChunks` -> `NotebookContextRetriever` | Đọc nhầm dữ liệu chưa quét virus hoặc chưa qua chu trình chuẩn trên Google Drive. | Bắt buộc file phải đẩy lên Google Drive, qua `DocumentIndexWorker` (`ScanStatus == Clean` + `FileSearchGeneration` `Ready`/`Partial`), cấm fallback đọc nóng không qua index (`REQ-AI-06`). | `REQ-AI-04`, `REQ-AI-06` |

> **Gate Decision:** **`PASSED (All Technical Questions Q1–Q4 RESOLVED; Chờ Human Final Review APPROVED)`**

---

## 8. Dependencies & Execution Sequence

```mermaid
flowchart TD
    G0["Gate: Human APPROVED trên Profile + SPEC + PLAN + TASKS"]
    T001["T001: Domain Entities + EF Migration<br/>(AiChatNotebook, NotebookFile, Thread, Message)"]
    T002["T002: CheckManyCleanOnlyAsync + NotebookContextRetriever<br/>(Qdrant MatchAny FileIds + FileTextChunks)"]
    T003["T003: services/ai-chat Sidecar<br/>(FastAPI + X-Internal-Secret + Ollama qwen2.5:3b)"]
    T004["T004: Infra Adapter<br/>(HttpAiChatService + DI ValidateOnStart)"]
    T005["T005: Application CQRS Handlers<br/>(Notebook/Source/Thread CRUD + Chat Stream + Audit)"]
    T006["T006: AiChatController + Rate Limit<br/>(/api/ai/notebooks/... SSE)"]
    T007["T007: Kong Gateway + Docker Compose<br/>(dms-ai-stream 300s + compose.local/search-read)"]
    T008["T008: Frontend Notebook UI & SSE API<br/>(Cloud-DMS-FE/src/features/ai-chat)"]
    T009["T009: Frontend Drive/Shared Integration<br/>(Thả/chọn nhiều file vào Notebook + chặn chưa Clean)"]
    T010["T010: Security, IDOR, Multi-file & ZIP Tests<br/>(BE Unit/Security + FE lint/test/build)"]

    G0 --> T001
    G0 --> T003
    T001 --> T002
    T002 --> T004
    T003 --> T004
    T001 --> T005
    T002 --> T005
    T004 --> T005
    T005 --> T006
    T006 --> T007
    T006 --> T008
    T008 --> T009
    T007 --> T010
    T009 --> T010
```

---

## 9. Technical Risks & Mitigations

1. **Tài nguyên CPU/RAM khi chạy đồng thời `Cloud-DMS` stack và `Ollama qwen2.5:3b`:**
   - *Mitigation:* Giới hạn concurrency của `ai-chat` (1–2 stream đồng thời trên CPU), `MaxContextChunks = 8`, `AbortController` hủy tức thì, khuyến nghị RAM >= 16 GB.
2. **Đóng gói ZIP nhiều file (`ArchiveKind = 'folder' | 'batch'`) hoặc nhiều file trong Notebook làm loãng context:**
   - *Mitigation:* Dùng Hybrid Qdrant + Keyword scoring theo `FileIds` trong Notebook để chỉ chọn tối đa 8 chunks liên quan nhất (hoặc trải đều chunk đại diện khi hỏi tổng quan), mỗi citation gắn rõ `fileName` và `location` (ví dụ `hopdong.pdf#page:2`).
3. **Ngắt kết nối SSE giữa chừng do Kong timeout (60s):**
   - *Mitigation:* Tách route `dms-ai-stream` (`read_timeout: 300000`), đặt `X-Accel-Buffering: no`, `Cache-Control: no-store`, flush ngay các event đầu (`thread`, `warnings`, `citations`).
4. **Môi trường Windows dev không chạy được `pdftotext` trong `bwrap`:**
   - *Mitigation:* Vì quy tắc bắt buộc cắt chunk trước khi hỏi (không ngoại lệ fallback), toàn bộ API/Worker khi thử nghiệm file PDF **phải chạy qua Docker Linux (`deploy/Start-Local.ps1` / `deploy/api/Dockerfile`)** để `bwrap` + `pdftotext` hoạt động và tạo `FileTextChunks`.

---

## 10. Questions for Human Reviewer (ALL RESOLVED)

### Q1: Nơi lưu trữ Sổ tay & Lịch sử hội thoại (`AiChatNotebook`, `AiChatThread`, `AiChatMessage`) — `RESOLVED`
- **Quyết định của Human (2026-12-02):** Lưu trong **MySQL (`Cloud-DMS` `AppDbContext`)** qua EF Core Migration `AddAiChatNotebooks`, giữ container `ai-chat` stateless (`read_only: true`).
- **Trạng thái:** `RESOLVED BY HUMAN`

### Q2: Cơ chế Fallback bóc PDF trực tiếp từ Google Drive khi chưa cắt chunk — `RESOLVED`
- **Quyết định của Human (2026-12-02):** **TỪ CHỐI FALLBACK — KHÔNG NGOẠI LỆ.** File bắt buộc phải được đẩy lên Google Drive, qua worker quét ClamAV (`Clean`) và cắt chunk (`FileTextChunks` + `Qdrant`) xong thì mới được hỏi AI (`REQ-AI-06`).
- **Trạng thái:** `RESOLVED BY HUMAN`

### Q3: Hành vi khi người dùng chọn 1 `FileEntry` dạng gói nhiều file (`ArchiveKind = 'folder' | 'batch'`) — `RESOLVED`
- **Quyết định của Human (2026-12-02):** **Đọc từng file con cụ thể.** Khi nguồn thuộc gói `folder`/`batch`, bắt buộc mở `ArchiveBrowser` chọn từng `ArchiveMemberId` cụ thể; `AiChatNotebookFile` lưu thêm `ArchiveMemberId?` + `TargetMemberKey` (non-null sentinel cho MySQL unique index) và `NotebookContextRetriever` lọc `FileTextChunks` theo `Location` của `member.Path`.
- **Trạng thái:** `RESOLVED BY HUMAN`

### Q4: Cách chạy Ollama trong Docker Compose — `RESOLVED`
- **Quyết định của Human (2026-12-02):** Chọn **Cách 1** trước (`deploy/compose.local.yml` trỏ `OLLAMA_BASE_URL=http://host.docker.internal:11434` ra Ollama Windows cho nhẹ máy lúc code; `deploy/compose.search-read.yml` deploy chạy container `ollama` nội bộ `http://ollama:11434`). Sau khi hệ thống chạy ổn định sẽ chuyển `compose.local.yml` sang **Cách 2** (chạy container `ollama` trong Docker).
- **Trạng thái:** `RESOLVED BY HUMAN`

---

## 11. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** `.sdd/features/ai-chat-integration/PLAN.md` (v1.1.0 — Strict Index-First Designated-Files AI Notebook)
- **Recommendation:** Phê duyệt `PLAN.md` v1.1.0 với đầy đủ 4 quyết định đã chốt (`Q1`: MySQL, `Q2`: Không fallback — bắt buộc cắt chunk xong mới hỏi, `Q3`: Đọc từng file con `ArchiveMemberId` cho gói `folder`/`batch`, `Q4`: Ollama Cách 1 rồi chuyển Cách 2 sau khi ổn định) để khóa kiến trúc và bắt đầu triển khai `TASKS.md`.
- **Evidence:** Đã đối chiếu Performance & Security Gate với 4 skill audit (`efcore-performance-reviewer`, `api-security-auditor`, `sql-performance-tuner`, `security-audit`/`AI-AND-LLM.md`) và các test kiến trúc hiện hữu.
- **Risks and assumptions:** Không còn câu hỏi mở nào; chạy API/Worker trong Docker Linux để PDF được bóc qua `bwrap`; đảm bảo RAM >= 16 GB khi chạy full stack cùng `qwen2.5:3b`.
- **Alternatives considered:** Đọc toàn gói `folder`/`batch` hoặc đọc nóng khi chưa chunk (đã loại bỏ theo chỉ đạo Human).
- **Required human decision:** Human Reviewer ghi `APPROVED` cho `.sdd/architecture-profile.md`, `SPEC.md`, `PLAN.md`, và `TASKS.md` để mở khóa giai đoạn thực thi code (`T001` & `T003`).

### Human Final Review
- **Status:** `APPROVED`
- **Decision:** Phê duyệt PLAN.md v1.1.0 (gồm Q1–Q4 đã chốt) theo chỉ đạo trực tiếp của Project Owner.
- **Reviewer:** Human Project Owner
- **Reviewed at:** 2026-12-02T15:53:17+07:00
- **Follow-up:** Thực thi T001–T010 theo TASKS.md.
