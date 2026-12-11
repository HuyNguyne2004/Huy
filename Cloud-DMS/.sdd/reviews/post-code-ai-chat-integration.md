# Post-Code Review — AI Chat Notebook Integration

- **Feature:** `ai-chat-integration`
- **Date:** 2026-12-02
- **Reviewer:** Antigravity (Automated Implementation & Verification)
- **Status:** COMPLETED (Phase 1 — Host Ollama in `compose.local.yml`, Container Ollama in `compose.search-read.yml`)

## 1. Architecture & Policy Compliance
- **Strict Index-First (No Fallback):** Enforced in `NotebookContextRetriever.cs`. Files must be uploaded to Google Drive (ZIP), scanned `Clean` (`FileScanGate.CleanOnly`), and indexed (`ActiveSearchGenerationId` with `Ready`/`Partial`, matching `DocumentVersion` and `SearchPolicy.Model`). Missing index returns `409 AI_FILE_INDEX_NOT_READY`; empty chunks return `422 AI_NO_EXTRACTABLE_TEXT`.
- **Clean-Only Virus Gate:** `IFileAccessService.CheckManyCleanOnlyAsync` blocks `Pending`, `Infected`, `Failed`, and `TooLargeToScan` files (`403 AI_FILE_NOT_CLEAN`). `CheckManyAsync` (`CleanOrTooLargeToScan`) is untouched for search/metadata.
- **Folder / Batch Archive Granularity (Q3):** `AddNotebookSourcesCommandHandler` rejects `folder`/`batch` files without `ArchiveMemberId` (`400 AI_ARCHIVE_MEMBER_REQUIRED`). `NotebookContextRetriever` filters `FileTextChunks` by `Location == memberPath || Location.StartsWith(memberPath + "#")`.
- **MySQL Persistence (Q1):** `AiChatNotebooks`, `AiChatNotebookFiles`, `AiChatThreads`, `AiChatMessages` persisted in `AppDbContext` with EF migration `AddAiChatNotebooks`. Python `ai-chat` sidecar remains stateless.
- **Zero Content in Logs/Audit:** `AiNotebookStreamService` writes `AuditLog` (`AiNotebookQueried`) with IDs and counts only; `HttpAiChatService` and `services/ai-chat/app.py` never log user prompts, chunks, or LLM outputs.
- **Retired Content Viewer Preserved:** `/api/files/{id}/text` remains `410 CONTENT_VIEWER_REMOVED`; `RetiredContentViewerTests`, `EndpointAuthorizationCoverageTests`, `LayerDependencyTests`, and `KongTemplateTests` all pass.
- **Gateway & Rate Limiting:** Dedicated `dms-ai-stream` service in `Gateway/kong.yml.template` (`read_timeout: 300000`, `jwt` plugin) and `"ai-chat"` rate-limiter policy (`10 req/min/user`).
- **Frontend Safety:** `AiNotebookView.tsx` renders plain text and structured citation cards without `dangerouslySetInnerHTML`, uses `fetch` SSE + `AbortController`, and gates file selection by `scanStatus === 'Clean'`.

## 2. Verification Summary
- **Backend Build:** `dotnet build` (`Release`) — 0 errors.
- **Unit & Architecture Tests (`CloudDms.UnitTests`):** Passed (includes 5 new `AiChatTests`, `KongTemplateTests`, `EndpointAuthorizationCoverageTests`, `LayerDependencyTests`, `RetiredContentViewerTests`).
- **Python Sidecar Tests (`services/ai-chat/tests`):** 4/4 passed.
- **Frontend TypeScript (`tsc --noEmit`) & Vite Build:** 0 errors.
- **Frontend AI Chat Tests (`aiChatApi.test.ts`):** Passed.
