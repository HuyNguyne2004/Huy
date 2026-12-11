# Architecture Profile — Cloud-DMS & Feature Extensions

Scope (cập nhật 2026-12-11): thêm delta `ai-minio-integration` (Index-on-Attach, `DocumentIndex__Mode`, `AiChat__MaxFileBytes`, lệnh verify), đã APPROVED. Preserves the existing approved local correction `INV-RESEND-SYNC-1` plus approved verification commands for `file-retention-lifecycle` / `offboard-employee`, and adds **proposed (PENDING HUMAN REVIEW)** technology bindings, environment variables, and verification commands for `ai-chat-integration`.

## Repository evidence and approved bindings (Baseline — APPROVED)

- Runtime: .NET 8 target in the existing API/application/infrastructure/test project manifests. Installed SDK reported 10.0.401; using it does not change project target frameworks.
- Architecture: existing Clean Architecture, CQRS/MediatR and application ports; no new package or project reference without explicit feature approval below.
- Persistence: existing EF Core/Pomelo MySQL, `AppDbContext`, authorization coordinator transaction, identity/authorization outbox. Existing scope publication owns Redis writes.
- Identity: separate Auth service and DMS; retain mTLS, version checks, and fail-closed activation. No readiness bypass.
- Test binding: existing xUnit/Moq/FluentAssertions/EF InMemory project `tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj` and `tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`.
- Runtime integration evidence: existing MySQL/Redis Docker fixtures and integration project. Running a new integration command/environment remains separately reviewable, as stated in the approved packet; no production test fixture is authorized.
- Constraints: `constraints/global.md`, `constraints/business.md`, `constraints/safety.md`, summarizing the existing locked Constitution and current security contracts.

## Feature Extension: `ai-chat-integration` (v1.0.0 — PENDING HUMAN REVIEW)

- **AI Sidecar Service (`ai-chat`)**:
  - Runtime: Python 3.11+ / FastAPI + Uvicorn internal stateless generation sidecar adapted from `AI_chat/` into `Cloud-DMS/services/ai-chat/` (deployable via `Cloud-DMS/deploy/ai-chat/Dockerfile`, non-root, read-only rootfs).
  - Network & Auth Boundary: bound exclusively to internal Docker network (`backend` / `search-internal`, `internal: true`), never exposed directly to browser or Kong public routes; authenticates callers via `X-Internal-Secret` (`INTERNAL_SHARED_SECRET`, minimum 32 chars, matching `services/embedding/server.py` pattern).
  - LLM Engine: Self-hosted local **Ollama** running `qwen2.5:3b` (`temperature <= 0.1`), configured via `OLLAMA_BASE_URL` on `ai-chat`:
    - Phase 1 Dev (`deploy/compose.local.yml`): `http://host.docker.internal:11434` (host Windows Ollama for lighter dev iteration; migrates to containerized `ollama` in Phase 2 after stability verification).
    - Deploy / Production (`deploy/compose.search-read.yml`): dedicated internal `ollama` container (`http://ollama:11434` on `backend` internal network).
  - Extraction & Chunking Policy: **Index-on-Attach** (thay "Strict Index-First" theo `ai-minio-integration` D8; Human Project Owner duyệt 2026-12-11, PLAN PQ1).
    - Việc đọc file (MinIO khi `Staging`, ghép mảnh qua `ChunkAggregateReader` khi `Persisted`, object đơn cho file legacy), ZIP unpacking, text extraction (`FileTextExtractor`) và chunking (`/chunk`, `/embed`) vẫn **chỉ** chạy trong `DocumentIndexWorker`.
    - Việc này chỉ chạy khi file được gắn vào Notebook (`DocumentAiIndexRequested`), hoặc khi file đã gắn mà có version mới hay đổi metadata, hoặc khi `DocumentIndex__Mode = Eager`.
    - Quét ClamAV giữ nguyên nơi hiện có: `ChunkDistributionWorker` quét file đi qua MinIO, `DocumentIndexProcessor` quét file legacy.
    - Câu hỏi AI chỉ đọc chunk đã lập chỉ mục. Không có đường đọc file "nóng" lúc chat.
- **Backend Environment & Configuration Bindings (`Cloud-DMS` — PENDING HUMAN REVIEW)**:
  - `AiChat__Endpoint`: Internal HTTP endpoint URL ending with `/` (e.g., `http://ai-chat:8002/` in Docker Compose or `http://127.0.0.1:8002/` in local dev), validated on startup via `ValidInternalEndpoint`.
  - `AiChat__SharedSecret`: Shared secret (>= 32 chars) supplied via secret store / env var (`AI_CHAT_SHARED_SECRET`), matching `INTERNAL_SHARED_SECRET` on service `ai-chat`. Must never be hardcoded or logged (`SEC-01`).
  - `AiChat__TimeoutSeconds`: Bounded inference/stream timeout (default `180`, valid range `10..600`).
  - `AiChat__OllamaModel`: Pinned Ollama model ID (`qwen2.5:3b`).
  - `AiChat__MaxContextChunks`: Maximum chunks forwarded per chat request across the notebook's designated sources (default `8`, range `1..20`).
  - `AiChat__MaxFilesPerNotebook`: Maximum designated sources (`FileId` or `(FileId, ArchiveMemberId)`) allowed in a single AI Notebook (default `20`, range `1..50`).
  - `RateLimiting__AiChatPerMinute`: Per-user rate limit for AI chat requests (default `10`, range `1..10000`).
  - `DocumentIndex__Mode` (`ai-minio-integration`, APPROVED 2026-12-11): `OnDemand` | `Eager`, mặc định `OnDemand`.
    - `OnDemand`: chỉ lập chỉ mục file đã chọn cho AI.
    - `Eager`: giữ hành vi lập chỉ mục khi upload như trước.
  - `AiChat__MaxFileBytes` (`ai-minio-integration`, APPROVED 2026-12-11): giới hạn `FileContentVersion.SizeBytes` cho AI, mặc định `26214400` (25 MiB). Vượt giới hạn thì trả `422 AI_FILE_TOO_LARGE`.
- **Gateway Binding (`Gateway/kong.yml.template` — PENDING HUMAN REVIEW)**:
  - Dedicated service/route `dms-ai-stream` for `~/api/ai/notebooks/[0-9a-fA-F-]{36}/chat/stream$` (`POST`, `jwt` plugin with `auth_key`, `read_timeout: 300000`, `write_timeout: 60000`) to prevent 60s timeout drops on CPU LLM SSE streaming while preserving strict `/internal` route rejection (`KongTemplateTests`).
- **Persistence & Retrieval Binding (PENDING HUMAN REVIEW)**:
  - Primary retrieval reuses existing `QdrantVectorSearchService` (`multilingual-e5-small`) + MySQL `FileTextChunks` + `ArchiveMembers` + `FileMetadata` scoped strictly to the Notebook's designated `FileIds` / child `ArchiveMemberIds` with verified `DocumentVersion` / `ActiveSearchGenerationId` and `FileScanGate.CleanOnly`.
  - Notebook, source-file link (`ArchiveMemberId?` + `TargetMemberKey`), chat thread & message persistence (`AiChatNotebooks`, `AiChatNotebookFiles`, `AiChatThreads`, `AiChatMessages`) in `AppDbContext` (MySQL/Pomelo EF Core migration) scoped by `(TenantId, UserId)`.
- **Frontend Binding (`Cloud-DMS-FE`)**:
  - Existing React 19 + TypeScript + Vite + Tailwind CSS; SSE streaming via `fetch` + `ReadableStream` + `AbortController` with existing Bearer auth flow.

## Approved verification commands

These exact candidates were presented in the review packet before ManhNT's implementation approval. They apply only to the previously approved scopes noted below.

- Command: `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false`
  - Status: APPROVED (Scope: `INV-RESEND-SYNC-1`)
  - Evidence: existing API manifest and review packet; ManhNT decision below.
- Command: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~InvitationLifecycleTests`
  - Status: APPROVED (Scope: `INV-RESEND-SYNC-1`)
  - Evidence: existing test manifest, `Invitations/InvitationLifecycleTests.cs`, and review packet.
- Command: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - Status: APPROVED (Scope: `INV-RESEND-SYNC-1`)
  - Evidence: existing test manifest and review packet.
- Command: `npm --prefix Cloud-DMS-FE run build`
  - Status: APPROVED
  - Scope: `file-retention-lifecycle` v3.0.0 frontend verification (typecheck + Vite build).
  - Evidence: existing `Cloud-DMS-FE/package.json` build script; Human Project Owner (@arch-board) approval on 2026-11-29.

- Command: `npm --prefix Cloud-DMS-FE run test`
  - Status: APPROVED
  - Scope: `offboard-employee` v2.0.0 frontend verification (Vitest unit tests).
  - Evidence: existing `Cloud-DMS-FE/package.json` script `"test": "vitest run"`; Human reviewer Huy approval on 2026-11-29 (PLAN v2.0.0 §8.7).
- Command: `npm --prefix Cloud-DMS-FE run lint`
  - Status: APPROVED
  - Scope: `offboard-employee` v2.0.0 frontend verification (`tsc --noEmit`).
  - Evidence: existing `Cloud-DMS-FE/package.json` script `"lint": "tsc --noEmit"`; Human reviewer Huy approval on 2026-11-29 (PLAN v2.0.0 §8.7).

### Candidate verification commands for `ai-chat-integration` (PENDING HUMAN REVIEW)

- Command: `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` full backend solution compile check.
  - Evidence: existing `Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`.
- Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` unit, architecture (`EndpointAuthorizationCoverageTests`, `LayerDependencyTests`), and Kong template (`KongTemplateTests`) verification.
  - Evidence: existing `Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`.
- Command: `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` regression tests.
  - Evidence: existing `Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`.
- Command: `dotnet test Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj --configuration Release --no-restore`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` security & isolation checks.
  - Evidence: existing `Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj`.
- Command: `npm --prefix Cloud-DMS-FE run lint`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` frontend TypeScript check.
  - Evidence: existing `Cloud-DMS-FE/package.json` (`"lint": "tsc --noEmit"`).
- Command: `npm --prefix Cloud-DMS-FE run test`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` frontend Vitest suite.
  - Evidence: existing `Cloud-DMS-FE/package.json` (`"test": "vitest run"`).
- Command: `npm --prefix Cloud-DMS-FE run build`
  - Status: PENDING HUMAN REVIEW
  - Scope: `ai-chat-integration` frontend Vite production build.
  - Evidence: existing `Cloud-DMS-FE/package.json` (`"build": "vite build"`).
- Command: `.\venv\Scripts\python.exe -m unittest discover -s tests` (or `CONFIGURATION GAP` until `Cloud-DMS/services/ai-chat/` test suite is created)
  - Status: PENDING HUMAN REVIEW (CONFIGURATION GAP)
  - Scope: `ai-chat` Python sidecar unit tests (secret validation, prompt assembly, PDF extraction fallback).
  - Evidence: `AI_chat/venv` and `AI_chat/test_smart_ingestion.py` exist; target `Cloud-DMS/services/ai-chat/tests/` does not yet exist.

### Approved verification commands for `ai-minio-integration` (APPROVED 2026-12-11, PLAN PQ2)

Human Project Owner duyệt các lệnh dưới đây, **chỉ cho scope** `ai-minio-integration` (PLAN v1.0.0 §7). Trạng thái các candidate của `ai-chat-integration` ở mục trên không đổi.

- Command: `dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln --configuration Release --no-restore`
  - Status: APPROVED (Scope: `ai-minio-integration`)
- Command: `dotnet test Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - Status: APPROVED (Scope: `ai-minio-integration`; T001–T003, T007–T009 và hồi quy `ChunkDistributionWorkerTests`, `LargeCompletionTests`)
- Command: `dotnet test Cloud-DMS/tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --configuration Release --no-restore`
  - Status: APPROVED (Scope: `ai-minio-integration`; T004–T005, `LayerDependencyTests`, `EndpointAuthorizationCoverageTests`)
- Command: `dotnet test Cloud-DMS/tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj --configuration Release --no-restore`
  - Status: APPROVED (Scope: `ai-minio-integration`; T009)
- Command: `npm --prefix Cloud-DMS-FE run lint`, `npm --prefix Cloud-DMS-FE run test`, `npm --prefix Cloud-DMS-FE run build`
  - Status: APPROVED (Scope: `ai-minio-integration`; T006)
- `CloudDms.IntegrationTests` (`DocumentLeaseIntegrationTests`, cần MySQL thật): `CONFIGURATION GAP`. Chưa có lệnh nào được duyệt, chỉ chạy khi Human duyệt riêng.

No restore, package installation, production migration, publish, live repair, or integration invocation is implicitly added if one of these checks fails.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Scope: Feature extension `ai-chat-integration` (service `ai-chat`, `AiChat__Endpoint`, `AiChat__SharedSecret`, Kong SSE route, Ollama `qwen2.5:3b`, and candidate verification commands).
- Recommendation: Approve the `ai-chat` internal sidecar bindings (`AiChat__Endpoint`, `AiChat__SharedSecret`, internal network + `X-Internal-Secret`, Ollama `qwen2.5:3b`, Kong `dms-ai-stream` route) and candidate verification commands above so `ai-chat-integration` planning and task execution can proceed cleanly under `CONSTITUTION.md`.
- Evidence: `AI_chat/api.py`, `AI_chat/smart_ingestion.py`, `Cloud-DMS/services/embedding/server.py`, `Cloud-DMS/Gateway/kong.yml.template`, `Cloud-DMS/deploy/compose.search-read.yml`, `Cloud-DMS/tests/CloudDms.UnitTests/`.
- Risks and assumptions: Running Ollama `qwen2.5:3b` alongside MySQL, Redis, ClamAV, `embedding` (`e5-small`), and Qdrant requires adequate host/container RAM (16 GB+ recommended); Python service test runner inside `Cloud-DMS/services/ai-chat/` is currently a `CONFIGURATION GAP` until T003 defines the test module.
- Alternatives considered: Allowing `ai-chat` to connect directly to Google Drive or exposing FastAPI directly to browser (rejected — violates `SEC-01`, `SEC-02`, `ARCH-01`, and breaks on `ZIP-01` transparent ZIP packaging); using external OpenAI/Gemini API (rejected per `CloudDMS_Search_Read_Spec.md` §2.2 and user selection of Ollama `qwen2.5:3b`).
- Required human decision: Authorized Human Reviewer records `APPROVED` on the updated `architecture-profile.md` (confirming `ai-chat` bindings, `AiChat__Endpoint`, `AiChat__SharedSecret`, and verification commands) before `/add-execute` begins implementation.

## Human Final Review

- Status: APPROVED
- Decision: Phê duyệt architecture-profile.md cho ai-chat-integration (v1.0.0) theo chỉ đạo trực tiếp của Project Owner ("tôi duyệt plan và task bắt đầu làm cho tôi").
- Reviewer: Human Project Owner
- Reviewed at: 2026-12-02T15:53:17+07:00
- Follow-up: Thực thi T001–T010 theo TASKS.md.

### Review Record — `ai-minio-integration` delta

- Status: APPROVED
- Decision: Đổi "Strict Index-First" thành "Index-on-Attach". Thêm `DocumentIndex__Mode` và `AiChat__MaxFileBytes`. Duyệt bộ lệnh verify ở PLAN §7 cho `ai-minio-integration`. Ghi theo trả lời trực tiếp của Project Owner: "PQ1: Đồng ý đổi architecture-profile.md sang Index-on-Attach + thêm DocumentIndex__Mode và AiChat__MaxFileBytes. PQ2: Đồng ý duyệt bộ lệnh ở PLAN §7 cho ai-minio-integration".
- Reviewer: Human Project Owner
- Reviewed at: 2026-12-11
- Follow-up: PLAN `ai-minio-integration` v1.0.0 chờ ghi review; tiếp theo là `/sdd-tasks`.

### Historical Preserved Review Record (`INV-RESEND-SYNC-1`)

- Status: APPROVED (scoped historical record for `INV-RESEND-SYNC-1` only; superseded for `ai-chat-integration` delta above)
- Decision: local implementation and the proposed verification scope, recorded from the user's review reply `team;direct;ManhNT;approve implementation` to the review-packet question. No historical approval is inferred for `ai-chat-integration`.
- Reviewer: ManhNT
- Reviewed at: 2026-11-21T19:16:19+07:00
- Follow-up: execute the scoped local tasks; record results and any unavailable checks; production repair reviewed separately.
