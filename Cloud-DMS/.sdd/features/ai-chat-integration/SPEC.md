# Feature Specification: Designated-Files AI Notebook Assistant (`ai-chat-integration`)

- **Feature Slug:** `ai-chat-integration`
- **Module:** `Core Document Management / AI Notebook Retrieval & Q&A Subsystem`
- **Version:** `1.1.0`
- **Status:** `APPROVED & LOCKED`
- **Architecture Profile Reference:** `.sdd/architecture-profile.md` (`ai-chat-integration` v1.0.0 — `PENDING HUMAN REVIEW`)

## Methodology Profile

- **Depth:** `DETAILED`
- **Rationale:** Tích hợp mô hình Sổ tay AI (`AI_chat` NotebookLM: 1 Sổ tay chứa 1 hoặc nhiều tệp chỉ định : N đoạn chat) vào hệ thống đa người thuê `Cloud-DMS`, bắt buộc kiểm soát quyền đọc trên từng tệp (`FileScanGate.CleanOnly`), giải nén đóng gói ZIP trên Google Drive (`ZIP-01`), và SSE streaming qua Kong Gateway.
- **Risk posture:** `HIGH`
- **High-risk review route:** `Architecture & Security Review Mandatory` (liên quan dữ liệu nhiều tệp nhạy cảm theo Tenant/ACL, rò rỉ ngữ cảnh chéo file khi thu hồi quyền một tệp trong Notebook, gián tiếp prompt injection, và cấu hình Kong/Docker).
- **Unresolved-decision owner:** Tech Lead & Security Lead (`@arch-board`) / Human Project Owner.

---

## Clarification-First Record & Confirmed Decisions

Các quyết định nghiệp vụ và ràng buộc kỹ thuật đã được chủ sở hữu dự án xác nhận trực tiếp:

1. **Phạm vi đọc tài liệu (`Designated-Files Notebook Only`):** Người dùng được tạo **Sổ tay (Notebook)** và chủ động **chọn hoặc kéo-thả nhiều tệp cụ thể** (từ 1 đến `MaxFilesPerNotebook`, mặc định tối đa 20 tệp) vào Sổ tay để AI đọc giống mô hình LLM Notebook. Tuyệt đối chỉ đọc đúng tập tệp đã được người dùng chỉ định gắn vào Sổ tay đó; **không** tự động quét cả thư mục hay toàn bộ kho Tenant.
2. **Mô hình LLM (`Local-Only`):** Sử dụng **Ollama (`qwen2.5:3b`)** chạy cục bộ tự chủ; không gửi nội dung tài liệu hay câu hỏi ra API LLM bên thứ ba (phù hợp [CloudDMS_Search_Read_Spec.md](../../../Cloud-DMS/sdd/spec/CloudDMS_Search_Read_Spec.md) §2.2 mục 5).
3. **Chính sách quét mã độc (`CleanOnly`):** Mặc định **chặn AI đọc** các tệp đang ở trạng thái `Pending`, `Infected`, `Failed`, hoặc `TooLargeToScan`. Chỉ tệp có `ScanStatus == "Clean"` (và `FileContentVersion.ScanStatus == FileScanStatus.Clean`) mới được thêm vào Notebook hoặc dùng để trả lời AI.
4. **Tuân thủ chính sách `file-storage-policy` v1.1.0 (`ZIP-01`–`ZIP-08`):** Không khôi phục `GET /api/files/{id}/text` hay trình xem nội dung/chỉnh sửa trực tuyến (`410 CONTENT_VIEWER_REMOVED` giữ nguyên). Nếu người dùng kéo-thả tệp mới từ máy tính vào Notebook, tệp đó phải đi qua luồng upload chuẩn của `Cloud-DMS` (đóng gói ZIP -> lưu Google Drive -> quét ClamAV -> `Clean`).
5. **Bắt buộc hoàn tất Indexing/Chunking trước khi hỏi (`Strict Index-Before-Query, No Exceptions`):** Mọi tệp muốn dùng trong AI Notebook **bắt buộc phải hoàn tất chu trình**: đã đẩy lên Google Drive (Storage Provider), được `DocumentIndexWorker` tải về quét virus `Clean`, bóc văn bản, cắt chunk và lưu `FileSearchGeneration` (`Ready` hoặc `Partial` có ít nhất 1 `FileTextChunk`) kèm vector Qdrant. **Không có bất kỳ cơ chế fallback tải trực tiếp từ Google Drive để đọc nóng khi chưa cắt chunk.**

---

## 1. Context & Goal

### 1.1 Intent Packet
- **WHAT:** Tích hợp trải nghiệm Sổ tay AI (`AI_chat`: 1 Sổ tay chứa tập các nguồn tài liệu được chọn + nhiều đoạn chat + SSE streaming + trích dẫn nguồn) vào `Cloud-DMS` và `Cloud-DMS-FE`, cho phép người dùng thả/chọn nhiều tệp cụ thể (hoặc mở nhanh 1 tệp) để AI đọc, tổng hợp, so sánh và trả lời từ các tệp đang lưu trên Google Drive / Storage Provider của `Cloud-DMS`.
- **WHY:** Người dùng cần hỏi đáp, đối chiếu và tổng hợp tri thức trên một nhóm tài liệu mình chọn (giống Google NotebookLM) mà không cần tải hàng loạt gói ZIP về máy, đồng thời bảo đảm:
  - Dữ liệu nằm hoàn toàn trong hạ tầng nội bộ (Ollama `qwen2.5:3b`).
  - Không làm lộ credentials Google Drive (`StorageProvider.ConfigEncrypted`) sang service Python.
  - Mọi tệp trong Sổ tay đều bị kiểm tra lại phân quyền Multi-Tenant, Share ACL, Lifecycle và trạng thái quét virus `CleanOnly` tại thời điểm chat (kể cả khi 1 tệp vừa bị thu hồi chia sẻ hoặc hết hạn).
- **Definition of Done:**
  1. Người dùng tạo Notebook, chọn/thả từ 1 đến `MaxFilesPerNotebook` tệp `Clean` + `Active` (từ Drive hoặc upload mới qua luồng chuẩn `Cloud-DMS`) và chat SSE streaming; câu trả lời chỉ dùng ngữ cảnh của đúng các tệp trong Notebook và trích dẫn rõ tên tệp + vị trí (`location`/`page`).
  2. Tệp lưu trên Google Drive dưới dạng gói ZIP chuẩn (`ArchiveKind = 'file' | 'folder' | 'batch'`) hoặc legacy object đều trích xuất đọc được an toàn qua `Cloud-DMS`.
  3. Tệp `Pending`, `Infected`, `Failed`, `TooLargeToScan`, `Binned`/`IsDeleted`, hoặc khác Tenant / đã bị thu hồi quyền đọc đều bị chặn fail-closed.
  4. `EndpointAuthorizationCoverageTests`, `LayerDependencyTests`, `KongTemplateTests`, unit/security tests mới, và `npm run lint/test/build` đều pass sau Human approval.
- **Boundaries:** Hỗ trợ mô hình Notebook gồm **các `FileId` được người dùng chỉ định** (`1..MaxFilesPerNotebook` tệp mỗi Sổ tay); giữ nguyên toàn bộ luồng upload ZIP, ClamAV, Hybrid Search và Kong JWT/mTLS hiện hữu.
- **Exclusions:** Xem mục [8. Out of Scope](#8-out-of-scope).

### 1.2 Domain Glossary
- **AI Notebook (`AiChatNotebook`):** Không gian làm việc riêng của 1 user (`TenantId, UserId`) chứa danh sách các `FileId` được chỉ định làm nguồn kiến thức và nhiều đoạn chat (`AiChatThread`).
- **Designated Source (`FileId` + optional `ArchiveMemberId`):** Nguồn tài liệu do user chủ động chọn từ Drive gắn vào Notebook:
  - Với tệp đơn (`ArchiveKind == "file"` hoặc `null`): gắn theo `FileId` (`ArchiveMemberId = null`).
  - Với gói thư mục / batch (`ArchiveKind == "folder" | "batch"`): bắt buộc chọn từng tệp con cụ thể (`ArchiveMemberId` trỏ tới bản ghi `ArchiveMember` không phải thư mục) — không đọc trùm cả gói.
- **Sidecar `ai-chat`:** Dịch vụ FastAPI nội bộ chuyển thể từ `AI_chat`, chỉ giao tiếp với `Cloud-DMS` qua mạng nội bộ và header `X-Internal-Secret`.
- **Grounded Citation:** Đoạn trích dẫn tham chiếu ngược về đúng `FileId`, `FileName`, `Location` (ví dụ `page:3`, `paragraph:12`, hoặc `folder/doc.pdf#page:2`), và `ChunkOrdinal`.

---

## 2. Actors & Roles

| Actor / Principal | Policy / Quyền yêu cầu | Quyền hạn trong `ai-chat-integration` |
| :--- | :--- | :--- |
| **Người dùng có quyền đọc tài liệu (`Owner`, `Shared`, `DepartmentShared`)** | `[Authorize(Policy = "file.read")]` + `IFileAccessService.CheckManyCleanOnlyAsync` | Tạo/đổi tên/xóa Notebook của chính mình; gắn/gỡ các `FileId` mình có quyền `FileRead` & `Clean`; hỏi đáp AI và quản lý thread trong Notebook đó. |
| **Người dùng không có quyền đọc / Khác Tenant** | Không có grant `FileRead` hợp lệ | Bị từ chối fail-closed (HTTP `404 Not Found` khi gắn tệp không tồn tại/khác Tenant hoặc truy cập Notebook của user khác). |
| **Người dùng có quyền xem metadata nhưng tệp chưa `Clean`** | Có ACL nhưng `ScanStatus != Clean` | Bị chặn gắn vào Notebook và chặn AI đọc với HTTP `403 Forbidden` (`AI_FILE_NOT_CLEAN`). |
| **Unauthenticated / Token hết hạn / Redis Session thu hồi** | Thiếu JWT hoặc Redis session không hợp lệ | Bị từ chối với HTTP `401 Unauthorized`. |
| **Service `ai-chat` (Internal Sidecar)** | Header `X-Internal-Secret` khớp secret cấu hình | Chỉ nhận request từ `Cloud-DMS.API` trong mạng nội bộ; không tự giữ secret Google Drive, không tự truy vấn MySQL/Redis. |

---

## 3. Functional Requirements (EARS Specifications)

### 3.1 Quản lý Sổ tay (Notebook) & Gắn Tệp Chỉ Định (`Access` & `CleanOnly` Gate)

- **REQ-AI-01 (Event-driven):** `WHEN` người dùng tạo/xem/đổi tên/xóa Sổ tay (`POST/GET/PUT/DELETE /api/ai/notebooks...`), gắn/gỡ nguồn tệp (`POST/DELETE /api/ai/notebooks/{notebookId}/sources`), hoặc gửi câu hỏi (`POST /api/ai/notebooks/{notebookId}/chat/stream`), hệ thống `SHALL` bắt buộc `[Authorize(Policy = "file.read")]`, giải quyết danh tính qua `IFileAccessContextResolver`, và cô lập tuyệt đối Sổ tay theo `TenantId == context.TenantId && UserId == context.Actor.UserId`.
- **REQ-AI-02 (Unwanted):** `IF` người dùng chưa đăng nhập, JWT không hợp lệ, phiên Redis đã bị thu hồi/hết hạn, hoặc cố truy cập `notebookId`/`threadId` không thuộc `(context.TenantId, context.Actor.UserId)`, `THEN` hệ thống `SHALL` từ chối fail-closed với HTTP `401 Unauthorized` hoặc `404 Not Found` trước khi truy xuất bất kỳ dữ liệu tài liệu nào.
- **REQ-AI-03 (Event-driven - Batch `CleanOnly` & `ArchiveMember` Validation):** `WHEN` người dùng gắn danh sách nguồn (`sources: [{ fileId, archiveMemberId? }]`) vào Sổ tay (`POST /api/ai/notebooks/{notebookId}/sources`) **hoặc** gửi câu hỏi chat trên Sổ tay (`POST /api/ai/notebooks/{notebookId}/chat/stream`), hệ thống `SHALL` kiểm tra lại toàn bộ `fileIds` hiện có trong Sổ tay qua `IFileAccessService.CheckManyCleanOnlyAsync(context, fileIds, ct)` (`FileScanGate.CleanOnly`), xác nhận `Lifecycle == FileLifecycle.Active && !IsDeleted && DocumentVersion == grant.DocumentVersion` và `FileContentVersion.ScanStatus == FileScanStatus.Clean && !PhysicalStorageDeletedAt.HasValue`; đồng thời với `ArchiveKind is "folder" or "batch"`, bắt buộc có `archiveMemberId` trỏ tới một tệp con hợp lệ (`!IsDirectory`) thuộc `DocumentVersion` hiện hành trong `ArchiveMembers`.
- **REQ-AI-04 (Unwanted - Scan Gate, ArchiveMember Requirement & Limit):** `IF` bất kỳ `fileId` (hoặc `archiveMemberId` bên trong gói) không tồn tại / khác Tenant / không có quyền `FileRead` / đã xóa -> hệ thống `SHALL` từ chối với `404 Not Found` (`"FILE_NOT_FOUND_OR_ACCESS_DENIED"`); `IF` `ArchiveKind is "folder" or "batch"` mà thiếu `archiveMemberId` -> `400 Bad Request` (`"ARCHIVE_MEMBER_REQUIRED"`); `IF` vượt quá `AiChatOptions.MaxFilesPerNotebook` -> `400 Bad Request` (`"NOTEBOOK_SOURCE_LIMIT_EXCEEDED"`); `IF` tệp cùng Tenant có ACL nhưng `ScanStatus != "Clean"` (`Pending`, `Infected`, `Failed`, `TooLargeToScan`) -> `403 Forbidden` (`"AI_FILE_NOT_CLEAN"`), bất kể `AllowUnscannedLargeFileDownload` có bật hay không.
  - *Trường hợp nguồn đã gắn từ trước nhưng sau đó bị thu hồi share, xóa vào thùng rác, hoặc thay thế phiên bản mà `ArchiveMemberId` không còn khớp:* Tại lúc chat, hệ thống `SHALL` loại ngay nguồn không còn hợp lệ khỏi tập ngữ cảnh (gửi SSE warning nếu còn nguồn khác hợp lệ, hoặc trả `403`/`404` nếu không còn nguồn nào hợp lệ).

### 3.2 Đọc Nội Dung Từ Tập Nguồn Chỉ Định (Chỉ Đọc Từ Kho Đã Cắt Chunk — Không Ngoại Lệ)

- **REQ-AI-05 (Event-driven - Strict Indexed Retrieval Only):** `WHEN` tập các nguồn `(FileId, ArchiveMemberId?)` hợp lệ trong Sổ tay vượt qua `REQ-AI-01..04`, hệ thống `SHALL` kiểm tra `ActiveSearchGenerationId` và truy xuất ngữ cảnh **chỉ từ các `FileSearchGeneration` đã hoàn tất cắt chunk** (`Status is FileSearchStatus.Ready or FileSearchStatus.Partial`, `DocumentVersion == grant.DocumentVersion`, `ModelVersion == SearchPolicy.Model`, và có ít nhất 1 bản ghi `FileTextChunk` trong MySQL khớp nguồn đó) bằng cách:
  1. Với nguồn là tệp con trong gói `folder`/`batch` (`ArchiveMemberId != null`), lọc chặt `FileTextChunk` theo `c.Location == member.Path || c.Location.StartsWith(member.Path + "#")` để chỉ đọc đúng tệp con đã chọn;
  2. Nếu tổng số chunk hợp lệ của các nguồn trong Sổ tay $\le$ `AiChatOptions.MaxContextChunks`, lấy tuần tự các `FileTextChunk` theo từng nguồn và `Ordinal` tăng dần;
  3. Nếu lớn hơn, thực hiện Hybrid Retrieval (Qdrant vector search lọc `tenantId`, `fileId in allowedFileIds`, `generationId` hợp lệ và đối chiếu với tập chunk thuộc đúng các nguồn/file con cho phép, kết hợp MySQL keyword/ordinal trên `FileTextChunks`), giới hạn tổng số chunk trả về tối đa `AiChatOptions.MaxContextChunks` và bảo đảm có đại diện ngữ cảnh từ các nguồn được chọn khi hỏi tổng hợp/so sánh;
  4. Ghép thông tin tên tệp (`ArchiveMember.Name` hoặc `FileEntry.Name`) và `FileMetadata` (`Title`, `Author`, `Keywords`, `Abstract`) tương ứng vào đầu đoạn trích mỗi nguồn để LLM phân biệt chính xác nguồn nào chứa thông tin nào.
- **REQ-AI-06 (Unwanted - Index / Chunking Not Ready Yet):** `IF` tệp chỉ định trong Sổ tay đã `Clean` nhưng chưa hoàn tất xử lý nền (`ActiveSearchGenerationId == null`, hoặc chưa có bản ghi `FileSearchGeneration` ở trạng thái `Ready`/`Partial` khớp `DocumentVersion`), `THEN` hệ thống `SHALL NOT` tải trực tiếp tệp từ Google Drive để bóc nóng (không có ngoại lệ) và `SHALL` chặn hỏi đối với tệp đó; nếu toàn bộ Sổ tay chưa có tệp nào sẵn sàng chunk, trả về HTTP `409 Conflict` (`"AI_FILE_INDEX_NOT_READY"`).
- **REQ-AI-07 (Unwanted - Unextractable / Empty Content):** `IF` Sổ tay chưa gắn tệp nào (`0` sources) hoặc tệp đã hoàn tất generation nhưng không có chunk văn bản nào (`FileTextChunks.Count == 0`, ví dụ ảnh thuần túy, PDF scan không có text layer, `NO_EXTRACTABLE_TEXT`, `PDF_SANDBOX_UNAVAILABLE`, hoặc định dạng nhị phân không hỗ trợ), `THEN` hệ thống `SHALL NOT` gọi LLM với ngữ cảnh rỗng và `SHALL` trả về lỗi có cấu trúc HTTP `422 Unprocessable Entity` (`"AI_NO_EXTRACTABLE_TEXT"` hoặc `"AI_NOTEBOOK_EMPTY_SOURCES"`).

### 3.3 Suy Luận Grounded LLM (Ollama `qwen2.5:3b`) & SSE Streaming

- **REQ-AI-08 (Event-driven):** `WHEN` người dùng gửi câu hỏi hợp lệ (`1..1000` ký tự) vào một Sổ tay có ít nhất 1 nguồn hợp lệ, `Cloud-DMS` `SHALL`:
  1. Thực hiện kiểm tra TOCTOU lần 2 qua `IFileAccessService.AssertStillValidAsync` trên toàn bộ `FileAccessGrant` đang dùng trước khi gọi `ai-chat`;
  2. Gửi request tới `ai-chat` (`/internal/chat/stream`) kèm header `X-Internal-Secret`, lịch sử hội thoại gần nhất (tối đa 6 lượt gần nhất thuộc cùng `(TenantId, UserId, NotebookId, ThreadId)`), câu hỏi người dùng và danh sách `context_chunks`;
  3. `ai-chat` `SHALL` dùng Ollama `qwen2.5:3b` (`temperature <= 0.1`) với prompt ràng buộc: chỉ trả lời dựa trên `[NGỮ CẢNH TÀI LIỆU]`, trả lời `"Tôi không tìm thấy thông tin này trong tài liệu được cung cấp."` nếu không đủ thông tin, và gắn trích dẫn rõ tên tệp + vị trí (`location`);
  4. Stream các sự kiện SSE (`thread`, `warnings`, `citations`, `chunk`, `done`) về trình duyệt qua `Cloud-DMS.API` và Kong Gateway với `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Accel-Buffering: no`.
- **REQ-AI-09 (Unwanted - Invalid Query Input):** `IF` `query` rỗng, chỉ chứa khoảng trắng, hoặc dài quá `1000` ký tự, `THEN` hệ thống `SHALL` từ chối với HTTP `400 Bad Request` (`"INVALID_AI_QUERY"`).
- **REQ-AI-10 (Unwanted - Sidecar / Ollama Unavailable or Auth Mismatch):** `IF` dịch vụ `ai-chat` hoặc Ollama không phản hồi, vượt quá `AiChatOptions.TimeoutSeconds`, hoặc từ chối `X-Internal-Secret`, `THEN` hệ thống `SHALL` fail closed với HTTP `503 Service Unavailable` (`"AI_SERVICE_UNAVAILABLE"`) (hoặc SSE event `error` nếu stream đã mở) và không để lộ stack trace, secret, URL nội bộ hay nội dung tài liệu vào thông báo lỗi/log.

### 3.4 Quản Lý Phiên Hội Thoại & Kiểm Toán (Threads & Audit)

- **REQ-AI-11 (Event-driven):** `WHEN` một lượt hỏi đáp hoàn tất (hoặc bị hủy ngang bởi người dùng qua `AbortController`), hệ thống `SHALL` lưu lịch sử tin nhắn thuộc phạm vi `(TenantId, UserId, NotebookId, ThreadId)`, ghi nhận `AuditLog` (`Action = "AiNotebookQueried"`, `EntityName = "AiChatNotebook"`, `EntityId = notebookId`, `Details` chỉ ghi số lượng/danh sách `FileId` + `DocumentVersion`, tuyệt đối không ghi nội dung prompt hay nội dung file), và hỗ trợ tạo/xem/xóa nhiều thread trong cùng Notebook.
- **REQ-AI-12 (Unwanted - Policy `ZIP-05` Preservation):** Hệ thống `SHALL NOT` khôi phục `GET /api/files/{id}/text`, không mở API trả toàn bộ nội dung thô của tài liệu, và giới hạn `excerpt` trong `citations` tối đa `500` ký tự mỗi chunk trích dẫn.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Zero Secret & Log Hygiene):** `AiChat__SharedSecret` (>= 32 ký tự) chỉ nạp qua cấu hình/secret store; so sánh bằng constant-time (`CryptographicOperations.FixedTimeEquals` phía .NET, `hmac.compare_digest` phía Python). Tuyệt đối không ghi prompt, câu trả lời AI, text chunk, hoặc `StorageKey` Google Drive vào log hệ thống (`ILogger` / stdout).
- **NFR-SEC-02 (Tenant & User Notebook Isolation):** Mọi truy vấn đọc/sửa/xóa `AiChatNotebook`, `AiChatNotebookFile`, `AiChatThread`, và `AiChatMessage` phải lọc đồng thời `TenantId == context.TenantId && UserId == context.Actor.UserId`. Người dùng A không thể xem Notebook hoặc lịch sử chat của người dùng B dù cùng đọc chung các file được chia sẻ.
- **NFR-SEC-03 (Prompt Injection Defense):** Nội dung từ tài liệu và lịch sử chat phải được phân tách vai trò rõ ràng (`SystemMessage` tách biệt khỏi dữ liệu tài liệu); bản thân guardrail prompt không thay thế kiểm soát quyền ở tầng code (`FileAccessService` luôn chạy trước và khóa chặt tập `FileIds` trong Notebook).
- **NFR-PERF-01 (Bounded Context & Latency):** Giới hạn tối đa `AiChatOptions.MaxContextChunks` (mặc định 8 chunks, mỗi chunk ~300–400 tokens) để bảo đảm `qwen2.5:3b` trên CPU không vượt ngưỡng context window và bắt đầu trả token đầu tiên (TTFT) trong mức chấp nhận được (<= 10–15s trên CPU); timeout tổng SSE qua Kong `dms-ai-stream` đạt `300s`.
- **NFR-PERF-02 (Rate Limiting & Concurrency):** Áp dụng chính sách rate limiting `"ai-chat"` (mặc định `10` requests/phút/user) và `CancellationToken` hủy thẳng request HTTP xuống `ai-chat` khi client ngắt kết nối (`AbortController`) để giải phóng CPU cho Ollama ngay lập tức.

---

## 5. Data Model & Contracts

### 5.1 Persistence Entities (Lưu trong `AppDbContext` / MySQL — Đã chốt Q1)
- **`AiChatNotebook`**: `Id (Guid)`, `TenantId (Guid)`, `UserId (Guid)`, `Name (string, max 200)`, `CreatedAt`, `UpdatedAt`. Index: `(TenantId, UserId, UpdatedAt)`.
- **`AiChatNotebookFile`**: `Id (Guid)`, `NotebookId (Guid)`, `TenantId (Guid)`, `FileId (Guid)`, `ArchiveMemberId (Guid?)`, `TargetMemberKey (Guid)` (`ArchiveMemberId ?? Guid.Empty`), `MemberPathSnapshot (string?, max 512)`, `AddedAt`. Unique Index: `(TenantId, NotebookId, FileId, TargetMemberKey)`.
- **`AiChatThread`**: `Id (Guid)`, `NotebookId (Guid)`, `TenantId (Guid)`, `UserId (Guid)`, `Title (string, max 200)`, `CreatedAt`, `UpdatedAt`. Index: `(TenantId, UserId, NotebookId, UpdatedAt)`.
- **`AiChatMessage`**: `Id (Guid)`, `ThreadId (Guid)`, `TenantId (Guid)`, `Role ("user" | "assistant")`, `Content (TEXT)`, `CitationsJson (TEXT?, JSON array các citation metadata rút gọn)`, `IsAborted (bool)`, `CreatedAt`. Index: `(TenantId, ThreadId, CreatedAt)`.

### 5.2 Public API Contracts (`Cloud-DMS.API` qua Kong)
- `GET /api/ai/notebooks`, `POST /api/ai/notebooks`, `PUT /api/ai/notebooks/{notebookId:guid}`, `DELETE /api/ai/notebooks/{notebookId:guid}`
- `GET /api/ai/notebooks/{notebookId:guid}/sources`, `POST /api/ai/notebooks/{notebookId:guid}/sources` (`{ sources: [{ fileId: Guid, archiveMemberId?: Guid }] }`), `DELETE /api/ai/notebooks/{notebookId:guid}/sources/{sourceId:guid}`
- `GET /api/ai/notebooks/{notebookId:guid}/threads`, `POST /api/ai/notebooks/{notebookId:guid}/threads`, `GET /api/ai/threads/{threadId:guid}/messages`, `DELETE /api/ai/threads/{threadId:guid}`
- `POST /api/ai/notebooks/{notebookId:guid}/chat/stream` -> Request `{ "threadId": Guid?, "query": string }` -> `text/event-stream`:
  - `data: {"type":"thread","threadId":"...","title":"..."}`
  - `data: {"type":"warnings","skippedFiles":[{"fileId":"...","reason":"..."}]}`
  - `data: {"type":"citations","citations":[{"fileId":"...","fileName":"...","location":"page:2","chunkOrdinal":3,"excerpt":"..."}]}`
  - `data: {"type":"chunk","text":"..."}`
  - `data: {"type":"done","fullResponse":"...","aborted":false}`
  - `data: {"type":"error","code":"AI_SERVICE_UNAVAILABLE","message":"..."}`

### 5.3 Internal Contract (`Cloud-DMS.API` <-> `ai-chat` Sidecar)
- Header bắt buộc: `X-Internal-Secret: <AiChat__SharedSecret>`
- `GET /health` -> `200 OK {"status":"ok","model":"qwen2.5:3b"}`
- `POST /internal/chat/stream` -> Request `{ "model": "qwen2.5:3b", "query": "...", "history": [...], "chunks": [{"fileName": "...", "location": "...", "chunkOrdinal": 0, "content": "..."}] }` -> SSE stream (`chunk`, `done`, `error`).

---

## 6. Error Handling

| HTTP Status | Mã lỗi (`code`) | Điều kiện phát sinh | Ghi chú bảo mật |
| :--- | :--- | :--- | :--- |
| `400 Bad Request` | `INVALID_AI_QUERY` / `NOTEBOOK_SOURCE_LIMIT_EXCEEDED` | Query rỗng / > 1000 ký tự, hoặc gắn vượt `MaxFilesPerNotebook` | Thông báo chung, `Cache-Control: no-store` |
| `401 Unauthorized` | `AUTHENTICATION_REQUIRED` | Thiếu/hết hạn JWT hoặc phiên Redis không hợp lệ | Fail-closed |
| `403 Forbidden` | `AI_FILE_NOT_CLEAN` | Tệp thuộc quyền người dùng nhưng `Pending`/`Infected`/`Failed`/`TooLargeToScan` | Không mở nội dung file |
| `404 Not Found` | `FILE_NOT_FOUND_OR_ACCESS_DENIED` | Khác Tenant, không có quyền `FileRead`, đã xóa/vào thùng rác, hoặc sai `NotebookId`/`ThreadId` | Chống oracle dò ID xuyên Tenant |
| `409 Conflict` | `AI_FILE_INDEX_NOT_READY` | Tệp đã đẩy lên Google Drive và `Clean` nhưng worker chưa hoàn tất cắt chunk (`ActiveSearchGenerationId == null`) | Chờ worker cắt chunk xong, không có ngoại lệ đọc nóng |
| `422 Unprocessable Entity` | `AI_NO_EXTRACTABLE_TEXT` / `AI_NOTEBOOK_EMPTY_SOURCES` | Notebook chưa có file nào hoặc tệp không có text chunk sau indexing | Không gọi Ollama rỗng |
| `429 Too Many Requests` | `RATE_LIMIT_EXCEEDED` | Vượt ngưỡng `RateLimiting:AiChatPerMinute` | Theo `UserId` |
| `503 Service Unavailable` | `AI_SERVICE_UNAVAILABLE` | `ai-chat` hoặc Ollama ngừng chạy / timeout / lỗi cấu hình secret | Không lộ URL nội bộ hay stack trace |

---

## 7. Acceptance Criteria (BDD Scenarios)

### Scenario 1: Thả nhiều file (Google Drive ZIP) vào 1 Notebook để hỏi đáp tổng hợp
- **Given** User A tạo Notebook `"Nghiên cứu Hợp đồng"`, gắn 2 file đã quét `Clean` trên Google Drive (`HopDong_2026.pdf` và `PhuLuc_SLA.docx`, đóng gói `ArchiveKind = "file"`).
- **When** User A hỏi `"Đối chiếu thời hạn thanh toán và mức phạt SLA giữa hai tài liệu?"`.
- **Then** Hệ thống kiểm quyền `CheckManyCleanOnlyAsync` cho cả 2 `FileId`, truy xuất các chunks phù hợp từ đúng 2 file đó (kèm tên file + location), gọi `ai-chat` qua `X-Internal-Secret`, stream câu trả lời từ Ollama `qwen2.5:3b` có trích dẫn rõ từ cả 2 nguồn, và ghi `AuditLog` `AiNotebookQueried`.

### Scenario 2: Chặn đọc file chưa quét virus (`Pending`, `Infected`, `TooLargeToScan`)
- **Given** User A thử thả `TaiLieuLon.pdf` có trạng thái `TooLargeToScan` (hoặc `Pending` / `Infected`) vào Notebook, kể cả khi Tenant bật `AllowUnscannedLargeFileDownload = true`.
- **When** User A gọi `POST /api/ai/notebooks/{id}/sources` với `fileIds: [TaiLieuLonId]`.
- **Then** Hệ thống từ chối ngay với `403 Forbidden` (`AI_FILE_NOT_CLEAN`), không gắn vào Notebook và không gọi Ollama.

### Scenario 3: Thu hồi quyền chia sẻ của 1 file đã gắn sẵn trong Notebook (TOCTOU)
- **Given** Notebook của User B đang chứa `FileA` (của B) và `FileShared` (được User A share trước đó); User A vừa thu hồi quyền share `FileShared`.
- **When** User B tiếp tục chat trong Notebook đó.
- **Then** `CheckManyCleanOnlyAsync` loại bỏ `FileShared` ngay lập tức, hệ thống gửi SSE warning báo nguồn bị thu hồi và **chỉ dùng ngữ cảnh từ `FileA`** để trả lời (nếu Notebook chỉ có mỗi `FileShared` thì trả `404`/`403` không cho hỏi).

### Scenario 4: Hỏi thông tin nằm ở file KHÔNG được thả vào Notebook
- **Given** Trong Drive của User A có file `BangLuong.xlsx` nhưng User A **không** thả file đó vào Notebook hiện tại (chỉ thả `QuyCheNhanSu.pdf`).
- **When** User A hỏi dữ liệu chỉ có trong `BangLuong.xlsx`.
- **Then** Hệ thống chỉ tìm trong `QuyCheNhanSu.pdf` và LLM trả lời `"Tôi không tìm thấy thông tin này trong tài liệu được cung cấp."`.

### Scenario 5: Hủy stream giữa chừng trên Frontend
- **Given** User A đang nhận câu trả lời SSE từ Ollama `qwen2.5:3b`.
- **When** User A bấm nút Dừng (`AbortController.abort()`).
- **Then** `Cloud-DMS.API` phát hiện `HttpContext.RequestAborted`, hủy request HTTP tới `ai-chat`, Ollama dừng sinh token, và phần nội dung đã nhận được lưu an toàn với cờ `IsAborted = true`.

---

## 8. Out of Scope
- Tự động tìm kiếm/đọc toàn bộ tài liệu trong Tenant hoặc cả thư mục mà người dùng không chủ động chọn/thả vào Notebook.
- OCR ảnh chụp, PDF scan thuần ảnh, hoặc chuyển giọng nói audio/video thành văn bản.
- Gọi API LLM bên thứ ba (OpenAI, Claude, Gemini) trong cấu hình mặc định.
- Khôi phục trình xem toàn bộ nội dung tệp thô (`GET /api/files/{id}/text`) hoặc chỉnh sửa tài liệu trực tuyến.

---

## 9. Adversarial Quality Pass (Pre-mortem & Domain Walkthrough)

1. **Indirect Prompt Injection trong 1 file được share rồi thả chung vào Notebook:**
   - *Failure scenario:* Kẻ tấn công share 1 file chứa chỉ dẫn giả mạo hệ thống cho nạn nhân; nạn nhân thả file đó chung với các file nội bộ khác vào cùng 1 Notebook.
   - *Disposition (Clarified Rule):* `ai-chat` không có tool, không có quyền truy vấn DB/Drive hay gọi ngược `Cloud-DMS`, nên dù văn bản trong file bị cài prompt injection, LLM không bao giờ đọc được file ngoài Notebook hay thực thi hành động nào trên `Cloud-DMS`. Phía Frontend cấm render HTML thô từ đầu ra LLM (`AI-AND-LLM.md`).
2. **File đóng gói thư mục (`ArchiveKind = "folder" | "batch"`) trong 1 `FileEntry`:**
   - *Failure scenario:* Người dùng chọn một gói ZIP nhiều file con (`folder`/`batch`), có thể gây loãng ngữ cảnh hoặc lẫn lộn giữa 30 file con bên trong gói.
   - *Disposition (Clarified — Q3 `RESOLVED`):* Bắt buộc mở `ArchiveBrowser` để **chọn từng file con cụ thể (`ArchiveMemberId`)** khi gắn nguồn thuộc gói `folder`/`batch`. `DocumentIndexProcessor` đã gắn `Location = "{memberPath}#page:{n}"` vào `FileTextChunks`, nên hệ thống chỉ lọc đúng các chunk thuộc `member.Path` đã chọn.
3. **Môi trường Windows Dev không có Linux `bwrap` cho PDF (`PDF_SANDBOX_UNAVAILABLE`):**
   - *Failure scenario:* Nếu chạy API/Worker trực tiếp trên Windows thay vì Docker Linux, `FileTextExtractor.PdfAsync` trả `PDF_SANDBOX_UNAVAILABLE` nên file PDF không có chunk và bị chặn trả `422 AI_NO_EXTRACTABLE_TEXT` (không có ngoại lệ fallback).
   - *Disposition (Clarified Rule):* Để AI đọc được file PDF theo đúng nguyên tắc bắt buộc cắt chunk trước khi hỏi, toàn bộ backend/worker **phải chạy qua Docker Linux** (`deploy/Start-Local.ps1` / `deploy/api/Dockerfile`, đã cài sẵn `poppler-utils bubblewrap util-linux`) hoặc môi trường Linux có user namespace cho `bwrap`.
4. **Hết timeout Kong (60s) khi Ollama `qwen2.5:3b` chạy trên CPU:**
   - *Failure scenario:* Kong cắt kết nối sau 60s ở route `/api/` mặc định trước khi Ollama sinh xong câu trả lời.
   - *Disposition (Clarified Rule):* Tách service/route Kong riêng `dms-ai-stream` (`read_timeout: 300000`) và gửi ngay các event mở đầu (`thread`, `citations`) trước khi chờ LLM sinh token.

---

## 10. Feature Lock

```markdown
- Locked scope: Designated-Files AI Notebook Assistant (`ai-chat-integration` v1.1.0) following the NotebookLM pattern (1 Notebook : M designated `FileId`s dropped/selected by user : N chat threads), powered by internal `ai-chat` FastAPI sidecar + Ollama `qwen2.5:3b`, strictly gated on every file by `IFileAccessService.CheckManyCleanOnlyAsync` (`FileScanGate.CleanOnly` blocking `Pending`/`Infected`/`TooLargeToScan`), respecting `file-storage-policy` v1.1.0 (ZIP-only storage, no raw content viewer).
- Deferred work: Auto whole-tenant or folder-wide RAG without explicit file selection, OCR/audio transcription, third-party cloud LLM providers.
- Change path: /sdd-update --feature=ai-chat-integration --artifact=spec --bump=minor --reason="..."
- Lock boundary: Feature-level AI subsystem only; existing search/read, upload, retention, and offboarding contracts remain unchanged.
```

---

## 11. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** `.sdd/features/ai-chat-integration/SPEC.md` (v1.1.0)
- **Recommendation:** Phê duyệt `SPEC.md` v1.1.0 (mô hình Sổ tay nhiều file chỉ định giống LLM Notebook + giữ nguyên `CleanOnly`, Ollama `qwen2.5:3b`, và `ZIP-05`) để khóa Spec làm cơ sở cho `PLAN.md` và `TASKS.md`.
- **Evidence:** Đã đối chiếu trực tiếp với `AI_chat/api.py`, `AI_chat/session_store.py`, `AI_chat/smart_ingestion.py`, `Cloud-DMS/src/CleanArchCqrs.Application/Common/Authorization/FileAccessService.cs`, `DocumentIndexProcessor.cs`, `storage-policy/SPEC.md`, và `CONSTITUTION.md`.
- **Risks and assumptions:** Cần mở rộng `IFileAccessService` thêm `CheckManyCleanOnlyAsync` vì `CheckManyAsync` hiện tại dùng `CleanOrTooLargeToScan` (không chặn `TooLargeToScan`); PDF scan thuần ảnh chưa hỗ trợ OCR.
- **Alternatives considered:** Chỉ giới hạn 1 file mỗi chat (đã mở rộng theo yêu cầu user sang Notebook chứa nhiều file chỉ định); quét cả Tenant (bị loại theo yêu cầu user).
- **Required human decision:** Human Reviewer xác nhận phê duyệt `SPEC.md` v1.1.0.

### Human Final Review
- **Status:** `APPROVED`
- **Decision:** Phê duyệt SPEC.md v1.1.0 theo chỉ đạo trực tiếp của Project Owner.
- **Reviewer:** Human Project Owner
- **Reviewed at:** 2026-12-02T15:53:17+07:00
- **Follow-up:** Thực thi theo PLAN.md và TASKS.md.
