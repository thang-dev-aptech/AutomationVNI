# Component và chuyển động

Hai web dùng cùng một nhịp: `CrmApp/src/styles/motion.css` và `ClientApp/src/styles/motion.css`.
Thêm component mới thì chọn một kiểu dưới đây và thêm class vào đúng nhóm trong file đó, không viết `@keyframes` riêng.

| Kiểu | Chuyển động | Thời lượng |
|---|---|---|
| Trang | Hiện dần, nhô lên 8px | 300ms |
| Danh sách | Từng mục nhô lên, cách nhau 30ms, trễ nhiều nhất 240ms | 320ms |
| Khối | Hiện dần, nhô lên | 240ms |
| Gập/mở, thông báo | Trượt xuống 6px | 220ms |
| Menu | Phóng từ 95%, mở từ phía nút bấm | 200ms |
| Hộp thoại | Nền mờ dần, khung phóng từ 96% | 260ms |
| Ngăn kéo | Trượt từ cạnh màn hình | 320–360ms |
| Số đếm, thẻ nhỏ | Bật lên | 360ms |
| Nhấn | Lún còn 97% | 80–160ms |
| Biểu đồ | Vẽ dần | 600–700ms |

Đóng hộp thoại, menu là tắt ngay, chưa có chuyển động lúc đóng. Máy bật "giảm chuyển động" thì các hiệu ứng trên tắt.

Trong CRM, khối viết style trực tiếp thì gắn `crm-anim-rise`, `crm-anim-list` hoặc `crm-anim-alert`.

## CRM (`CrmApp`)

| Component | Kiểu |
|---|---|
| CrmLayout | Sóng nền, thanh bên co giãn, icon nhích khi rê chuột; ngăn kéo trên điện thoại |
| LoginPage | Hộp thoại; báo lỗi trượt xuống |
| InboxPage, InboxFeature | Trang (chỉ mờ dần, không trượt) |
| CustomersPage, CustomersFeature, TasksPage, OpportunitiesFeature, SettingsPage | Trang |
| InboxPlatformRail, InboxSourceTabs, PlatformLogo | Danh sách; số chưa đọc bật lên; logo phóng nhẹ khi rê chuột |
| InboxChannelBubbles | Danh sách; số chưa đọc bật lên; thẻ xem trước mở/đóng mượt |
| InboxFilterBar | Khung lọc nhô lên; thẻ đang lọc bật lên |
| InboxList | Danh sách |
| InboxDetail | Tin khách vào từ trái, tin trang vào từ phải |
| Tin gốc trong InboxDetail | Cuộn đến tin và làm nổi nhẹ 1,2 giây; giảm chuyển động dùng cuộn tức thì |
| Thông báo trả lời Zalo | Thông báo trượt xuống |
| Khung chọn tin gốc Zalo | Thông báo trượt xuống; tắt khi giảm chuyển động |
| QuickReplyInput | Menu, mở từ dưới lên |
| ScheduleMessagePopover | Hộp thoại |
| ScheduledMessageList | Danh sách |
| CustomerPanel | Khối; từng mục gập/mở; ảnh phóng to là hộp thoại |
| CustomerList | Danh sách; hộp thoại tạo khách |
| CustomerProfile | Trang; đổi tab là khối; dòng thời gian, ghi chú, danh tính là danh sách; hộp thoại sửa |
| CsvImportModal, MergeModal | Hộp thoại; gợi ý gộp là danh sách |
| OpportunityTable, OpportunityStatsBar | Danh sách |
| OpportunityPipeline, PipelineColumn, OpportunityCard | Danh sách; thẻ nổi khi rê chuột; toast |
| OpportunityDrawer | Ngăn kéo |
| OpportunityFormModal, LostReasonDialog | Hộp thoại; kết quả chọn khách là menu |
| OpportunityFilters | Khối |
| ColumnSettings | Menu |
| SettingsModal, SettingsFeature | Hộp thoại; đổi tab là khối |
| TagsSettings, AutoAssignSettings, QuickReplySettings, UserAccountsSettings | Danh sách; khung nhập là khối; thông báo trượt xuống |
| ActionMenu, SearchableSelect | Menu |
| ConfirmDialog | Hộp thoại |
| Button | Nhấn |
| Badge, SourceBadge, Card | Đổi màu mượt |
| Icon | Theo nút hoặc mục chứa nó |
| RoleGuard, SettingsModalProvider | Không có giao diện |

## Auto (`ClientApp`)

| Component | Kiểu |
|---|---|
| MainLayout, Topbar | Nhóm menu gập/mở; icon nhích khi rê chuột; ngăn kéo trên điện thoại |
| AuthLayout, LoginPage | Hộp thoại |
| DashboardPage, PlatformsPage, PostListPage, PostCalendarPage, PostCreatePage, PostDetailPage, CampaignListPage, CampaignDetailPage, CampaignPagePostsPage, MediaPage, MediaCaptionJobPage, MediaCaptionJobListPage, MusicLibraryPage, JobsPage, PromptTemplateListPage, CategoryListPage, PageContextListPage, BulkCreatePage, BulkChungChiPage, BatchProgressPage | Trang; thẻ và dòng bảng bên trong so le |
| ForbiddenPage, NotFoundPage, ComingSoonPage | Trang |
| DataDeletionPage, PrivacyPolicyPage, TermsPage | Hộp thoại |
| CrmRedirectPage | Mờ dần |
| PageHeader | Theo trang |
| Modal, CampaignFormModal, CategoryFormModal, AiBackgroundPromptModal, AiMediaPickerModal, MediaFolderFormModal, MediaFolderPickerModal, MoveMediaFolderModal, PageContextFormModal, PromptTemplateFormModal, PromptTemplateImportModal, ChannelGroupImportModal, SocialChannelFormModal | Hộp thoại; trên điện thoại trượt lên từ đáy |
| ContextMenu, ChannelMultiSelect, BulkActionMenu, NotificationBell | Menu; số thông báo và thẻ kênh bật lên |
| MediaFolderSearchBox | Kết quả là menu |
| ToastContainer | Trượt xuống |
| EmptyState, ErrorState, LoadingState | Khối |
| Charts | Đường vẽ từ trái sang, vòng tròn chạy dần, chấm bật lên, chú thích mờ dần |
| CustomerOverview, StatCard, RecentPostsPanel, DashboardSection, ChannelHealthPanel, JobHealthPanel | Danh sách; thanh xếp hạng kéo dài dần |
| GenerationJobTable, PublishLogTable, SocialChannelTable | Danh sách; đổi tab là khối |
| JobActionButtons, JobErrorPanel, PostGenerationActions, PostWorkflowActions | Nhấn; thông báo trượt xuống |
| JobStatusBadge, JobTypeBadge, PublishStatusBadge, PostStatusBadge, StatusBadge | Đổi màu mượt |
| CampaignRunSwitch, GoogleDrivePipelineSwitch | Nút gạt trượt |
| MediaBrowserGrid, MediaGrid, MediaAssetCard, MediaFolderCard | Danh sách; thẻ nổi khi rê chuột; dấu chọn bật lên |
| MediaFolderPickerTree | Gập/mở |
| MediaUploadForm, PostMediaPanel, MusicTrackCard | Thẻ; ảnh là danh sách |
| GenerationFlowPicker, PostFormatPicker, PostFilterBar, PostCreateForm, PostFromMediaForm, PostGenerationStatus, ReelsFramePicker | Thẻ hoặc khối |
| PostCalendar, WeekView, ChannelTimelineView, ScheduleListView | Khối khi đổi chế độ xem; bài trong lịch mở như menu |
| CalendarFilterSidebar | Gập/mở; ngăn kéo trên điện thoại |
| ChannelGroupTab, ConnectionCard, PlatformCard | Danh sách hoặc thẻ; phần chi tiết gập/mở |
| ZaloOaConnectionPanel | Danh sách OA hiện so le |
| AppProviders, AuthBootstrap, GuestRoute, ProtectedRoute | Không có giao diện |
| InboxDetail | Cuộn mượt tới phản hồi đã gửi; giảm chuyển động thì cuộn tức thời |
