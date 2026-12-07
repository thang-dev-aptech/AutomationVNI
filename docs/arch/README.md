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

`ArchOnion04LayerTests` kiểm hai luật cho CRM và PageMessage. Các type trong `Backend.Application` đi qua port thay cho `IAppDbContext`, `AppDbContext`, EF Core và ASP.NET Core. Namespace trong bốn assembly production phải khớp segment tầng (`Application`, `Infrastructure`, `Domain` cho Core, `Api` nếu API có segment tầng). Entity/model Core chưa có `Domain` được ghi theo từng type trong allowlist.

Hai allowlist [truy cập dữ liệu](arch-onion-04/application-data-access-allowlist.txt) và [segment tầng](arch-onion-04/layer-segment-allowlist.txt) chốt hiện trạng tại baseline `9d96cb8`. Mỗi dòng có tên type đầy đủ và lý do, sắp xếp theo tên với thứ tự ordinal, mỗi type chỉ xuất hiện một lần trong từng file. Test báo `Unexpected` cho vi phạm mới và `Missing` cho mục hết hiệu lực. Khi bỏ một vi phạm, xóa đúng mục tương ứng trong cùng thay đổi để allowlist thu nhỏ dần.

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
