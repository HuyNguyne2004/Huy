# Thiết kế: Lộ trình đọc hiểu source Cloud-DMS

Ngày: 2026-11-29
Trạng thái: chờ duyệt

## 1. Ý định và lý do

Chủ sở hữu hệ thống (đồng thời là người bảo vệ đồ án) hiện **mù mờ về toàn bộ source code**: không biết dòng code nào phục vụ chức năng gì, và không biết bắt đầu tìm từ đâu khi có lỗi.

Hai năng lực cần đạt được, do chính người dùng nêu ra:

1. **Tự định vị**: nghe một triệu chứng lỗi hoặc một yêu cầu sửa chức năng là biết đi đến file nào — không grep mò, không nhờ AI tìm.
2. **Tự giải trình**: hiểu *vì sao* đoạn code viết như vậy (nghiệp vụ + đánh đổi thiết kế), đủ để ngồi trước bất kỳ người có chuyên môn code và bảo vệ được.

Lý do năng lực 2 quan trọng không kém năng lực 1: mục tiêu không chỉ là sửa được lỗi, mà là **độc lập với AI** và **chịu được chất vấn**.

## 2. Goals / Non-goals / Anti-goals

### Goals
- Người dùng tự định vị được code cho mọi chức năng chính của hệ thống.
- Người dùng giải thích được nghiệp vụ và lý do thiết kế của từng chặng trong các luồng quan trọng.
- Mỗi luồng học xong để lại **1 trang ghi chú** tra cứu được về sau.
- Người dùng nắm được **khuôn lặp lại** của codebase (Controller → MediatR → Handler → Interface → Infrastructure), để 12 feature area còn lại trở thành việc tra cứu chứ không phải đọc hết.

### Non-goals
- Không viết lại tài liệu kiến trúc tổng thể (`ARCHITECTURE.md` đã có).
- Không giải nghĩa từng dòng của cả 178 endpoint / ~28.000 dòng application code.
- Không sửa, refactor hay tối ưu code trong quá trình học. Phát hiện vấn đề thì ghi lại, không sửa.
- Không liên quan đến độ phủ test (Report 5.3 / `system-test-md/`) — đó là công việc riêng.

### Anti-goals (thất bại dù "làm đúng")
- Sinh ra một tập tài liệu dày mà người dùng vẫn không tự định vị được khi có lỗi. Đây chính là cách đã thất bại trước đó: tài liệu kiến trúc tồn tại nhưng người dùng vẫn mù mờ.
- Người dùng đọc thụ động và nhớ chữ của Claude thay vì hiểu code.

## 3. Ràng buộc

- **Xuất phát điểm bằng không**: không giả định người dùng biết CQRS, MediatR, EF Core, DI hay background worker. Mọi khái niệm phải được giải nghĩa ngay khi gặp lần đầu, bằng chính code của dự án chứ không bằng ví dụ trừu tượng.
- **Tài liệu sẵn có không đáng tin**: `README.md` backend và một phần `docs/claude-code-project-guide.md` đã lỗi thời; `CLAUDE.md` ghi "login nằm ở `Users/`" nhưng thực tế login nằm ở `src/CloudDms.Auth.Application/Features/Login/`. **Luôn trace code thật, không suy từ tài liệu.**
- **Hai repo Git độc lập**: `Cloud-DMS/` (backend) và `Cloud-DMS-FE/` (frontend). Luồng đầy đủ đi qua cả hai.
- Tiếng Việt. Identifier, path, CLI command, status token giữ nguyên gốc (theo `AGENTS.md` §5).
- **Mỗi buổi phải tự chứa**: context hội thoại sẽ bị reset giữa các buổi, nên mỗi buổi phải đọc được độc lập và ghi chú phải đủ để quay lại.
- Người dùng phải thực sự đọc code giữa các buổi. Nếu điều này không xảy ra, cách làm này mất tác dụng.

## 4. Các cách đã cân nhắc

| Cách | Nội dung | Đánh đổi |
|---|---|---|
| A. Claude viết tài liệu bản đồ chức năng | Mỗi chức năng 1 trang: triệu chứng → file, trace request, lý do thiết kế. Người dùng đọc. | Có tài liệu ngay, nhưng đọc thụ động; bị hỏi lệch khỏi trang tài liệu là tắc. Đã chứng minh không hiệu quả: `ARCHITECTURE.md` tồn tại mà người dùng vẫn mù mờ. |
| B. Lộ trình đọc code có hướng dẫn | Claude chỉ thứ tự đọc và câu hỏi kiểm tra; người dùng đọc code thật. | Hiểu thật, nhưng không đọng lại tài liệu tra cứu. |
| **C. B + ghi chú đọng lại (ĐÃ CHỌN)** | Đi theo B từng luồng, hết mỗi luồng đúc kết 1 trang ghi chú. | Đạt cả hai mục tiêu; chậm nhất, cần nhiều phiên. |
| D. (loại) Dump toàn bộ kiến trúc một lần | — | 178 endpoint, đọc xong không nhớ gì. Trùng với tài liệu đã có. |

Người dùng chọn **C** vào 2026-11-29, và bổ sung yêu cầu: **phải giải nghĩa từng đoạn code làm gì và phục vụ chức năng nào**, không chỉ chỉ cho đọc.

## 5. Thiết kế lộ trình

### 5.1 Nguyên lý: dạy khuôn trước, dạy nội dung sau

Khảo sát cho thấy 12 feature area của DMS lặp lại đúng một khuôn. Vì vậy **Buổi 0 dạy khuôn đó**, rồi mỗi buổi sau chỉ là một thực thể cụ thể của khuôn. Đây là điểm đòn lực cao nhất: hiểu khuôn một lần thì ~28.000 dòng còn lại trở thành tra cứu.

### 5.2 Thứ tự các buổi (cơ sở → phức tạp)

| # | Buổi | Lý do đặt ở vị trí này |
|---|---|---|
| 0 | **Khuôn chung + cách đọc một handler bất kỳ** | Chìa khóa cho mọi buổi sau. Lấy `Login` làm ví dụ vì handler ngắn (62 dòng). |
| 1 | **Login**: FE → Kong → proxy DMS → Auth API → handler → Redis → cookie | Mọi chức năng khác đều cần danh tính trước. Giải thích luôn vì sao Redis **fail closed** và vì sao login trả 503. |
| 2 | **"Tôi là ai" + phân quyền**: `MeController`, snapshot quyền trong Redis, `KongTokenAuthenticationHandler` + mTLS | Trả lời câu hỏi reviewer hay hỏi nhất: làm sao hệ thống biết request này là ai và được làm gì. |
| 3 | **Upload file** (gồm nén ZIP trong suốt, quét virus, trừ quota) | Chức năng trung tâm của DMS. |
| 4 | **Download / đọc file** (ticket query string, range + giải nén, presigned chỉ S3) | Cặp đôi của buổi 3; giải thích vì sao không bung ZIP ra server. |
| 5 | **Drive / thư mục / chia sẻ (ACL)** | Nơi quyền truy cập được quyết định thực sự. |
| 6 | **Tìm kiếm lai**: MySQL full-text + Qdrant/E5, hợp nhất RRF, SQL/ACL kiểm lại | Phức tạp nhưng là điểm nhấn kỹ thuật khi bảo vệ. |
| 7 | **Quota 4 tầng** | Nhiều khái niệm dễ lẫn: granted / used / retained / external / reservation. |
| 8 | **Mời người dùng: Invitation → outbox → `IdentityProvisioningWorker` → Auth** | Buổi đầu tiên ra khỏi mô hình request/response đồng bộ. |
| 9 | **14 background worker** | Điểm mù lớn nhất, và chỉ hiểu được sau khi đã nắm buổi 8. |
| 10 | **Ba cấp quản trị** (SystemAdmin / TenantAdmin / DepartmentAdmin) | Chủ yếu là áp dụng lại khuôn đã học; đọc nhanh. |

Thứ tự này có thể điều chỉnh nếu khảo sát sau cho thấy một luồng quá dài, nhưng **buổi 0, 1, 2 giữ nguyên vị trí**.

### 5.3 Cấu trúc mỗi buổi (3 phần)

1. **Giải nghĩa** — Claude đi từng chặng của luồng; với mỗi đoạn code nói rõ *đoạn này làm gì* (kỹ thuật) và *phục vụ nghiệp vụ nào* (lý do tồn tại). Đọc bằng `file:line` thật, không paraphrase tài liệu.
2. **Người dùng đọc lại + kiểm tra** — Claude đặt 3-5 câu hỏi; người dùng trả lời từ code. Trả lời sai thì giải nghĩa lại cho đến khi đúng. Bước này không thể bỏ: nó là khác biệt duy nhất giữa cách C và cách A.
3. **Đúc kết** — Claude viết 1 trang ghi chú theo template ở 5.4.

### 5.4 Template trang ghi chú

```
# <Tên chức năng>
## Entry point        — URL + file:line nơi request vào
## Các chặng          — bảng: file:line | làm gì | nghiệp vụ
## Dữ liệu đi đâu     — MySQL / Redis / storage / Qdrant, cái nào là source of truth
## Nơi hay lỗi        — triệu chứng quan sát được → file cần mở đầu tiên
## Lý do thiết kế     — câu trả lời sẵn cho reviewer ("vì sao làm thế?")
## Câu hỏi bẫy        — câu hỏi reviewer có thể hỏi mà dễ trả lời sai
## Đã phát hiện       — code đáng nghi / trùng lặp; ghi lại, KHÔNG sửa
```

Mục **Nơi hay lỗi** phục vụ năng lực 1; mục **Lý do thiết kế** và **Câu hỏi bẫy** phục vụ năng lực 2.

### 5.5 Nơi đặt file

`Cloud-DMS/docs/superpowers/learning/NN-<ten-luong>.md`, số thứ tự theo buổi. Một file `00-index.md` liệt kê các buổi và trạng thái.

## 6. Đã chốt trong hội thoại

- Cách làm: C (lộ trình đọc + ghi chú).
- Bắt đầu từ chức năng cơ sở nhất, không dàn đều.
- Phải giải nghĩa từng đoạn code, không chỉ chỉ cho đọc.

## 7. Điều để người thực hiện tự quyết

- Mức chi tiết "từng dòng" vs "từng khối" cho mỗi chặng — điều chỉnh theo độ khó thật của đoạn code.
- Có vẽ sơ đồ hay không, và vẽ bằng text hay bằng ảnh.
- Số lượng buổi thực tế có thể gộp/tách (ví dụ buổi 3 có thể phải tách thành 2).
- Cách kiểm tra ở bước 2 (câu hỏi mở hay yêu cầu chỉ ra file).
