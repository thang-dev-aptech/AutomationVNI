# Rà soát DateTime cho DB-POSTGRES-01

Đối chiếu 67 thuộc tính khai báo trong `Backend.Core` tại base `f1d0431` với các đường ghi trong mã nguồn. Ba thuộc tính của `BaseEntity` được nhiều bảng kế thừa. Bảng dùng tên lớp và phương thức ghi để reviewer tra lại. Cột “Xử lý riêng” chỉ đánh dấu trường có ngữ nghĩa khác mốc UTC hoặc cần theo dõi nguồn đầu vào.

| Thuộc tính | Nguồn gán chính | Ngữ nghĩa hiện tại | Xử lý riêng |
|---|---|---|---|
| `BaseEntity.CreatedAt` | `GenericRepository` và service tạo entity dùng `UtcNow` hoặc clock UTC | UTC | — |
| `BaseEntity.UpdatedAt` | `GenericRepository` và service cập nhật dùng `UtcNow` hoặc clock UTC | UTC | — |
| `BaseEntity.DeletedAt` | `GenericRepository` và service xóa mềm dùng `UtcNow` hoặc clock UTC | UTC hoặc null | — |
| `CampaignModel.StartDate` | `CampaignRepository.NormalizeDate` khi tạo và sửa | Ngày chiến dịch được chuẩn hóa về 00:00 UTC | Giữ quy tắc lấy `.Date` hiện có |
| `CampaignModel.EndDate` | `CampaignRepository.NormalizeOptionalEnd` khi tạo và sửa | Ngày chiến dịch chuẩn hóa như StartDate hoặc null | Giữ quy tắc hiện có |
| `CampaignModel.QualityPausedAt` | `FullMediaPipelineService` đọc để lọc, không tìm thấy đường ghi hiện hành | Null mặc định | Giữ cột |
| `CampaignMediaEvaluationModel.NextAttemptAt` | `FullMediaPipelineService` lấy clock UTC và backoff | UTC hoặc null | — |
| `CampaignMediaEvaluationModel.EvaluatedAt` | `FullMediaPipelineService` lấy `TimeProvider.GetUtcNow` | UTC hoặc null | — |
| `CampaignMediaScoreModel.ScoredAt` | `FullMediaPipelineService` lấy `TimeProvider.GetUtcNow` | UTC | — |
| `CrawlSourceModel.LastRunAt` | `ContentCrawlPipelineService` ghi `UtcNow` khi một lượt kết thúc | UTC hoặc null | — |
| `CrawlSourceModel.LastSuccessAt` | `ContentCrawlPipelineService` ghi `UtcNow` khi thành công | UTC hoặc null | — |
| `CrawlRunModel.StartedAt` | `ContentCrawlPipelineService` tạo log lượt bằng `UtcNow` | UTC | — |
| `CrawlRunModel.FinishedAt` | `ContentCrawlPipelineService` ghi `UtcNow` khi thành công hoặc lỗi | UTC hoặc null | — |
| `CrawledArticleModel.PublishedAt` | `ContentCrawlPipelineService` lấy `PublishedAtUtc` từ fetcher/RSS | UTC hoặc null | — |
| `CrawledArticleModel.FetchedAt` | `ContentCrawlPipelineService` dùng `UtcNow` của lô | UTC | — |
| `CrawledArticleModel.ReviewedAt` | `ContentCrawlPipelineService` dùng `UtcNow` khi duyệt, bỏ hoặc tự đăng | UTC hoặc null | — |
| `CrawledArticleModel.TelegramResultAt` | `CrawlAutoPublishService` dùng `UtcNow`, `NewsFanpageService` xóa khi đặt lại tác vụ | UTC hoặc null | — |
| `ContentFingerprintModel.ContentAt` | `ContentCrawlPipelineService` chọn `PublishedAt`, `FetchedAt` hoặc `CreatedAt` | UTC từ bản ghi nguồn | — |
| `CrmCustomerReminderModel.DueAtUtc` | `CrmReminderService` gắn Kind UTC lên giá trị request | UTC theo hợp đồng request | Giữ nguyên giờ đầu vào |
| `CrmCustomerReminderModel.CompletedAtUtc` | `CrmReminderService` dùng `UtcNow` | UTC hoặc null | — |
| `CrmCustomerReminderModel.NotifiedAtUtc` | `CrmReminderService` ghi `UtcNow` khi gửi nhắc hoặc xóa khi đổi lịch | UTC hoặc null | — |
| `CrmOpportunityModel.ClosedAtUtc` | `EfCrmOpportunityQueries` trả DTO, không tìm thấy đường ghi hiện hành | Null mặc định | Giữ cột |
| `CrmOpportunityModel.LastActivityAtUtc` | `CrmOpportunityService`, `CrmOpportunityLinks` và `EfCrmOpportunityStore` dùng giờ UTC | UTC hoặc null | — |
| `CrmScheduledMessageModel.ScheduledAtUtc` | `CrmScheduledMessageService` chuẩn hóa request khi tạo lịch | UTC | — |
| `CrmScheduledMessageModel.SentAtUtc` | `CrmScheduledMessageService` cập nhật trạng thái gửi với clock UTC | UTC hoặc null | — |
| `CrmScheduledMessageModel.ClaimedAtUtc` | `CrmScheduledMessageService` nhận và gia hạn lease với clock UTC | UTC hoặc null | — |
| `GenerationJobModel.ScheduledAt` | `PostWorkflowService` chuyển giờ khi lên lịch, `GenerationJobRepository` nhận request | UTC theo luồng lịch hoặc giá trị request | Converter chuẩn hóa Kind |
| `GenerationJobModel.StartedAt` | `GenerationJobPipelineService` và `PublishPipelineService` dùng `UtcNow`, repository nhận request cập nhật | UTC theo worker hoặc giá trị request | Converter chuẩn hóa Kind |
| `GenerationJobModel.CompletedAt` | `GenerationJobPipelineService` và `PublishPipelineService` dùng `UtcNow`, repository nhận request cập nhật | UTC theo worker hoặc giá trị request | Converter chuẩn hóa Kind |
| `GoogleDriveImportFailureModel.LastAttemptAt` | `GoogleDriveRepository` ghi `UtcNow` lúc thêm hoặc sửa lỗi import | UTC | — |
| `GoogleDriveKnownFolderModel.DiscoveredAt` | `GoogleDriveRepository` ghi `UtcNow` lúc thêm thư mục | UTC | — |
| `GoogleDriveSyncStateModel.LastSyncAt` | `GoogleDriveRepository` ghi `UtcNow` khi đồng bộ | UTC hoặc null | — |
| `GoogleDriveSyncStateModel.FullTreeReconciledAt` | `GoogleDriveRepository` ghi `UtcNow` khi đối chiếu cây | UTC hoặc null | — |
| `GoogleDriveSyncStateModel.InitialSnapshotCompletedAt` | `GoogleDriveRepository` ghi `UtcNow` khi xong snapshot đầu | UTC hoặc null | — |
| `MediaCaptionJobModel.FinishedAt` | `MediaCaptionJobService` và `MediaCaptionWorker` ghi giờ UTC hoặc đặt lại null | UTC hoặc null | — |
| `MediaCaptionJobItemModel.StartedAt` | `MediaCaptionWorker` ghi `UtcNow` khi nhận item | UTC hoặc null | — |
| `MediaCaptionJobItemModel.FinishedAt` | `MediaCaptionWorker` ghi `UtcNow` khi xong hoặc lỗi | UTC hoặc null | — |
| `NewsArticleModel.PublishedAt` | `NewsPublisher` đặt `UtcNow` lần đầu publish | UTC hoặc null | Feed giữ chuỗi hậu tố Z |
| `NewsArticleModel.LastBuiltAt` | `NewsSiteBuilder` đặt `UtcNow` | UTC hoặc null | — |
| `NewsArticleModel.NewsletterSentAt` | `NewsSiteRepository` đặt `UtcNow` hoặc xóa khi hoàn tác | UTC hoặc null | — |
| `NewsSubscriberModel.UnsubscribedAt` | `NewsSiteRepository` đặt `UtcNow` khi hủy hoặc xóa khi đăng ký lại | UTC hoặc null | — |
| `AppNotificationModel.ReadAt` | `NotificationService` ghi `UtcNow` khi đánh dấu đã đọc | UTC hoặc null | — |
| `PageConversationModel.LastMessageAt` | `PageMessageIngestor` dùng timestamp Unix UTC, DTO Graph hoặc max của tin đã lưu | UTC hoặc null | — |
| `PageConversationModel.LastCustomerMessageAt` | `PageMessageIngestor` dùng ngày gửi của tin khách hoặc max khi tính lại | UTC hoặc null | — |
| `PageConversationModel.LastPageMessageAt` | `PageMessageIngestor` dùng ngày gửi của tin Page hoặc max khi tính lại | UTC hoặc null | — |
| `PageConversationModel.LastReadAtUtc` | `EfCrmInboxQueries` dùng mốc UTC khi chuyển trạng thái đọc | UTC hoặc null | — |
| `PageConversationModel.LastSyncedAt` | `PageMessageIngestor` dùng `UtcNow` khi đồng bộ | UTC hoặc null | — |
| `PageMessageModel.SentAt` | `PageMessageIngestor` đọc timestamp Unix UTC, DTO Graph hoặc dùng `UtcNow` | UTC hoặc null | — |
| `ChannelMetricDailyModel.Date` | `PageMetricsSyncService.RecordAsync` đổi `UtcNow` sang giờ Việt Nam rồi lấy `.Date` | **Nhãn ngày Việt Nam lúc 00:00**, khóa cùng `SocialChannelId` | Giữ nguyên ngày và giờ trên DB. `PageMetricsController` giữ JSON không offset. |
| `PostModel.CampaignSlotAt` | `CampaignGenerationService` chuyển khe lịch Việt Nam thành `slotUtc` | UTC hoặc null | — |
| `PostModel.ScheduledPublishAt` | `PostWorkflowService`, `PublishPipelineService` và `CampaignGenerationService` quy đổi giờ lên lịch | UTC hoặc null | — |
| `PostModel.PublishedAt` | `PublishPipelineService` ghi `UtcNow` khi đăng xong | UTC hoặc null | — |
| `PostModel.ApprovedAt` | `PostWorkflowService`, `PostRecycleService` và `CampaignGenerationService` dùng giờ UTC | UTC hoặc null | — |
| `PublishLogModel.PublishedAt` | `PublishPipelineService` ghi `UtcNow`, `PublishLogRepository` nhận request tạo/cập nhật | UTC theo pipeline hoặc giá trị request | Converter chuẩn hóa Kind |
| `ShortLinkModel.LastClickedAt` | `ShortLinkService` ghi `UtcNow` | UTC hoặc null | — |
| `SocialChannelModel.TokenExpiresAt` | `SocialChannelRepository` nhận mốc từ request và kết nối OAuth | Mốc hết hạn hoặc null | Converter chuẩn hóa Kind |
| `SocialCommentModel.CommentedAt` | `SocialCommentService` nhận DTO hoặc đổi timestamp Unix sang UTC | UTC hoặc null | — |
| `SocialCommentModel.RepliedAt` | `SocialCommentService` dùng `UtcNow` | UTC hoặc null | — |
| `SocialCommentModel.LastReadAtUtc` | `SocialCommentService` và `EfCrmInboxQueries` dùng giờ UTC | UTC hoặc null | — |
| `SocialCommentModel.LastSyncedAt` | `SocialCommentService` ghi `UtcNow` khi đồng bộ bình luận | UTC hoặc null | — |
| `SocialPostModel.PostedAt` | `SocialCommentService` và `PageMetricsSyncService` lấy ngày đăng từ DTO provider | UTC từ provider hoặc null | — |
| `SocialPostModel.LastCommentAt` | `SocialCommentService` lấy max của mốc bình luận đã lưu | UTC hoặc null | — |
| `SocialPostModel.LastSyncedAt` | `SocialCommentService` ghi `UtcNow` khi đồng bộ bài/bình luận | UTC hoặc null | — |
| `SocialPostModel.MetricsSyncedAt` | `PageMetricsSyncService` và `SocialCommentService` ghi `UtcNow` | UTC hoặc null | — |
| `WebhookEventModel.ProcessedAt` | `SocialCommentService` ghi `UtcNow` sau khi xử lý webhook | UTC hoặc null | — |
| `SocialConnectionModel.ConnectedAt` | `SocialConnectionRepository` ghi `UtcNow` khi thêm kết nối | UTC | — |
| `SocialConnectionModel.LastSyncedAt` | `SocialConnectionRepository` ghi `UtcNow` khi lưu/cập nhật kết nối | UTC hoặc null | — |

- `ApplicationUser.LockoutEnd` là thuộc tính `DateTimeOffset?` do Identity cung cấp, ngoài 67 thuộc tính trên. Converter đưa offset về 0 khi ghi/đọc. `UsersService` giữ cách lọc với `DateTimeOffset.UtcNow`.
- Tìm chuỗi `DateTime.Now` trong mã sản phẩm cho một lời gọi thực sự tại `DatabaseBackupService`, dùng đặt tên file. Kết quả đối chiếu còn có khai báo `DateTime Now` của `CrmScheduledMessageService`, vốn lấy clock UTC.
- `ChannelMetricDaily.Date` là ngoại lệ duy nhất tìm thấy về ngữ nghĩa giờ Việt Nam. Converter giữ 00:00 và chỉ gắn Kind UTC trong lớp lưu trữ. Phép lọc cuối ngày và nhãn ngày tiếp tục dùng giá trị lịch Việt Nam. Việc chuyển dữ liệu sau này cần giữ nguyên ngày và phần giờ của cột này.
- PostgreSQL `timestamptz` có độ phân giải microsecond. Giá trị cũ có chữ số thứ bảy sau dấu thập phân cần được lưu ý khi đối chiếu ở Task 3.
