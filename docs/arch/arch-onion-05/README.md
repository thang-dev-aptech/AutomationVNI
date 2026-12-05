# Kiến trúc backend sau ARCH-ONION-05

| Project | Trách nhiệm | ProjectReference |
| --- | --- | --- |
| `Backend.Core` | Entity, kiểu dữ liệu và quy tắc nghiệp vụ thuần | ∅ |
| `Backend.Application` | Use case, port, hợp đồng và truy vấn EF trung lập với provider | Core |
| `Backend.Infrastructure` | SQLite, `AppDbContext`, migrations, adapter và worker hạ tầng | Application, Core |
| `Backend.Api` | HTTP, controllers và composition root | Application, Infrastructure, Core |

Application khai báo `IAppDbContext`. Infrastructure đăng ký interface và `AppDbContext` trỏ vào cùng một instance trong mỗi scope. EF Core và EF Core Relational được dùng ở Application trong giai đoạn chuyển tiếp. `AppDbContextRatchetTests` quét bốn assembly và so tập consumer với `iappdbcontext-baseline.txt`. Khi một consumer chuyển sang port riêng của module, xóa mục tương ứng khỏi baseline. Consumer mới làm test thất bại.

Khi thêm module, đặt entity và quy tắc thuần ở Core, use case và port ở Application, adapter ở Infrastructure và controller ở API. Đặt port theo module sở hữu hành vi, đăng ký adapter ở Infrastructure rồi gọi extension từ composition root. `ProjectLayerTests` kiểm tra chiều tham chiếu và phụ thuộc cấm ở hai tầng trong.

Chạy lệnh EF từ thư mục gốc sau khi restore công cụ bằng `(cd src/Backend.Api && dotnet tool restore)`. Manifest hiện ở `src/Backend.Api`, nên dùng subshell để lệnh tìm được công cụ.

```bash
(cd src/Backend.Api && dotnet ef migrations list --project ../Backend.Infrastructure --startup-project .)
(cd src/Backend.Api && dotnet ef migrations add TenMigration --project ../Backend.Infrastructure --startup-project .)
(cd src/Backend.Api && dotnet ef database update --project ../Backend.Infrastructure --startup-project .)
```
