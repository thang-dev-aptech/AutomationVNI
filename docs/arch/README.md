# Chuyển backend sang Onion

## Baseline và gate

Baseline B của ARCH-ONION-02 là commit `540c7c4adf61910c9cb2866cfa7308ca170cb987`. Kết quả full suite tại B nằm ở [baseline.trx](arch-onion-02/baseline.trx); [rename-map.txt](arch-onion-02/rename-map.txt) ánh xạ tên lớp test cũ sang tên mới. Đây là baseline của pha 02, không dùng lại TRX pha 01.

Chuẩn bị checkout sạch và restore dependency trước khi làm việc offline. Từ root repository, sau restore, chạy tuần tự trên merge commit của từng task và trên SHA cuối của pha (commit test đỏ trung gian của luồng tester-first được loại trừ):

```sh
dotnet test tests/Backend.Tests --no-restore --logger 'trx;LogFileName=current.trx' --results-directory /tmp/arch-onion-results
python3 tests/tools/compare-trx.py --baseline docs/arch/arch-onion-02/baseline.trx --current /tmp/arch-onion-results/current.trx --rename-map docs/arch/arch-onion-02/rename-map.txt
```

Dùng thư mục kết quả riêng cho mỗi lượt, tránh chạy đồng thời và ghi đè TRX. Cả suite phải pass, không skip; compare kiểm tra mọi kết quả baseline vẫn có đủ theo multiset tên test, cho phép thêm test. Nếu đổi namespace hoặc tên lớp test do chuyển module, ghi từng dòng `Old.Fully.Qualified.Class => New.Fully.Qualified.Class` trong map; không đổi tên test case hoặc tham số để lách gate. Chỉ sửa cơ học namespace, using và đường dẫn cần thiết, giữ nguyên nội dung và ý nghĩa test case.

PCS tạo commit cho mỗi task; điều phối viên xác nhận SHA rồi chạy lại full suite và compare tuần tự trên chính commit đó. Kết quả worktree trước commit không thay thế gate trên commit. Trước khi ghi evidence, đồng bộ commit vào PCS root, reindex và xác nhận `get_index_status` nhận đúng SHA, worktree sạch. Review độc lập phải chỉ rõ cùng SHA, requirement, invariant, AC và `review_ref`; chỉ ghi evidence sau khi thực sự chạy hoặc review. Hoàn tất requirement khi compliance và close gate đã cấu hình đều pass; nếu chưa, giữ trạng thái đang làm hoặc blocked và nêu phần thiếu.

### Pha 03

Baseline B của ARCH-ONION-03 là commit `c40abd887066e2ab36d407fc9d9d2051f72a988f` (merge PR #17, cây code giống `c4d9e66`). Kết quả full suite tại B nằm ở [baseline.trx](arch-onion-03/baseline.trx); [rename-map.txt](arch-onion-03/rename-map.txt) rỗng. Gate trên mỗi merge commit của task và SHA cuối của pha:

```sh
dotnet test tests/Backend.Tests --no-restore --logger 'trx;LogFileName=current.trx' --results-directory <dir>
python3 tests/tools/compare-trx.py --baseline docs/arch/arch-onion-03/baseline.trx --current <dir>/current.trx --rename-map docs/arch/arch-onion-03/rename-map.txt
```

Sau pha 03, đồ thị module còn 89 cạnh và `ModuleCycleRules.Baseline` còn 23 chu trình (bỏ `PageMessage→Crm`, `SocialComment→Crm` và ba chu trình đi qua hai cạnh đó).

### Pha 04

CRM và PageMessage đã tách đủ tầng. `ArchOnion04LayerTests` kiểm truy cập dữ liệu từ Application và segment namespace trong bốn assembly production. Application dùng port để truy cập dữ liệu. Namespace dùng `Application`, `Infrastructure`, `Domain` cho Core và `Api` nếu API có segment tầng. Entity, enum và model EF hiện hữu ở Core được giữ namespace theo ngoại lệ từng type.

Hai allowlist [truy cập dữ liệu](arch-onion-04/application-data-access-allowlist.txt) và [segment tầng](arch-onion-04/layer-segment-allowlist.txt) chốt hiện trạng tại baseline `9d96cb8`. Allowlist truy cập dữ liệu hiện rỗng, allowlist segment tầng chỉ còn các ngoại lệ ở Core. [Baseline IAppDbContext](arch-onion-05/iappdbcontext-baseline.txt) đã sạch mục CRM và PageMessage. Mỗi dòng allowlist ghi tên type đầy đủ và lý do, duy nhất và xếp theo thứ tự ordinal. Test báo `Unexpected` khi có vi phạm mới và `Missing` khi mục cũ hết hiệu lực. Các danh sách này chỉ được thu nhỏ bằng cách xóa đúng mục đã xử lý trong cùng thay đổi.

Đặt port trong `src/Backend.Application/Modules/<M>/<Sub>/Application/`, dùng entity Core, DTO và kiểu BCL. Đặt `Ef*` store trong `src/Backend.Infrastructure/Modules/<M>/<Sub>/Infrastructure/` và dùng DbContext tại đó. Đăng ký store qua extension ở Infrastructure, ví dụ `AddCrmQuickReplyStore` hoặc `AddPageMessagingStores`. Gọi các extension đó từ `AddCrmModule` hoặc `AddPageMessaging` tương ứng, rồi dùng chung extension của module ở production và test host.

Use case giữ ranh giới transaction và thứ tự lưu. Với merge/split khách hàng, `ICrmCustomerMergeStore` mở transaction qua port `ICrmCustomerTransaction`, Infrastructure hiện thực bằng EF, use case quyết định lúc lưu và commit. Các thao tác `StageLog` và `TouchActivityAsync` chỉ đưa thay đổi vào context trong cùng scope. Caller gọi `SaveChanges` ở điểm lưu sẵn có để ghi thay đổi chính cùng audit hoặc thời điểm hoạt động.

### Pha 07

Baseline B của ARCH-ONION-07 là commit `f359734`. Kết quả full suite tại B nằm ở [baseline.trx](arch-onion-07/baseline.trx); [rename-map.txt](arch-onion-07/rename-map.txt) rỗng vì không đổi namespace lớp test. Gate trên commit cuối của pha:

```sh
dotnet build
dotnet test tests/Backend.Tests --no-build --logger 'trx;LogFileName=current.trx' --results-directory <dir>
python3 tests/tools/compare-trx.py --baseline docs/arch/arch-onion-07/baseline.trx --current <dir>/current.trx --rename-map docs/arch/arch-onion-07/rename-map.txt
git diff f359734 --name-only -- '**/Migrations/**'
```

Lệnh diff migrations phải trả về rỗng. Pha 07 chuyển bảy module media/kênh sang đủ bốn segment tầng. `ArchOnion07LayerTests` giữ hai allowlist [truy cập dữ liệu](arch-onion-07/application-data-access-allowlist.txt) và [segment tầng](arch-onion-07/layer-segment-allowlist.txt): allowlist truy cập dữ liệu rỗng, allowlist segment tầng chỉ còn entity/enum Core. `ModuleCycleRules` không còn chu trình giữa bảy module, và `src/Backend.Api/Program.cs` chỉ đăng ký qua extension `AddXxx` của module.

Hai helper dùng chung `StoredEntityRepository<TEntity, TStore>` và `EfEntityStore<TEntity>` tách hợp đồng repository khỏi EF: Application chỉ thấy `IEntityStore<TEntity>`, còn `EfEntityStore` giữ `AppDbContext`, `NotDeleted`, `SaveAsync` và `PaginateByCreationAsync` trong Infrastructure. Nhờ đó store mới không cần thêm mục `IAppDbContext`.

Port đọc `ISocialChannelDirectory` (SocialChannel.Application, hiện thực `EfSocialChannelDirectory`) là đường duy nhất để MediaAsset/MediaFolder đọc kênh có quyền ghi và Page của thư mục, nên không phát sinh cạnh ngược MediaAsset/MediaFolder → SocialConnection. Mẫu cắt cạnh ngược: khai báo port nhỏ ở Application của module cần dữ liệu, đặt adapter EF trong Infrastructure của module sở hữu dữ liệu, và truyền DTO/projection đã materialize; use case giữ nguyên thứ tự lưu, transaction và điều kiện WHERE. Các cạnh và chu trình của bảy module đã được xóa khỏi baseline ratchet, không đưa lại mục đã loại bỏ.

### Pha 06

Baseline B của ARCH-ONION-06 là `4bbe8ef4569093837c0ea2ff5b71cdab5cd14219`. Pha 06 đưa Post, Campaign, GenerationJob và PublishLog theo segment tầng; NewsSite và ContentCrawl đã bị xóa theo các quyết định `89f545b7` và `3e3690ad` cùng các migration drop đã duyệt. Sáu cạnh được cắt: Post→GenerationJob, Post→Campaign, Post→PublishLog, PublishLog→GenerationJob, PublishLog→ContentCrawl và ContentCrawl→NewsSite. Các cạnh còn lại được giữ theo [thiết kế](arch-onion-06/design.md).

Ratchet `iappdbcontext-baseline.txt` không còn type thuộc sáu module; allowlist data-access rỗng. Allowlist segment chỉ giữ các ngoại lệ entity/enum Core có lý do riêng. `Program.cs` giữ thứ tự đăng ký hosted services đã có. Bốn module đăng ký qua extension; `AddFullMediaPipeline` vẫn được gọi riêng tại vị trí cũ vì extension này đăng ký worker CampaignFullMedia nằm xen thứ tự với các hosted service khác. Đường ghi trước/sau và vị trí Save/transaction/CAS được ghi trong [write-paths.md](arch-onion-06/write-paths.md), đối chiếu với code tại B và implementation hiện tại.

Điều phối viên chạy OpenAPI probe trên TestServer/mock trước/sau, build và focused architecture tests. Gate suite/compare cho SHA cuối:

```sh
dotnet build AutomationVNI.slnx
dotnet test tests/Backend.Tests --no-build --logger 'trx;LogFileName=current.trx' --results-directory <dir>
python3 tests/tools/compare-trx.py --baseline docs/arch/arch-onion-06/baseline.trx --current <dir>/current.trx --rename-map docs/arch/arch-onion-06/rename-map.txt --removed docs/arch/arch-onion-06/removed-tests.txt
```

Không dùng `--artifacts-path`; đặt TRX trong thư mục riêng dưới `/tmp` và xóa sau khi compare. Chỉ test riêng NewsSite/ContentCrawl mới được liệt kê trong [removed-tests.txt](arch-onion-06/removed-tests.txt); tên lớp test đổi namespace phải được ánh xạ trong [rename-map.txt](arch-onion-06/rename-map.txt).

## Tổ chức module

Ví dụ cấu trúc namespace khi chuyển một module:

```text
Backend.Modules.Example.Domain
Backend.Modules.Example.Application
Backend.Modules.Example.Infrastructure
Backend.Modules.Example.Api
```

Domain chứa quy tắc nghiệp vụ; Application điều phối use case và khai báo port theo nhu cầu nghiệp vụ. Infrastructure hiện thực port, gồm store truy cập dữ liệu và tích hợp ngoài; API chuyển HTTP sang use case. Port là hợp đồng mà Application cần, còn store là một hiện thực truy cập dữ liệu, không đưa DbContext hay kiểu EF vào Domain/Application. Ranh giới transaction thuộc use case: các thao tác cần tính nguyên tử phải cùng transaction và commit hoặc rollback cùng nhau; hiện thực transaction ở Infrastructure, không chia transaction thành các lần lưu độc lập làm đổi hành vi.

Ví dụ module cung cấp extension `AddExample` đăng ký service và port với implementation thực tế. Composition root production gọi `services.AddExample(...)`; fixture/test host cũng gọi extension đó với các dependency phù hợp hoặc thay thế port bằng fake khi cần. Kiểm tra cả hai đường đăng ký để không chỉ test được fixture mà thiếu DI production.

Detector `OnionLayerViolations` cấm Domain phụ thuộc Application/Infrastructure, Application phụ thuộc Infrastructure, và Domain/Application phụ thuộc EF Core, ASP.NET Core, `System.Net.Http` hoặc `Backend.Data`. Application của PageMessage cũng không phụ thuộc Crm. Quy tắc áp dụng cả trong cùng module; waiver theo cặp type nguồn/đích phải có lý do trong `OnionLayerAllowlist`.

## Ratchet cạnh và chu trình

Tại B, `ModuleBoundaryTests.BackendModulePairs` có 91 cạnh giữa module, khớp đồ thị thực tế. Kiểm tra cạnh yêu cầu tập thực tế là tập con baseline: cạnh mới thất bại, cạnh mất đi không tự thất bại. `ModuleCycleRules.Baseline` khởi tạo với 26 chu trình đơn có hướng thực tế; test chu trình so tập bằng nhau và báo cả `Added` lẫn `Removed`. Chu trình được xoay về nút nhỏ nhất theo Ordinal, còn chiều ngược là chu trình riêng.

Sau pha 02, khi loại bỏ phụ thuộc, xóa các cạnh và chu trình không còn hiệu lực khỏi baseline tương ứng trong cùng thay đổi; cập nhật snapshot test chu trình theo hợp đồng của pha, không chỉ giảm số lượng. So tập allowlist hiện hành với tập tại B và baseline đã thu nhỏ của pha trước: không đưa lại cạnh, chu trình hoặc waiver đã loại bỏ; điều tra mọi mục mới thay vì tăng baseline để làm xanh test. Ghi lý do, review và evidence cho thay đổi cần thiết theo contract PCS.

Pha 02 chỉ chuẩn bị luật, fixture và tài liệu; không triển khai production hay migration. Demo/HA chỉ thực hiện khi decision liên quan cho phép và điều kiện của decision được đáp ứng; không coi demo là gate đã pass nếu chưa có evidence.
