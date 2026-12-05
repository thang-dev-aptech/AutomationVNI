# ARCH-ONION-05 · Bản đồ project

Task `t1` của plan `44de6ab4-974b-41e1-9cea-7edeed36ce34`, PCS project `AutomationVNI`, requirement `R-059` (`ea476675-29c1-406c-8557-c48794cbdcf2`). Mốc khảo sát `bd5d80e1637fda31299fc6945be3a848c628578c` trên `arch/onion-05`. Bố cục theo decision `7e9df4ca-78f5-4679-ab6b-3ba4a868f356` (hướng A).

## 1. Bảng gán file nguồn

Giữ tên namespace và tên type hiện có khi dời hoặc tách file. Api tiếp tục dùng `backend/backend.csproj`, assembly `backend`. Ba project mới ở `src/Backend.Core`, `src/Backend.Application`, `src/Backend.Infrastructure`. Chiều `ProjectReference` là Application → Core, Infrastructure → Application/Core, Api → Infrastructure/Application/Core.

Đường dẫn trong bảng tính từ `backend/`. `/**` bao gồm mọi file C# được Git theo dõi trong thư mục. Mỗi file nguồn có một đích chính để đếm. Các type cần tách sang project khác được ghi ở lý do hoặc §3. Kiểm kê có **406 file** ngoài `Migrations`. Có thêm **141 file migration/snapshot** chuyển nguyên nội dung sang Infrastructure ở t5, ngoài số đếm trong bảng.

| File hoặc thư mục | Đích chính | Số file | Lý do |
| --- | --- | ---: | --- |
| `Data/AppDbContext.cs` | Infrastructure | 1 | EF/Identity, mapping, SQLite. Tách hai entity Identity sang Core. |
| `Data/IdentitySeeder.cs` | Infrastructure | 1 | Seed qua `UserManager` / `RoleManager` và Identity store. |
| `Modules/Ai/**` | Api | 1 | Điểm vào HTTP. |
| `Modules/ApiLog/ApiLogController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/ApiLog/ApiLogDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/ApiLog/ApiLogModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/ApiLog/ApiLogRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Auth/AuthController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Auth/AuthDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Auth/JwtTokenService.cs` | Api | 1 | Phát JWT cho API bằng signing stack của host. |
| `Modules/Campaign/` `CampaignChannelGroupModel.cs`, `CampaignChannelModel.cs`, `CampaignModel.cs` | Core | 3 | Entity, trạng thái và quan hệ miền. |
| `Modules/Campaign/` `CampaignController.cs`, `CampaignQueryController.cs` | Api | 2 | Điểm vào HTTP. |
| `Modules/Campaign/CampaignDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Campaign/CampaignGenerationService.cs` | Infrastructure | 1 | Nhận diện xung đột bằng `SqliteException`. Tách codec warning theo §3. |
| `Modules/Campaign/` `CampaignQueryService.cs`, `CampaignRepository.cs` | Application | 2 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Campaign/CampaignWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/Campaign/CampaignWorkerOptions.cs` | Application | 1 | Options POCO. |
| `Modules/Campaign/Enums/**` | Core | 1 | Enum miền. |
| `Modules/Campaign/FullMedia/CampaignFullMediaWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/Campaign/FullMedia/` `CampaignMediaEvaluationModel.cs`, `CampaignMediaScoreModel.cs`, `MediaVisionProfileModel.cs` | Core | 3 | Entity, trạng thái và quan hệ miền. |
| `Modules/Campaign/FullMedia/` `FitThreshold.cs`, `FullMediaScoreReuse.cs`, `VisionDescription.cs`, `VisionOutcome.cs`, `VisionPass.cs` | Core | 5 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/Campaign/FullMedia/FullMediaCircuitBreaker.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Campaign/FullMedia/FullMediaEnums.cs` | Core | 1 | Enum miền. |
| `Modules/Campaign/FullMedia/FullMediaPipelineOptions.cs` | Application | 1 | Options POCO. |
| `Modules/Campaign/FullMedia/FullMediaPipelineService.cs` | Infrastructure | 1 | Xử lý xung đột SQLite và điều phối workflow chạy adapter ngoài. |
| `Modules/Campaign/FullMedia/FullMediaPipelineServiceCollectionExtensions.cs` | Api | 1 | Extension đăng ký DI tổng hợp. |
| `Modules/Campaign/FullMedia/IMediaVisionDescriber.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/Campaign/FullMedia/MediaVisionService.cs` | Application | 1 | Use case cache/đánh giá ảnh qua port vision và storage. |
| `Modules/Campaign/FullMedia/Scoring/FullMediaPageFitServiceCollectionExtensions.cs` | Api | 1 | Extension đăng ký DI tổng hợp. |
| `Modules/Campaign/FullMedia/Scoring/InvalidPageFitModeScorer.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Campaign/FullMedia/Scoring/IPageFitScorer.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/Campaign/FullMedia/Scoring/` `LlmLogprobPageFitScorer.cs`, `PageFitScorerSupport.cs`, `VotingPageFitScorer.cs` | Infrastructure | 3 | Adapter mạng/provider hoặc helper của adapter. |
| `Modules/Campaign/FullMedia/Scoring/` `PageFitCandidate.cs`, `PageFitPermanentException.cs`, `PageFitResult.cs`, `PageFitTransientException.cs` | Application | 4 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Campaign/FullMedia/Scoring/` `PageFitOptions.cs`, `PageFitScoreOptions.cs` | Application | 2 | Options POCO. |
| `Modules/Campaign/FullMedia/TagConsistency.cs` | Core | 1 | Quy tắc so khớp token. Tách parser tag thuần theo §3. |
| `Modules/Campaign/FullMedia/` `VisionConfigurationException.cs`, `VisionImageRejectedException.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Category/CategoryController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Category/CategoryDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Category/CategoryModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Category/CategoryRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/ChannelGroup/` `ChannelGroupController.cs`, `ChannelGroupImportController.cs` | Api | 2 | Điểm vào HTTP. |
| `Modules/ChannelGroup/` `ChannelGroupDtos.cs`, `ChannelGroupImportDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/ChannelGroup/ChannelGroupImportService.cs` | Infrastructure | 1 | Nhận `IFormFile` và quản lý transaction import CSV. |
| `Modules/ChannelGroup/` `ChannelGroupMemberModel.cs`, `ChannelGroupModel.cs` | Core | 2 | Entity, trạng thái và quan hệ miền. |
| `Modules/ChannelGroup/ChannelGroupRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/ContentCrawl/ContentCrawlController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/ContentCrawl/ContentCrawlDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/ContentCrawl/ContentCrawlOptions.cs` | Application | 1 | Options POCO. |
| `Modules/ContentCrawl/` `ContentCrawlPipelineService.cs`, `ContentCrawlRepository.cs`, `ContentDedupService.cs`, `CrawlAutoPublishService.cs`, `CrawlSourcePortability.cs`, `CrawlTelegramService.cs`, `NewsCategorySeeder.cs` | Application | 7 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/ContentCrawl/` `ContentCrawlPipelineStateModel.cs`, `CrawlSourceModel.cs`, `CrawledArticleModel.cs` | Core | 3 | Entity, trạng thái và quan hệ miền. |
| `Modules/ContentCrawl/` `ContentCrawlWorker.cs`, `CrawlTelegramWorker.cs` | Infrastructure | 2 | Hosted worker và vòng lặp tích hợp. |
| `Modules/ContentCrawl/` `CrawlContentGuard.cs`, `NewsTaxonomy.cs`, `SimHash.cs` | Core | 3 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/ContentCrawl/` `CrawlScreenService.cs`, `CrawlTelegramSelection.cs` | Application | 2 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/ContentCrawl/Enums/**` | Core | 1 | Enum miền. |
| `Modules/ContentCrawl/` `FeedDiscoveryService.cs`, `FeedSourceFetcher.cs`, `HttpArticleFetcher.cs`, `RssFeedReader.cs` | Infrastructure | 4 | Adapter mạng/provider hoặc helper của adapter. |
| `Modules/ContentCrawl/` `HtmlArticleParser.cs`, `OpenClawWebCrawler.cs`, `ReadableArticleParser.cs` | Infrastructure | 3 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Modules/Crm/Assignment/Application/**` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/Assignment/CrmAutoAssignController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Assignment/CrmAutoAssignDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Assignment/CrmAutoAssignModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Crm/Assignment/CrmAutoAssignService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/Assignment/Infrastructure/**` | Infrastructure | 1 | EF store/query cài đặt port. |
| `Modules/Crm/Audit/CrmAuditController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Audit/CrmAuditDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Audit/CrmAuditService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/CrmModuleRegistration.cs` | Api | 1 | Extension đăng ký DI tổng hợp. |
| `Modules/Crm/Customers/Application/**` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/Customers/` `CrmCustomerCareDtos.cs`, `CrmCustomerDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Customers/CrmCustomerCareService.cs` | Infrastructure | 1 | CSV qua `IFormFile`, cùng transaction cho các thao tác hồ sơ. |
| `Modules/Crm/Customers/CrmCustomerController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Customers/CrmCustomerModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Crm/Customers/CrmCustomerService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/Customers/Infrastructure/**` | Infrastructure | 1 | EF store/query cài đặt port. |
| `Modules/Crm/Customers/VietnamesePhoneNormalizer.cs` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/Crm/Inbox/Application/**` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/Inbox/CrmInboxController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Inbox/CrmInboxDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Inbox/CrmInboxService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/Inbox/InboxSourceRegistry.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/Inbox/Infrastructure/**` | Infrastructure | 1 | EF store/query cài đặt port. |
| `Modules/Crm/Integration/**` | Application | 1 | Các adapter nối port nghiệp vụ. Tách lớp đăng ký tổng hợp sang Api. |
| `Modules/Crm/MockMessaging/` `CrmMockIncomingService.cs`, `MockMessagingGateway.cs` | Application | 2 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/MockMessaging/CrmMockMessaging.cs` | Application | 1 | Options, DTO và hàng đợi demo nội bộ. Tách hosted worker sang Infrastructure. |
| `Modules/Crm/MockMessaging/CrmMockMessagingController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Opportunities/Application/**` | Application | 3 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. Port và kiểu dữ liệu của port. |
| `Modules/Crm/Opportunities/` `CrmOpportunityController.cs`, `CrmOpportunityStageController.cs` | Api | 2 | Điểm vào HTTP. |
| `Modules/Crm/Opportunities/CrmOpportunityDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Opportunities/CrmOpportunityModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Crm/Opportunities/CrmOpportunityStageService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/Opportunities/Domain/**` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/Crm/Opportunities/Infrastructure/CrmCustomerIdentityLinker.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Modules/Crm/Opportunities/Infrastructure/CrmOpportunityLinks.cs` | Application | 1 | Kiểm tra link và cập nhật activity trên context chung, dùng EF trung lập provider. |
| `Modules/Crm/Opportunities/Infrastructure/` `EfCrmOpportunityQueries.cs`, `EfCrmOpportunityStore.cs`, `EfOpportunitySourceLookup.cs` | Infrastructure | 3 | EF store/query cài đặt port. |
| `Modules/Crm/QuickReplies/Application/CrmQuickReply.cs` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/Crm/QuickReplies/Application/CrmQuickReplyService.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Crm/QuickReplies/Application/ICrmQuickReplyStore.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/Crm/QuickReplies/CrmQuickReplyController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/QuickReplies/Infrastructure/**` | Infrastructure | 2 | Mapping `IEntityTypeConfiguration`. EF store/query cài đặt port. |
| `Modules/Crm/Reminders/CrmReminderController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Reminders/CrmReminderDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Reminders/CrmReminderService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/Reminders/CrmReminderWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/Crm/Reminders/CrmReminderWorkerOptions.cs` | Application | 1 | Options POCO. |
| `Modules/Crm/ScheduledMessages/CrmScheduledMessageController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/ScheduledMessages/CrmScheduledMessageDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/ScheduledMessages/CrmScheduledMessageModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Crm/ScheduledMessages/CrmScheduledMessageService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Crm/ScheduledMessages/CrmScheduledMessageWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/Crm/Tags/CrmTagController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Crm/Tags/CrmTagDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Crm/Tags/CrmTagModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Crm/Tags/CrmTagService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Dashboard/**` | Api | 1 | Điểm vào HTTP. |
| `Modules/GenerationJob/AiImageFolderBackfillService.cs` | Application | 1 | Hosted service backfill chỉ dùng EF quan hệ, qua `IAppDbContext`. |
| `Modules/GenerationJob/` `AiImageFolderService.cs`, `GenerationJobRepository.cs` | Application | 2 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/GenerationJob/CreativeDirectionLibrary.cs` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/GenerationJob/Enums/**` | Core | 1 | Enum miền. |
| `Modules/GenerationJob/GenerationJobController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/GenerationJob/GenerationJobDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/GenerationJob/GenerationJobModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/GenerationJob/GenerationJobPipelineService.cs` | Application | 1 | Điều phối sinh nội dung. Tách phụ thuộc AI, render và dọn file tạm qua port. |
| `Modules/GenerationJob/` `MockImageGenerator.cs`, `MockTextGenerator.cs`, `RenderOutputHelper.cs` | Application | 3 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/GoogleDrive/GoogleDriveApiClient.cs` | Infrastructure | 1 | Google Drive SDK và stream tải file. |
| `Modules/GoogleDrive/GoogleDriveController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/GoogleDrive/` `GoogleDriveImportFailureModel.cs`, `GoogleDriveKnownFolderModel.cs`, `GoogleDriveSyncStateModel.cs` | Core | 3 | Entity, trạng thái và quan hệ miền. |
| `Modules/GoogleDrive/GoogleDriveImportWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/GoogleDrive/GoogleDriveOptions.cs` | Application | 1 | Options POCO. |
| `Modules/GoogleDrive/GoogleDriveRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/GoogleDrive/GoogleDriveSyncService.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/GoogleDrive/IGoogleDriveClient.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/Inbox/InboxDtos.cs` | Application | 1 | Enum wire và converter JSON cho inbox. |
| `Modules/Inbox/InboxSuggestController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Inbox/InboxSuggestService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/MediaAsset/Enums/**` | Core | 1 | Enum miền. |
| `Modules/MediaAsset/IImageOverlayService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/MediaAsset/` `ImageOverlayDtos.cs`, `MediaAssetDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/MediaAsset/` `ImageOverlayService.cs`, `RichTemplateRenderService.cs`, `SlideshowVideoRenderService.cs` | Infrastructure | 3 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Modules/MediaAsset/MediaAssetController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/MediaAsset/MediaAssetModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/MediaAsset/MediaAssetRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/MediaAsset/MediaAssetUrls.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/MediaAsset/MediaIntelligenceService.cs` | Infrastructure | 1 | HTTP AI, I/O ảnh và EF. Tách DTO sang Application và parser thuần sang Core. |
| `Modules/MediaCaption/CaptionInFlight.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/MediaCaption/MediaCaptionJobController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/MediaCaption/MediaCaptionJobDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/MediaCaption/MediaCaptionJobModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/MediaCaption/MediaCaptionJobService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/MediaCaption/MediaCaptionWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/MediaEmbedding/MediaEmbeddingController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/MediaEmbedding/MediaEmbeddingDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/MediaEmbedding/MediaEmbeddingModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/MediaEmbedding/MediaEmbeddingRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/MediaFolder/MediaFolderController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/MediaFolder/MediaFolderDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/MediaFolder/MediaFolderModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/MediaFolder/MediaFolderRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Meta/**` | Api | 1 | Điểm vào HTTP. |
| `Modules/MusicTrack/MusicTrackController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/MusicTrack/MusicTrackDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/MusicTrack/MusicTrackModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/MusicTrack/MusicTrackRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/MusicTrack/MusicTrackUrls.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/NewsSite/` `NewsArticleModel.cs`, `NewsSubscriberModel.cs` | Core | 2 | Entity, trạng thái và quan hệ miền. |
| `Modules/NewsSite/` `NewsComposeService.cs`, `NewsDedupService.cs`, `NewsHtml.cs`, `NewsSiteRenderer.cs` | Application | 4 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/NewsSite/` `NewsFanpageService.cs`, `NewsSiteRepository.cs` | Application | 2 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/NewsSite/NewsletterSendWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/NewsSite/` `NewsOgImageService.cs`, `NewsSiteBuilder.cs` | Infrastructure | 2 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Modules/NewsSite/` `NewsPublicController.cs`, `NewsSiteController.cs` | Api | 2 | Điểm vào HTTP. |
| `Modules/NewsSite/NewsPublisher.cs` | Application | 1 | Use case publish website qua port dựng trang. |
| `Modules/NewsSite/NewsSiteOptions.cs` | Application | 1 | Options POCO. |
| `Modules/Notification/AppNotificationModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/Notification/NotificationController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Notification/NotificationService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/PageContext/PageContextController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/PageContext/PageContextDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/PageContext/PageContextModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PageContext/` `PageContextRepository.cs`, `PromptContextDefaults.cs` | Application | 2 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/PageContext/PageProfileSnapshot.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/PageMessage/Application/**` | Application | 5 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/PageMessage/Infrastructure/**` | Infrastructure | 4 | EF store/query cài đặt port. Adapter tích hợp hoặc công việc hạ tầng. |
| `Modules/PageMessage/PageMessageController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/PageMessage/` `PageMessageDtos.cs`, `ReplyWindowClosedException.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/PageMessage/PageMessageModels.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PageMessage/PageMessageService.cs` | Application | 1 | Façade use case và truy vấn DbSet. Inject store và port ingest. |
| `Modules/PageMessage/PageMessageWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/PageMessage/PageMessagingRegistration.cs` | Api | 1 | Extension đăng ký DI tổng hợp. |
| `Modules/PageMetrics/ChannelMetricDailyModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PageMetrics/PageMetricsController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/PageMetrics/PageMetricsSyncService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Modules/PageMetrics/PageMetricsWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/Post/Enums/**` | Core | 1 | Enum miền. |
| `Modules/Post/` `PendingReelsHelper.cs`, `PendingScheduleHelper.cs`, `PostTypeClassifier.cs`, `ScheduleSlotHelper.cs`, `SourceArticleBrief.cs` | Core | 5 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Modules/Post/PostBulkActionService.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/Post/` `PostBulkController.cs`, `PostController.cs` | Api | 2 | Điểm vào HTTP. |
| `Modules/Post/` `PostBulkDtos.cs`, `PostDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Post/` `PostFromMediaService.cs`, `PostRecycleService.cs`, `PostRepository.cs`, `PostWorkflowService.cs`, `RecycleSourcePicker.cs` | Application | 5 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Post/PostModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PromptTemplate/Enums/**` | Core | 1 | Enum miền. |
| `Modules/PromptTemplate/PromptTemplateController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/PromptTemplate/PromptTemplateDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/PromptTemplate/PromptTemplateModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PromptTemplate/PromptTemplateRenderer.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/PromptTemplate/PromptTemplateRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/PublishLog/Enums/**` | Core | 1 | Enum miền. |
| `Modules/PublishLog/IPublishPipelineService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Modules/PublishLog/PublishLogController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/PublishLog/` `PublishLogDtos.cs`, `PublishPipelineDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/PublishLog/PublishLogModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/PublishLog/` `PublishLogRepository.cs`, `PublishPipelineService.cs` | Application | 2 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/ShortLink/ShortLinkController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/ShortLink/ShortLinkModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/ShortLink/ShortLinkService.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/SocialChannel/Enums/**` | Core | 1 | Enum miền. |
| `Modules/SocialChannel/PageOrdering.cs` | Application | 1 | Biểu thức EF quan hệ với collation `VI`. Đăng ký collation ở Infrastructure. |
| `Modules/SocialChannel/SocialChannelController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/SocialChannel/SocialChannelDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/SocialChannel/SocialChannelModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/SocialChannel/SocialChannelRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/SocialComment/Application/**` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Modules/SocialComment/` `CommentActionLogModel.cs`, `SocialCommentModel.cs`, `SocialPostModel.cs`, `WebhookEventModel.cs` | Core | 4 | Entity, trạng thái và quan hệ miền. |
| `Modules/SocialComment/CommentWorkers.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Modules/SocialComment/Enums/**` | Core | 1 | Enum miền. |
| `Modules/SocialComment/SocialCommentController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/SocialComment/SocialCommentDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/SocialComment/SocialCommentService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Modules/SocialConnection/SocialConnectionController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/SocialConnection/SocialConnectionDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/SocialConnection/SocialConnectionModel.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Modules/SocialConnection/SocialConnectionRepository.cs` | Application | 1 | Service hoặc query EF không gọi provider trực tiếp. Xem cách chuyển context ở §2–3. |
| `Modules/Threads/**` | Api | 1 | Điểm vào HTTP. |
| `Modules/TikTok/**` | Api | 1 | Điểm vào HTTP. |
| `Modules/Users/UsersController.cs` | Api | 1 | Điểm vào HTTP. |
| `Modules/Users/UsersDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Modules/Users/UsersService.cs` | Application | 1 | Tra cứu người dùng qua `UserManager` từ gói Identity được phép. |
| `Program.cs` | Api | 1 | Composition root, cấu hình host và bootstrap. |
| `Shared/Ai/` `AiExceptions.cs`, `FacebookPostComposer.cs` | Application | 2 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Shared/Ai/` `AiImageGenerationDtos.cs`, `AiTextGenerationDtos.cs` | Application | 2 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/Ai/` `AiImageProvidersOptions.cs`, `AiProvidersOptions.cs` | Application | 2 | Options POCO. |
| `Shared/Ai/AiJudgeService.cs` | Infrastructure | 1 | Adapter HTTP. Tách `IAiJudgeService` sang Application. |
| `Shared/Ai/FacebookCaptionRules.cs` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Shared/Ai/GeminiImageGenerationService.cs` | Infrastructure | 1 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Shared/Ai/` `IAiImageGenerationService.cs`, `IAiTextGenerationService.cs` | Application | 2 | Port và kiểu dữ liệu của port. |
| `Shared/Ai/OpenAiCompatibleTextGenerationService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/ApiResponse.cs` | Api | 1 | Envelope HTTP được dùng từ lớp web. |
| `Shared/Backup/BackupController.cs` | Api | 1 | Điểm vào HTTP. |
| `Shared/Backup/DatabaseBackupOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Backup/DatabaseBackupService.cs` | Infrastructure | 1 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Shared/Backup/DatabaseBackupWorker.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Shared/BaseController.cs` | Api | 1 | Lớp cơ sở MVC. |
| `Shared/BaseEntity.cs` | Core | 1 | Entity, trạng thái và quan hệ miền. |
| `Shared/DevSeed/DevDataSeeder.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/DevSeed/IDevDataSeeder.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/` `DevSeedOptions.cs`, `GenerationWorkerOptions.cs`, `SchedulerOptions.cs` | Application | 3 | Options POCO. |
| `Shared/Email/EmailOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Email/IEmailSender.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/Email/SmtpEmailSender.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/FileStorageOptions.cs` | Application | 1 | POCO cấu hình dung lượng, đường dẫn và storage. |
| `Shared/Generation/**` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Shared/GlobalExceptionFilter.cs` | Api | 1 | Chuyển lỗi thành HTTP response. |
| `Shared/JwtSettings.cs` | Application | 1 | POCO `JwtSettings` và `SeedSettings` cho cả host và seeder. |
| `Shared/Logging/` `ElasticsearchLogEntry.cs`, `ElasticsearchLogQueue.cs`, `ElasticsearchLogShipper.cs`, `ElasticsearchLogger.cs`, `LogFieldRedactor.cs` | Infrastructure | 5 | Kiểu nội bộ của pipeline log Elasticsearch. |
| `Shared/Logging/ElasticsearchLoggerProvider.cs` | Infrastructure | 1 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/Logging/ElasticsearchLoggingExtensions.cs` | Api | 1 | Composition của Web host và shipper HTTP. |
| `Shared/Logging/ElasticsearchLoggingOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Meta/IMetaOAuthService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/Meta/MetaOAuthDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/Meta/MetaOAuthOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Meta/MetaOAuthService.cs` | Infrastructure | 1 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/Meta/MetaPageSyncService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/Middleware/**` | Api | 1 | Middleware. Nhánh metadata-only ghi log qua `IAppDbContext`. |
| `Shared/Notification/TelegramClient.cs` | Infrastructure | 1 | Adapter Telegram HTTP. Tách DTO và port phía Application. |
| `Shared/Notification/TelegramOptions.cs` | Application | 1 | Options POCO. |
| `Shared/OpenClaw/OpenClawBrowserClient.cs` | Infrastructure | 1 | Adapter HTTP. Tách port/kiểu kết quả sang Application. |
| `Shared/OpenClaw/OpenClawOptions.cs` | Application | 1 | Options POCO. |
| `Shared/PagedFilterRequest.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Shared/PagedResult.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/PageMessage/**` | Infrastructure | 1 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/PayloadSanitizer.cs` | Api | 1 | Che dữ liệu trong payload tại biên HTTP. |
| `Shared/Repositories/GenericRepository.cs` | Application | 1 | CRUD EF dùng `IAppDbContext` và giữ audit/soft delete. |
| `Shared/Repositories/HttpUserContext.cs` | Api | 1 | Đọc danh tính từ `IHttpContextAccessor`. |
| `Shared/Repositories/IGenericRepository.cs` | Application | 1 | Port CRUD với entity `BaseEntity`. |
| `Shared/Repositories/IUserContext.cs` | Application | 1 | Port đọc ID, tên và role người dùng. |
| `Shared/Scheduler/**` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Shared/SocialComment/` `FacebookCommentProvider.cs`, `ThreadsCommentProvider.cs` | Infrastructure | 2 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/SocialComment/ISocialCommentProvider.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/SocialPublish/` `FacebookPagePublishService.cs`, `SocialPublishService.cs`, `ThreadsPublishService.cs`, `TikTokPublishService.cs` | Infrastructure | 4 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/SocialPublish/ISocialPublishService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/SocialPublish/MockSocialPublishService.cs` | Application | 1 | Use case, chính sách điều phối hoặc helper thuần phía ứng dụng. |
| `Shared/SocialPublish/SocialChannelTokenConstants.cs` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Shared/SocialPublish/SocialPublishDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/SocialPublish/SocialPublishOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Startup/**` | Infrastructure | 1 | Probe hạ tầng đọc DB, tệp và môi trường host. |
| `Shared/Storage/FileSaveResult.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/Storage/IFileStorageService.cs` | Application | 1 | Port storage sau khi đưa `IFormFile` ra biên HTTP. |
| `Shared/Storage/LocalFileStorageService.cs` | Infrastructure | 1 | Adapter I/O, filesystem, renderer hoặc SDK. |
| `Shared/Text/**` | Core | 1 | Giá trị, hằng hoặc quy tắc miền thuần. |
| `Shared/Threads/IThreadsOAuthService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/Threads/ThreadsOAuthDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/Threads/ThreadsOAuthOptions.cs` | Application | 1 | Options POCO. |
| `Shared/Threads/ThreadsOAuthService.cs` | Infrastructure | 1 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/Threads/ThreadsProfileSyncService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/Threads/ThreadsTokenRefreshService.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |
| `Shared/TikTok/ITikTokOAuthService.cs` | Application | 1 | Port và kiểu dữ liệu của port. |
| `Shared/TikTok/TikTokOAuthDtos.cs` | Application | 1 | DTO, kết quả hoặc lỗi của use case. |
| `Shared/TikTok/TikTokOAuthOptions.cs` | Application | 1 | Options POCO. |
| `Shared/TikTok/TikTokOAuthService.cs` | Infrastructure | 1 | Adapter mạng/provider hoặc helper của adapter. |
| `Shared/TikTok/TikTokProfileSyncService.cs` | Infrastructure | 1 | Adapter tích hợp hoặc công việc hạ tầng. |
| `Shared/TikTok/TikTokTokenRefreshService.cs` | Infrastructure | 1 | Hosted worker và vòng lặp tích hợp. |


## 2. Consumer và bề mặt của IAppDbContext

**54 type sản xuất dự kiến chuyển sang `Backend.Data.IAppDbContext`**, gồm 50 ở Application và 4 ở Api. Số này tính cả constructor chuyển tiếp xuống lớp cha, tham số helper và resolve từ scope. `MediaAssetRepository.cs` chứa hai type. Hai façade CRM ở cuối mục này chuyển sang port khác và nằm ngoài 54 type. Đây là danh sách đề xuất cho baseline t2, kiểm lại trên IL sau khi wiring xong.

| Type đầy đủ | Đích | Cách dùng ngoài thuộc tính DbSet |
| --- | --- | --- |
| `Backend.Modules.ApiLog.ApiLogRepository` | Application | Chuyển constructor truyền xuống `GenericRepository<ApiLogModel>`. |
| `Backend.Modules.Campaign.CampaignQueryService` | Application | `Set<T>`. Đọc cảnh báo qua codec thuần. |
| `Backend.Modules.Campaign.CampaignRepository` | Application | `BeginTransactionAsync`, `SaveChangesAsync`, `Set<T>`. |
| `Backend.Modules.Campaign.FullMedia.MediaVisionService` | Application | `SaveChangesAsync`. Gọi vision qua port thuần. |
| `Backend.Modules.Category.CategoryRepository` | Application | `SaveChangesAsync`. CRUD khác qua lớp cha. |
| `Backend.Modules.ChannelGroup.ChannelGroupRepository` | Application | `SaveChangesAsync`, `Set<T>`. |
| `Backend.Modules.ContentCrawl.ContentCrawlPipelineService` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.ContentCrawl.ContentCrawlRepository` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.ContentCrawl.ContentDedupService` | Application | `Set<T>`. |
| `Backend.Modules.ContentCrawl.CrawlAutoPublishService` | Application | `Set<T>`. |
| `Backend.Modules.ContentCrawl.CrawlSourcePortability` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.ContentCrawl.CrawlTelegramService` | Application | `Set<T>`. |
| `Backend.Modules.ContentCrawl.NewsCategorySeeder` | Application | `Set<T>`, `SaveChangesAsync` và resolve context từ scope. |
| `Backend.Modules.Crm.Audit.CrmAuditService` | Application | Chỉ dùng `DbSet` hoặc chuyển context xuống lớp cha. |
| `Backend.Modules.Crm.Customers.CrmCustomerService` | Application | `SaveChangesAsync`, transaction, `ExecuteUpdateAsync`. Inject port Customer Identity. |
| `Backend.Modules.Crm.Opportunities.CrmOpportunityStageService` | Application | `SaveChangesAsync`. |
| `Backend.Modules.Crm.Opportunities.Infrastructure.CrmOpportunityLinks` | Application | Hai method nhận context, truy vấn `CrmOpportunities`. Caller giữ `SaveChangesAsync`. |
| `Backend.Modules.Crm.Reminders.CrmReminderService` | Application | `SaveChangesAsync`. |
| `Backend.Modules.Crm.ScheduledMessages.CrmScheduledMessageService` | Application | `SaveChangesAsync`, `ExecuteUpdateAsync` và resolve context trong scope gia hạn claim. |
| `Backend.Modules.Crm.Tags.CrmTagService` | Application | `SaveChangesAsync`. |
| `Backend.Modules.GenerationJob.AiImageFolderBackfillService` | Application | `ExecuteUpdateAsync` và resolve context trong scope. |
| `Backend.Modules.GenerationJob.AiImageFolderService` | Application | `SaveChangesAsync` và resolve context trong scope. |
| `Backend.Modules.GenerationJob.GenerationJobPipelineService` | Application | `Set<T>`, `SaveChangesAsync`. Tách render, AI và thao tác file. |
| `Backend.Modules.GenerationJob.GenerationJobRepository` | Application | `SaveChangesAsync`. |
| `Backend.Modules.GoogleDrive.GoogleDriveRepository` | Application | `Set<T>`, `SaveChangesAsync`, `ChangeTracker.Clear`. |
| `Backend.Modules.Inbox.InboxSuggestService` | Application | Chỉ dùng `DbSet` hoặc chuyển context xuống lớp cha. |
| `Backend.Modules.MediaAsset.MediaAssetRepository` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.MediaAsset.PostMediaRepository` | Application | `Set<T>`, `SaveChangesAsync` và constructor cùng file. |
| `Backend.Modules.MediaCaption.MediaCaptionJobService` | Application | `SaveChangesAsync`, `ChangeTracker.Clear`. Đổi cả tham số helper tĩnh. |
| `Backend.Modules.MediaEmbedding.MediaEmbeddingRepository` | Application | `SaveChangesAsync`. |
| `Backend.Modules.MediaFolder.MediaFolderRepository` | Application | `Set<T>`, `SaveChangesAsync`, transaction và thứ tự theo `PageOrdering`. |
| `Backend.Modules.MusicTrack.MusicTrackRepository` | Application | `SaveChangesAsync`. |
| `Backend.Modules.NewsSite.NewsFanpageService` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.NewsSite.NewsSiteRepository` | Application | `Set<T>`, `SaveChangesAsync`, `Entry(article).State`, `ExecuteUpdateAsync`. |
| `Backend.Modules.Notification.NotificationService` | Application | `Set<T>`, `SaveChangesAsync`, `ExecuteUpdateAsync`, `ExecuteDeleteAsync`. |
| `Backend.Modules.PageContext.PageContextRepository` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.PageContext.PromptContextDefaults` | Application | `Set<T>`. |
| `Backend.Modules.PageMessage.PageMessageService` | Application | Truy vấn `PageConversations` và `SocialChannels`. Bỏ `new` adapter, giữ hai truy vấn trực tiếp. |
| `Backend.Modules.Post.PostFromMediaService` | Application | `Set<T>`, `BeginTransactionAsync`. |
| `Backend.Modules.Post.PostRecycleService` | Application | `Add`, `SaveChangesAsync`. |
| `Backend.Modules.Post.PostRepository` | Application | `Set<T>`, `SaveChangesAsync`, marker `vi_lower` trong biểu thức SQL. |
| `Backend.Modules.Post.PostWorkflowService` | Application | `SaveChangesAsync`, `Set<T>`. |
| `Backend.Modules.Post.RecycleSourcePicker` | Application | `Set<T>`, `Add`, `EF.Functions.Random()`. |
| `Backend.Modules.PromptTemplate.PromptTemplateRepository` | Application | `SaveChangesAsync`. |
| `Backend.Modules.PublishLog.PublishLogRepository` | Application | `SaveChangesAsync`. |
| `Backend.Modules.PublishLog.PublishPipelineService` | Application | `SaveChangesAsync`, `Set<T>`. |
| `Backend.Modules.ShortLink.ShortLinkService` | Application | `Set<T>`, `SaveChangesAsync`. Giữ đường xử lý xung đột hiện tại. |
| `Backend.Modules.SocialChannel.SocialChannelRepository` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Modules.SocialConnection.SocialConnectionRepository` | Application | `Set<T>`, `SaveChangesAsync`. |
| `Backend.Shared.Repositories.GenericRepository<TEntity>` | Application | `Set<TEntity>`, `SaveChangesAsync`, `Entry(existing).CurrentValues.SetValues`. |
| `Backend.Modules.Dashboard.DashboardController` | Api | Chỉ truy vấn `DbSet`. |
| `Backend.Modules.NewsSite.NewsSiteController` | Api | `Set<T>`. |
| `Backend.Modules.PageMetrics.PageMetricsController` | Api | `Set<T>`. |
| `Backend.Shared.Middleware.ApiLogMiddleware` | Api | `SaveChangesAsync` trong scope metadata-only. |

`CrmAutoAssignService` chỉ đưa context cho `new EfAutoAssignStore`. Inject `IAutoAssignStore` và giữ delegate tên user của `AutoAssignUseCases`. `CrmInboxService` chỉ đưa context cho `new EfCrmInboxQueries`. Inject `ICrmInboxQueries` và port đọc thread SocialComment. Cả hai façade hết dùng context ở production. `CrmModuleRegistration` chỉ nhắc `AppDbContext` trong chú thích hiện tại. `Program` chuyển đăng ký/khởi tạo persistence sang extension Infrastructure ở t5. Nếu giữ lời gọi trực tiếp ở `Program`, AC-3 chỉ cho ngoại lệ ghi tường minh tại composition root này.

### Context cụ thể giữ ở Infrastructure

- Persistence và worker có SQLite/provider, MVC upload hoặc gọi mạng trực tiếp gồm `AppDbContext`, `CampaignGenerationService`, `FullMediaPipelineService`, `ChannelGroupImportService`, `CrmCustomerCareService`, `MediaIntelligenceService`, `PageMetricsSyncService`, `SocialCommentService` và `DatabaseBackupService`. `IdentitySeeder` dùng Identity manager, không nhận context trực tiếp.
- Store và adapter giữ context thật gồm `EfAutoAssignStore`, `EfCustomerIdentityStore`, `EfCrmInboxQueries`, `EfCrmOpportunityQueries`, `EfCrmOpportunityStore`, `EfOpportunitySourceLookup`, `EfCrmQuickReplyStore`, `EfPageConversationReadStore`, `EfPageConversationStore` và `PageMessageIngestor`.
- Các tác vụ host gọi adapter/process ngoài hoặc bootstrap Infrastructure giữ context thật gồm `CrawlTelegramWorker`, `MediaCaptionWorker`, `CommentWebhookHydrationWorker` / `CommentReconcileWorker` trong `CommentWorkers.cs` (tham chiếu trực tiếp nằm ở worker reconcile), `DevDataSeeder`, `PostGenerationWorker`, `StartupHealthCheck`, `ThreadsTokenRefreshService`, `TikTokTokenRefreshService`. Kiểm tra cùng scope khi các worker gọi service Application dùng context qua interface.

### Bề mặt tối thiểu đề xuất

- Giữ `31` thuộc tính `DbSet<T>` đang được gọi trực tiếp trong các consumer đề xuất, với getter. Tập hiện tại gồm `ApiLogs`, `ChannelMetricDaily`, `CrmCustomerActionLogs`, `CrmCustomerIdentities`, `CrmCustomerMergeRecords`, `CrmCustomerNotes`, `CrmCustomerPhoneSuggestions`, `CrmCustomerReminders`, `CrmCustomerTagLinks`, `CrmCustomers`, `CrmOpportunities`, `CrmOpportunityStages`, `CrmScheduledMessages`, `CrmTagLinks`, `CrmTags`, `GenerationJobs`, `MediaAssets`, `MediaCaptionJobItems`, `MediaCaptionJobs`, `MediaFolders`, `MediaVisionProfiles`, `PageContexts`, `PageConversations`, `PageMessages`, `PostMedias`, `Posts`, `PromptTemplates`, `PublishLogs`, `SocialChannels`, `SocialComments`, `SocialPosts`. Giữ `DbSet<TEntity> Set<TEntity>() where TEntity : class` cho những chỗ đã dùng `Set<T>` và repository generic. Các `Set<ApplicationUser>()` hiện có dùng entity Core, nên không cần đưa trọn bộ Identity sets vào interface. Có thể thống nhất chỉ dùng `Set<T>` về sau nếu muốn một bề mặt nhỏ hơn, với chi phí sửa nhiều lời gọi ở t2.
- `Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)`. Hai lời gọi `DbContext.Add` trong `PostRecycleService` và `RecycleSourcePicker` có thể chuyển cơ học thành `Set<T>().Add` trên đúng entity. Không cần thêm CRUD cấp context, `SaveChanges()` hoặc lifecycle/dispose vào interface.
- `Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)` forward tới `Database.BeginTransactionAsync`. Chỉ bốn consumer Application cần gồm `CampaignRepository`, `CrmCustomerService`, `MediaFolderRepository`, `PostFromMediaService`. Giữ cùng transaction, thứ tự `SaveChangesAsync`, commit/rollback và disposal. Các transaction của import CSV và store EF vẫn đi qua context thật.
- `ChangeTracker ChangeTracker { get; }` chỉ được dùng để `Clear()` ở `GoogleDriveRepository` và `MediaCaptionJobService`. Ưu tiên `void ClearChangeTracker()` forward sang đúng `Clear()` vì hai caller có thể sửa cơ học. `EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class` giữ truy cập `CurrentValues.SetValues` của `GenericRepository` và `State` của `NewsSiteRepository`. `Entry().ReloadAsync`, `CurrentTransaction` và các thao tác tracker khác chỉ cần ở Infrastructure.
- `ExecuteUpdateAsync`, `ExecuteDeleteAsync`, `EF.Functions.Random()` và `Collate` thuộc query/extension EF. Giữ SQL server-side, giữ query shape, và kiểm package EF trung lập provider. `ExecuteSqlRawAsync` / `GetDbConnection` cho SQLite `VACUUM INTO` và migrations thuộc Infrastructure. Interface có thể bỏ `DatabaseFacade` và toàn bộ API SQL raw, provider và migrations.
- `ViLower` là marker tĩnh trong biểu thức EF của `PostRepository`, cùng đường normalize từ `SqliteVietnameseCollation.Lower`. Đề xuất dùng marker tĩnh ở Application và helper lowercase Unicode thuần dùng chung hai bên. Infrastructure tiếp tục map đúng SQL `vi_lower`, đăng ký collation `VI` và hàm trên cùng connection. Giữ case dấu tiếng Việt, null → chuỗi rỗng và khả năng dịch toàn bộ query sang SQL. `PostCalendarFiltersTests.cs:473` vẫn gọi marker cũ. Nếu giữ cả marker compatibility, map cả hai tới cùng tên SQL và kiểm `EfModelDriftTests`. Lựa chọn khác cần điều phối viên chốt là cập nhật đúng tham chiếu marker của test, giữ nguyên biểu thức, seed và assertion.
- Đăng ký `AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>())` trên đăng ký context scoped hiện tại. AC-3 yêu cầu test `Same` trong một scope. Có thể kiểm thêm hai scope dùng hai context độc lập. Giữ SQLite connection/interceptor và IAppDbContext alias đi cùng fixture override.

## 3. Cạnh ngược và cách xử lý

Các port dưới đây là đề xuất cho lúc triển khai. Giữ chữ ký nghiệp vụ, kết quả và lỗi hiện tại. Đặt port/DTO trong module sở hữu hành vi để giữ các cạnh module hiện có. Những phần thuần được tách file giữ nguyên namespace của type đã có.

| Cạnh ở B | Xử lý khi tách |
| --- | --- |
| `AppDbContext.cs` chứa `ApplicationUser` và `ApplicationRole` | Tách hai entity vào Core, giữ `Backend.Data` và khóa Identity `Guid`. Core dùng `Microsoft.Extensions.Identity.Stores`. Store EF và `IdentitySeeder` ở Infrastructure. `UsersService` dùng `UserManager<ApplicationUser>` từ Identity cho phép ở Application, không đưa framework web vào đó. |
| `TagConsistency` và `MediaAssetRepository` → `MediaIntelligenceService.ParseKeywords` | Tách parser tag thuần vào Core và giữ wrapper cũ nếu có caller trực tiếp. Giữ cách đọc JSON, giá trị fallback, chuẩn hóa và tập token. |
| `CampaignQueryService` → `CampaignGenerationService.ReadWarnings` | Tách codec warning và `CampaignPageWarning` / `CampaignWarningsPayload` sang Application. Service SQLite gọi lại cùng codec. Giữ JSON, lỗi parse và báo cáo warnings. |
| `MediaVisionService` và `GenerationJobPipelineService` → `MediaIntelligenceService` | Tách port hẹp cho model/structured vision và cho analyze/match. Tách DTO AI/media dùng ở chữ ký khỏi file implementation. Dùng `IMediaVisionDescriber` sẵn có cho caller chỉ cần kết quả vision. Adapter HTTP, lưu/chấm ảnh và exception handling tại `MediaIntelligenceService` ở Infrastructure. |
| `GenerationJobPipelineService` → `SlideshowVideoRenderService` và `File.Delete(audioOverridePath)` | Trừu tượng render và thao tác với file tạm sang adapter Infrastructure. Giữ cleanup trong nhánh `finally` và nguyên hành vi thất bại dọn file. `IImageOverlayService` đã là port cho render ảnh. FFmpeg, SkiaSharp/ImageSharp và filesystem nằm ở Infrastructure. |
| `IFileStorageService.SaveAsync(IFormFile, ...)` đưa ASP.NET vào port | Đổi biên Application sang stream kèm tên, MIME và độ dài, giữ `FileSaveResult` thuần. Api chuyển `IFormFile` ở `MediaAssetController` và `MusicTrackController`. `LocalFileStorageService` giữ validation và copy hiện hành, gồm giới hạn/empty file, extension, MIME, tên trả về và path safety. Giữ khác biệt giữa luồng tải lên với `SaveBytesAsync`. `IWebHostEnvironment` trong storage/backup/build/probe giữ ở Infrastructure hoặc truyền content root từ host. |
| `ContentCrawlPipelineService` → `OpenClawWebCrawler`, `HttpArticleFetcher`, `FeedSourceFetcher` và `CrawledPageItem` | Tách port fetch theo thao tác đang gọi và đưa DTO `CrawledPageItem`, `DiscoveredLink` cần cho port sang Application. HTTP, parsing RSS/HTML và browser nằm ở Infrastructure. Tách `IOpenClawBrowserClient`, `BrowserEvalResult` và lỗi contract khỏi `OpenClawBrowserClient.cs`. Giữ `CancellationToken` và thứ tự fallback. |
| `ContentCrawlPipelineService`, `CrawlAutoPublishService`, `CrawlTelegramService` → `TelegramClient` | Đưa port các thao tác gửi/chỉnh message cần thiết và `TelegramButton` / DTO cần dùng sang Application. `TelegramClient` và worker long-poll ở Infrastructure. Giữ định dạng callback và fallback ảnh → chữ. |
| `ContentDedupService`, `CrawlScreenService`, `NewsComposeService`, `NewsDedupService` → `IAiJudgeService` khai báo cùng adapter HTTP | Tách interface và kiểu dữ liệu contract sang Application. HTTP judge ở Infrastructure. Các port AI text/image, email, Google Drive, OAuth và social publish đã có thể dùng lại. |
| `NewsPublisher` → `NewsSiteBuilder` | Đưa port build và `BuildResult` sang Application. Renderer dùng dữ liệu thuần có thể đứng ở Application. `NewsSiteBuilder`, `NewsOgImageService`, file template, đường dẫn publish và SVG/ảnh thực tế do Infrastructure/host xử lý. |
| `CrmAutoAssignService` → `EfAutoAssignStore`, `CrmCustomerService` → `EfCustomerIdentityStore` | Inject `IAutoAssignStore` và `ICustomerIdentityStore` hoặc use case tương ứng. `CrmCustomerService` vẫn dùng `IAppDbContext` cho query, cập nhật hàng loạt và transaction còn lại. Adapter/store cùng scope để `SaveChangesAsync` thấy đúng tracker. |
| `CrmInboxService` → `EfCrmInboxQueries`, `CrmCustomerCareService`, `SocialCommentService` | Inject `ICrmInboxQueries` thay dựng EF store trong façade. `CrmCustomerCareService` là dependency của adapter query. Dùng port đọc `GetThreadAsync` phía SocialComment để giữ detail mà không đưa HTTP provider vào Application. `ICrmInboxQueries` internal thì dùng constructor internal và factory Infrastructure, hoặc chốt public hóa đồng bộ cả chữ ký nếu cần để host tự dựng. |
| `CrmReminderService` → `CrmOpportunityLinks` | Dời helper provider-neutral vào Application và đổi tham số context, giữ namespace `Backend.Modules.Crm.Opportunities.Infrastructure`. `CrmCustomerCareService` ở Infrastructure vẫn gọi được, và caller tiếp tục sở hữu `SaveChangesAsync` / transaction. |
| `PageMessageService` tự dựng `EfPageConversationReadStore`, `EfPageConversationStore`, `PageMessageIngestor` và nhận `FacebookPageMessagingProvider` | Inject store/use case từ port hiện có và tách port ingest/sync/subscribe. Dùng `IPageMessageEchoRecorder` đã có cho echo, alias cùng ingestor scoped nếu có state. Hai lookup trực tiếp của façade dùng `IAppDbContext`. Adapter Facebook và xử lý webhook/đính kèm trong `PageMessageIngestor` ở Infrastructure. |
| `PostRepository` → `AppDbContext.ViLower` và `SqliteVietnameseCollation.Lower` và `PageOrdering` dùng EF collation | Xử lý marker như §2, giữ collation `VI` và vị trí sort trước paging. `PageOrdering` ở Application với EF Relational trong phương án chuyển tiếp. Registration SQLite vẫn ở `AppDbContext` Infrastructure. Nếu giới hạn Application chỉ được base EF Core, cần port query có thể bảo toàn sort/filter SQL và số cạnh module. |
| Options, DTO và các type chung đang nằm cùng adapter/worker | `JwtSettings`, `SeedSettings`, options files và options POCO trong `CommentWorkers`, `PageMessageWorker`, `PageMetricsWorker`, `MediaCaptionWorker` sang Application. `CrmMockMessagingOptions` đã theo file chính Application, tách worker Infrastructure. Tách `ChannelSyncOutcome`, `MetricsSyncResult`, `CampaignGenerationResult`, `BackupResult` và DTO AI/Telegram/browser/Facebook dùng xuyên tầng. Tách `MediaAiTimeouts` và đặt giới hạn thử caption dùng chung ở Application để công thức deadline không tham chiếu adapter. State entry OAuth internal đi cùng adapter. Request/response OAuth và options giữ ở Application. DTO wire và enum serialization nằm cùng contract để giữ JSON. |
| `BaseController`, `ApiResponse`, `PagedResult`, `GenericRepository`, `IUserContext` | `BaseController`/filter/middleware và HTTP envelope `ApiResponse` ở Api. `PagedResult<T>` và `PagedFilterRequest` ở Application vì xuất hiện trong port và query. `GenericRepository<TEntity>`, `IGenericRepository<TEntity>`, `IUserContext` ở Application. Giữ soft delete, audit và paging ở repository. `HttpUserContext` ở Api. Infrastructure phụ thuộc vào port, không đọc HTTP context. |
| `AddCrmModule`, `AddCrmOpportunities`, `AddCrmQuickReplies`, `AddCrmMockMessagingCore`, `AddCrmMessagingAdapters`, `AddPageMessaging`, `AddFullMediaPipeline`, `AddFullMediaPageFit`, `AddElasticsearchLogging` | Giữ entry point tổng hợp và namespace tại Api. Tách `CrmMessagingAdapterRegistration` khỏi các adapter. Ở Infrastructure, extension đăng ký persistence, store internal và client concrete, để Api gọi theo thứ tự hiện có. Ưu tiên đặt factory `ICrmInboxQueries` → `EfCrmInboxQueries`, `ICrmQuickReplyStore` → `EfCrmQuickReplyStore`, và binding ingestor scoped ngay tại Infrastructure. Giữ `TryAdd`/`Replace`, lifetime và callback cấu hình `IHttpClientBuilder`. `AddFullMediaPipeline` vẫn là entry point gọi `AddFullMediaPageFit` một lần theo test hiện có. |

## 4. Internal và InternalsVisibleTo

Tên friend assembly dùng đúng `Backend.Infrastructure`, `backend`, `Backend.Tests`, `ArchFixture`. Giữ visibility hiện tại khi có thể.

| Assembly khai báo | Friend cần với sơ đồ trên | Căn cứ |
| --- | --- | --- |
| Application | `Backend.Infrastructure` | `ICrmInboxQueries`, `InboxKey`, `InboxFilter`, `CrmInboxQueries` được `EfCrmInboxQueries` dùng. `MediaCaptionJobService.RecalculateAsync` được `MediaCaptionWorker` gọi. |
| Application | `backend` | `AddFullMediaPageFit` ở Api dựng `InvalidPageFitModeScorer` internal ở Application. Có thể tránh friend này nếu đưa factory fallback vào cùng assembly và giữ điểm gọi tổng hợp ở Api. |
| Application | `Backend.Tests` | Test gọi `InvalidPageFitModeScorer`, hook circuit breaker và các helper internal của Application. Cần cả khi test dựng `CrmInboxService` qua constructor internal. |
| Infrastructure | `Backend.Tests` | Test dùng `PageFitScorerSupport`, method internal của các scorer, hook/nested type FullMedia và helper Campaign/CRM. Cần cả khi fixture trực tiếp dựng `EfCrmInboxQueries`. |
| Infrastructure | `backend` nếu chọn giữ binding cụ thể ở Api | `EfCrmQuickReplyStore` đang được `CrmModuleRegistration` gọi trực tiếp. Factory cho store/ingestor nằm trong Infrastructure theo đề xuất thì Api chỉ gọi extension public, nên friend này có thể bỏ. `CrmQuickReplyConfiguration` cùng assembly `AppDbContext`, không cần friend cho mapping. |
| Api | `Backend.Tests` | Giữ friend hiện có trong `backend.csproj`. |
| Core hoặc Application | `ArchFixture` chưa cần | Fixtures âm đang tham chiếu `AppDbContext` public hoặc tự định nghĩa type. Thêm reference đến project thực sự chứa marker/type dùng trong fixture. Có thể giữ ca âm ratchet dùng `IAppDbContext` public. |

`PageMessageIngestor`, `ElasticsearchLogger`, OAuth state entries và `CampaignWarningsPayload` có thể giữ internal trong assembly đang sử dụng chúng nếu composition gọi qua port, hoặc codec/payload dời cùng nhau. §3 ghi rõ các chỗ tách. Giữ friend Core → `Backend.Tests` chỉ khi lần dời Core để lại member internal mà test đang truy cập.

## 5. Test và fixture cần sửa cơ học

| Nhóm | Sửa cơ học ở bước dời tương ứng |
| --- | --- |
| `ModuleBoundaryTests` / `ArchRules` | Marker `typeof(AppDbContext).Assembly` hiện đại diện toàn backend. Guard controller nạp assembly `typeof(DashboardController).Assembly` hoặc marker Api và tiếp tục kiểm danh sách 3 ngoại lệ khi nhận diện cả phụ thuộc `IAppDbContext`. Giữ detector `AppDbContext` và ca âm `BadController` của ArchFixture. Với module-pair, hợp tập `ModulePair` từ đủ assembly sản xuất rồi áp allowlist cũ. |
| `ModuleCycleTests` | Hợp các cạnh từ bốn assembly **trước** khi duyệt đồ thị. Giữ assertion 89 cạnh ở B và tập cycle pin cứng. Nếu cạnh đổi khi thêm port, kiểm tra cạnh cụ thể và vị trí namespace của port trước khi xem xét lại baseline. Giữ các test đồ thị giả lập trong `ModuleCycleGraphTests`. |
| `OnionLayerTests` | Hiện dùng `typeof(OpportunityStageRules).Assembly` làm marker production. Quét cả bốn assembly để duy trì kiểm tra theo namespace và non-empty guard. Các ca âm Cecil/ArchFixture giữ assembly cũ. |
| `ArchOnion03LayerTests` | Hiện marker là `AppDbContext`. Aggregate qua production assemblies, và vẫn kiểm mỗi layer namespace được liệt kê có type. Fixture `HostResolvesPageMessageAndSocialComment` bổ sung scoped alias và wiring port thêm. |
| `OpportunityLayerTests` và `PageMessageLayerTests` | Các rule Opportunity dùng marker `OpportunityStageRules` cho cả Domain và Application. Đổi marker phần Application sang `CrmOpportunityService` hoặc `ICrmOpportunityQueries`. PageMessage đang dùng `MessagingGatewayResolver` đúng layer đích, kiểm coverage sau t4. Giữ rule namespace đặc thù và các case âm, gồm cấm `Backend.Data` trong PageMessage Application đã tách trước đây. |
| `EfModelDriftTests` | `UseSqlite(connection)` hiện kỳ vọng snapshot ở assembly chứa context. Trỏ cấu hình design/runtime cùng Infrastructure, hoặc giữ default khi context và snapshot cùng assembly. Giữ mở connection, shadow-property probe trên `ApplicationUser`, cả hai assertion false/true. Không đổi ID/snapshot. |
| `ArchFixture` và ProjectReference test | `FixtureTypes.cs` và `OnionLayerFixtureTypes.cs` cố ý dùng type public và type framework để tạo vi phạm. Cho fixture reference Infrastructure khi cần AppDbContext, Application khi cần ca giả dùng interface. Test project có thể reference project chứa marker/test targets trực tiếp. Giữ `FrameworkReference Microsoft.AspNetCore.App` ở fixture. |
| Load assembly HTTP | Ở B không thấy `typeof(Program).Assembly` trong C# test. Các `AddApplicationPart(typeof(...Controller).Assembly)` và `CrmEndpointRoleMatrixTests` dùng assembly controller đúng đích Api. Các harness HTTP dùng entry point `Program`, nếu có, tiếp tục nạp `backend`. Reflection private trong `GenerationJobTemplateFolderResolveTests`, `GenerationJobChungChiGalleryTests` giữ tên method được phản chiếu. |
| Source path của FullMedia | `FullMediaPipelineTests` chạm `FitThreshold.cs` (Core), `FullMediaPipelineService.cs` (Infrastructure) và `FullMediaCircuitBreaker.cs` (Application). Test đọc chung hai file phải dùng hai đường dẫn, giữ nguyên assertion nội dung. `FullMediaScoreReuseTests` trỏ Core. `VotingPageFitScorerTests` quét `Scoring` qua các project chứa nó, rồi đọc `VotingPageFitScorer.cs` trong Infrastructure. `LlmLogprobPageFitScorerTests` tiếp tục đọc `Program.cs` và extension FullMedia tại Api nếu giữ vị trí cũ. |
| Đường dẫn migrations trong test | `FullMediaPipelineTests`, `FullMediaPipelineNaNbTests`, `FullMediaScoreVotesTests` và helper tìm thư mục của `MediaIntelligenceCaptionTests` chuyển sang `src/Backend.Infrastructure/Migrations`. Giữ pattern và assertion nội dung gốc. Các đường dẫn `backend/Program.cs`, `backend/appsettings.json` trong test cấu trúc có đích hiện tại. |
| DI tạo host thử nghiệm | Quét mọi `AddDbContext<AppDbContext>`, `AddScoped(_ => new AppDbContext(...))`, thay service bằng `ConfigureTestServices` và `BuildServiceProvider`. Gắn alias đến **instance test đang có**, không đăng ký DbContext thứ hai. Các suite có rủi ro cao là CRM module/authorization/message/rollback, PageMessage sync/send, Caption auth/race/deadline, Campaign FullMedia workers, ContentCrawl và MediaFolder auth. Bổ sung binding port mới nơi fixture chỉ đăng ký một phần module. |
| Fixture dựng thẳng object | `new AppDbContext` vẫn truyền được vào tham số interface. Nếu facade/AI/Telegram/fetch/render thêm dependency, cập nhật đúng fixture wiring, ví dụ `CrmInboxSqlPaginationTests`, `CrmMessagingAdaptersTests`, `MediaVisionServiceTests`, `WebsitePublishToggleTests` và builders của GenerationJob. Đồng bộ fake storage theo biên upload đã chốt. Giữ input, SQLite, interceptor, handler giả, hành vi lỗi, số case và assertion. |

Phần ratchet (AC-3) cần nạp đủ 4 assembly và đếm type theo tên metadata đầy đủ, kể cả arity của generic. Detector kiểm cả khai báo lẫn IL, vì `GetRequiredService<IAppDbContext>()` có thể chỉ nằm trong thân hàm. Nếu IL dời vào async/lambda do compiler sinh, quy về type nguồn sở hữu để tránh đếm state machine thành consumer riêng. Thêm hai ca âm cho mục mới và mục baseline đã hết dùng. Kiểm độc lập tham chiếu tới `Backend.Data.AppDbContext` ngoài Infrastructure sau t5.

## 6. Rủi ro, thứ tự và số file dự kiến

| Project | File nguồn B theo đích chính | Ước lượng sau khi tách |
| --- | ---: | --- |
| Backend.Core | 75 | Khoảng 78–79, cộng hai file Identity và helper thuần được tách. |
| Backend.Application | 186 | Khoảng 203–218, cộng IAppDbContext, port, options và DTO được tách. |
| Backend.Infrastructure | 84 | Khoảng 226–232, đã gồm 141 file migration/snapshot, worker tách riêng và extension đăng ký. |
| Api (`backend`) | 61 | Khoảng 62–65, tùy cách tách đăng ký CRM và adapter upload. |
| **Tổng file được gán ở B, ngoài migrations** | **406** | Các khoảng ước lượng phụ thuộc vào số port/DTO cùng file. |

1. **t2** · Thêm interface và scoped alias ngay trong monolith. Ưu tiên kiểm tracker clear, transaction, EF bulk update, `vi_lower` và ba controller đọc DB. Chuyển façade CRM sang port ở t2 nếu chốt được wiring để baseline chốt ngay tại bước này. Nếu làm ở t4, ghi rõ đây là hai trường hợp bỏ context, không cộng vào baseline cuối. Map AC-3 vào ratchet/DI và so TRX theo AC-2.
2. **t3** · Tách Core và tạo solution. Tách hai entity Identity khỏi `AppDbContext.cs`, parser thuần khỏi adapter AI và bảo toàn tên namespace. Kiểm namespace tests theo project đang chứa source ngay ở commit dời. Model EF tham chiếu `Backend.Data.ApplicationUser` / `ApplicationRole` theo tên CLR cũ.
3. **t4** · Tách Application theo các cụm CRM/PageMessage, crawl/news và media/AI. Cắt phụ thuộc adapter và bù DI/test wiring cùng commit. Giữ overload/entry point được test và điều phối viên chấp nhận phạm vi wiring. Xử lý `IFileStorageService` trước khi đưa các caller Application sang project riêng. Giữ Activity/assignment/echo trên đúng scope và kiểm các graph guard ở commit dời.
4. **t5** · Dời Infrastructure và migration R100. Định cấu hình SQLite, Identity store và `MigrationsAssembly` trong composition hạ tầng, đồng bộ đường chạy thật với `EfModelDriftTests` và CLI. Kiểm `dotnet ef migrations list --project src/Backend.Infrastructure --startup-project backend`. Xác nhận gói EF Design cần thiết ở startup nếu CLI yêu cầu package private tại đó. Rủi ro lớn nhất là mất registration collation/UDF, snapshot bị tìm sai assembly hoặc giữ nhầm web implicit usings trong class library.
5. **t6** · AC-1 kiểm đúng tập ProjectReference, PackageReference và type dependency trên assembly mới, kèm ca âm. AC-2 build solution, full suite, 0 skip, compare TRX và migration R100. AC-3 kiểm exact set của baseline và scoped alias. AC-4 publish Api và đối chiếu file với B, giữ `backend.dll`, `Templates/news/**`, `Resources/**` trừ archive, giữ `UserSecretsId`, loại `appsettings.Production.json` và khởi động bằng SQLite tạm. Cập nhật nạp assembly/path từ t3–t5 để các lần kiểm giữa bước vẫn có coverage.

### Điểm cần điều phối viên chốt trước t2–t4

- Cho phép Application dùng trực tiếp `Microsoft.EntityFrameworkCore.Relational` trung lập provider trong giai đoạn chuyển tiếp. `ExecuteUpdate/Delete` và `PageOrdering` cần xác nhận phạm vi này. Nếu chỉ cho base EF package, phải chuyển các thao tác quan hệ qua port và chốt lại bản đồ consumer.
- Chốt đường tương thích cho marker `AppDbContext.ViLower` trong test, và biên upload stream của `IFileStorageService`. Các lựa chọn này quyết định số fixture cần sửa cơ học và cách giữ hành vi SQL/upload.
- Chốt việc đổi constructor/wiring của các fixture CRM/PageMessage, Vision, Crawl và Generation khi chuyển sang port. Giữ kiểm tra 89 cạnh và cycle ở B, ưu tiên tái dùng port/namespace để tránh đổi graph. Cùng lúc chốt factory internal hay friend assembly cho đăng ký module.
- Claude Code review tài liệu trước t2 theo AC của task t1. Các kiểm tra AC-1 đến AC-4 của requirement thuộc các bước triển khai sau.

## 7. Chốt của điều phối viên và chủ dự án (2026-12-05)

Các mục dưới đây thay cho "Điểm cần điều phối viên chốt" ở §6 và ràng buộc t2–t6.

1. **EF Relational ở Application: được phép** (chủ dự án duyệt; INV-1/AC-1 đã cập nhật). Application tham chiếu `Microsoft.EntityFrameworkCore` và `Microsoft.EntityFrameworkCore.Relational`; cấm `*.Sqlite`, `*.Design`, `Microsoft.Data.Sqlite`. `ExecuteUpdate/ExecuteDelete`, `Collate`, `PageOrdering` giữ nguyên ở Application.
2. **Phương án a cho các service gọi adapter** (chủ dự án chọn): ở t4 tách port bằng cách rút interface/DTO từ chính class adapter hiện có (không viết lại logic) cho crawl/Telegram/AI judge/news build/render/vision/Facebook messaging theo §3. Service lên Application, adapter ở Infrastructure. Không để service nghiệp vụ nào ở Infrastructure chỉ vì gọi adapter, trừ danh sách "Context cụ thể giữ ở Infrastructure" §2 (persistence/worker/provider thật).
3. **`ViLower`**: thêm marker tĩnh mới ở Application (namespace giữ `Backend.Data`), giữ `AppDbContext.ViLower` cũ; Infrastructure map CẢ HAI marker tới cùng SQL `vi_lower`. Không sửa `PostCalendarFiltersTests`. `EfModelDriftTests` phải pass.
4. **Upload**: port lưu file ở Application nhận stream + tên + MIME + độ dài; Api chuyển `IFormFile` (MediaAssetController, MusicTrackController). Validation giữ nguyên trong `LocalFileStorageService` (giới hạn, file rỗng, extension, MIME, tên trả về, path safety, thông điệp lỗi).
5. **Đăng ký DI**: extension public ở Infrastructure đăng ký persistence, store internal, client concrete; Api gọi theo thứ tự hiện có. `InternalsVisibleTo`: Application → `Backend.Infrastructure`, `Backend.Tests` (thêm `backend` chỉ khi không tránh được); Infrastructure → `Backend.Tests`; giữ friend hiện có của `backend`.
6. **Façade CRM** (`CrmAutoAssignService`, `CrmInboxService`) chuyển sang port ngay ở t2 để baseline ratchet chốt từ t2.
7. **Fixture test**: được sửa cơ học theo INV-2 (using, ProjectReference, nạp assembly, InternalsVisibleTo, DI/dựng fixture cho port mới, đường dẫn file đã dời). Không đổi seed, input, assertion, không Skip/xoá case. Alias `IAppDbContext` trỏ tới **instance test đang có**, không đăng ký DbContext thứ hai.
8. **Ratchet đồ thị module**: giữ 89 cạnh / tập chu trình ở B. Port mới đặt trong module sở hữu hành vi để không thêm cạnh; nếu buộc phải đổi cạnh thì dừng và báo điều phối viên.
