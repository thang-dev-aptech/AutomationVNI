# ARCH-ONION-07 · Thiết kế cụm media và kênh

Baseline **B = `f359734`**. PCS **AutomationVNI**, requirement **R-063** (`38aa142a-b00f-47ab-a3f3-5a1e453b231e`), plan `a8020489-cf9c-4655-916c-24b477db257c`, task **t1**. Phần này chuẩn bị AC-2, AC-3, AC-4 và AC-5. [Bảng đường ghi tại B](write-paths.md).

## Tham chiếu tại B

Trong bảng, tiền tố `A/`, `I/`, `C/`, `API/` lần lượt là `src/Backend.Application/Modules/`, `src/Backend.Infrastructure/Modules/`, `src/Backend.Core/Modules/`, `src/Backend.Api/Modules/`. Đếm file nguồn có tham chiếu tới cạnh, kể cả hằng được nội tuyến. Các vị trí cùng file được nhóm theo loại.

| Cạnh | File:dòng và tham chiếu | File tại B |
| --- | --- | ---: |
| MediaAsset → GoogleDrive | **DTO** `A/MediaAsset/MediaAssetRepository.cs:4,174,176–188` dùng `GoogleDriveFileInfo`. **Service/hằng** `I/MediaAsset/MediaIntelligenceService.cs:10,519` dùng `GoogleDriveRepository.DedicatedFolderName`, C# nội tuyến hằng nên dòng 519 không tự tạo cạnh IL. | 2 |
| GoogleDrive → MediaAsset | **Entity/DbSet, enum** `A/GoogleDrive/GoogleDriveRepository.cs:2–3,482–488,508–512` dùng `MediaAssetModel`, `MediaSource.GoogleDrive`. **Service, entity suy kiểu** `A/GoogleDrive/GoogleDriveSyncService.cs:1,21,143–147,169–173,199,343–345,413–417,447–454,487,621–623` gọi `MediaAssetRepository` để tìm, tạo, cập nhật vị trí/xóa mềm asset. | 2 |
| MediaAsset → MediaCaption | **Service/lỗi** `A/MediaAsset/MediaAssetRepository.cs:1,107–108,310–311,326–327` truy vấn queue qua `MediaCaptionJobService`, ném `CaptionQueuedException`. `I/MediaAsset/MediaIntelligenceService.cs:1,433,439–440` dùng `CaptionInFlight`, service và lỗi đó. `API/MediaAsset/MediaAssetController.cs:1,62,258` bắt lỗi để trả HTTP 409. | 3 |
| MediaCaption → MediaAsset | **Entity/DbSet, service** `A/MediaCaption/MediaCaptionJobService.cs:2,29–33,47–53,179` đọc asset ảnh trong cây, dùng `MediaAssetUrls.Preview`. `I/MediaCaption/MediaCaptionWorker.cs:2,12–15,58,69–70,104,106–109` dùng `MediaAiTimeouts`, đọc `db.MediaAssets`, gọi `MediaIntelligenceService.GenerateCaptionIfEmptyAsync`. | 2 |
| MediaAsset → MediaFolder | **Service, entity/DbSet** `A/MediaAsset/MediaAssetRepository.cs:6,16,20,27,31,103–105,275–283,293–294` dùng `MediaFolderRepository`, `MediaFolderModel` để chiếu Page và kiểm quyền đích. `I/MediaAsset/MediaIntelligenceService.cs:423–426,512–517` dùng `db.MediaFolders` lấy Page và tên cho prompt. | 2 |
| MediaFolder → MediaAsset | **Entity/DbSet** `A/MediaFolder/MediaFolderRepository.cs:3,118–122,501–505,554–558,779–787,820–827,1363–1366,1484–1488` dùng `MediaAssetModel` để đếm asset active trực tiếp, đưa asset về chưa phân loại, xóa mềm theo nhánh và lọc Page có ảnh `chung_chi`. | 1 |
| MediaFolder → GoogleDrive | **Entity/DbSet, hằng** `A/MediaFolder/MediaFolderRepository.cs:2,1259–1263` truy vấn singleton `GoogleDriveSyncStateModel` lấy `DedicatedFolderId`. | 1 |
| GoogleDrive → MediaFolder | **Entity/DbSet** `A/GoogleDrive/GoogleDriveRepository.cs:4,234–235,307–318,351–357,363–369,433–434,446–457,502–506` tra, tạo, đổi tên, đổi cha folder và sửa folder mồ côi. **Service** `A/GoogleDrive/GoogleDriveSyncService.cs:2,22,584,614` gọi `MediaFolderRepository.CascadeSoftDeleteAsync`. | 2 |
| MediaCaption → MediaFolder | **Entity/DbSet, service** `A/MediaCaption/MediaCaptionJobService.cs:3,12,16–18,28,39` đọc folder/tên, kiểm cây Drive và lấy ID cây con. | 1 |
| SocialChannel → SocialConnection | **Entity/DbSet** `A/SocialChannel/SocialChannelRepository.cs:3,23–26,43–46,259–262` đọc connection sống/chết để lọc và dọn kênh. | 1 |
| SocialConnection → SocialChannel | **Enum** `C/SocialConnection/SocialConnectionModel.cs:1,8` dùng `SocialProvider`, `A/SocialConnection/SocialConnectionDtos.cs:2,10,27` và `A/SocialConnection/SocialConnectionRepository.cs:3,23,30,122,176–180` dùng `SocialProvider`/`SocialChannelType`. **DTO** `A/SocialConnection/SocialConnectionDtos.cs:1,22` trả `SocialChannelResponse`. **Entity/DbSet, service** `A/SocialConnection/SocialConnectionRepository.cs:2,13,94,102–113,137–138,151–157,163,181` dùng `SocialChannelModel`, `OrderByVniFirst`, cleanup/disconnect và mapper của `SocialChannelRepository`. | 3 |

Các cạnh còn lại bên trong bảy module ở `ModuleBoundaryTests.cs` là **MediaAsset → SocialChannel** (entity suy kiểu từ `GetWritablePagesAsync`, `A/MediaAsset/MediaAssetRepository.cs:283,294)), **MediaFolder → SocialChannel** (entity, enum, sắp xếp và DTO, `A/MediaFolder/MediaFolderRepository.cs:70–73,339–349,1213–1215,1311–1333,1353–1355`, `API/MediaFolder/MediaFolderController.cs:159–172)) và **MediaFolder → SocialConnection** (entity, `A/MediaFolder/MediaFolderRepository.cs:1227–1229`, kiểm chủ kết nối). MediaEmbedding chỉ mang `Guid MediaAssetId` ở `C/MediaEmbedding/MediaEmbeddingModel.cs:7`, không sinh cạnh trong cụm. Các tập EF khai báo ở `Backend.Data` vẫn được tính vào cạnh khi mã module dùng type entity qua chữ ký hoặc lệnh IL, đối chiếu `tests/Backend.Tests/Architecture/ArchRules.cs:176–195,241–310`.

## Ratchet đồ thị

[ModuleBoundaryTests.cs](../../../tests/Backend.Tests/Architecture/ModuleBoundaryTests.cs) cho phép tập con của baseline. 11 cạnh trọng tâm nằm ở dòng 49–50, 54–56, 59–62, 93 và 98. Khi cạnh biến mất, **t3** bỏ dòng 93, **t4** bỏ dòng 55, **t5** bỏ dòng 54 và 61, **t6** bỏ dòng 62. Ba cạnh tra cứu kênh ở dòng 58, 63, 64 nằm ngoài nhóm chu trình. Dòng 64 cũng có thể xóa ở t6 khi chuyển toàn bộ truy vấn ownership sang directory như dưới đây.

[ModuleCycleRules.cs](../../../tests/Backend.Tests/Architecture/ModuleCycleRules.cs) có đúng chín chu trình của cụm sau. Task là bước đầu tiên làm mất chu trình.

| Dòng tại B | Chu trình | Task |
| ---: | --- | --- |
| 59 | `GoogleDrive→MediaAsset→GoogleDrive` | t5 |
| 60 | `GoogleDrive→MediaAsset→MediaCaption→MediaFolder→GoogleDrive` | t4 |
| 61 | `GoogleDrive→MediaAsset→MediaFolder→GoogleDrive` | t5 |
| 62 | `GoogleDrive→MediaFolder→GoogleDrive` | t5 |
| 63 | `GoogleDrive→MediaFolder→MediaAsset→GoogleDrive` | t5 |
| 64 | `MediaAsset→MediaCaption→MediaAsset` | t4 |
| 65 | `MediaAsset→MediaCaption→MediaFolder→MediaAsset` | t4 |
| 66 | `MediaAsset→MediaFolder→MediaAsset` | t6 |
| 68 | `SocialChannel→SocialConnection→SocialChannel` | t3 |

## Chiều giữ và port cắt cạnh

Giữ **GoogleDrive → MediaAsset/MediaFolder**, **MediaCaption → MediaAsset/MediaFolder**, **MediaAsset → MediaFolder** và **SocialConnection → SocialChannel**, theo quyết định PCS `9c724804-2d8b-455d-b6cf-01ef3db4c7a4`. Tên port và bố trí file dưới đây là thiết kế t1. Số file triển khai là ước lượng tối thiểu cho riêng cạnh, tính cả file mới, gộp thay đổi đăng ký DI, store, test và ratchet ở bảng task.

| Cạnh gỡ | Port ở .Application | Adapter ở Infrastructure | File bị ảnh hưởng |
| --- | --- | --- | --- |
| MediaAsset → GoogleDrive (t5) | `MediaAsset.Application.IMediaAssetDriveCaptionPolicy` nhận tên folder và quyết định bỏ tên dedicated khỏi prompt. `MediaAsset.Application.DriveAssetImport` chứa ID/tên/MIME cần để tạo asset. | `GoogleDrive.Infrastructure.DriveCaptionPolicyAdapter` dùng hằng `DedicatedFolderName`, so sánh `Ordinal` sau khi trim như B. Sync ánh xạ `GoogleDriveFileInfo` sang DTO của MediaAsset tại hai chỗ gọi import. | 3 file cũ (repo asset, intelligence, sync) + 3 file mới (port, DTO, adapter) |
| MediaFolder → GoogleDrive (t5) | `MediaFolder.Application.IDedicatedMediaFolderLookup` trả `Guid?`. Folder vẫn kiểm root active, page-less và ancestry. | `GoogleDrive.Infrastructure.EfDedicatedMediaFolderLookup` chiếu `DedicatedFolderId` từ singleton, giữ `SingleOrDefault` của B. | 1 file cũ (repo folder) + 2 file mới |
| MediaAsset → MediaCaption (t4) | `MediaAsset.Application.IMediaAssetCaptionQueue` tra theo lô/ID và mở marker in-flight. Đưa `CaptionQueuedException` về MediaAsset để API, repo và intelligence dùng chung. | `MediaCaption.Infrastructure.CaptionQueueAdapter` dùng query queue và cùng một registry `CaptionInFlight` với worker. Tránh phụ thuộc ngược vào job service cấp cao. | 4 file cũ (3 file gọi và file khai báo lỗi ở MediaCaption) + 3 file mới (port, lỗi, adapter) |
| MediaFolder → MediaAsset (t6) | `MediaFolder.Application.IMediaFolderAssetAccess` đếm asset active trực tiếp, truy vấn Page có ảnh `chung_chi`, stage bỏ gán folder hoặc xóa mềm asset trong tập folder. | `MediaAsset.Infrastructure.EfMediaFolderAssetAccess` lọc trên DB, dùng cùng scoped context với store folder và để use case folder lưu. Giữ truy vấn đủ điều kiện Page ở SQL, ghép với truy vấn kênh có quyền trong Infrastructure. | 1 file cũ (repo folder) + 2 file mới |
| SocialChannel → SocialConnection (t3) | `SocialChannel.Application.IChannelConnectionDirectory` trả ID sống (`!IsDeleted && IsActive`) và chết (`IsDeleted || !IsActive`) để lọc/cleanup. | `SocialConnection.Infrastructure.EfChannelConnectionDirectory` truy vấn connection trực tiếp. Kênh có ID trỏ tới connection không tồn tại vẫn giữ cách xử lý riêng của B. | 1 file cũ (repo kênh) + 2 file mới |

Đảo chiều MediaAsset/MediaCaption chạm 2 file tham chiếu ở B thay vì 3, nhưng phải chuyển cả chọn ứng viên, URL preview, cấu hình timeout và thao tác CAS của worker. Đảo chiều MediaAsset/GoogleDrive cũng chạm 2 file tại B, với nhiều thao tác repo và backfill hơn một DTO cùng policy tên folder. Ba cạnh ngược còn lại chạm 2, 2 và 3 file, so với 1 file cho mỗi cạnh chọn gỡ. Giữ chiều đã duyệt.

Port chỉ trả dữ liệu cần cho use case, DTO hoặc tập kết quả đã materialize. Các adapter EF nhận `AppDbContext` trong Infrastructure và chia sẻ instance scoped với caller còn dùng `IAppDbContext`. Ratchet quét cả Infrastructure nên dùng `IAppDbContext` trong adapter mới sẽ thêm mục. Context chung giữ tracking, audit, thứ tự lưu và rollback tại các thao tác liên module. Adapter stage thay đổi theo chỉ thị của use case, tránh gọi chuỗi repository phụ thuộc vòng qua DI. Với truy vấn cần ghép `Any`/phân trang trên DB, giữ hàm ghép truy vấn, `IQueryable`, provider, DbSet và exception EF trong Infrastructure.

## Store cho chín mục IAppDbContext

Bảng dẫn số dòng trong [iappdbcontext-baseline.txt](../arch-onion-05/iappdbcontext-baseline.txt). Tên type tại B có tiền tố `Backend.Modules.`. Mỗi port ở `<Module>.Application`, adapter cùng module ở Infrastructure, trừ các adapter cắt cạnh trong bảng trên.

| Dòng | Type tại B | Port → adapter và phạm vi | Task |
| ---: | --- | --- | --- |
| 20 | `GoogleDrive.GoogleDriveRepository` | `IGoogleDriveStore` → `EfGoogleDriveStore`: state/cursor, failure, mapping, thao tác folder/asset chung một lần lưu, xóa tracking sau lỗi. `IGoogleDriveClient` và DTO client ở Application để sync sử dụng, `GoogleDriveApiClient` và worker ở Infrastructure. | t5 |
| 22 | `MediaAsset.MediaAssetRepository` | `IMediaAssetStore` → `EfMediaAssetStore`: filter, tìm theo ID Drive cả hai chế độ soft-delete, stage/ghi create, edit, move, preview. Dùng truy vấn folder và các port cắt cạnh khi cần. | t7 |
| 23 | `MediaAsset.MediaIntelligenceService` | `IMediaIntelligenceStore` → `EfMediaIntelligenceStore`: tracking/no-tracking, lựa chọn ảnh, metadata/prompt và CAS caption. `IMediaVisionClient` → `HttpMediaVisionClient` cho HTTP AI, dùng tiếp `IFileStorageService`. | t7 |
| 24 | `MediaAsset.PostMediaRepository` | `IPostMediaStore` → `EfPostMediaStore`: đọc/ghi liên kết, soft-delete theo vai trò, giữ các lần lưu của replace. | t7 |
| 25 | `MediaCaption.MediaCaptionJobService` | `IMediaCaptionJobStore` → `EfMediaCaptionJobStore`: job/item, chọn ảnh theo cây, aggregate, atomic insert và xử lý đụng unique index. Worker dùng query/store ở Infrastructure và gọi thao tác caption do MediaAsset.Application cung cấp. | t4 |
| 26 | `MediaEmbedding.MediaEmbeddingRepository` | `IMediaEmbeddingStore` → `EfMediaEmbeddingStore`: CRUD, filter và vector đầu vào để Application chấm cosine. | t4 |
| 27 | `MediaFolder.MediaFolderRepository` | `IMediaFolderStore`, `IMediaFolderQueries` → `EfMediaFolderStore`, `EfMediaFolderQueries`: CRUD/cây, transaction bulk, tìm/lọc/đếm/phân trang theo thứ tự từng truy vấn tại B. | t6 |
| 45 | `SocialChannel.SocialChannelRepository` | `ISocialChannelStore` → `EfSocialChannelStore`: CRUD, upsert, lọc và các đường ghi cleanup. | t3 |
| 46 | `SocialConnection.SocialConnectionRepository` | `ISocialConnectionStore` → `EfSocialConnectionStore`: upsert, nguồn list, disconnect, kênh tiếp tục được cập nhật qua SocialChannel. | t3 |

**`ISocialChannelDirectory`** thuộc `SocialChannel.Application`, hiện thực `EfSocialChannelDirectory` ở Infrastructure. Projection dùng ID, tên Page, platform, loại kênh, trạng thái hoạt động/kết nối và các trường an toàn để dựng đúng DTO HTTP cũ của picker. Không đưa access/refresh token vào contract. Giữ chế độ tra tên theo ID như B, truy vấn kênh đang kết nối và truy vấn quyền ghi thành các thao tác riêng: Admin thấy kênh chưa xóa, người dùng khác dựa vào `CreatedBy` của kênh hoặc connection chưa xóa, kể cả connection inactive. Đọc directory không kích hoạt cleanup. Với ownership dùng projection ID của connection trong truy vấn nội bộ Infrastructure do SocialConnection cung cấp qua contract của SocialChannel, adapter ở MediaAsset có thể ghép truy vấn kênh với điều kiện root/child/ảnh mà không tạo cạnh MediaAsset → SocialConnection. t3 cung cấp port, t6 chuyển đường đọc Page của MediaFolder, t7 dùng port để kiểm quyền MediaAsset. Giữ `OrderByVniFirst`, điều kiện root và phân trang tại DB, với collation hiện hành (`src/Backend.Infrastructure/Data/AppDbContext.cs:140`). `SocialConnection.GetWithChannelsAsync` có thể dùng projection theo tập connection ID sau lời gọi cleanup hiện hữu.

## Giao việc và kiểm chứng

| Task | Phần thiết kế cần triển khai |
| --- | --- |
| t3 | Hai store Social, adapter trạng thái/ownership, directory, `AddSocialChannels`/`AddSocialConnections`. Xóa 2 mục IAppDbContext và cạnh/chu trình SocialChannel → SocialConnection. |
| t4 | Store caption/embedding, worker, queue adapter và sửa ba consumer MediaAsset. `AddMediaCaption` chuyển options và hosted worker, `AddMediaEmbedding` đăng ký store. Xóa 2 mục IAppDbContext và cạnh/chu trình tương ứng. |
| t5 | Drive store, client/worker Infrastructure, DTO import, hai adapter Drive, `AddGoogleDrive`. Xóa 1 mục IAppDbContext và hai cạnh/chu trình tương ứng. Không đổi số lần lưu folder/mapping/asset. |
| t6 | Store/query folder, directory, `IMediaFolderAssetAccess` và adapter hoạt động, `AddMediaFolders`. Xóa 1 mục IAppDbContext, cạnh/chu trình còn lại và mục ownership nếu cạnh đã mất. |
| t7 | Ba store asset/post-media/intelligence, adapter AI, `AddMediaAssets` gộp đăng ký intelligence. Hoàn thiện adapter MediaAsset của t6 qua store mới và chuyển kiểm quyền sang directory. Xóa 3 mục IAppDbContext. |
| t8 | Rà segment tầng, thu allowlist, đối chiếu OpenAPI trước/sau, DI production/test, chín chu trình và cạnh đã mất, điền cột **Sau** của bảng đường ghi và cập nhật tài liệu kiến trúc. |

Điều phối viên cần chốt phạm vi file trước khi triển khai. t4 chạm repo và intelligence của MediaAsset ngoài các đường dẫn ghi rõ trong task. t5 chạm intelligence ở Infrastructure. t6 cần adapter và đăng ký DI tối thiểu ở MediaAsset ngay trong commit của t6 để luật cạnh pass. t7 hoàn thiện adapter với store mới. Ở t6 chuyển caller `PostRepository` sang nhận dependency qua DI, vì constructor dự phòng tại `A/Post/PostRepository.cs:22–27` tự tạo repo folder bằng context cũ. Chuyển các caller/test khác theo DI hoặc namespace bằng sửa cơ học. t3 có thể triển khai song song với t4–t5 ở file riêng của module. Điều phối viên tích hợp tuần tự các hunk chung ở `Program.cs`, ratchet và test kiến trúc. Tách interface `IGoogleDriveClient` ở Application khỏi client thật ở Infrastructure để thỏa I-2 và chiều project, vì objective t5 hiện ghi cả hai ở Infrastructure.

AC-2 đối chiếu 9 mục trên với `AppDbContextRatchetTests` và allowlist data-access rỗng. AC-3 chạy `ModuleCycleTests`, `ModuleCycleGraphTests`, `ModuleBoundaryTests` và luật segment. AC-4 so bảng đường ghi với mã sau, diff migrations rỗng và `EfModelDriftTests` pass. AC-5 kiểm resolve production/test host qua extension. AC-1 và AC-6 giữ build/TRX và smoke PostgreSQL của plan.

## Cần chủ dự án quyết

Tại B chưa thấy cạnh nào trong năm cạnh cần gỡ buộc phải đổi schema. `SocialConnectionModel.Provider` dùng enum Core `SocialProvider` của SocialChannel trên **chiều giữ**. Giữ type, giá trị enum và mapping hiện hành (`src/Backend.Infrastructure/Data/AppDbContext.cs:250`). `MediaSource.GoogleDrive` thuộc Core MediaAsset, được GoogleDrive dùng trên **chiều giữ**. Các ID liên module của các model còn lại là `Guid`/`Guid?`. Riêng nếu muốn đảo chiều SocialConnection → SocialChannel, chủ dự án cần duyệt xử lý enum/type và hợp đồng serialization trước.

## Nợ kỹ thuật

`EfMediaIntelligenceStore.ResolvePromptContextAsync` (`src/Backend.Infrastructure/Modules/MediaAsset/Infrastructure/EfMediaIntelligenceStore.cs:90–104`) lặp lại đúng hai truy vấn của `PromptContextDefaults.ResolveAsync` (`src/Backend.Application/Modules/PageContext/PromptContextDefaults.cs:50–63`): đọc `PageContextModel` chưa xóa theo `SocialChannelId` và `PageName` của `SocialChannelModel` chưa xóa, rồi áp cùng fallback. Nguyên nhân là module PageContext vẫn nhận `IAppDbContext` thay vì một port đọc, nên Application của MediaAsset không thể tái dùng `ResolveAsync` mà không kéo EF vào tầng Application. Khi PageContext có port đọc riêng (ví dụ `IPromptContextReader`) và adapter Infrastructure tương ứng, thay phần lặp trong store bằng lời gọi port đó; giữ nguyên điều kiện `!IsDeleted`, projection `PageName` và thứ tự fallback để không đổi prompt/caption.
