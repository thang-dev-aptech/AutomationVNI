# Thiết kế: bảng bên kiểu ZChat, bấm icon mở bảng, khoá lần đầu (tiện ích 1.8.0)

Ngày: 2026-12-21. Nối tiếp `2026-12-19-zalo-bang-ben-design.md` (bản 1.7.0, PR #39). Thay cho kế hoạch `docs/superpowers/plans/2026-12-21-zalo-bam-icon-mo-bang-ben.md` (bản 1.7.1, reviewer trả FAIL, chưa làm).

## 1. Quyết định của chủ dự án (2026-12-21)

| Câu hỏi | Trả lời |
|---|---|
| Bấm icon tiện ích | "mặc định khi ấn vào extensions thì sẽ mở side panel luôn thay vì popup" |
| Tab không phải Zalo | "Ở tab khác thì extensions sẽ bị mất khi bấm vào tab zalo thì lại mở lại" |
| Khoá bảng | "khi nào đưa được hết chat về rồi thì mới interact được với extensions": khoá tới khi xong **đồng bộ + tin cũ + tên nhóm** |
| Giao diện | "làm cấu trúc giống với ZChat"; màn chính **chỉ có ô chức năng** như ZChat; **màu sáng theo CRM** |
| Lấy tin cũ | "1 lời gọi Zalo mỗi 15 giây và khoảng 15 nhóm thôi" (thay cho lấy mọi nhóm, cách 30 giây) |

ZChat chèn thanh công cụ vào trang Zalo Web. Ta **chỉ chép cấu trúc** vào bảng bên của Chrome; không chèn gì vào trang Zalo (phản mục tiêu ở spec 1.7.0 §2 vẫn giữ).

## 2. Phạm vi

**Làm**
1. Bấm icon tiện ích mở bảng bên, bỏ popup.
2. Bảng bên chỉ có trên tab Zalo (như 1.7.0), và tắt ngay khi tab đó rời Zalo.
3. Màn khoá lần đầu: chưa dùng được chức năng khách cho tới khi xong 3 bước.
4. Giao diện kiểu ZChat: thanh trên, ô tìm chức năng, các nhóm ô có icon, bấm ô mở màn riêng có nút quay lại và thanh nút dưới.
5. Lấy tin cũ: chỉ 15 nhóm, nhịp 15 giây (tiện ích và CRM).

**Không làm**
- Không chèn DOM, không bấm hộ, không gửi tin, không gửi hàng loạt, không tự kết bạn, không AI trả lời. Các ô ZChat loại này không có ở ta.
- Không đổi trần 100 tin mỗi nhóm, 60 lời gọi mỗi giờ, 200 lời gọi mỗi ngày, 120 giây giữa hai máy khác nhau.
- Không làm nhãn Zalo → thẻ (spec 1.7.0 §5.5 vẫn chờ đo). Ô này hiện nhãn "Sắp có" và không bấm được.

## 3. Thiết kế

### 3.1 Bấm icon

- `manifest.json`: bỏ `action.default_popup`. Giữ `popup.html` để dùng lại bên trong bảng (§3.4) và cho chế độ `?view=tab`.
- `setPanelBehavior({ openPanelOnActionClick: false })` như 1.7.0, thêm `chrome.action.onClicked`:
  - Tab đang ở `chat.zalo.me`: gọi `chrome.sidePanel.open({ tabId })` **ngay trong hàm xử lý**, không có `await` nào trước (Chrome đòi cử chỉ người dùng).
  - Tab khác: chuyển tới tab Zalo đầu tiên đang mở (và đưa cửa sổ của nó lên trước); không có thì mở tab mới `https://chat.zalo.me/`. Bảng chưa mở được ở lần bấm này vì đã qua `await`; người dùng bấm icon lần nữa trên tab Zalo. Đây là *quyết định của mình*.
- Bật/tắt bảng theo tab giữ như 1.7.0: `setOptions({ enabled:false })` chung, `setOptions({ tabId, path:'panel.html', enabled:true })` cho từng tab Zalo. Không dùng `side_panel.default_path`. Chrome tự giấu bảng khi sang tab khác và hiện lại khi quay về tab Zalo.

### 3.2 Tab Zalo rời Zalo hoặc tải lại

Lỗi chặn của reviewer kế hoạch 1.7.1: tab Zalo chuyển sang trang khác mà bảng vẫn hiện khách cũ.

- `tabs.onUpdated` với `status === 'loading'` trên một tab đang có chat mở: xoá chat đang mở của tab đó (`setOpenChat(tabId, null)` qua `panelEvent`) **trước** mọi việc khác.
- URL mới không phải Zalo: tắt bảng cho tab đó như 1.7.0.

### 3.3 Màn khoá lần đầu

**Khi nào khoá.** Lần đầu một tài khoản Zalo được ghép trên lần cài này, hoặc lần đầu sau khi lên 1.8.0. Mốc lưu trong `chrome.storage.local`, khoá theo UID Zalo: `setup[uid] = { status, groups, startedAt }`.
- `status`: `running`, `done` hoặc `skipped`.
- `groups`: danh sách chụp lúc bắt đầu, gồm tối đa **15 nhóm** có tin gần nhất (`lastAt` lớn nhất) trong các nhóm đủ điều kiện lấy tin cũ như hiện nay (không ẩn, đã có tin thật qua máy này).
- Đã `done` hoặc `skipped` thì không khoá lại, kể cả khi ngắt rồi ghép lại cùng UID, hay khi có nhóm mới.

**Ba bước (đều phải xong mới mở khoá):**

| Bước | Xong khi |
|---|---|
| 1. Đồng bộ chat | Đã ghép, đã có danh sách chat ẩn, lần đẩy danh sách chat đầu tiên lên CRM thành công, và hàng đợi tin đã trống ít nhất một lần |
| 2. Tin cũ | Mọi nhóm trong `groups` đã xong (đủ 100 tin, hết tin, hoặc bị bỏ vì thành nhóm ẩn hay không còn đủ điều kiện) |
| 3. Tên nhóm | Không còn nhóm chưa tên nào cần hỏi lúc này (`nameCandidates(...)` rỗng; nhóm đã hỏi trong 24 giờ coi là đã hỏi) |

**Màn khoá hiện:**
- tiêu đề "Đang chuẩn bị dữ liệu";
- 3 bước, mỗi bước có trạng thái ("Xong", "Đang làm 7/15", "Chờ");
- thời gian còn lại ước tính, tính từ số lời gọi còn lại nhân 15 giây;
- hàng nút dưới cùng: "Kết nối", "Chép báo cáo", "Ngắt kết nối". Các nút này luôn dùng được.

**Khi bị dừng** (dừng an toàn như `chua-ban-giao`, chạm trần giờ hoặc ngày, Zalo báo lỗi, nhiều tab Zalo):
- Hiện lý do bằng chữ dễ hiểu và nút sửa nếu có: "Gỡ dừng an toàn", "Thử lại", hoặc "Đóng bớt tab Zalo".
- Có thêm link nhỏ **"Bỏ qua, dùng luôn"**. Bấm vào thì `status = 'skipped'`; phần còn lại chạy nền như 1.7.0, và ô Đồng bộ hiện cảnh báo vàng. Đây là *quyết định của mình*: thiếu lối ra này thì một lần dừng không gỡ được sẽ khoá bảng mãi. Chủ dự án bỏ được nếu không muốn.

Chưa ghép (chưa kết nối CRM) thì bảng hiện màn kết nối (§3.4), không hiện màn khoá.

### 3.4 Giao diện kiểu ZChat (màu sáng CRM)

Màu lấy từ `CrmApp/src/index.css`:
- nền `#F5F7FB`, mặt ô `#FFFFFF`, viền `#E4E7EC`;
- chính `#2867AC`, đậm `#1C4B7E`, nhạt `#EAF2FB`;
- nhấn cam `#BD570A`, xanh lá `#067647`, cảnh báo `#B54708`, lỗi `#B42318`.

Bảng rộng mặc định khoảng 360 px, nên ô xếp 2 cột.

```
┌ [VNI] Zalo → CRM ───── ● Đã kết nối ──┐   thanh trên: tên + trạng thái
│ 🔍 Tìm chức năng…                      │   lọc ô theo tên, không phân biệt dấu
├ KHÁCH HÀNG ───────────────────────── ▲┤   tiêu đề nhóm có màu, thu gọn được
│ [👤 Khách đang chat ] [🏷 Thẻ        ] │
│ [   Nguyễn Văn A   ] [   2 thẻ      ] │   dòng phụ = số liệu sống, như ZChat
│ [📝 Ghi chú        ] [🕘 Lịch sử     ] │
├ TIN MẪU ──────────────────────────── ▲┤
│ [💬 Tin mẫu · 12   ]                   │
├ DỮ LIỆU CRM ──────────────────────── ▲┤
│ [📤 Xuất hội thoại ] [📊 File khách  ] │   mở trang CRM tương ứng
│ [🏷 Nhãn Zalo · Sắp có]                │
├ ĐỒNG BỘ ──────────────────────────── ▲┤
│ [🔄 Chat · 320     ] [📜 Tin cũ 15/15] │
│ [👥 Tên nhóm · xong] [🙈 Chat ẩn · lọc] │
├ HỆ THỐNG ─────────────────────────── ▲┤
│ [🔗 Kết nối CRM    ] [📄 Chép báo cáo] │
│ [🛡 Gỡ dừng an toàn] [⏻ Ngắt kết nối ] │   "Gỡ dừng" chỉ hiện khi đang dừng
└ [ Mở CRM ]                [ Làm mới ] ┘   thanh nút dưới cố định
```

**Ô và màn riêng.** Bấm ô thì mở màn riêng với đầu màn "← Tên chức năng" và thanh nút dưới riêng.

| Ô | Màn riêng / việc làm | Dòng phụ trên ô |
|---|---|---|
| Khách đang chat | Thẻ khách 1.7.0: tên, SĐT, thẻ, nhắc việc, "Mở trong CRM" | tên khách; "Chưa có trong CRM"; "Nhóm"; "Chưa mở chat" |
| Thẻ | gắn/gỡ thẻ (`panel-tags`, `panel-tag`) | số thẻ |
| Ghi chú | ô nhập + danh sách ghi chú (`panel-note`), nút dưới "Lưu" | số ghi chú |
| Lịch sử | dòng thời gian khách | ngày hoạt động gần nhất |
| Tin mẫu | tìm + danh sách + "Chép" (`panel-quick-replies`) | số tin mẫu |
| Xuất hội thoại | mở `/inbox` của CRM (nút "Xuất" ở từng hội thoại) | — |
| File khách | mở trang khách của CRM (xuất CSV cho Excel) | — |
| Nhãn Zalo | không bấm được | "Sắp có" |
| Chat | số chat đã đưa về, tin đang chờ, gửi gần nhất, danh sách chat như popup cũ | số chat |
| Tin cũ | tiến độ 15 nhóm, tạm dừng / tiếp tục | `x/15` |
| Tên nhóm | trạng thái, "Thử lấy tên nhóm" | "xong" hoặc "còn N" |
| Chat ẩn | giải thích chat ẩn được lọc, không bao giờ rời trình duyệt | "đang lọc" |
| Kết nối CRM | màn kết nối/ghép của popup cũ | tên CRM |
| Chép báo cáo | chép ngay, báo "Đã chép" | — |
| Gỡ dừng an toàn | như nút cũ (`halt-clear`) | lý do dừng |
| Ngắt kết nối | hỏi lại rồi ngắt | — |

- **Chat ẩn hoặc chat chưa biết là gì:** mọi ô khách hiện "Không hiện cho chat này", không gửi `panel-*`, như 1.7.0.
- **Màn kết nối dùng lại `popup.html?view=panel` trong một iframe**, không viết lại luồng ghép đã có test. `?view=panel` giấu phần trùng với các ô (chat, lịch sử nhóm, menu). Đây là *quyết định của mình*.
- **Ô số liệu sống** đọc từ `panel-view` và từ trạng thái mà popup đang đọc. Không thêm lời gọi CRM nào chỉ để vẽ ô.

### 3.5 Lấy tin cũ: 15 nhóm, nhịp 15 giây

**Tiện ích (`core.js`):**
- `PACE.MIN_GAP_MS` 30000 → 15000;
- `PACE.JITTER_MS` 30000 → 5000 (khoảng 15–20 giây một lời gọi);
- `HOUR_CAP` và `DAY_CAP` giữ nguyên.

**Chọn nhóm:** chỉ lấy tin cũ cho các nhóm trong `setup[uid].groups`. Hết 15 nhóm thì việc lấy tin cũ dừng hẳn; nhóm khác chỉ có tin Zalo Web tự tải, như trước 1.4.0. Hỏi tên nhóm vẫn áp cho mọi nhóm chưa tên, vì một lời gọi hỏi được 20 nhóm.

**CRM (`EfZaloPersonalStore.ActiveCalls.cs`):**
- Cùng máy: lượt kế được cấp sớm nhất ở `max(GrantedAt + 15 giây, NotAfter + Slack)`, tức 15 giây tính từ lúc cấp lượt trước. Hiện nay là `NotAfter + Slack + 30 giây`, tức 45 giây sau lúc cấp; cộng độ lệch của tiện ích thì thực tế khoảng 45–60 giây một lời gọi;
- `OtherDeviceGap`, `HourLimit` và `DayLimit` giữ nguyên.
- Sửa test CRM đang ghi số 30 giây.

**Ước tính:** 120 giây chờ sau khi ghép (giữ như cũ), cộng tối đa 15 nhóm × 2 lời gọi × khoảng 17 giây, cộng vài lời gọi tên nhóm. Tổng khoảng 10–11 phút trong trường hợp xấu nhất.

**Rủi ro:** nhịp nhanh hơn khoảng 3 lần so với hiện nay (45–60 giây xuống 15–20 giây), nên khả năng Zalo để ý tăng lên. Chủ dự án đã chọn đổi tốc độ lấy ít nhóm hơn (15 thay vì mọi nhóm).

### 3.6 Lên bản 1.8.0 từ 1.7.0

- Chưa có `setup[uid]`: chụp 15 nhóm như §3.3. Nhóm đã đủ 100 tin tính là xong, nên phần lớn máy đã chạy 1.7.0 chỉ khoá rất ngắn.
- Lịch sử đang chạy cho nhóm ngoài 15 nhóm thì dừng ở lần chọn nhóm kế tiếp, không cắt giữa một lời gọi.

## 4. Acceptance criteria

| # | Đầu vào | Kết quả mong đợi | Kiểm bằng |
|---|---|---|---|
| AC1 | Bấm icon trên tab `chat.zalo.me` | `sidePanel.open({tabId})` được gọi đồng bộ trong `action.onClicked`; manifest không có `default_popup` | Chromium + core test |
| AC2 | Bấm icon trên tab khác, có tab Zalo | tab Zalo được chọn, không mở tab mới | Chromium |
| AC3 | Bấm icon trên tab khác, không có tab Zalo | mở đúng 1 tab `https://chat.zalo.me/` | Chromium |
| AC4 | Tab Zalo đang mở chat khách rồi chuyển sang `https://example.com` | chat đang mở của tab bị xoá trước khi bảng nhận được trạng thái mới; bảng của tab bị tắt | Chromium |
| AC5 | Ghép lần đầu, 20 nhóm đủ điều kiện | `setup.groups` có đúng 15 nhóm `lastAt` lớn nhất; nhóm ẩn không có trong đó | unit |
| AC6 | Đang `running` | màn khoá hiện 3 bước; ô khách không hiện; `panel-*` của khách không được gửi; Kết nối / Chép báo cáo / Ngắt vẫn bấm được | Chromium |
| AC7 | Cả 3 bước xong | `status = 'done'`, màn ô hiện; ghép lại cùng UID không khoá lại | unit + Chromium |
| AC8 | Đang khoá và bị dừng `chua-ban-giao` | hiện lý do + "Gỡ dừng an toàn" + "Bỏ qua, dùng luôn"; bấm bỏ qua → `skipped`, mở khoá, ô Đồng bộ có cảnh báo | Chromium |
| AC9 | Chọn nhóm lấy tin cũ khi `setup.groups` có 15 nhóm và còn nhóm khác chưa lấy | chỉ chọn nhóm trong 15; hết 15 thì không chọn nhóm nào | unit |
| AC10 | Hai lời gọi liền nhau cùng máy | tiện ích lên lịch cách ≥ 15 000 ms và ≤ 20 000 ms; CRM cấp giấy phép lời gọi thứ hai sau 15 giây, từ chối trước 15 giây | unit + backend test |
| AC11 | Gõ "ghi chu" vào ô tìm | chỉ còn ô "Ghi chú" (không phân biệt dấu) | Chromium |
| AC12 | Chat đang mở là chat ẩn | mọi ô khách hiện "Không hiện cho chat này"; không có `panel-*` nào được gửi | Chromium (giữ test 1.7.0) |

Còn phải thử tay trên Zalo thật trước khi phát hành:
- 4 phép thử của 1.7.0;
- bấm icon;
- lên bản từ 1.7.0;
- thời gian khoá thực tế khi có 15 nhóm.

## 5. Thứ tự giao hàng

1. **CRM:** đổi nhịp 15 giây tính từ lúc cấp. Nhánh nhỏ tách từ `main`, kèm test backend.
2. **Tiện ích 1.8.0** trên `claude/zalo-ban-do` (PR #39):
   1. bấm icon và tab rời Zalo;
   2. chọn 15 nhóm, nhịp mới, trạng thái `setup`;
   3. giao diện ô và màn khoá.
3. Zip bản dev vào outbox để chủ dự án thử. Hỏi trước khi push.

Tiện ích 1.8.0 vẫn chạy với CRM chưa đổi nhịp: CRM từ chối giấy phép sớm thì tiện ích chờ rồi thử lại, chỉ chậm hơn.

## 6. Rủi ro đã biết

- Nhịp 15 giây (§3.5).
- Nút "Bỏ qua, dùng luôn" làm việc khoá không tuyệt đối (§3.3).
- Màn kết nối dùng iframe: chiều cao và menu ⋯ của popup phải chỉnh cho vừa (`?view=panel`).
- Ô "Xuất hội thoại": API bảng bên (PR #38) chưa trả mã hội thoại CRM, nên bản 1.8.0 mở `/inbox`. Nhân viên tự chọn hội thoại rồi bấm "Xuất". Muốn mở thẳng hội thoại (`/inbox?id=…`) thì phải thêm trường vào API, để sau.
