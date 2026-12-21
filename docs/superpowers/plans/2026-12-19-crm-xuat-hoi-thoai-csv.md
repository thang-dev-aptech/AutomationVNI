# CRM: xuất hội thoại và file khách cho Excel — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nhân viên tải một hội thoại trong Inbox CRM ra HTML/TXT/JSON. File khách xuất ra có thêm cột thẻ và cột Zalo, và nhập lại được.

**Architecture:**
- Thêm endpoint `GET api/CrmInbox/message/{id}/export?format=html|txt|json`. Endpoint dùng lại `PageMessageService.GetAsync` để lấy hội thoại đã định dạng, rồi dựng file trong một lớp thuần `CrmConversationExporter`.
- File khách CSV giữ cột cũ ở đầu, nối thêm cột mới ở cuối. Bản nhập đã khớp tiêu đề theo tên chính xác (`FindHeader`), nên tự bỏ qua cột mới. Chỉ cần thêm test để giữ hành vi này.

**Tech Stack:** ASP.NET Core 10, EF Core + PostgreSQL (test bằng Testcontainers), React + Vite + Vitest.

**Spec:** `docs/superpowers/specs/2026-12-19-zalo-bang-ben-design.md`, mục 5.6, 5.7 và bước 1 của mục 6.

## Global Constraints

- **Quyền xuất hội thoại:** `Admin,ContentManager,Reviewer`, giống quyền xuất CSV khách (`CrmCustomerController.Export`). Viewer nhận 403.
  - Đây là chỗ lệch spec mục 5.6. Spec ghi "quyền đọc khách", tức có cả Viewer. Plan theo quy ước sẵn có của dự án: Viewer không được xuất dữ liệu ra file.
- **Giờ trong file** đổi sang giờ Việt Nam (UTC+7), định dạng `dd/MM/yyyy HH:mm`. JSON giữ thêm giá trị UTC gốc dạng ISO 8601.
- **Tệp đính kèm** chỉ ghi đường dẫn hoặc tên tệp lấy từ `AttachmentsJson`, không tải ảnh về.
- **Mỗi lần xuất ghi một dòng log** qua `CrmCustomerService.AddLogAsync(null, "ConversationExport", "conversation=<id>;format=<f>;count=<n>", ct)`. Payload không chứa nội dung tin hay tên người.
- **CSV:**
  - giữ BOM UTF-8 như hiện có;
  - giữ 4 cột cũ đúng thứ tự: `Id,Tên,Số điện thoại,Ngày tạo`;
  - cột mới nối sau: `Thẻ,Kênh Zalo,Tên Zalo,Lần nhắn cuối`.
- **Chống chèn công thức Excel, chỉ áp cho CSV khách** (TXT/HTML/JSON hội thoại không thêm gì):
  - Khi xuất: ô khớp `^'*[=+\-@\t\r]` được thêm **một** `'` ở đầu. Ví dụ `=Lan` → `'=Lan`, `'=Lan` → `''=Lan`, `+8490…` → `'+8490…`, `'Lan` giữ nguyên.
  - Khi nhập (cột tên và SĐT): ô khớp `^'+[=+\-@\t\r]` bị bỏ **một** `'` ở đầu. Nhờ vậy xuất rồi nhập lại trả đúng giá trị gốc, kể cả tên vốn có dấu nháy.
  - Hệ quả đã chấp nhận: file nhập do người tự gõ có tên `'=Lan` sẽ được đọc thành `=Lan`. Đây là cách viết chuẩn để Excel hiện chữ `=Lan`.
- **Không đổi file mẫu nhập** (`GetCsvTemplateBytes`), không đổi cách nhập.

## Review Focus

0. **Nút Xuất ở giao diện** dùng cờ `canCare` của `useAuth` (Admin, ContentManager, Reviewer), khớp quyền backend. Không dùng `canManage` vì cờ đó không có Reviewer.
1. **Hội thoại rất dài (≥ 5.000 tin).** Phải xuất đủ, không cắt, và không lỗi bộ nhớ. Test gắn vào Task 1: 5.000 tin thì ra đủ 5.000 dòng.
2. **Tin có ký tự HTML** (`<script>`, `&`, `"`). File HTML phải hiện đúng chữ, không chạy mã. Test gắn vào Task 1.
3. **Tên bắt đầu bằng `=`** (ví dụ `=HYPERLINK(...)`), tên vốn có dấu nháy, và SĐT `+84…`. CSV có `'` đúng quy tắc, nhập lại ra đúng giá trị gốc. Test gắn vào Task 2.
4. **Xuất CSV khách rồi nhập lại chính file đó.** Không lỗi, không tạo trùng khách đã có SĐT, cột thừa bị bỏ qua. Test gắn vào Task 2.
5. **Hội thoại đã xoá hoặc id không tồn tại** thì trả 404, và không ghi log xuất. Test gắn vào Task 1.

---

### Task 1: API xuất một hội thoại

**Files:**
- Create: `src/Backend.Application/Modules/Crm/Inbox/Application/CrmConversationExporter.cs`
- Modify: `src/Backend.Application/Modules/Crm/Inbox/Application/CrmInboxService.cs`, thêm `ExportMessageAsync`.
- Modify: `src/Backend.Api/Modules/Crm/Inbox/CrmInboxController.cs`, thêm action `ExportMessage`.
- Modify: `tests/Backend.Tests/Modules/Crm/CrmEndpointRoleMatrixTests.cs`, thêm dòng `("GET", "api/CrmInbox/message/{id:guid}/export", Care)`. Nếu `CrmEndpointRoleSuccessMatrixTests.cs` cũng liệt kê endpoint thì thêm vào đó.
- Test: `tests/Backend.Tests/Modules/Crm/Inbox/CrmConversationExportTests.cs`. Gồm test đơn vị cho exporter và test pipeline theo mẫu `CrmProfileCarePipelineTests`.

**Interfaces:**
- Produces:
  - `public enum CrmConversationExportFormat { Html, Txt, Json }`
  - `public static class CrmConversationExporter`, có hàm `public static (byte[] Bytes, string ContentType, string FileName) Build(PageConversationResponse conversation, CrmConversationExportFormat format, TimeZoneInfo vietnam)`
  - `CrmInboxService.ExportMessageAsync(Guid id, CrmConversationExportFormat format, CancellationToken ct)` trả `Task<(byte[] Bytes, string ContentType, string FileName)?>`. Trả null nếu không có hội thoại.
- `FileName` = `hoi-thoai-<8 ký tự đầu của id>-<yyyyMMdd>.<html|txt|json>`. Không đưa tên khách vào tên file.
- `ContentType`: `text/html; charset=utf-8`, `text/plain; charset=utf-8`, `application/json; charset=utf-8`.
- Định dạng từng loại:
  - **TXT:** mỗi tin một dòng `[dd/MM/yyyy HH:mm] <Người gửi>: <nội dung>`. Mỗi tệp đính kèm thêm một dòng thụt lề `  [Tệp] <url hoặc tên>`.
    - Người gửi: `SenderName`. Nếu trống thì dùng `Mình` khi `IsFromPage`, còn lại dùng `Khách`.
  - **HTML:** một trang tự chứa, không có script, CSS nội tuyến. Mọi chữ đi qua `System.Net.WebUtility.HtmlEncode`. Đường dẫn đính kèm chỉ thành `<a>` khi bắt đầu bằng `https://`; còn lại hiện dạng chữ.
  - **JSON:** `{ conversationId, channelName, participantName, exportedAtUtc, messages: [{ id, sentAtUtc, sentAtVietnam, senderName, isFromPage, text, attachments }] }`.
    - `attachments` là `AttachmentsJson` đã parse. Parse lỗi thì là `[]`.

- [ ] **Step 1: Viết test đơn vị cho exporter (đang fail)**
  - `Txt_FormatsVietnamTime_AndSenderFallback`: tin `SentAt` = `2026-12-19T01:05:00Z`, `SenderName` = null, `IsFromPage` = false → dòng bắt đầu `[19/12/2026 08:05] Khách: `.
  - `Html_EncodesText_NoScript`: tin có text `<script>alert(1)</script> & "x"` → file chứa `&lt;script&gt;` và không chứa chuỗi `<script>`.
  - `Html_LinksOnlyHttps`: hai đính kèm `https://a/b.jpg` và `javascript:alert(1)` → có `href="https://a/b.jpg"`, không có `href="javascript:`.
  - `Html_EncodesAttributeAndNames`:
    - Dữ liệu: đính kèm `https://a/b"onmouseover="x`, người gửi `<b>Lan</b>`, tên tệp `<img src=x>.pdf`.
    - Kỳ vọng: số lần xuất hiện `href=` đúng bằng số link `https`; không có chuỗi `onmouseover="`, `<b>`, `<img`; có `&quot;`, `&lt;b&gt;`.
  - `Json_RoundTripsFields`: parse lại JSON, `messages.Length` bằng số tin, `sentAtVietnam` = `19/12/2026 08:05`.
  - `Txt_FiveThousandMessages_AllPresent`: 5.000 tin → đúng 5.000 dòng bắt đầu bằng `[`.
- [ ] **Step 2:** Chạy `dotnet test tests/Backend.Tests --filter CrmConversationExport`. Kỳ vọng: FAIL vì chưa có lớp.
- [ ] **Step 3:** Viết `CrmConversationExporter.Build` như phần Interfaces.
- [ ] **Step 4:** Chạy lại lệnh trên. Kỳ vọng: PASS.
- [ ] **Step 5: Viết test pipeline (đang fail)**
  - `Export_Reviewer_Ok_WritesLog`: GET `.../export?format=txt` với vai trò Reviewer → 200, `Content-Disposition` có tên file `.txt`, và có đúng một `CrmCustomerActionLogs` với `ActionType == "ConversationExport"` và payload **bằng đúng** `conversation=<id>;format=txt;count=<số tin>`.
  - `Export_Viewer_Forbidden`: → 403, không có log.
  - `Export_UnknownOrDeleted_404_NoLog`.
  - `Export_BadFormat_400`: `format=pdf` → 400.
- [ ] **Step 6:** Thêm action `[HttpGet("message/{id:guid}/export")] [Authorize(Roles = "Admin,ContentManager,Reviewer")]` và `ExportMessageAsync`.
  - Thiếu `format` thì mặc định `html`.
  - Lấy múi giờ Việt Nam bằng cách đưa `ResolveVietnamTz` hiện là private trong `CrmCustomerCareService` ra một helper dùng chung `internal`. Không viết bản thứ hai.
- [ ] **Step 7:** Chạy `dotnet test tests/Backend.Tests --filter "CrmConversationExport|CrmEndpointRole"`. Kỳ vọng: PASS.
- [ ] **Step 8:** Commit: `feat(crm): xuất một hội thoại Inbox ra HTML/TXT/JSON`.

### Task 2: CSV khách thêm cột thẻ và Zalo, chống chèn công thức, nhập lại được

**Files:**
- Modify: `src/Backend.Application/Modules/Crm/Customers/Application/ICrmCustomerCsvQueries.cs`, mở rộng `CustomerCsvExportRow`.
- Modify: `src/Backend.Infrastructure/Modules/Crm/Customers/Infrastructure/EfCrmCustomerCsvQueries.cs`, sửa `ListExportRowsAsync`.
- Modify: `src/Backend.Application/Modules/Crm/Customers/Application/CrmCustomerCareService.cs`, sửa `ExportCsvAsync` và `Escape`.
- Test: `tests/Backend.Tests/Modules/Crm/CrmCustomerCsvExportTests.cs`, mới, theo mẫu pipeline.

**Interfaces:**
- Produces: `public sealed record CustomerCsvExportRow(Guid Id, string DisplayName, string? PhoneE164, DateTime CreatedAt, IReadOnlyList<string> Tags, IReadOnlyList<string> ZaloChannels, IReadOnlyList<string> ZaloNames, DateTime? LastMessageAt)`.
- Cách tính từng cột:
  - **`Tags`:** tên các `CrmTag` gắn với khách qua `CrmCustomerTagLinks` (bỏ link và thẻ đã xoá), sắp theo tên.
  - **`ZaloChannels` / `ZaloNames`:** các `CrmCustomerIdentities` chưa xoá, có `Platform == SocialPlatform.Zalo`, kênh chưa xoá, sắp theo `CreatedAt` rồi `Id`. Hai danh sách cùng thứ tự: phần tử thứ i là `SocialChannel.PageName` và `identity.DisplayName ?? ""` của identity thứ i.
  - **`LastMessageAt`:** `max(PageConversations.LastMessageAt)` của các hội thoại có `SocialChannelId` và `ParticipantExternalId` khớp một identity **chưa xoá** bất kỳ của khách, bỏ hội thoại đã xoá. Không có thì null.
  - Truy vấn phải làm theo lô, không gọi một truy vấn cho mỗi khách.
- **Định dạng ô:**
  - `Thẻ`, `Kênh Zalo`, `Tên Zalo` nối bằng `; `.
  - `Lần nhắn cuối` theo giờ Việt Nam `dd/MM/yyyy HH:mm`, trống nếu null.
  - `Ngày tạo` giữ ISO `o` như cũ.
- `Escape(string)` thêm 2 việc:
  - thêm `'` theo quy tắc ở Global Constraints;
  - bọc ngoặc kép khi có `\r`.
- Bước parse nhập bỏ `'` theo quy tắc ở Global Constraints cho cột tên và SĐT, trước khi chuẩn hoá SĐT.

- [ ] **Step 1: Viết test (đang fail)**
  - `Export_HeaderKeepsOldColumnsFirst`: dòng đầu sau BOM = `Id,Tên,Số điện thoại,Ngày tạo,Thẻ,Kênh Zalo,Tên Zalo,Lần nhắn cuối`.
  - `Export_TagsZaloLastMessage`:
    - Dữ liệu: khách có 2 thẻ `B`, `A`; một identity Zalo trên kênh `Zalo VNI` với DisplayName `Lan`; một hội thoại `LastMessageAt` = `2026-12-19T01:05:00Z`.
    - Kỳ vọng: các ô lần lượt là `A; B`, `Zalo VNI`, `Lan`, `19/12/2026 08:05`.
  - `Export_TwoZaloIdentities_SameOrder_SkipsDeleted`: khách có 3 identity Zalo (kênh `K1`/tên `X` tạo trước, `K2`/`Y` tạo sau, một cái đã xoá với hội thoại mới hơn) → `K1; K2`, `X; Y`, và `Lần nhắn cuối` không lấy hội thoại của identity đã xoá.
  - `Export_FormulaCellsPrefixed`: tên `=HYPERLINK("x")` → ô bắt đầu `'=HYPERLINK`; tên `'=a` → `''=a`; tên `'Lan` → `'Lan`; SĐT `+84901234567` → `'+84901234567`.
  - `Export_ThenImport_RoundTrip`:
    - Xuất 2 khách, một có SĐT và một không. Gọi `POST import/preview` với chính file đó.
    - Kỳ vọng: không lỗi tiêu đề. Dòng có SĐT báo trùng (status trùng SĐT như hiện có). SĐT đọc ra `+84901234567`.
  - `Import_StripsFormulaQuote_RoundTrip`: xuất 3 khách tên `=Lan`, `'=Mai`, `'Hoa` (không SĐT), rồi `import/preview` chính file đó → tên đọc ra đúng `=Lan`, `'=Mai`, `'Hoa`.
  - `Export_NoQueryPerCustomer`: dựng `AppDbContext` có `AddInterceptors(counter)` theo mẫu `CrmMessagingAdaptersTests.cs:36`. Tạo dữ liệu trước, đặt lại bộ đếm, rồi gọi `ListExportRowsAsync`. Số lệnh khi có 1 khách phải **bằng** số lệnh khi có 200 khách (mỗi khách có thẻ, identity và hội thoại).
- [ ] **Step 2:** Chạy `dotnet test tests/Backend.Tests --filter CrmCustomerCsvExport`. Kỳ vọng: FAIL.
- [ ] **Step 3:** Sửa record, truy vấn, `ExportCsvAsync` và `Escape`. Ở bước parse nhập, áp quy tắc bỏ `'` của Global Constraints (regex `^'+[=+\-@\t\r]`, bỏ đúng một dấu) cho **cả cột tên và cột SĐT**.
- [ ] **Step 4:** Chạy lại lệnh trên, và chạy `--filter "CrmProfileCare|CrmAuthRoles"` để test CSV cũ vẫn xanh. Kỳ vọng: PASS.
- [ ] **Step 5:** Commit: `feat(crm): CSV khách thêm cột thẻ, Zalo, lần nhắn cuối; chống chèn công thức`.

### Task 3: Nút "Xuất" trong Inbox CRM

**Files:**
- Modify: `CrmApp/src/features/inbox/api/inboxApi.js`, thêm `exportMessage(id, format)` gọi `crmApi.get(\`/CrmInbox/message/${id}/export\`, { params: { format }, responseType: 'blob' })`.
- Modify: phần đầu khung chi tiết hội thoại trong `CrmApp/src/features/inbox/components/InboxDetail.jsx`.
- Test: `CrmApp/src/test/inboxExportConversation.test.jsx`.

**Interfaces:**
- Consumes: endpoint của Task 1.
- Produces: `inboxApi.exportMessage(id: string, format: 'html'|'txt'|'json'): Promise<{ blob: Blob, fileName: string }>`.
  - `fileName` đọc từ header `content-disposition` (ưu tiên `filename*=UTF-8''…`, rồi `filename=`). Thiếu header thì dùng `hoi-thoai.<format>`.
  - `crmApi` gọi cùng origin (`baseURL: '/api'`, `CrmApp/src/api/crmApi.js:57`), nên đọc được header này mà không cần sửa CORS.

**Giao diện:**
- Nút `Xuất` chỉ hiện khi đang mở hội thoại tin nhắn (`kind = message`) và `useAuth().canCare` là true (Admin, ContentManager, Reviewer).
- Bấm nút mở menu 3 mục: `HTML (xem trên trình duyệt)`, `TXT`, `JSON`.
- Tải file theo cách tạo link tải trong `CustomerList.handleExportCsv`, nhưng tên file là `fileName` do `exportMessage` trả về.
- Lỗi thì hiện `Không xuất được hội thoại: <message>`.

- [ ] **Step 1: Viết test (đang fail)**
  - Viewer không thấy nút `Xuất`.
  - Reviewer bấm `Xuất` → `TXT` thì `inboxApi.exportMessage` được gọi với `(id, 'txt')`, và link tải có `download` bằng `fileName` mock trả về (`hoi-thoai-abcd1234-20261219.txt`).
  - Test `exportMessage` riêng: header `content-disposition: attachment; filename=a.txt; filename*=UTF-8''b%20c.txt` → `fileName === 'b c.txt'`.
  - Hội thoại bình luận không có nút.
- [ ] **Step 2:** Chạy `cd CrmApp && npx vitest run src/test/inboxExportConversation.test.jsx`. Kỳ vọng: FAIL.
- [ ] **Step 3:** Viết `exportMessage` và nút cùng menu.
- [ ] **Step 4:** Chạy lại lệnh trên, rồi `npm test`, `npm run lint`, `npx vite build`. Kỳ vọng: tất cả PASS. Bước nén zip của `npm run build` hỏng vì máy ảo không có `zip`; lỗi này đã biết, không tính.
- [ ] **Step 5:** Commit: `feat(crm): nút xuất hội thoại trong Inbox`.

### Task 4: Kiểm tra toàn bộ

- [ ] Chạy `dotnet build` và `dotnet test tests/Backend.Tests` (toàn bộ). Kỳ vọng: PASS. Nếu có lỗi ngoài phạm vi thì ghi rõ tên test và lý do.
- [ ] Chạy `cd CrmApp && npm test && npm run lint && npx vite build`. Kỳ vọng: PASS.
