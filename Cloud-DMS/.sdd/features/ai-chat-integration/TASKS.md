# SDD Phase 3: Task Decomposition — Designated-Files AI Notebook Assistant (`ai-chat-integration`)

- **Feature Slug:** `ai-chat-integration`
- **Module:** `Core Document Management / AI Notebook Retrieval & Q&A Subsystem`
- **Version:** `1.1.0`
- **Status:** `APPROVED`
- **Spec Reference:** `.sdd/features/ai-chat-integration/SPEC.md` (`v1.1.0` — `DRAFT`)
- **Plan Reference:** `.sdd/features/ai-chat-integration/PLAN.md` (`v1.1.0` — `PENDING HUMAN REVIEW`)
- **Profile Reference:** `.sdd/architecture-profile.md` (`ai-chat-integration` v1.0.0 — `PENDING HUMAN REVIEW`)

> **Governance Gate:** Các task `T001`–`T010` **chỉ được thực thi qua `/add-execute`** sau khi Human Reviewer có thẩm quyền đã ghi `APPROVED` trên `.sdd/architecture-profile.md`, `SPEC.md`, `PLAN.md` (`Q1`–`Q4` đều đã chốt), và `TASKS.md` này.

---

## 1. Execution Status Matrix

| Task ID | Tên tác vụ | Layer / Phân hệ | Trạng thái | Phụ thuộc (`blockedBy`) | Sizing |
| :--- | :--- | :--- | :---: | :--- | :--- |
| **T001** | Domain Entities & MySQL Schema (`AiChatNotebook`, `NotebookFile + ArchiveMemberId`, `Thread`, `Message`) | Domain & Infrastructure | `[ ]` | `none` | `within-guideline` (3.0h) |
| **T002** | `CheckManyCleanOnlyAsync`, `IAiChatService` & Notebook Context Retriever (`Qdrant MatchAny`) | Application, Auth & Search | `[ ]` | `T001` | `within-guideline` (4.0h) |
| **T003** | Refactor `AI_chat` thành `services/ai-chat` FastAPI + Ollama (`qwen2.5:3b`) | Sidecar (Python) & Docker | `[ ]` | `none` | `within-guideline` (3.5h) |
| **T004** | `HttpAiChatService` (`AiChatOptions`) & DI `ValidateOnStart` | Infrastructure & DI | `[ ]` | `T002`, `T003` | `within-guideline` (2.5h) |
| **T005** | CQRS Commands/Queries cho Notebook, Sources, Threads & Chat Stream | Application (MediatR) | `[ ]` | `T001`, `T002`, `T004` | `within-guideline` (4.0h) |
| **T006** | `AiChatController` (SSE Streaming) & Rate Limit `"ai-chat"` | API | `[ ]` | `T005` | `within-guideline` (2.5h) |
| **T007** | Kong Gateway (`dms-ai-stream`) & Docker Compose / Env Templates | Gateway & Deploy | `[ ]` | `T003`, `T006` | `within-guideline` (2.5h) |
| **T008** | Frontend AI Notebook Workspace, SSE Client & Citation UI (`Cloud-DMS-FE`) | Frontend | `[ ]` | `T006` | `within-guideline` (4.0h) |
| **T009** | Tích hợp Chọn/Thả nhiều file từ Drive & Upload mới vào Notebook (`Cloud-DMS-FE`) | Frontend | `[ ]` | `T008` | `within-guideline` (3.5h) |
| **T010** | Kiểm thử Bảo mật (IDOR, `CleanOnly`, TOCTOU, Multi-file), Google Drive ZIP & E2E | QA & Verification | `[ ]` | `T007`, `T009` | `within-guideline` (4.0h) |

---

## 2. Atomic Task Records

### T001 — Domain Entities & Persistence Migration cho AI Notebook
- **Intent reference:** `Intent Packet WHAT/DoD`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-01`, `#REQ-AI-11`, `#NFR-SEC-02`
- **Input and expected outcome:**
  - *Input:* `AppDbContext` chưa có bảng lưu Notebook, nguồn tệp chỉ định, đoạn chat và tin nhắn gắn theo `(TenantId, UserId)`.
  - *Expected Outcome:*
    - Tạo 4 entity thuần ở `CleanArchCqrs.Domain/Entities/`: `AiChatNotebook.cs`, `AiChatNotebookFile.cs` (gồm `FileId`, `ArchiveMemberId?`, `TargetMemberKey`, `MemberPathSnapshot?`), `AiChatThread.cs`, `AiChatMessage.cs`.
    - Thêm `DbSet` tương ứng vào `IApplicationDbContext.cs` và `AppDbContext.cs`.
    - Tạo EF Configurations trong `Infrastructure/Persistence/Configurations/` với index `(TenantId, UserId, UpdatedAt)`, unique `(TenantId, NotebookId, FileId, TargetMemberKey)`, `(TenantId, UserId, NotebookId, UpdatedAt)`, `(TenantId, ThreadId, CreatedAt)` khớp collation MySQL Pomelo hiện tại.
    - Sinh EF Core migration `AddAiChatNotebooks`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AiChatNotebook.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AiChatNotebookFile.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AiChatThread.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AiChatMessage.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/AiChat*.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Migrations/*AddAiChatNotebooks*`
- **Owner and dependencies:** Backend Engineer (`@backend-team`); `blockedBy: none` (chờ Human chốt Q1).
- **Estimated effort:** 3.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `.NET 8`, `EF Core 8 / Pomelo MySQL` (`.sdd/architecture-profile.md`)
  - Command: `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore`
- **Scope category:** `persistence schema or business-data mutation`
- **Human checkpoint:** `required; Schema & Migration review (Q1 decision + collation check)`
- **Shared contract and sync-back:** `IApplicationDbContext`, MySQL schema; `/sdd-trace`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required; EF migration boundary & Tenant/User indexes`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T002 — `CheckManyCleanOnlyAsync`, `IAiChatService` & Notebook Context Retriever (`Qdrant MatchAny`)
- **Intent reference:** `Intent Packet WHAT/Boundaries`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-03`, `#REQ-AI-04`, `#REQ-AI-05`, `#REQ-AI-06`, `#REQ-AI-07`, `#NFR-PERF-01`
- **Input and expected outcome:**
  - *Input:* `IFileAccessService.CheckManyAsync` dùng `CleanOrTooLargeToScan` (không chặn `TooLargeToScan`); `SearchRequest` và `QdrantVectorSearchService` chưa hỗ trợ lọc theo danh sách `FileIds`.
  - *Expected Outcome:*
    - Thêm `CheckManyCleanOnlyAsync(FileAccessContext context, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)` vào `IFileAccessService.cs` & triển khai trong `FileAccessService.cs` bằng `CheckBatchAsync(..., PermissionNames.FileRead, FileScanGate.CleanOnly, ct)`.
    - Thêm `IAiChatService.cs` (`StreamChatAsync`).
    - Mở rộng `SearchRequest` (`FileContracts.cs`) thêm `IReadOnlyCollection<Guid>? FileIds = null` ở cuối và cập nhật `QdrantVectorSearchService.Filter(...)` hỗ trợ `match: { any = ... }` khi `FileIds` khác rỗng.
    - Tạo `AiChatContracts.cs` và `NotebookContextRetriever.cs`: kiểm quyền batch `CheckManyCleanOnlyAsync`, nạp metadata + `ArchiveMembers` + `FileSearchGeneration` bằng LINQ JOIN `AsNoTracking()`, **chặn cứng `409 AI_FILE_INDEX_NOT_READY` / `422 AI_NO_EXTRACTABLE_TEXT` nếu tệp chưa cắt chunk xong** (`REQ-AI-06`), lọc đúng `FileTextChunks` theo `member.Path` khi có `ArchiveMemberId` (Q3), lấy tối đa `MaxContextChunks` (mặc định 8) kết hợp Qdrant + MySQL keyword/ordinal kèm tên file & `FileMetadata`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IFileAccessService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Authorization/FileAccessService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IAiChatService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Common/Models/Files/FileContracts.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/QdrantVectorSearchService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/DTOs/AiChatContracts.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Services/NotebookContextRetriever.cs`
- **Owner and dependencies:** Backend Engineer (`@backend-team`); `blockedBy: T001`.
- **Estimated effort:** 4.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `.NET 8`, `QdrantVectorSearchService`, `IFileAccessService`
  - Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
- **Scope category:** `shared/public contract`
- **Human checkpoint:** `required; CheckManyCleanOnlyAsync & Qdrant MatchAny filter review`
- **Shared contract and sync-back:** `IFileAccessService`, `SearchRequest`; `/sdd-trace`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T003 — Refactor `AI_chat` thành Internal Sidecar `services/ai-chat` (FastAPI + Ollama `qwen2.5:3b`)
- **Intent reference:** `Intent Packet WHAT/DoD`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-08`, `#REQ-AI-10`, `#NFR-SEC-01`, `#NFR-SEC-03`
- **Input and expected outcome:**
  - *Input:* `d:\Ky 9\AI_chat\` chạy độc lập, mở `CORS *`, không auth.
  - *Expected Outcome:*
    - Tạo `Cloud-DMS/services/ai-chat/` gồm `app.py`, `prompt_builder.py` (tách `SystemMessage` và đánh dấu nguồn từng file trong `[NGỮ CẢNH TÀI LIỆU]`), `requirements.txt`, `tests/test_ai_chat.py`, và `Cloud-DMS/deploy/ai-chat/Dockerfile` (non-root, read-only).
    - Xác thực `X-Internal-Secret` bắt buộc (>= 32 chars, `hmac.compare_digest`), giới hạn concurrency bằng `asyncio.Semaphore`, cung cấp `GET /health` và `POST /internal/chat/stream` (stateless, không đụng Drive/disk).
- **Layer and file boundary:**
  - `Cloud-DMS/services/ai-chat/*`
  - `Cloud-DMS/deploy/ai-chat/Dockerfile`
- **Owner and dependencies:** AI / Python Engineer (`@ai-team`); `blockedBy: none` (chạy song song với `T001`).
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `Python 3.11+`, `FastAPI`, `langchain-ollama` (`qwen2.5:3b`)
  - Command: `.\venv\Scripts\python.exe -m unittest discover -s tests` *(CONFIGURATION GAP — cập nhật `architecture-profile.md` khi có `services/ai-chat/tests/`)*
- **Scope category:** `permission, security, dependency or runtime configuration`
- **Human checkpoint:** `required; Secret check, non-root Dockerfile & prompt-role review`
- **Shared contract and sync-back:** Internal HTTP contract; cập nhật `.sdd/shared_context.md`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `parallel-owned; direct; exclusive boundary (services/ai-chat/ and deploy/ai-chat/)`

---

### T004 — Infrastructure Adapter `HttpAiChatService` & DI `ValidateOnStart`
- **Intent reference:** `Intent Packet WHAT`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-08`, `#REQ-AI-10`, `#NFR-SEC-01`
- **Input and expected outcome:**
  - *Input:* Chưa có adapter HTTP gọi `ai-chat` sidecar.
  - *Expected Outcome:*
    - Tạo `AiChatOptions.cs` (`Endpoint`, `SharedSecret`, `TimeoutSeconds`, `OllamaModel`, `MaxContextChunks`, `MaxFilesPerNotebook`).
    - Tạo `HttpAiChatService.cs : IAiChatService` (`SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }`, `X-Internal-Secret`, parse SSE stream, hủy qua `CancellationToken`, không log nội dung prompt/file).
    - Đăng ký DI & `ValidateOnStart()` trong `DependencyInjection.cs` (khớp pattern `EmbeddingOptions`).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/AI/AiChatOptions.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/AI/HttpAiChatService.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
- **Owner and dependencies:** Backend Engineer (`@backend-team`); `blockedBy: T002, T003`.
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `.NET 8`, `SocketsHttpHandler`, `IOptions<AiChatOptions>`
  - Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
- **Scope category:** `permission, security, dependency or runtime configuration`
- **Human checkpoint:** `required; Startup validation & no-content-logging audit`
- **Shared contract and sync-back:** `AiChat__Endpoint`, `AiChat__SharedSecret`; `/sdd-trace`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T005 — Application CQRS Handlers cho Notebook, Sources, Threads & Chat Stream
- **Intent reference:** `Intent Packet WHAT`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-01..04`, `#REQ-AI-08..11`
- **Input and expected outcome:**
  - *Input:* Chưa có MediatR Commands/Queries quản lý Sổ tay, gắn/gỡ danh sách file chỉ định, quản lý thread và stream chat.
  - *Expected Outcome:*
    - `CreateNotebookCommand`, `RenameNotebookCommand`, `DeleteNotebookCommand`, `GetNotebooksQuery`.
    - `AddNotebookSourcesCommand` (nhận `sources: [{ fileId, archiveMemberId? }]`, kiểm tra `MaxFilesPerNotebook`, `CheckManyCleanOnlyAsync`, và bắt buộc `archiveMemberId` hợp lệ khi `ArchiveKind is "folder" or "batch"` theo Q3 — trả `400 ARCHIVE_MEMBER_REQUIRED` nếu thiếu, `403 AI_FILE_NOT_CLEAN` nếu chưa `Clean`, `404` nếu không có quyền/khác Tenant), `RemoveNotebookSourceCommand`, `GetNotebookSourcesQuery`.
    - `CreateAiThreadCommand`, `DeleteAiThreadCommand`, `GetAiThreadsQuery`, `GetAiMessagesQuery`.
    - `StreamNotebookAiChatCommand` + Validator (`query` `1..1000` chars): chạy `NotebookContextRetriever` -> `AssertStillValidAsync` -> stream `IAiChatService.StreamChatAsync` -> lưu `AiChatMessage` (`IsAborted` nếu hủy) -> ghi `AuditLog` (`Action = "AiNotebookQueried"`, không chứa prompt/text).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Commands/*`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/AiChat/Queries/*`
- **Owner and dependencies:** Backend Engineer (`@backend-team`); `blockedBy: T001, T002, T004`.
- **Estimated effort:** 4.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `.NET 8`, `MediatR`, `FluentValidation`
  - Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
- **Scope category:** `persistence schema or business-data mutation`
- **Human checkpoint:** `required; TOCTOU AssertStillValidAsync & AuditLog hygiene check`
- **Shared contract and sync-back:** CQRS handlers & DTO contracts; `/sdd-trace`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T006 — API Controller `AiChatController` (SSE) & Rate Limiting Policy
- **Intent reference:** `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-01`, `#REQ-AI-08..10`, `#REQ-AI-12`, `#NFR-PERF-02`
- **Input and expected outcome:**
  - *Input:* API chưa có route `/api/ai/...` và chưa có rate limit `"ai-chat"`.
  - *Expected Outcome:*
    - Tạo `AiChatController.cs` (`[Route("api/ai")]`, `[Authorize(Policy = "file.read")]`), cung cấp đủ endpoints Notebook, Sources, Threads và `POST /api/ai/notebooks/{notebookId:guid}/chat/stream` (`[EnableRateLimiting("ai-chat")]`, headers `text/event-stream`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Accel-Buffering: no`).
    - Cập nhật `Program.cs` thêm `"ai-chat"` rate-limiting policy (`RateLimiting:AiChatPerMinute`, mặc định 10).
    - Giữ nguyên `FilesController.RetiredContentViewer` (`410 CONTENT_VIEWER_REMOVED`).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.API/Controllers/AiChatController.cs`
  - `Cloud-DMS/src/CleanArchCqrs.API/Program.cs`
- **Owner and dependencies:** Backend Engineer (`@backend-team`); `blockedBy: T005`.
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `.NET 8`, `ASP.NET Core RateLimiting`, `KongTokenAuthenticationHandler`
  - Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore --filter "FullyQualifiedName~EndpointAuthorizationCoverageTests|FullyQualifiedName~RetiredContentViewerTests"`
- **Scope category:** `shared/public contract`
- **Human checkpoint:** `required; Authorization coverage & error sanitization check`
- **Shared contract and sync-back:** Public HTTP SSE API; cập nhật `.sdd/shared_context.md`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T007 — Kong Gateway (`dms-ai-stream`) & Docker Compose / Env Templates
- **Intent reference:** `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-08`, `#NFR-SEC-01`, `#NFR-PERF-01`
- **Input and expected outcome:**
  - *Input:* `Gateway/kong.yml.template` dùng `read_timeout: 60000`; Compose & env template chưa khai báo `ai-chat`, `AiChat__Endpoint`, `AiChat__SharedSecret`.
  - *Expected Outcome:*
    - Thêm service `dms-ai-stream` vào `Gateway/kong.yml.template` cho route `~/api/ai/notebooks/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/chat/stream$` (`POST`, `regex_priority: 10`, `read_timeout: 300000`, `jwt` plugin `auth_key`, pass `KongTemplateTests`).
    - Thêm service `ai-chat` (mạng internal) + `AiChat__Endpoint`, `AiChat__SharedSecret` vào `deploy/compose.local.yml` (`OLLAMA_BASE_URL=http://host.docker.internal:11434` cho Phase 1 dev theo Q4), `deploy/compose.search-read.yml` (thêm service `ollama` nội bộ + `OLLAMA_BASE_URL=http://ollama:11434`), `deploy/search-read.env.example`, và non-secret dev config trong `appsettings.Development.json`. *(Giai đoạn 2 sau khi ổn định sẽ nâng cấp `compose.local.yml` sang container `ollama`).*
- **Layer and file boundary:**
  - `Cloud-DMS/Gateway/kong.yml.template`
  - `Cloud-DMS/deploy/compose.local.yml`
  - `Cloud-DMS/deploy/compose.search-read.yml`
  - `Cloud-DMS/deploy/search-read.env.example`
  - `Cloud-DMS/src/CleanArchCqrs.API/appsettings.Development.json`
- **Owner and dependencies:** DevOps / Backend Engineer (`@backend-team`); `blockedBy: T003, T006`.
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `Kong 3.0 template`, `Docker Compose`, `KongTemplateTests`
  - Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore --filter FullyQualifiedName~KongTemplateTests`
- **Scope category:** `permission, security, dependency or runtime configuration`
- **Human checkpoint:** `required; Zero-secret check & Kong route regex/timeout review`
- **Shared contract and sync-back:** `.sdd/architecture-profile.md`, deploy env contract
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T008 — Frontend AI Notebook Workspace, SSE Client & Citation UI (`Cloud-DMS-FE`)
- **Intent reference:** `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-08`, `#REQ-AI-11`, `#REQ-AI-12`, `#NFR-SEC-03`
- **Input and expected outcome:**
  - *Input:* `AI_chat/frontend/src/` là React JS Notebook 3 cột gọi `/api/chat/stream` không auth; `Cloud-DMS-FE` dùng TypeScript + Tailwind + Bearer auth.
  - *Expected Outcome:*
    - Cập nhật `Cloud-DMS-FE/src/api/endpoints.ts` thêm các route `AI.*` (`/ai/notebooks`, `/ai/notebooks/:id/sources`, `/ai/notebooks/:id/threads`, `/ai/notebooks/:id/chat/stream`).
    - Tạo `Cloud-DMS-FE/src/features/ai-chat/`:
      - `types/aiChat.types.ts`, `api/aiChatApi.ts` (`fetch` SSE + Bearer token + `AbortController`).
      - Chuyển thể các component từ `AI_chat/frontend/src/components/` sang TypeScript + Tailwind (`AiNotebookView.tsx`, `NotebookSourcesPanel.tsx`, `AiChatArea.tsx`, `AiChatInput.tsx`, `AiCitationsList.tsx`) theo bố cục 3 cột (Sidebar Sổ tay/Đoạn chat + Danh sách file nguồn trong Sổ tay + Khung chat & Trích dẫn).
      - Render đầu ra LLM an toàn (không dùng `dangerouslySetInnerHTML`, chặn HTML thô và `javascript:` URI).
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/api/endpoints.ts`
  - `Cloud-DMS-FE/src/features/ai-chat/*`
- **Owner and dependencies:** Frontend Engineer (`@frontend-team`); `blockedBy: T006`.
- **Estimated effort:** 4.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `React 19`, `TypeScript`, `Vite`, `Tailwind CSS`
  - Command: `npm --prefix Cloud-DMS-FE run lint && npm --prefix Cloud-DMS-FE run build`
- **Scope category:** `none`
- **Human checkpoint:** `required; Client-side XSS / safe rendering & ZIP-05 compliance review`
- **Shared contract and sync-back:** BE <-> FE SSE schema; `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `parallel-owned; direct; exclusive boundary`

---

### T009 — Tích hợp Chọn/Thả Nhiều File từ Drive & Upload Mới vào Notebook (`Cloud-DMS-FE`)
- **Intent reference:** `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-01`, `#REQ-AI-03`, `#REQ-AI-04`
- **Input and expected outcome:**
  - *Input:* Chưa có luồng chọn nhiều file từ My Drive / Shared / Department Shared hoặc nút "Hỏi AI" trên Drive đưa vào Sổ tay.
  - *Expected Outcome:*
    - Thêm modal/picker `SelectDriveFilesModal.tsx` cho phép chọn nhiều tệp `Clean` từ My Drive, File được chia sẻ, hoặc Kho chung phòng ban để gắn vào Notebook; với item gói `ArchiveKind = 'folder' | 'batch'`, mở cây thành viên (`GET /api/files/{id}/archive` giống `ArchiveBrowser`) để chọn từng file con cụ thể (`ArchiveMemberId`) theo Q3; hiển thị trạng thái bị khóa cho các tệp `Pending`/`Infected`/`TooLargeToScan` hoặc chưa index xong.
    - Hỗ trợ kéo-thả tệp từ máy tính vào Notebook thông qua luồng upload ZIP chuẩn của `Cloud-DMS` (`driveApi.uploadFiles` / `uploadSelection`) và chỉ gắn vào Notebook khi backend xác nhận upload thành công & `Clean`.
    - Thêm lối vào **"Trợ lý AI Notebook"** trong `UserPortal` / `DriveView.tsx` / `SharedFilesView.tsx` (kèm chọn nhanh tệp đang bấm "Hỏi AI" để tạo/thêm vào Notebook) và viết Vitest unit tests.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/ai-chat/components/SelectDriveFilesModal.tsx`
  - `Cloud-DMS-FE/src/features/user/UserPortal.tsx`
  - `Cloud-DMS-FE/src/features/user/views/DriveView.tsx`
  - `Cloud-DMS-FE/src/features/user/views/SharedFilesView.tsx`
  - `Cloud-DMS-FE/src/features/ai-chat/**/*.test.tsx`
- **Owner and dependencies:** Frontend Engineer (`@frontend-team`); `blockedBy: T008`.
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Binding: `React 19`, `Vitest`, `TypeScript`
  - Command: `npm --prefix Cloud-DMS-FE run lint && npm --prefix Cloud-DMS-FE run test && npm --prefix Cloud-DMS-FE run build`
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

### T010 — Kiểm thử Bảo mật (IDOR, `CleanOnly`, TOCTOU, Multi-file), Google Drive ZIP & Full Verification
- **Intent reference:** `Intent Packet Definition of Done`, `@ears .sdd/features/ai-chat-integration/SPEC.md#REQ-AI-01..12`
- **Input and expected outcome:**
  - *Input:* Các module BE (`T001`–`T007`), Python sidecar (`T003`), và FE (`T008`–`T009`) đã hoàn tất code.
  - *Expected Outcome:*
    - Viết và chạy bộ kiểm thử xUnit trong `CloudDms.UnitTests` & `CloudDms.SecurityTests`:
      1. Pass `EndpointAuthorizationCoverageTests`, `LayerDependencyTests`, `RetiredContentViewerTests`, `KongTemplateTests`.
      2. Chặn `Pending`, `Infected`, `TooLargeToScan` trả `403 AI_FILE_NOT_CLEAN` cả khi gắn nguồn lẫn lúc chat (kể cả khi Tenant bật `AllowUnscannedLargeFileDownload = true`).
      3. Chặn cross-tenant & truy cập Notebook/Thread của user khác trả `404`.
      4. Xác minh thu hồi quyền share trên 1 file trong Notebook (TOCTOU): loại file bị thu hồi ngay và `AssertStillValidAsync` bảo vệ biên đọc.
      5. Xác minh Notebook Scope Isolation: file không nằm trong Notebook tuyệt đối không bao giờ xuất hiện trong ngữ cảnh gửi cho `ai-chat`.
      6. Xác minh **Strict Index-First (`REQ-AI-06`)**: tệp `Clean` chưa cắt chunk (`ActiveSearchGenerationId == null`) bị chặn trả `409 AI_FILE_INDEX_NOT_READY`, không có ngoại lệ gọi Google Drive đọc nóng; không log nội dung file/prompt.
    - Chạy đủ bộ verify đã approved trên BE, FE và lập báo cáo post-code review tại `.sdd/reviews/post-code-ai-chat-integration.md`.
- **Layer and file boundary:**
  - `Cloud-DMS/tests/CloudDms.UnitTests/Files/AiChatTests.cs`
  - `Cloud-DMS/tests/CloudDms.SecurityTests/AiChatSecurityTests.cs`
  - `.sdd/reviews/post-code-ai-chat-integration.md`
- **Owner and dependencies:** QA / Security Engineer (`@backend-team`); `blockedBy: T007, T009`.
- **Estimated effort:** 4.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore
  dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore
  dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore
  dotnet test Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj --configuration Release --no-restore
  npm --prefix Cloud-DMS-FE run lint
  npm --prefix Cloud-DMS-FE run test
  npm --prefix Cloud-DMS-FE run build
  ```
- **Scope category:** `none`
- **Human checkpoint:** `required; Final Security/E2E Sign-off & Post-code review approval`
- **Shared contract and sync-back:** `/sdd-trace`, `/sdd-sync`, `.sdd/reviews/post-code-ai-chat-integration.md`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `sequential-handoff; direct; exclusive boundary`

---

## 3. Dependency & Execution Order Graph

```mermaid
flowchart LR
    T001 --> T002
    T001 --> T005
    T002 --> T004
    T002 --> T005
    T003 --> T004
    T003 --> T007
    T004 --> T005
    T005 --> T006
    T006 --> T007
    T006 --> T008
    T008 --> T009
    T007 --> T010
    T009 --> T010
```

---

## 4. Delivery Risk & Mitigation Matrix

| Task ID | Rủi ro triển khai | Biện pháp giảm thiểu | Checkpoint |
| :--- | :--- | :--- | :--- |
| **T001** | EF Core MySQL GUID collation mismatch gây lỗi FK khi migrate thật. | Đối chiếu cấu hình bảng `FileEntries` / `Tenants` (`ascii_general_ci` / `char(36)`) trước khi sinh migration. | Schema review |
| **T002** | Dùng nhầm `CheckManyAsync` (`CleanOrTooLargeToScan`) làm lọt file `TooLargeToScan` vào Notebook. | Bắt buộc viết và dùng `CheckManyCleanOnlyAsync` (`FileScanGate.CleanOnly`) có unit test kiểm chứng riêng. | Security review |
| **T002–T004** | Chưa chạy được PDF extraction trên Windows dev nếu không bật Docker Linux `bwrap`. | Chạy stack qua `deploy/Start-Local.ps1` (Docker Linux) để `DocumentIndexWorker` bóc PDF và cắt chunk hợp lệ trước khi hỏi AI (`REQ-AI-06`). | Index readiness test |
| **T006–T007** | Kong ngắt kết nối SSE sau 60s hoặc `KongTemplateTests` fail do pattern route. | Tách service `dms-ai-stream` (`read_timeout: 300000`), kiểm bằng `KongTemplateTests`. | `KongTemplateTests` |
| **T008** | XSS qua Markdown output của LLM khi 1 file trong Notebook chứa payload độc hại. | Render plain text / safe Markdown sanitizer không cho phép raw HTML hay `javascript:` URL. | FE Security review |

---

## 5. Current Handoff State

- **Active Phase:** Đã cập nhật Spec/Plan/Tasks sang mô hình **Strict Index-First Designated-Files AI Notebook** với toàn bộ quyết định `Q1`–`Q4` đã chốt, chờ Human Final Review Gate.
- **Blocked By:** Human Final Review `PENDING` trên `.sdd/architecture-profile.md`, `SPEC.md`, `PLAN.md`, và `TASKS.md`.
- **Eligible Execution Command (chỉ sau khi tất cả artifact trên đạt `APPROVED`):** `/add-execute --feature=ai-chat-integration --all` (hoặc từng task từ `T001` và `T003`).

---

## 6. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** `.sdd/features/ai-chat-integration/TASKS.md` (v1.1.0 — `T001` đến `T010`)
- **Recommendation:** Phê duyệt danh sách 10 task nguyên tử (`T001`–`T010`) với đầy đủ 4 quyết định `Q1`–`Q4` đã chốt (`Q1`: MySQL, `Q2`: Strict Index-First không ngoại lệ, `Q3`: Chọn từng file con `ArchiveMemberId` cho gói `folder`/`batch`, `Q4`: Ollama `host.docker.internal:11434` ở dev -> container `ollama` ở deploy và giai đoạn 2), giữ ranh giới sạch giữa `Cloud-DMS`, `services/ai-chat`, `Gateway`, `deploy`, và `Cloud-DMS-FE`.
- **Evidence:** Mỗi task đều ánh xạ 1-1 tới `@ears REQ-AI-XXX`, bổ sung `CheckManyCleanOnlyAsync` chống lọt `TooLargeToScan`, loại bỏ hoàn toàn on-demand extraction fallback, giữ nguyên `EndpointAuthorizationCoverageTests`, `LayerDependencyTests`, `KongTemplateTests`, và `RetiredContentViewerTests`.
- **Risks and assumptions:** Lệnh test Python cho `T003` đang ở `CONFIGURATION GAP` cho tới khi `services/ai-chat/tests/` được khởi tạo; chạy API/Worker trong Docker Linux để file PDF được bóc và cắt chunk qua `bwrap`.
- **Alternatives considered:** Cho phép đọc nóng từ Google Drive khi chưa cắt chunk hoặc đọc trùm cả gói `folder`/`batch` (đã loại bỏ theo chỉ đạo Human).
- **Required human decision:** Human Reviewer ghi `APPROVED` cho `.sdd/architecture-profile.md`, `SPEC.md`, `PLAN.md`, và `TASKS.md` để bắt đầu triển khai code (`T001` & `T003`).

### Human Final Review
- **Status:** `APPROVED`
- **Decision:** Phê duyệt TASKS.md v1.1.0 (T001–T010) theo chỉ đạo trực tiếp của Project Owner.
- **Reviewer:** Human Project Owner
- **Reviewed at:** 2026-12-02T15:53:17+07:00
- **Follow-up:** Bắt đầu thực thi tuần tự T001, T003 -> T010.
