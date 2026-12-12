# AutomationVNI — Quy ước làm việc cho agent

Tài liệu này áp dụng cho mọi agent làm việc trong repository AutomationVNI.

## 1. Trước khi triển khai

- Xác định rõ yêu cầu, phạm vi và các file sẽ sửa. Nếu nhiều agent làm song song, không giao cùng file cho nhiều agent trong cùng một đợt.
- Với thay đổi có rủi ro, viết rõ:
  - Invariant: hành vi, quyền truy cập, ranh giới dữ liệu hoặc tích hợp không được vi phạm.
  - Acceptance criteria đo được: nêu input, hành vi, ranh giới dữ liệu và kết quả mong đợi. Không viết AC mơ hồ như “hoạt động đúng”.
- Khi đụng chức năng cũ, mô tả hành vi cần được bảo toàn dựa trên nguồn cụ thể: code hiện tại, test hiện tại, commit hoặc pull request, tài liệu dự án, API contract, migration, cấu hình đang dùng, hoặc xác nhận trực tiếp của người dùng.
- Không coi suy đoán là quyết định hay business requirement. Nếu chưa đủ bằng chứng thì hỏi người dùng.

## 2. Trình tự cho mỗi task

1. Đọc code hiện tại và đối chiếu với từng invariant và AC.
2. Map từng AC thành regression test hoặc cách kiểm chứng tương ứng.
3. Sửa root cause và review toàn bộ production paths liên quan, không chỉ file trong diff.
4. Chạy focused tests, sau đó chạy test và build rộng hơn phù hợp.
5. Commit thay đổi. Không merge hoặc push nếu task không yêu cầu rõ.
6. Giao một agent khác review độc lập (mục 3).
7. Chỉ báo hoàn thành khi test và build đã pass trên commit đó và review độc lập đã PASS.

Thay đổi có rủi ro cao bắt buộc phải có review độc lập: authorization, data boundary, migration, transaction hoặc production integration.

## 3. Review độc lập

Reviewer không được là agent đã triển khai và không được sửa code trong lượt review.

Prompt cho reviewer phải có:

- Commit SHA cần review.
- Invariants và AC cần xác minh.
- Các lỗi đã biết cần kiểm tra lại.
- Production paths cần review.
- Yêu cầu trả verdict `PASS` hoặc `FAIL`.
- Findings có `file:line`.
- Test command đã chạy hoặc lý do không chạy.
- Một `review_ref` ổn định, ví dụ:

```text
MEDIA-010203-REVIEW-2f49e58-auth-acmap
```

## 4. Bằng chứng và trung thực

- Kết quả kiểm chứng phải gắn với commit SHA thật, không dùng SHA giả hoặc kết quả của working tree chưa commit.
- Ghi lệnh test hoặc build đã chạy thật, test hoặc file cụ thể, và kết quả `passed`, `failed` hoặc chưa kiểm chứng đúng sự thật.
- Không báo pass nếu test chưa chạy hoặc review chưa diễn ra. Test cũ chỉ được dùng làm bằng chứng khi đã thực sự chạy trên commit đang xét.
- Không coi một lỗi là đã sửa chỉ vì đã sửa code. Chỉ coi là xong khi root cause đã được sửa, test pass, đã commit và review độc lập xác nhận.

## 5. Checklist kết thúc

Trước khi báo hoàn thành, xác nhận tất cả:

- [ ] Yêu cầu, invariant và AC đã được nêu rõ.
- [ ] Không coi suy đoán là quyết định hay requirement.
- [ ] Mỗi AC có regression test hoặc bằng chứng hợp lệ.
- [ ] Focused tests pass.
- [ ] Test suite và build phù hợp pass, hoặc lỗi ngoài phạm vi được báo rõ.
- [ ] Thay đổi đã commit bằng SHA thật.
- [ ] Review độc lập do agent khác thực hiện và có `review_ref`.
- [ ] Các lỗi chặn đã được xử lý sau review.
- [ ] Không merge hoặc push nếu người dùng không yêu cầu.
