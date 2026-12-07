# ARCH-ONION-07 · Đường ghi DB tại B

**B = `f359734`**, PCS **AutomationVNI**, **R-063 / I-4 / AC-4**. Số ở cột **B · Save** đếm lần gọi `SaveChangesAsync`, kể cả lần gọi khi tracker rỗng. Cột thứ tự ghi nêu các bước stage và flush trong code. **Không** ở cột **Transaction** nghĩa là use case dựa vào cơ chế transaction của EF tại từng lần Save. Cột **Sau** cho t8.

Tiền tố `A/`, `I/`, `API/` tương ứng `src/Backend.Application/Modules/`, `src/Backend.Infrastructure/Modules/`, `src/Backend.Api/Modules/`. `Generic` là [GenericRepository.cs](../../../src/Backend.Application/Shared/Repositories/GenericRepository.cs). Dòng trong bảng thuộc commit B. Các controller dùng thao tác kế thừa tại `src/Backend.Api/Shared/BaseController.cs:47–95`.

## MediaAsset, PostMedia và MediaEmbedding

| Use case | B · Save | Transaction | B · Thứ tự ghi và file:dòng | Sau |
| --- | ---: | --- | --- | --- |
| MediaAsset · tạo từ metadata | 1 | Không | Insert asset đã audit. `A/MediaAsset/MediaAssetRepository.cs:223–245`, `Generic:32–39`. | |
| MediaAsset · upload | 2 khi tạo xong, tối đa 3/file ảnh | Không | Ghi file vào storage → insert asset → cập nhật URL preview/audit → nếu MIME là ảnh, thử AI rồi lưu metadata nếu tới bước Save. Hai Save tạo asset xảy ra trước AI, kể cả khi AI lỗi. `API/MediaAsset/MediaAssetController.cs:86–116`, `A/MediaAsset/MediaAssetRepository.cs:124–145`, `Generic:32–39`, `I/MediaAsset/MediaIntelligenceService.cs:69–75`. | |
| MediaAsset · upload batch | Tổng từng file | Không | Cùng chuỗi upload cho từng file, xử lý tuần tự. File bị từ chối trước khi tạo có 0 Save, lỗi của một file có thể xảy ra sau khi đã ghi một phần. `API/MediaAsset/MediaAssetController.cs:120–159`. | |
| MediaAsset · nhập từ Drive | 2/file mới | Không | Lưu bytes vào storage → insert asset, nguồn Drive, ID file và folder đã map → cập nhật URL preview/audit. `A/MediaAsset/MediaAssetRepository.cs:173–194`, `Generic:32–39`. | |
| MediaAsset · đổi vị trí/tên từ Drive | 0–1/file | Không | Nếu khác, đổi `FolderId` và/hoặc tên gốc đã trim, audit và lưu một lần. `A/MediaAsset/MediaAssetRepository.cs:201–220`. | |
| MediaAsset · move nhiều asset | 0–1 | Không | Rỗng ID → 0. Kiểm quyền đích khi có folder, lấy asset active theo ID, stage `FolderId` và audit, một Save cả lô kể cả truy vấn không trả hàng nào. `A/MediaAsset/MediaAssetRepository.cs:249–285`. | |
| MediaAsset · sửa metadata/caption | 0–1 | Không | Không tìm thấy hoặc caption bị queue khóa → 0. Kiểm khóa trước mọi sửa đổi → ghi field được gửi và audit cùng lần. `A/MediaAsset/MediaAssetRepository.cs:303–322`, `API/MediaAsset/MediaAssetController.cs:47–65`. | |
| MediaAsset · set preview sau render | 1 | Không tại repo | Gán URL preview và audit. `A/MediaAsset/MediaAssetRepository.cs:296–300`, caller `A/GenerationJob/GenerationJobPipelineService.cs:1322,1596,1731`. | |
| MediaAsset · phân tích ảnh đơn hoặc toàn kho | 1/ảnh tới bước lưu | Không | AI → alt text, mô tả, tags, `UpdatedAt` → Save. Bulk duyệt ảnh active theo `CreatedAt`, bỏ ảnh đã có keyword trừ `force`, giữ phần đã lưu nếu dừng/lỗi. `I/MediaAsset/MediaIntelligenceService.cs:38–76,83–139`. | |
| MediaAsset · phân tích layout đơn hoặc theo folder | 1/ảnh tới bước lưu | Không | AI → trộn metadata layout vào tags, gán audit AI → `Update` + Save. Bulk lọc ảnh active trong folder, duyệt theo `CreatedAt`, giữ phần đã lưu. `I/MediaAsset/MediaIntelligenceService.cs:142–213,273–305`. | |
| MediaAsset · sinh caption đồng bộ | 0–1 | Không | Đặt marker → kiểm queue → sinh caption theo Page → ghi caption/`UpdatedAt` bằng Save có deadline riêng → nhả marker. Từ chối trước lưu có 0 lần Save. `API/MediaAsset/MediaAssetController.cs:231–260`, `I/MediaAsset/MediaIntelligenceService.cs:340–350,429–465`. | |
| MediaAsset · caption worker, CAS | 0 | Không | Nếu ảnh còn caption rỗng theo `IsNullOrWhiteSpace`, sinh rồi chạy tối đa 1 `ExecuteUpdate`. **WHERE** `Id == mediaId && !IsDeleted && Caption == observed` (giá trị đọc ban đầu, kể cả null/khoảng trắng). SET `Caption`, `UpdatedAt`. 0 hàng → báo skipped. `I/MediaAsset/MediaIntelligenceService.cs:476–489`. | |
| PostMedia · tạo liên kết | 1 | Không tại repo | Insert `PostId, MediaId, MediaRole, SortOrder` đã audit. `A/MediaAsset/MediaAssetRepository.cs:427–438`, `Generic:32–39`. | |
| PostMedia · sửa liên kết | 0–1 | Không | Nếu row active tồn tại, sửa role/thứ tự theo DTO và audit. `A/MediaAsset/MediaAssetRepository.cs:441–451`. | |
| PostMedia · thay cover | 1 | Không tại repo | Update cover active đầu tiên theo `SortOrder`, reset thứ tự về 0, nếu thiếu, insert cover. `A/MediaAsset/MediaAssetRepository.cs:455–478`. | |
| PostMedia · xóa mềm liên kết theo role | 0–1 | Không tại repo | Stage soft-delete mọi row active theo `postId` và tập role, lưu khi có hàng. `A/MediaAsset/MediaAssetRepository.cs:486–495`. | |
| PostMedia · thay ảnh nguồn template | 0–1 + N | Không tại repo | Soft-delete các `TemplateSource` cũ một lần nếu có → mỗi media ID insert và Save riêng theo chỉ số mảng. `A/MediaAsset/MediaAssetRepository.cs:503–524`, `Generic:32–39`, API caller `API/Post/PostController.cs:417`. | |
| PostMedia · thay gallery | 0–1 + N | Không tại repo | Soft-delete cover/attachment cũ một lần nếu có → mỗi media ID insert và Save riêng, đầu là Cover, còn lại Attachment. `A/MediaAsset/MediaAssetRepository.cs:534–555`, `Generic:32–39`. | |
| PostMedia · tạo bài từ media đã chọn | N Save PostMedia mỗi Page, cộng lần lưu của Post/Workflow ở module gọi | Có, transaction của caller | Trong mỗi Page, tạo draft → thay gallery của draft mới → submit review → approve. Các Page dùng cùng transaction, commit sau vòng lặp, rollback khi lỗi. `A/Post/PostFromMediaService.cs:58–75`. | |
| MediaEmbedding · tạo | 1 | Không | Insert asset ID, model, dimension, embedding, source text và audit. `A/MediaEmbedding/MediaEmbeddingRepository.cs:37–49`, `Generic:32–39`. | |
| MediaEmbedding · sửa | 0–1 | Không | Nếu row active tồn tại, áp các trường được gửi và audit → Save. `A/MediaEmbedding/MediaEmbeddingRepository.cs:52–64`. | |
| Xóa mềm MediaAsset, PostMedia, MediaEmbedding hoặc SocialChannel | 0–1/ID | Không tại repo | Controller gọi repo kế thừa. Tìm row active theo ID → cập nhật cờ/xóa audit → Save khi tìm thấy. Drive dùng cùng đường cho file đã import. `src/Backend.Api/Shared/BaseController.cs:89–95`, `Generic:28–30,92–100,130–135`. | |
| Ghi kế thừa của repo trong cụm | 1 cho Create/MultiCreate, 0–1 cho Update/Delete, tổng từng hàng cho MultiUpdate/MultiSoftDelete | Không tại repo | Tạo áp audit rồi Add/AddRange và Save. Update giữ created audit, áp giá trị mới, cập nhật audit rồi Save. Hai vòng lặp gọi virtual method theo thứ tự input, xóa folder dùng override ở dưới. Ghi nhận hợp đồng repository kế thừa. `Generic:32–114`. | |

## MediaFolder

| Use case | B · Save | Transaction | B · Thứ tự ghi và file:dòng | Sau |
| --- | ---: | --- | --- | --- |
| Tạo folder | 1 sau validation | Không | Kiểm parent/cùng Page hoặc duy nhất một root → tạo folder và audit. `A/MediaFolder/MediaFolderRepository.cs:587–622`, `Generic:32–39`. | |
| Sửa/đổi cha folder | 0–1 | Không | Tìm folder active → sửa metadata, nếu đổi cha, kiểm cùng Page/chống cycle hoặc root duy nhất → cập nhật audit và Save. `A/MediaFolder/MediaFolderRepository.cs:724–765`. | |
| Xóa mềm thủ công | 0–1 | Không | Có folder con active → chặn. Stage đưa asset active trực tiếp về `FolderId=null` và audit → stage xóa mềm folder → cùng một Save. Nếu folder không tồn tại, base trả false trước Save. `A/MediaFolder/MediaFolderRepository.cs:773–789`, `Generic:92–100`. | |
| Xóa nhánh khi Drive báo xóa/di chuyển ra ngoài | 1 | Không | Tập ID gốc và hậu duệ → stage xóa mềm folder active → stage xóa mềm asset active thuộc tập ID → cùng một Save, kể cả không có hàng. Xóa mapping Drive là bước sau. `A/MediaFolder/MediaFolderRepository.cs:804–830`. | |
| Bulk create · validate-only | 0 | Không | Duyệt topo, cùng quy tắc duplicate và lập kế hoạch ID như tạo thật, không add entity. `A/MediaFolder/MediaFolderRepository.cs:979–1036,1083–1190`. | |
| Bulk create · ghi thật | 1/node mới | Có, một transaction mỗi request bulk | Sau validation, begin → duyệt topo cha trước con, skip dùng lại ID, node mới add rồi Save ngay → commit cuối hoặc rollback khi lỗi. Batch toàn skip có 0 Save trong transaction. `A/MediaFolder/MediaFolderRepository.cs:1039–1055,1146–1186`. | |
| Tạo folder cho nhiều Page | Tổng node mới của các Page đã xử lý | Có, một transaction mỗi Page tới bước bulk | Lần lượt từng Page, kiểm quyền → bulk với Skip: root → `template` → `chung_chi`. Một Page rollback khi bulk lỗi, tiếp tục Page khác, không có transaction bao toàn request. `A/MediaFolder/MediaFolderRepository.cs:645,656–713,1039–1055,1184–1185`. | |

## MediaCaption

| Use case | B · Save | Transaction | B · Thứ tự ghi và file:dòng | Sau |
| --- | ---: | --- | --- | --- |
| Tạo caption job | 0–1 | Không | Trả job active có sẵn → 0. Job mới: stage job → items pending cho ảnh chưa có caption → nếu không có item đánh dấu Completed ngay → cùng một Save. Đụng unique index: xóa tracker, đọc job thắng, không Save lại. `A/MediaCaption/MediaCaptionJobService.cs:14–78`. | |
| Retry một item | 0–1 | Không | Chỉ nhận item Failed → reset Pending/error/timestamps → đặt job Running, xóa FinishedAt → đọc aggregate từ DB trước Save → một Save chung. `A/MediaCaption/MediaCaptionJobService.cs:98–112,157–167`. | |
| Retry các item Failed | 0–1 | Không | Job thiếu → 0. Reset item Failed, chỉ mở lại job nếu có item → đọc aggregate DB trước Save → một Save chung kể cả khi không có item Failed. `A/MediaCaption/MediaCaptionJobService.cs:115–134,157–167`. | |
| Worker · khôi phục lúc khởi động | 0–1 | Không | Nếu bật, đưa item active Running về Pending, đặt StartedAt null, Save cả lô khi có hàng. Không cập nhật trạng thái job ở bước này. `I/MediaCaption/MediaCaptionWorker.cs:16–34`. | |
| Worker · tick xử lý một item | 0 hoặc 3 khi đi hết luồng | Không | Chọn item Pending của job active theo thứ tự tạo job/item. Nếu item không còn Pending, 0. Save 1: item Running/tăng Attempts + job Running → đọc asset, chờ marker, có thể chạy 1 CAS theo WHERE ở bảng MediaAsset → Save 2: item Succeeded/Skipped/Failed → tính aggregate, nếu hết Pending/Running thì Completed → Save 3: job. Hủy/lỗi DB có thể ngắt giữa các bước. `I/MediaCaption/MediaCaptionWorker.cs:37–98,106–109`, CAS tại `I/MediaAsset/MediaIntelligenceService.cs:484–488`. | |

## GoogleDrive

Ký hiệu **R** là `A/GoogleDrive/GoogleDriveRepository.cs`, **S** là `A/GoogleDrive/GoogleDriveSyncService.cs`. Các lần Save của asset và folder trong bảng này dẫn tới các use case ở trên, mỗi lần chỉ tính một lần trong tổng của tick.

| Use case | B · Save | Transaction | B · Thứ tự ghi và file:dòng | Sau |
| --- | ---: | --- | --- | --- |
| Bật/tắt pipeline | 1 | Không | Cập nhật singleton `IsEnabled`, timestamp và actor → Save. `API/GoogleDrive/GoogleDriveController.cs:25–43`, `R:73–81`. | |
| Ghi cursor/thống kê | 1 | Không | Cập nhật `PageToken`, `LastImportedCount`, `LastSyncAt` → Save, kể cả imported = 0. `R:29–37`. | |
| Đánh dấu snapshot hoặc reconcile xong | 1/cờ | Không | Mỗi method cập nhật một timestamp trên singleton và Save riêng. `R:47–64`. | |
| Ghi failure mới/thử lại thất bại | 1 | Không | Upsert theo `GoogleDriveFileId`: insert AttemptCount 1 hoặc cập nhật tên/MIME/size/lỗi/parent và tăng attempt → Save. `R:117–149`, `Generic:32–39`. | |
| Gỡ failure khỏi hàng đợi | 0–1 | Không | Tìm theo `GoogleDriveFileId` → `Remove` row tìm thấy → Save (xóa cứng qua tracking). `R:154–161`. | |
| Bổ sung/upsert root mapping | 0–2 | Không | Root ID trống hoặc mapping hợp lệ → 0. Thiếu mapping → insert 1. Mapping rỗng/trỏ folder cũ đã xóa hoặc mất → sửa rồi Save 1 → nếu ID cũ khác rỗng, chuyển các folder/asset active trực tiếp còn dưới ID cũ, Save 1 khi có hàng. `R:171–180,213–270,499–515`. | |
| Tạo folder con đã map | 0–1 | Không | Mapping đã có folder ID → 0. Còn lại stage insert folder → update mapping legacy hoặc insert mapping → Save chung. `R:293–344`. | |
| Đổi tên/cha folder đã map | 0–1/động tác folder, 0–1/lần cập nhật mapping | Không | Folder active tồn tại → sửa tên/cha và audit → Save. Flow sync sau mỗi động tác gọi update parent/tên trên mapping active → Save riêng. Nếu cùng đổi tên và cha, cặp rename chạy trước cặp reparent. `R:273–287,348–369`, `S:555–580`. | |
| Xóa nhánh mapping | 0–1 | Không | Lấy mapping active, duyệt theo `DriveParentId`, stage xóa mềm đúng tập ID → Save nếu có hàng. `R:379–411`. | |
| Dedicated folder còn sống | 1 + 0–1 legacy + 0–2 root mapping | Không | Stage asset Drive active chưa có folder → backfill mapping legacy (Save riêng nếu có, có thể flush asset đang track) → đảm bảo root mapping và sửa orphan nếu cần → Save cuối luôn gọi. `R:423–441,480–488,523–542`. | |
| Dedicated folder mới hoặc folder cũ đã mất | 1 + 0–1 legacy + 0–2 root mapping | Không | Stage tạo folder → đổi singleton → stage asset Drive active còn chưa phân loại → backfill mapping legacy (nếu có, Save cùng các thay đổi đang track) → Save chính → đảm bảo root mapping và sửa orphan nếu cần. `R:423–468,480–488,523–542`. | |
| Đọc map có backfill legacy | 0–1/lần đọc | Không | Nếu có dedicated ID, cập nhật `MediaFolderId`, tên mặc định và audit cho mapping active có ID rỗng → Save khi có hàng → đọc map đã lọc. `R:193–206,523–542`. | |
| Retry failure · từng file | 0–3/file, tối đa 4 lần gọi nếu Save gỡ failure lỗi, cộng backfill map | Không | Nếu asset đã tồn tại kể cả xóa mềm, chỉ gỡ failure. Nếu tải hợp lệ, import (2) → gỡ failure (0–1). Lỗi/oversize → ghi failure, khi lỗi sau ghi dở, clear tracker rồi thử upsert failure, các lần đã flush vẫn tồn tại. `S:153–231`, `R:67–71,117–161`. | |
| Import file đã liệt kê · từng file | 0–3/file, tối đa 4 lần gọi nếu Save gỡ failure lỗi, cộng backfill map | Không | Không ra folder đích → bỏ. Asset đã tồn tại → gỡ failure trước, chỉ update tên/vị trí nếu active. Với file mới đủ điều kiện: tải → import (2) → gỡ failure (0–1), oversize ghi failure, lỗi clear tracker rồi thử ghi failure. Giữ dedupe kể cả asset đã xóa và quy tắc failure đang retry. `S:423–511`. | |
| Reconcile cây cho cài đặt cũ | Tổng Save con | Không | Chỉ khi chưa reconcile và có root hợp lệ: đọc/backfill map → tạo folder/mapping cha trước con → đặt lại asset active sang thư mục đã map → Save timestamp reconcile. `S:103–150`. | |
| Snapshot lần đầu · một tick | Tổng Save con + 0–1 cursor + 0 hoặc 2 cờ | Không | Chưa có cursor → lưu start token trước listing. Listing lỗi → dừng. Dựng cây từ listing → cập nhật placement asset cũ → import tối đa một batch. Còn file/cây chưa map → giữ snapshot mở. Hoàn tất → lưu timestamp snapshot rồi timestamp reconcile, delta đợi tick sau. `S:234–303,369–420`. | |
| Delta · một tick | Tổng Save con + 1 cursor cuối | Không | Đọc/backfill map → reconcile folder (tạo, rename rồi reparent, hoặc xóa nhánh) → xử lý ID removed/trashed → import file → Save cursor/thống kê cuối. `S:306–316,518–625`. | |
| Folder bị xóa/trash/đưa ra khỏi cây | 1 + 0–1/nhánh | Không | Xóa mềm folder và asset theo cây MediaFolder (chung 1) → xóa mềm mapping theo cây Drive (0–1) → bỏ ID khỏi map trong bộ nhớ. Với ID file không thuộc map, tìm asset active và xóa mềm nếu còn (0–1). `S:584–590,602–623`. | |
| Worker và scan-now | 0 khi tắt, tổng các bước khi bật | Không, khóa tuần tự trong tiến trình | Bật → dedicated/mapping trước → nếu đã snapshot và client cấu hình, thử reconcile cũ → retry failure → nếu client có cấu hình, snapshot hoặc delta. Lưu có thể xảy ra cả khi thiếu cấu hình client. `S:35–88`, `I/GoogleDrive/GoogleDriveImportWorker.cs:55–69`, `API/GoogleDrive/GoogleDriveController.cs:46–50`. | |

## SocialChannel và SocialConnection

| Use case | B · Save | Transaction | B · Thứ tự ghi và file:dòng | Sau |
| --- | ---: | --- | --- | --- |
| Tạo/sửa kênh thủ công | 1 tạo, 0–1 sửa | Không | Tạo: suy loại kênh mặc định theo platform rồi insert đã audit. Sửa: tìm active, cập nhật field đã gửi và audit. Xóa mềm kế thừa ở bảng đầu. `A/SocialChannel/SocialChannelRepository.cs:76–119`, `Generic:32–39`. | |
| Upsert kênh từ provider | 1/kênh | Không | Tìm theo platform + external page ID đã trim, kể cả soft-delete. Update/reactivate và reset dấu xóa hoặc insert mới → một Save. `A/SocialChannel/SocialChannelRepository.cs:123–190`. | |
| Dọn kênh provider trả thiếu | 0–1 | Không | Lấy kênh chưa xóa cho đúng connection → stage gỡ kênh ngoài tập giữ `(Platform, ExternalPageId)` → Save một lần khi có hàng. Gỡ bao gồm xóa token và soft-delete/audit. `A/SocialChannel/SocialChannelRepository.cs:198–225,281–291`. | |
| Xóa kênh theo connection | 0–1 | Không | Lấy kênh chưa xóa của connection → stage gỡ → Save nếu có hàng. `A/SocialChannel/SocialChannelRepository.cs:230–250,281–291`. | |
| Cleanup stale, kể cả khi list/filter | 0–1/lần | Không | Lấy ID connection đã xóa hoặc inactive → stage gỡ kênh chưa xóa mà inactive hoặc trỏ ID chết → Save khi có hàng → mới tiếp tục list/filter. Kênh trỏ ID thiếu không tự bị xóa chỉ do thiếu connection. `A/SocialChannel/SocialChannelRepository.cs:19–49,257–291`, `A/SocialConnection/SocialConnectionRepository.cs:92–108`. | |
| Upsert connection Meta/provider | 1/connection | Không | Tìm provider + external user ID đã trim, ưu tiên chưa xóa và mới nhất → update/reactivate + audit hoặc insert → Save. `A/SocialConnection/SocialConnectionRepository.cs:15–23,29–88`. | |
| Đồng bộ kênh Meta, Threads hoặc TikTok | 1 connection + 1/kênh được upsert + 0–1 cleanup missing | Không ở các luồng sync này | Upsert connection trước → lưu từng kênh theo thứ tự provider → dọn kênh bị thiếu cuối. Meta: mỗi Facebook Page rồi Instagram đi kèm nếu có, sau vòng Page mới đến Group. `src/Backend.Infrastructure/Shared/Meta/MetaPageSyncService.cs:23,51,82,109,125`, `src/Backend.Infrastructure/Shared/Threads/ThreadsProfileSyncService.cs:26,43,62`, `src/Backend.Infrastructure/Shared/TikTok/TikTokProfileSyncService.cs:22,31,50`. | |
| Disconnect theo ID hoặc provider + external user ID | 0 hoặc 1–3 | Không | Không tìm thấy → 0. Save 1: connection inactive và xóa mềm → 0–1 Save gỡ kênh của connection → 0–1 Save cleanup stale toàn cục. Lỗi sau bước đầu có thể để lại dữ liệu cho lượt cleanup tiếp theo. `A/SocialConnection/SocialConnectionRepository.cs:121–158`, `A/SocialChannel/SocialChannelRepository.cs:230–277`. | |

Trong mã của bảy module tại B, **CAS caption là lần gọi `ExecuteUpdate` duy nhất** và không có `ExecuteDelete`. Xóa failure Drive dùng `Remove` + Save. Ngoài transaction bulk folder, điểm gọi PostMedia từ `PostFromMediaService` cho thấy lý do store phải dùng cùng scoped context với caller. Thay đổi schema/migration kiểm riêng ở AC-4.
