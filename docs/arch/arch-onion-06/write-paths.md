# ARCH-ONION-06 · Đường ghi DB tại B

Baseline `4bbe8ef`. `Save` đếm lời gọi `SaveChangesAsync`, kể cả flush khi tracker không đổi; `0–1` chỉ khi điều kiện nhánh nói rõ. Transaction ghi theo `BeginTransactionAsync`; không thấy `ExecutionStrategy` bao các luồng trong bảng. `Sau` để trống cho task triển khai sau. Mỗi vị trí dẫn đến method/flush trong source.

## Post

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Tạo post / `PostController.CreateEntityAsync` → `PostRepository.CreateAsync` (`API/Post/PostController.cs:57–61`; `A/Post/PostRepository.cs:569–608`) | 1 | Không | Thêm Post rồi `GenericRepository.CreateAsync` flush tại `src/Backend.Application/Shared/Repositories/GenericRepository.cs:33–41`.  |  |
| Tạo draft đã chọn / `CreateUserSelectedDraftAsync` (`A/Post/PostRepository.cs:610–631`) | 1 | Không | Thêm Post draft rồi gọi `base.CreateAsync`, flush trong cùng method.  |  |
| Sinh hàng loạt / `BulkCreateAsync`, `BulkCreateChungChiAsync`, `BulkImportAsync`, `CreateFanOutQueuedAsync` (`A/Post/PostRepository.cs:633–968`) | 1/batch | Không | Thêm các Post sau validation/page context; `MultiCreateAsync` flush tại `:692,941`; lọc trùng đầu vào theo channel/idea, không có atomic insert riêng.  |  |
| Tạo post từ media / `PostFromMediaService.CreateAsync` (`A/Post/PostFromMediaService.cs:25–91`) | 3 + số media, mỗi channel | Có, `BeginTransactionAsync:59` | Per channel: Create Post (1) → tạo từng PostMedia (N saves) → SubmitForReview (1) → Approve (1) → commit transaction.  |  |
| Tạo batch tái sử dụng post / `PostRecycleService.CreateRecycleBatchAsync` (`A/Post/PostRecycleService.cs:19–107`) | 1 | Không | Chọn nguồn Published chưa xóa, loại TextOnly/NewsArticle; stage Post mới + PostMedia KeepOld, flush cuối. Chống trùng dựa vào tập nguồn được chọn; không CAS.  |  |
| Sửa/xóa mềm post / `PostRepository.UpdateAsync`, `SoftDeleteAllAsync` (`A/Post/PostRepository.cs:970–1027`) | 1/method (0 nếu thiếu row) | Không | Update fields/audit; soft delete chỉ status eligible và bỏ bài có lịch; `IsDeleted=true` + audit → Save.  |  |
| Submit review / `PostWorkflowService.SubmitForReviewAsync` (`A/Post/PostWorkflowService.cs:22–34`) | 1 | Không | Status Draft/Ready → WaitingReview, audit → Save.  |  |
| Approve/reject / `ApproveAsync`, `RejectAsync` (`A/Post/PostWorkflowService.cs:36–65`) | 1/method | Không | Require status WaitingReview (approve/reject); cập nhật trạng thái/audit → Save.  |  |
| Lên lịch / `ScheduleAsync` (`A/Post/PostWorkflowService.cs:67–92`) | 2–4 | Không | Stage Post Scheduled → hủy publish pending, flush cancellation #1 → GenerationJob create flush #2 nếu chưa có → PublishLog create flush #3 nếu không có Pending/Success → final flush #4. Chỉ nhận Approved/Scheduled; dedupe bằng active job/log queries.  |  |
| Hủy lịch / `CancelScheduleAsync` (`A/Post/PostWorkflowService.cs:95–108`) | 1 | Không | Post Scheduled → Approved, clear schedule; cancel pending log/job cùng context → Save.  |  |
| Đăng ngay / `PublishNowAsync` (`A/Post/PostWorkflowService.cs:110–127`) | 2–4 | Không | Post → Publishing; cancel pending + flush #1 → GenerationJob create flush #2 nếu thiếu → PublishLog create flush #3 nếu thiếu → final flush #4.  |  |

## PublishLog

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Tạo/sửa log / `PublishLogRepository.CreateAsync`, `UpdateAsync` (`A/PublishLog/PublishLogRepository.cs:62–100`) | 1/method | Không | Create qua `base.CreateAsync` flush tại `:81`; update flush tại `:99`; idempotency lookup theo key tại `:119–127`.  |  |
| Bắt đầu đăng / `ExecutePublishAsync` (`A/PublishLog/PublishPipelineService.cs:78–98`) | 1 | Không | Yêu cầu log Pending, chưa có log Success khác cho post (`:575–588`); log → Processing, post → Publishing, job → Processing; Save trước gọi provider.  | Giữ 1 flush trước provider; adapter job chỉ stage trên scoped DbContext dùng chung, không tự Save. |
| Kết thúc đăng thành công / `ExecutePublishAsync` (`A/PublishLog/PublishPipelineService.cs:125–154`) | 1 thêm | Không | Sau HTTP provider: log → Success/ID/URL, post → Published, job → Completed → Save. Có thể xảy ra giữa hai flush ngoài DB.  | Giữ 1 flush sau provider; log, post, job commit cùng lượt. |
| Publish thất bại / `ApplyPublishFailureAsync` (`A/PublishLog/PublishPipelineService.cs:219–249`) | 1 | Không | Log Failed/DeadLetter theo AttemptNumber; Post NeedFix/Failed/Approved/Scheduled theo lỗi; job Failed → Save.  | Giữ 1 flush; adapter job chỉ stage, caller Save cuối. |
| Fail thủ công / `FailAsync` (`A/PublishLog/PublishPipelineService.cs:261–296`) | 1 | Không | Cho phép Pending/Processing; cập nhật log + Post + job theo max attempts → Save.  | Giữ 1 flush; adapter job chỉ stage, caller Save cuối. |
| Retry / `RetryAsync` (`A/PublishLog/PublishPipelineService.cs:298–325`) | 1 | Không | Chỉ Failed/DeadLetter/RateLimited dưới max; xác minh không có Success khác; reset log Pending + Post Publishing + job retry → Save.  | Giữ 1 flush; adapter chọn job Failed/DeadLetter mới nhất theo CreatedAt giảm dần rồi chỉ stage update. |
| Hủy / `CancelAsync` (`A/PublishLog/PublishPipelineService.cs:327–348`) | 1 | Không | Chỉ Pending/Processing; log Cancelled, Post quay về Scheduled/Approved nếu đang Publishing, hủy job → Save.  | Giữ 1 flush; adapter job chỉ stage trên cùng scoped DbContext. |
| Revert post kẹt / `RevertStuckPublishingAsync` (`A/PublishLog/PublishPipelineService.cs:59–76`) | 1 | Không | Chỉ Post Publishing; log active Pending/Processing → Cancelled, Post → Scheduled/Approved, job cancel → Save.  | Giữ 1 flush; adapter job chỉ stage trên cùng scoped DbContext. |
| Reschedule stale schedule / `RescheduleStalePostsAsync` (`A/PublishLog/PublishPipelineService.cs:439–477`) | 1/lô khi có stale post | Không | Chọn Scheduled quá ngưỡng 1h, giữ page và tìm slot tương lai, cập nhật Post/PublishLog rồi Save một lần.  |  |
| Tạo log cho lịch đến hạn / `EnsurePendingPublishLogAsync`, `ProcessScheduledPostAsync`, `ProcessDueScheduledAsync` (`A/PublishLog/PublishPipelineService.cs:358–438,479–541`) | 0–1/log + các flush publish sau | Không | Tìm log active trước khi tạo; tiến trình từng post theo batch, provider success/failure flush như trên. Dedupe ở trạng thái active theo post.  |  |
| Đánh dấu publish job / `IPublishGenerationJobStore` (`A/PublishLog/Application/IPublishGenerationJobStore.cs`; adapter `I/GenerationJob/Infrastructure/PublishGenerationJobAdapter.cs`) | 0, flush bởi method gọi | Không | Giữ lọc active/status, chọn job mới nhất, các trường cập nhật và audit như B; stage GenerationJob trên `AppDbContext` scoped dùng chung; adapter không Save.  | Giữ 0 Save trong port/adapter; các lần flush của caller giữ đúng vị trí và thứ tự ở các hàng phía trên. |

## Campaign

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Tạo campaign / `CampaignRepository.CreateAsync` (`A/Campaign/CampaignRepository.cs:76–128`) | 1 | Có, `BeginTransactionAsync:112` | Insert Campaign, replace channel/group joins → Save và commit.  |  |
| Sửa campaign / `UpdateAsync` (`A/Campaign/CampaignRepository.cs:130–300`) | 1 | Có, `BeginTransactionAsync:280` | Update campaign + replace channels/groups → Save khi row tồn tại.  |  |
| Pause / `PauseAsync` (`A/Campaign/CampaignRepository.cs:303–327`) | 1 | Có, `BeginTransactionAsync:313` | Campaign pause và hủy posts tương lai theo flow → Save.  |  |
| Resume / `ResumeAsync` (`A/Campaign/CampaignRepository.cs:329–342`) | 1 | Không | Campaign active/resume fields → Save.  |  |
| End / `EndAsync` (`A/Campaign/CampaignRepository.cs:344–362`) | 1 | Có, `BeginTransactionAsync:354` | Kết thúc campaign và hủy bài tương lai → Save.  |  |
| Xóa mềm campaign / `SoftDeleteAsync` (`A/Campaign/CampaignRepository.cs:370–410`) | 1 | Có, `BeginTransactionAsync:377` | Hủy bài tương lai + soft-delete campaign/joins → Save.  |  |
| Hủy post tương lai / `CancelFuturePostsAsync` (`A/Campaign/CampaignRepository.cs:420–442`) | 0 riêng; flush ở caller | Không riêng; kế thừa transaction của Pause/End/Delete | Chỉ post chưa xóa, campaign khớp, status thuộc CancellableStatuses và ScheduledPublishAt > now; đổi Post Cancelled, xóa CampaignSlotAt. Method chỉ stage, không tự Save.  |  |
| Sinh post theo lịch / `CampaignGenerationService.GenerateForCampaignAsync` (`I/Campaign/CampaignGenerationService.cs:49–165`) | 1/lần post tạo | Không | Tìm slot/channel còn thiếu → stage Post scheduled; kiểm existing post theo campaign/slot để tránh duplicate; Save từng post tại `:147`.  |  |
| Ghi campaign warnings / `PersistWarningsAsync` (`I/Campaign/CampaignGenerationService.cs:277–296`) | 1 | Không | Upsert warnings trên campaign → Save.  |  |
| Mô tả và cache vision / `MediaVisionService.DescribeAsync`, `UpsertCacheAsync` (`A/Campaign/FullMedia/MediaVisionService.cs:38–57,213–254`) | 1/lần cache | Không | Cache key `(MediaAssetId, FileHash, Pass, !IsDeleted)`; insert nếu thiếu, update JSON/metadata nếu có → Save.  |  |
| Reset stuck evaluation / `ResetStuckAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:65–80`) | 0 Save; 1 ExecuteUpdate | Không | `WHERE !IsDeleted AND Status IN (Scoring, Verifying)` → status Pending/clear claim fields (`:71–79`).  |  |
| Retry failed evaluations / `ResetFailedToPendingAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:155–173`) | 0 Save; 1 ExecuteUpdate | Không | `WHERE !IsDeleted AND CampaignId=... AND Status=Failed` → Pending/reset attempt/error fields.  |  |
| Claim evaluation / `TryClaimAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:950–972`) | 0 Save; 1 ExecuteUpdate/CAS | Không | `WHERE CampaignId, MediaAssetId, !IsDeleted, Status=Pending`; set Scoring/claim. Thành công nếu affected rows = 1.  |  |
| Đánh dấu rejected evaluation / `ProcessImageAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:275–295`) | 0 Save; 1 ExecuteUpdate/CAS | Không | `WHERE Id=eval.Id AND Status=Rejected`; chỉ chuyển state khi row còn rejected.  |  |
| Đảm bảo evaluation / `EnsureEvaluationAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:973–999`) | 0–1 | Không | Tìm theo campaign+media, chưa xóa; insert Pending nếu thiếu → Save.  |  |
| Tạo bài từ ảnh pass / `CreatePostsForAcceptedAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:685–824`) | 1/post | Không | Lọc channel chưa có bài của campaign/media, slots còn rảnh; insert Post + PostMedia → Save từng bài tại `:820`; dedupe check trong DB trước insert.  |  |
| Lưu score / `PersistScoresAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:881–948`) | 1/lô | Không | Insert/update CampaignMediaScore theo campaign/media/page/pass → Save.  |  |
| Finalize evaluation / `FinalizeStatusAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:1018–1105`) | 1–2 | Không | Update status/error/finished; nếu verify pass 2 cần đổi thì flush trước ở `:1065`, sau đó flush cuối `:1104`.  |  |
| Tick worker full-media / `ProcessDueAsync`, `ProcessImageAsync` (`I/Campaign/FullMedia/FullMediaPipelineService.cs:80–300`) | Số Save con | Không | Due evaluation → CAS claim → score/ensure → create Posts and media links → persist scores → finalize status. Worker gọi các luồng trên; không có transaction phủ toàn pipeline.  |  |

## GenerationJob

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Tạo/sửa generation job / `GenerationJobRepository.CreateAsync`, `UpdateAsync` (`A/GenerationJob/GenerationJobRepository.cs:58–94`) | 1/method | Không | Create flush trong generic repository; update flush tại `:92`.  |  |
| Tạo AI folder / `AiImageFolderService.GetOrCreateAiFolderIdAsync` (`A/GenerationJob/AiImageFolderService.cs:17–55`) | 0–1 | Không | Tìm active folder theo channel trước; insert folder nếu chưa có → Save.  |  |
| Backfill folder metadata / `AiImageFolderBackfillService.StartAsync` (`A/GenerationJob/AiImageFolderBackfillService.cs:15–76`) | 0 Save; 1 ExecuteUpdate | Không | Batch cập nhật `AiImageFolderId` cho job/post thiếu mapping theo filter tại `:58–68`; hosted startup service.  |  |
| Generate job/post defaults / `GenerateForPostAsync`, `GenerateFromChungChiAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:81–265`) | 1 ở mỗi nhánh persist | Không | Đọc Post; tạo/cập nhật job/output/media refs; bổ sung candidate images theo query; Save tại `:216,265`.  |  |
| Bổ sung template candidates / `EnsureEnoughTemplateCandidatesAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:285–305`) | 1 | Không | Chọn nguồn ảnh theo Page/folder, stage liên kết cần thiết → Save.  |  |
| Queue text / `QueueTextGenerationAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:335–372`) | 1 | Không | Tạo GenerationJob Pending gắn Post → Save.  |  |
| Queue image/image render/reels render/media match (`QueueImageGenerationAsync`, `QueueImageRenderAsync`, `QueueReelsRenderAsync`, `QueueMediaMatchAsync`; `A/GenerationJob/GenerationJobPipelineService.cs:374–563`) | 1/method | Không | Validate Post/media/job active rồi insert Pending job/request → Save ở `:404,447,495,553`; active job kiểm trước insert.  |  |
| Fail/retry/cancel job (`FailAsync`, `RetryAsync`, `CancelAsync`; `A/GenerationJob/GenerationJobPipelineService.cs:582–656`) | 1/method | Không | Validate trạng thái hiện tại; mutate job và Post khi phù hợp → Save.  |  |
| Process text generation / `ProcessTextGenerationAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:708–742`) | 2 | Không | Mark job processing + Post generation state → Save #1; sau provider, persist text/Post/job result → Save #2.  |  |
| Process image generation / `ProcessImageGenerationAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:1247–1356`) | 2–3 | Không | Mark Processing Save; provider/render có thể lưu asset; gắn PostMedia + output/status Save; lỗi intermediate có flush riêng.  |  |
| Process overlay / `ProcessImageOverlayAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:1368–1450`) | 2 | Không | Mark processing Save; render output/media link + final job/post Save.  |  |
| Process reels render / `ProcessReelsRenderAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:1588–1742`) | 2 | Không | Mark processing Save; render frames/video and PostMedia/job completion Save; không có transaction bao render.  |  |
| Process media match / `ProcessMediaMatchAsync` (`A/GenerationJob/GenerationJobPipelineService.cs:1774–1832`) | 2 | Không | Mark processing Save; persist matched PostMedia and job result Save.  |  |
| Worker run / `PostGenerationWorker` (`I/Shared/Generation/PostGenerationWorker.cs:146`) | Số Save trong pipeline | Không | Hosted worker lấy pending jobs rồi gọi GenerationJob pipeline; flush thực hiện trong pipeline, không tại worker.  |  |

## ContentCrawl (đã bỏ · t5b)

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Bật/tắt pipeline / `SetPipelineEnabledAsync` (`A/ContentCrawl/ContentCrawlRepository.cs:33–42`) | 1 | Không | Upsert singleton state → Save.  | đã bỏ · t5b |
| CRUD crawl source / `CreateSourceAsync`, `UpdateSourceAsync`, `SoftDeleteSourceAsync` (`A/ContentCrawl/ContentCrawlRepository.cs:160–225`) | 1/method | Không | Insert/update/soft-delete source + audit → Save.  | đã bỏ · t5b |
| Gán short codes / `EnsureShortCodesAsync` (`A/ContentCrawl/ContentCrawlRepository.cs:291–312`) | 0–1 | Không | Chỉ gán các article thiếu short code; Save khi `assigned>0`.  | đã bỏ · t5b |
| Import portable sources / `CrawlSourcePortability.ImportAsync` (`A/ContentCrawl/CrawlSourcePortability.cs:48–95`) | 1 | Không | Upsert source theo identity/export key → Save cuối.  | đã bỏ · t5b |
| Crawl một source / `ContentCrawlPipelineService.RunSourceAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:45–145`) | 2+ | Không | Chống run trùng: `Any` run cùng source đang Running (`:57–60`); insert CrawlRun/Running + Save; ingest articles + Save; finalize Completed + Save; lỗi finalize Failed + Save với CancellationToken.None.  | đã bỏ · t5b |
| Ingest article batch / `IngestAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:215–305`) | 1/lô | Không | Chuẩn hóa URL/GUID/fingerprint, bỏ duplicate/filtered theo known sets và DB; insert CrawledArticle → Save.  | đã bỏ · t5b |
| Process pending articles / `ProcessPendingAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:314–411`) | 2–3/article | Không | Claim status Deduping + Save; dedup/screen; duplicate/filtered/result state + Save; lỗi recovery Save. Không CAS atomic claim.  | đã bỏ · t5b |
| Recover lost duplicates / `RecoverLostDuplicatesAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:522–568`) | 0–1 | Không | Tìm filtered có duplicate winner và dangling Duplicate; reset/correct rows → Save nếu total > 0.  | đã bỏ · t5b |
| Approve and publish to website / `ApproveAsync`, `PublishToWebsiteAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:692–842`) | 2–3 | Không | Article Approved + Save; create/compose NewsSite article and mark state + Save; apply pending schedules may Save riêng. Dedupe NewsSite by crawled article ID in NewsSite store.  | đã bỏ · t5b |
| Apply pending schedule / `ApplyPendingScheduleAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:844–874`) | 1 | Không | Update pending Post schedule rows to selected open slots → Save.  | đã bỏ · t5b |
| Reject / mark not duplicate / rededup (`A/ContentCrawl/ContentCrawlPipelineService.cs:877–927`) | 1/method | Không | Set article status/reason/duplicate relation → Save.  | đã bỏ · t5b |
| Compose queued website article / `ComposeQueuedAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:938–1005`) | 1+ by invoked NewsSite services | Không | Load NewsArticle/CrawledArticle; transition failure on catch; NewsSite compose may perform separate saves; no cross-module transaction.  | đã bỏ · t5b |
| Upsert article fingerprint / `UpsertArticleFingerprintAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:1033–1055`) | 0–1 at caller | Không | Upsert by fingerprint identity; stage only, caller flushes.  | đã bỏ · t5b |
| Sync fingerprints from published Posts / `SyncPublishedPostFingerprintsAsync` (`A/ContentCrawl/ContentCrawlPipelineService.cs:1079–1124`) | 0–1 | Không | Query published Posts since cutoff; skip fingerprints already present by external/identity keys; insert fingerprints → Save if candidates.  | đã bỏ · t5b |
| Seed default categories / `NewsCategorySeeder.SeedAsync` (`A/ContentCrawl/NewsCategorySeeder.cs:16–50`) | 0–1/category | Không | Ensure matching category exists before insert; Save each inserted category.  | đã bỏ · t5b |
| Auto publish / `CrawlAutoPublishService.TickAsync` (`A/ContentCrawl/CrawlAutoPublishService.cs:43–110`) | Saves in callees | Không | Select eligible pending article, transition via ContentCrawl/NewsSite/Publish services; no standalone flush.  | đã bỏ · t5b |
| Telegram approve/reject / `CrawlTelegramService.ApproveAsync`, `RejectAsync` (`A/ContentCrawl/CrawlTelegramService.cs:385–458,518–535`) | Save(s) in callees | Không | Resolve article ID/short code then call pipeline; NewsSite fanpage flow calls Post/Publish pipeline; writes occur in callees.  | đã bỏ · t5b |
## NewsSite

| Use case / method (file:line) | B · Save | Transaction | B · thứ tự ghi, CAS/dedupe và điều kiện | Sau |
| --- | ---: | --- | --- | --- |
| Increment view count / `IncrementViewCountAsync` (`A/NewsSite/NewsSiteRepository.cs:54–65`) | 0 Save; 1 ExecuteUpdate | Không | `WHERE Slug == slug` (query also uses published/nondeleted filter at `:60–63`); atomic `ViewCount = ViewCount + 1`.  | đã bỏ · t5 |
| Save article / `SaveAsync` (`A/NewsSite/NewsSiteRepository.cs:148–154`) | 1 | Không | Insert/update NewsArticle → Save.  | đã bỏ · t5 |
| Subscribe / `SubscribeAsync` (`A/NewsSite/NewsSiteRepository.cs:182–207`) | 1 | Không | Find normalized email; existing subscriber reactivate + Save tại `:193`, hoặc insert mới + Save tại `:206` (hai nhánh loại trừ nhau); không thấy xử lý đua unique constraint trong method.  | đã bỏ · t5 |
| Unsubscribe / `UnsubscribeAsync` (`A/NewsSite/NewsSiteRepository.cs:211–222`) | 0–1 | Không | Find by unsubscribe token; mark inactive → Save if found.  | đã bỏ · t5 |
| Activate/deactivate subscriber / `SetSubscriberActiveAsync` (`A/NewsSite/NewsSiteRepository.cs:249–260`) | 0–1 | Không | Find subscriber by ID; update active/audit → Save if found.  | đã bỏ · t5 |
| Mark/reset newsletter sent / `MarkNewsletterSentAsync`, `ResetNewsletterSentAsync` (`A/NewsSite/NewsSiteRepository.cs:271–289`) | 1/method (reset 0–1) | Không | Update sent timestamp/status or clear it; Save; reset only if row matches eligibility filter.  | đã bỏ · t5 |
| Publish to fanpage / `NewsFanpageService.PublishAsync` (`A/NewsSite/NewsFanpageService.cs:34–150`) | 1/batch Post + 0–1 marker | Không | Bỏ page đã có Post cùng `NewsArticleId` (`:70–87`), áp quota/ngày (`:92–121`), tạo fan-out Post queued qua `CreateFanOutQueuedAsync`; nếu `autoPublish` và có post thì set marker CrawledArticle → Save tại `:149`.  | đã bỏ · t5 |
| Compose endpoint / `NewsSiteController.Compose` (`API/NewsSite/NewsSiteController.cs:95–114`) | 1+ ở `NewsPublisher`/compose services | Không | Đọc crawl article, tìm/ghi NewsArticle theo `CrawledArticleId`; lỗi compose cập nhật status/error. Không có transaction xuyên module.  | đã bỏ · t5 |
| Gỡ khỏi website / `NewsSiteController.Unpublish` (`API/NewsSite/NewsSiteController.cs:158–169`) | 1 | Không | Set Hidden + ErrorMessage → `NewsSiteRepository.SaveAsync`, sau đó build static site.  | đã bỏ · t5 |
| Bù ảnh bài cũ / `NewsSiteController.BackfillImages` (`API/NewsSite/NewsSiteController.cs:182–209`) | 1/bài đủ thumbnail và SourceName | Không | Chọn Published thiếu ảnh, map crawl thumbnails, chỉ cập nhật khi có ảnh và tên nguồn → Save từng article; build site nếu đã cập nhật.  | đã bỏ · t5 |
| Gửi lại newsletter / `NewsSiteController.ResendNewsletter` (`API/NewsSite/NewsSiteController.cs:219–227`) | 1 hoặc 0 | Không | Reset `NewsletterSentAt` theo article ID → Save nếu tìm thấy; worker gửi lại sau.  | đã bỏ · t5 |
| Bật/tắt subscriber / `NewsSiteController.SetSubscriberActive` (`API/NewsSite/NewsSiteController.cs:248–258`) | 1 hoặc 0 | Không | Gọi `SetSubscriberActiveAsync`; row ID không có thì 0, nếu có update active/unsubscribe timestamp và Save. `NewsSiteController` cũng đọc crawl entity trực tiếp ở `:48,101,189`, không phát sinh thêm write path.  | đã bỏ · t5 |
| Newsletter worker / `SendPendingAsync` (`I/NewsSite/NewsletterSendWorker.cs:50`) | Per article via `MarkNewsletterSentAsync` + possible reset | Không | Select pending newsletter articles, send messages, mark sent after send; failures retain/reset for retry.  | đã bỏ · t5 |

## Đối chiếu ExecuteUpdate/ExecuteDelete

Trong phạm vi sáu module, đã tìm thấy ExecuteUpdate ở `NewsSiteRepository.IncrementViewCountAsync` (slug/published filter, `src/Backend.Application/Modules/NewsSite/NewsSiteRepository.cs:60–65`), `AiImageFolderBackfillService.StartAsync` (`src/Backend.Application/Modules/GenerationJob/AiImageFolderBackfillService.cs:58–68`), và FullMedia `ResetStuckAsync`, `ResetFailedToPendingAsync`, rejected CAS, `TryClaimAsync` (`src/Backend.Infrastructure/Modules/Campaign/FullMedia/FullMediaPipelineService.cs:71–79,162–168,285–295,956–965`). Không thấy ExecuteDelete trong các module này. Mọi flush/transaction nêu trên được giữ làm contract cho cột **Sau** ở task migration.
