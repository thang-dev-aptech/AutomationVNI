using Backend.Modules.SocialChannel.Application;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;
using Backend.Shared.Text;

namespace Backend.Modules.MediaFolder.Application;

public class MediaFolderRepository(
    IMediaFolderStore store,
    IMediaFolderQueries queries,
    IMediaFolderAssetAccess assets,
    ISocialChannelDirectory channels,
    IUserContext userContext,
    IDedicatedMediaFolderLookup dedicatedFolders)
    : StoredEntityRepository<MediaFolderModel, IMediaFolderStore>(store, userContext)
{
    /// <summary>
    /// API duyệt folder một cấp theo Page (SocialChannelId) và ParentFolderId.
    /// - ParentFolderId = null: lấy danh sách thư mục gốc của Page.
    /// - ParentFolderId != null: lấy danh sách thư mục con trực tiếp (một cấp) của thư mục cha.
    /// Trả về ChildFolderCount và DirectAssetCount; tuyệt đối không tải descendants.
    /// </summary>
    public async Task<PagedResult<MediaFolderResponse>> GetChildrenAsync(
        GetMediaFolderChildrenRequest request, CancellationToken ct = default)
    {
        // GDRIVE-04/05: cây thư mục chuyên dụng Google Drive (page-less) — browse thật theo
        // ParentFolderId ở BẤT KỲ độ sâu nào trong cây (không chỉ đúng root như thiết kế
        // GDRIVE-04 cũ khi cây còn phẳng), bỏ qua yêu cầu SocialChannelId/EnsureSocialChannelAccessAsync
        // vì mọi folder trong cây này đều SocialChannelId=null, không thuộc Page nào.
        var isPageLessTree = await IsWithinDedicatedTreeAsync(request.ParentFolderId, ct);

        string? pageName = null;
        Guid? socialChannelId = null;

        if (!isPageLessTree)
        {
            if (request.SocialChannelId == Guid.Empty)
                throw new ArgumentException("SocialChannelId không được để trống.");

            await EnsureSocialChannelAccessAsync(request.SocialChannelId, ct);
            socialChannelId = request.SocialChannelId;

            if (request.ParentFolderId.HasValue)
            {
                var parent = await queries.FindInPageAsync(request.ParentFolderId.Value, request.SocialChannelId, ct);
                if (parent is null)
                    throw new KeyNotFoundException("Thư mục cha không tồn tại.");
            }

            pageName = await channels.FindNameAsync(request.SocialChannelId, ct);
        }

        // Khi duyệt cây Drive, chỉ lấy folder page-less để dữ liệu cũ gắn sai Page không bị lộ.
        var page = await queries.ListChildrenAsync(request, socialChannelId, ct);
        var (items, total, safeIndex, safeSize) = (page.Items, page.Total, page.Index, page.Size);

        if (items.Count == 0)
        {
            return new PagedResult<MediaFolderResponse>
            {
                Items = [],
                Total = total,
                Index = safeIndex,
                Size = safeSize
            };
        }

        var folderIds = items.Select(x => x.Id).ToList();

        var (directAssetCounts, childFolderCounts) =
            await LoadDirectCountsAsync(folderIds, socialChannelId, ct);

        var responseItems = items.Select(f =>
        {
            var childCount = childFolderCounts.GetValueOrDefault(f.Id, 0);
            var assetCount = directAssetCounts.GetValueOrDefault(f.Id, 0);
            return new MediaFolderResponse
            {
                Id = f.Id,
                Name = f.Name,
                Description = f.Description,
                ParentFolderId = f.ParentFolderId,
                SocialChannelId = f.SocialChannelId,
                PageName = pageName,
                SortOrder = f.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = assetCount,
                AssetCount = assetCount,
                HasChildren = childCount > 0,
                CreatedAt = f.CreatedAt,
                UpdatedAt = f.UpdatedAt
            };
        }).ToList();

        return new PagedResult<MediaFolderResponse>
        {
            Items = responseItems,
            Total = total,
            Index = safeIndex,
            Size = safeSize
        };
    }

    /// <summary>
    /// Breadcrumb từ gốc Page đến folder đích (MEDIA-02). Folder sai Page hoặc không tồn tại → KeyNotFound.
    /// </summary>
    public async Task<MediaFolderBreadcrumbResponse> GetBreadcrumbAsync(
        GetMediaFolderBreadcrumbRequest request, CancellationToken ct = default)
    {
        if (request.FolderId == Guid.Empty)
            throw new ArgumentException("FolderId không được để trống.");

        // GDRIVE-04/05: breadcrumb của cây page-less Google Drive — đi ngược ParentFolderId tới
        // dedicated root ở BẤT KỲ độ sâu nào (không chỉ đúng root), bỏ qua SocialChannelId.
        if (await IsWithinDedicatedTreeAsync(request.FolderId, ct))
        {
            var pageLessChain = new List<MediaFolderModel>();
            var pageLessCursor = await GetByIdAsync(request.FolderId, ct);
            var pageLessVisited = new HashSet<Guid>();
            while (pageLessCursor is not null && pageLessVisited.Add(pageLessCursor.Id))
            {
                pageLessChain.Add(pageLessCursor);
                if (!pageLessCursor.ParentFolderId.HasValue) break;
                pageLessCursor = await GetByIdAsync(pageLessCursor.ParentFolderId.Value, ct);
            }
            pageLessChain.Reverse();

            return new MediaFolderBreadcrumbResponse
            {
                Ancestors = pageLessChain
                    .Select(f => new MediaFolderBreadcrumbItem { Id = f.Id, Name = f.Name })
                    .ToList()
            };
        }

        if (request.SocialChannelId == Guid.Empty)
            throw new ArgumentException("SocialChannelId không được để trống.");

        await EnsureSocialChannelAccessAsync(request.SocialChannelId, ct);

        var pageFolders = await queries.ListForPageAsync(request.SocialChannelId, ct);

        var byId = pageFolders.ToDictionary(x => x.Id);
        if (!byId.TryGetValue(request.FolderId, out var target))
            throw new KeyNotFoundException("Không tìm thấy thư mục.");

        var chain = new List<MediaFolderModel>();
        var cursor = target;
        var visited = new HashSet<Guid>();

        while (true)
        {
            if (!visited.Add(cursor.Id))
                throw new KeyNotFoundException("Không tìm thấy thư mục.");

            if (cursor.SocialChannelId != request.SocialChannelId)
                throw new KeyNotFoundException("Không tìm thấy thư mục.");

            chain.Add(cursor);

            if (!cursor.ParentFolderId.HasValue)
                break;

            if (!byId.TryGetValue(cursor.ParentFolderId.Value, out var parent))
                throw new KeyNotFoundException("Không tìm thấy thư mục.");

            cursor = parent;
        }

        chain.Reverse();

        return new MediaFolderBreadcrumbResponse
        {
            Ancestors = chain.Select(f => new MediaFolderBreadcrumbItem
            {
                Id = f.Id,
                Name = f.Name
            }).ToList()
        };
    }

    /// <summary>
    /// Tìm folder trong một Page; hỗ trợ tên có/không dấu; trả full path và counts (MEDIA-02).
    /// Quyết định phạm vi (bug de712fc2/task t16-t18): CỐ Ý không mở rộng sang cây page-less
    /// Google Drive — tính năng gốc chỉ yêu cầu BROWSE được cây đó (GetChildrenAsync/GetBreadcrumbAsync),
    /// không có yêu cầu tìm kiếm xuyên cây Drive; SocialChannelId vẫn bắt buộc như trước.
    /// </summary>
    public async Task<PagedResult<MediaFolderSearchResultItem>> SearchFoldersAsync(
        SearchMediaFoldersRequest request, CancellationToken ct = default)
    {
        if (request.SocialChannelId == Guid.Empty)
            throw new ArgumentException("SocialChannelId không được để trống.");

        await EnsureSocialChannelAccessAsync(request.SocialChannelId, ct);

        var keyword = request.Keyword?.Trim();
        var (emptyIndex, emptySize) = NormalizeSearchPage(request.Index, request.Size);
        if (string.IsNullOrWhiteSpace(keyword))
            return EmptySearchPage(emptyIndex, emptySize);

        var pageFolders = await queries.ListForPageAsync(request.SocialChannelId, ct);

        var byId = pageFolders.ToDictionary(x => x.Id);
        return await ProjectSearchMatchesAsync(
            pageFolders,
            keyword,
            _ => byId,
            pageNames: null,
            request.SortBy,
            request.SortDirection,
            request.Index,
            request.Size,
            countSocialChannelId: request.SocialChannelId,
            ct);
    }

    /// <summary>
    /// Tìm folder trên mọi Page writable. Gom folder theo SocialChannelId trước khi dựng map id
    /// để HasIntactPageAncestorChain/BuildFullPath không đi xuyên Page.
    /// </summary>
    public async Task<PagedResult<MediaFolderSearchResultItem>> SearchFoldersGlobalAsync(
        SearchMediaFoldersGlobalRequest request, CancellationToken ct = default)
    {
        var keyword = request.Keyword?.Trim();
        var (emptyIndex, emptySize) = NormalizeSearchPage(request.Index, request.Size);
        if (string.IsNullOrWhiteSpace(keyword))
            return EmptySearchPage(emptyIndex, emptySize);

        var writablePages = await channels.ListWritableAsync(ct);
        var writableIds = writablePages.Select(p => p.Id).ToList();
        var pageNames = writablePages.ToDictionary(p => p.Id, p => p.PageName ?? string.Empty);

        if (writableIds.Count == 0)
            return EmptySearchPage(emptyIndex, emptySize);

        var folders = await queries.ListForPagesAsync(writableIds, ct);

        var byIdByPage = folders
            .GroupBy(f => f.SocialChannelId!.Value)
            .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Id));

        return await ProjectSearchMatchesAsync(
            folders,
            keyword,
            f => f.SocialChannelId.HasValue
                && byIdByPage.TryGetValue(f.SocialChannelId.Value, out var map)
                    ? map
                    : new Dictionary<Guid, MediaFolderModel>(),
            pageNames,
            request.SortBy,
            request.SortDirection,
            request.Index,
            request.Size,
            countSocialChannelId: null,
            ct);
    }

    /// <summary>
    /// Một hàng / Page writable đã có thư mục gốc — lưới cấp cao nhất. Default size 60.
    /// </summary>
    public async Task<PagedResult<MediaFolderResponse>> GetPageRootsAsync(
        GetMediaFolderPageRootsRequest request, CancellationToken ct = default)
    {
        var safeIndex = request.Index < 1 ? 1 : request.Index;
        var safeSize = request.Size < 1 ? 60 : (request.Size > 100 ? 100 : request.Size);

        var dedicated = await TryGetDedicatedFolderAsync(ct);
        var dedicatedOffset = dedicated is not null && safeIndex == 1 ? 1 : 0;

        var pages = await queries.ListPagesWithRootsAsync(safeIndex, safeSize, ct);
        var total = pages.Total + (dedicated is not null ? 1 : 0);
        var pageSlice = pages.Items;

        var items = new List<MediaFolderResponse>();

        if (dedicatedOffset == 1 && dedicated is not null)
        {
            var (dedAssetCounts, dedChildCounts) =
                await LoadDirectCountsAsync([dedicated.Id], socialChannelId: null, ct);
            var childCount = dedChildCounts.GetValueOrDefault(dedicated.Id, 0);
            var assetCount = dedAssetCounts.GetValueOrDefault(dedicated.Id, 0);
            items.Add(new MediaFolderResponse
            {
                Id = dedicated.Id,
                Name = dedicated.Name,
                Description = dedicated.Description,
                ParentFolderId = dedicated.ParentFolderId,
                SocialChannelId = dedicated.SocialChannelId,
                SortOrder = dedicated.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = assetCount,
                AssetCount = assetCount,
                HasChildren = childCount > 0,
                PageName = null,
                CreatedAt = dedicated.CreatedAt,
                UpdatedAt = dedicated.UpdatedAt
            });
        }

        if (pageSlice.Count == 0)
        {
            return new PagedResult<MediaFolderResponse>
            {
                Items = items,
                Total = total,
                Index = safeIndex,
                Size = safeSize
            };
        }

        var pageIds = pageSlice.Select(p => p.Id).ToList();
        var roots = await queries.ListRootsForPagesAsync(pageIds, ct);

        var rootByPage = roots
            .GroupBy(f => f.SocialChannelId!.Value)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name).ThenBy(f => f.Id).First());

        var orderedRoots = pageSlice
            .Where(p => rootByPage.ContainsKey(p.Id))
            .Select(p => (Folder: rootByPage[p.Id], p.PageName))
            .ToList();

        var folderIds = orderedRoots.Select(x => x.Folder.Id).ToList();
        var (directAssetCounts, childFolderCounts) =
            await LoadDirectCountsAsync(folderIds, socialChannelId: null, ct);

        items.AddRange(orderedRoots.Select(x =>
        {
            var f = x.Folder;
            var childCount = childFolderCounts.GetValueOrDefault(f.Id, 0);
            var assetCount = directAssetCounts.GetValueOrDefault(f.Id, 0);
            return new MediaFolderResponse
            {
                Id = f.Id,
                Name = f.Name,
                Description = f.Description,
                ParentFolderId = f.ParentFolderId,
                SocialChannelId = f.SocialChannelId,
                SortOrder = f.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = assetCount,
                AssetCount = assetCount,
                HasChildren = childCount > 0,
                PageName = x.PageName,
                CreatedAt = f.CreatedAt,
                UpdatedAt = f.UpdatedAt
            };
        }));

        return new PagedResult<MediaFolderResponse>
        {
            Items = items,
            Total = total,
            Index = safeIndex,
            Size = safeSize
        };
    }

    public async Task<PagedResult<MediaFolderResponse>> FilterAsync(
        MediaFolderFilterRequest request, CancellationToken ct = default)
    {
        var page = await queries.FilterAsync(request, ct);
        var (items, total, safeIndex, safeSize) = (page.Items, page.Total, page.Index, page.Size);

        if (items.Count == 0)
        {
            return new PagedResult<MediaFolderResponse>
            {
                Items = [],
                Total = total,
                Index = safeIndex,
                Size = safeSize
            };
        }

        var folderIds = items.Select(x => x.Id).ToList();

        var (directAssetCounts, childFolderCounts) =
            await LoadDirectCountsAsync(folderIds, request.SocialChannelId, ct);

        var responseItems = items.Select(f =>
        {
            var childCount = childFolderCounts.GetValueOrDefault(f.Id, 0);
            var assetCount = directAssetCounts.GetValueOrDefault(f.Id, 0);
            return new MediaFolderResponse
            {
                Id = f.Id,
                Name = f.Name,
                Description = f.Description,
                ParentFolderId = f.ParentFolderId,
                SocialChannelId = f.SocialChannelId,
                SortOrder = f.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = assetCount,
                AssetCount = assetCount,
                HasChildren = childCount > 0,
                CreatedAt = f.CreatedAt,
                UpdatedAt = f.UpdatedAt
            };
        }).ToList();

        return new PagedResult<MediaFolderResponse>
        {
            Items = responseItems,
            Total = total,
            Index = safeIndex,
            Size = safeSize
        };
    }

    /// <summary>Toàn bộ cây folder (không phân trang) — cho sidebar tree, kèm số ảnh + có con.</summary>
    public async Task<List<MediaFolderResponse>> GetTreeAsync(CancellationToken ct = default)
    {
        var folders = await queries.ListTreeAsync(ct);

        var assetCounts = await assets.CountActiveByFolderAsync(folderIds: null, ct);

        var childCounts = folders
            .Where(x => x.ParentFolderId.HasValue)
            .GroupBy(x => x.ParentFolderId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        return folders.Select(f =>
        {
            var directAssets = assetCounts.TryGetValue(f.Id, out var c) ? c : 0;
            var childCount = childCounts.GetValueOrDefault(f.Id, 0);
            return new MediaFolderResponse
            {
                Id = f.Id,
                Name = f.Name,
                Description = f.Description,
                ParentFolderId = f.ParentFolderId,
                SocialChannelId = f.SocialChannelId,
                SortOrder = f.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = directAssets,
                AssetCount = directAssets,
                HasChildren = childCount > 0,
                CreatedAt = f.CreatedAt,
                UpdatedAt = f.UpdatedAt
            };
        }).ToList();
    }

    public async Task<MediaFolderModel> CreateAsync(
        CreateMediaFolderRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new InvalidOperationException("Tên thư mục không được để trống.");

        if (request.ParentFolderId.HasValue)
        {
            var parent = await GetByIdAsync(request.ParentFolderId.Value, ct);
            if (parent is null)
                throw new InvalidOperationException("Thư mục cha không tồn tại.");

            // So khớp cả trường hợp null-vs-non-null (không chỉ non-null khác nhau) — một folder
            // page-less (cha SocialChannelId=null, ví dụ cây Google Drive) không được nhận một
            // Page thật làm con, và ngược lại (bug de712fc2 — tạo hố hổng bỏ qua access-control).
            if (request.SocialChannelId.HasValue && request.SocialChannelId != parent.SocialChannelId)
                throw new InvalidOperationException("Thư mục con phải thuộc cùng Page với thư mục cha.");

            request.SocialChannelId = parent.SocialChannelId;
        }
        else if (request.SocialChannelId.HasValue)
        {
            await EnsureSingleRootPerPageAsync(request.SocialChannelId.Value, null, ct);
        }

        var entity = new MediaFolderModel
        {
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            ParentFolderId = request.ParentFolderId,
            SocialChannelId = request.SocialChannelId,
            SortOrder = request.SortOrder
        };

        return await base.CreateAsync(entity, ct);
    }

    /// <summary>
    /// Mỗi Page chỉ được có ĐÚNG 1 thư mục gốc — thư mục gốc đóng vai trò "drive" của Page đó
    /// trên màn Media (lưới cấp cao nhất hiển thị mỗi Page 1 thẻ). Gọi khi tạo folder không có
    /// cha, và khi đưa một folder đang có cha trở về gốc.
    /// </summary>
    private async Task EnsureSingleRootPerPageAsync(
        Guid socialChannelId, Guid? excludeFolderId, CancellationToken ct)
    {
        var hasRoot = await queries.HasRootAsync(socialChannelId, excludeFolderId, ct);

        if (hasRoot)
            throw new InvalidOperationException("Page này đã có thư mục gốc.");
    }

    /// <summary>
    /// Thư mục con mặc định được tạo sẵn trong thư mục gốc của mỗi Page.
    /// </summary>
    public static readonly string[] DefaultPageSubfolders = ["template", "chung_chi"];

    /// <summary>
    /// MEDIA-06: tạo "drive" cho nhiều Page cùng lúc — mỗi Page 1 thư mục gốc (tên thường = tên
    /// Page) kèm sẵn các thư mục con mặc định (<see cref="DefaultPageSubfolders"/>).
    ///
    /// Best-effort per Page — Page này lỗi (tên trống, không có quyền, Page đã có thư mục gốc,
    /// v.v.) không chặn các Page khác. Nhưng TRONG một Page thì nguyên tử: đi qua
    /// <see cref="BulkCreateAsync"/> (có transaction thật) nên 1 Page hoặc có đủ gốc + thư mục con,
    /// hoặc không có gì — không để lại Page dựng dở. DuplicatePolicy.Skip khiến chạy lại an toàn.
    /// </summary>
    public async Task<CreateMediaFolderAcrossPagesResponse> CreateAcrossPagesAsync(
        CreateMediaFolderAcrossPagesRequest request, CancellationToken ct = default)
    {
        if (request.Items == null || request.Items.Count == 0)
            throw new ArgumentException("Danh sách Page không được để trống.");

        const int maxPages = 200;
        if (request.Items.Count > maxPages)
            throw new ArgumentException($"Số lượng Page vượt quá giới hạn cho phép (tối đa {maxPages}).");

        var results = new List<CreateMediaFolderAcrossPagesResultItem>();
        foreach (var item in request.Items)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(item.Name))
                    throw new ArgumentException("Tên thư mục không được để trống.");

                await EnsureSocialChannelAccessAsync(item.SocialChannelId, ct);

                const string rootRef = "root";
                var folders = new List<BulkCreateMediaFolderItem>
                {
                    new() { ClientRef = rootRef, Name = item.Name, Description = request.Description },
                };
                folders.AddRange(DefaultPageSubfolders.Select((name, index) => new BulkCreateMediaFolderItem
                {
                    ClientRef = $"sub-{index}",
                    Name = name,
                    ParentRef = rootRef,
                    SortOrder = index,
                }));

                var bulk = await BulkCreateAsync(new BulkCreateMediaFolderRequest
                {
                    SocialChannelId = item.SocialChannelId,
                    ParentFolderId = null,
                    DuplicatePolicy = BulkDuplicatePolicy.Skip,
                    Folders = folders,
                }, ct);

                results.Add(new CreateMediaFolderAcrossPagesResultItem
                {
                    SocialChannelId = item.SocialChannelId,
                    Success = true,
                    FolderId = bulk.Folders.FirstOrDefault(f => f.ClientRef == rootRef)?.Id,
                });
            }
            catch (Exception ex)
            {
                results.Add(new CreateMediaFolderAcrossPagesResultItem
                {
                    SocialChannelId = item.SocialChannelId,
                    Success = false,
                    ErrorMessage = ex.Message,
                });
            }
        }

        return new CreateMediaFolderAcrossPagesResponse
        {
            TotalRequested = results.Count,
            TotalSucceeded = results.Count(r => r.Success),
            TotalFailed = results.Count(r => !r.Success),
            Results = results,
        };
    }

    public async Task<MediaFolderModel?> UpdateAsync(
        Guid id, UpdateMediaFolderRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.Name is not null) entity.Name = request.Name.Trim();
        if (request.Description is not null) entity.Description = request.Description.Trim();
        if (request.SocialChannelId.HasValue) entity.SocialChannelId = request.SocialChannelId.Value;
        if (request.SortOrder.HasValue) entity.SortOrder = request.SortOrder.Value;

        // ParentFolderId: form luôn gửi kèm (rỗng = đưa về gốc). Đổi cha thì validate tồn tại + chống lặp cây.
        if (request.ParentFolderId != entity.ParentFolderId)
        {
            if (request.ParentFolderId.HasValue)
            {
                var parent = await GetByIdAsync(request.ParentFolderId.Value, ct);
                if (parent is null)
                    throw new InvalidOperationException("Thư mục cha không tồn tại.");

                // Cùng lý do với CreateAsync (bug de712fc2): null-vs-non-null cũng phải bị coi là
                // lệch Page, không chỉ non-null khác nhau — nếu không, một folder Page thật có
                // thể bị di chuyển vào làm con của cây page-less (Google Drive) hoặc ngược lại.
                var targetChannelId = request.SocialChannelId ?? entity.SocialChannelId;
                if (targetChannelId != parent.SocialChannelId)
                    throw new InvalidOperationException("Thư mục cha không thuộc Page yêu cầu.");

                await EnsureNoCycleAsync(id, request.ParentFolderId.Value, ct);
            }
            else
            {
                // Đưa folder về gốc: chỉ được phép nếu Page chưa có thư mục gốc nào khác.
                var targetChannelId = request.SocialChannelId ?? entity.SocialChannelId;
                if (targetChannelId.HasValue)
                    await EnsureSingleRootPerPageAsync(targetChannelId.Value, id, ct);
            }
            entity.ParentFolderId = request.ParentFolderId;
        }

        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    /// <summary>
    /// Xóa folder: còn thư mục con → chặn (xử lý con trước); ảnh trong folder → đưa về
    /// "Chưa phân loại" (FolderId = null) để không mồ côi.
    /// </summary>
    public override async Task<bool> SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        var hasChildren = await queries.HasChildrenAsync(id, ct);
        if (hasChildren)
            throw new InvalidOperationException("Thư mục còn thư mục con — hãy xử lý thư mục con trước khi xóa.");

        await assets.StageDetachAsync(id, ct);

        return await base.SoftDeleteAsync(id, ct);
    }

    /// <summary>
    /// GDRIVE-05 Task B: xoá đệ quy TOÀN BỘ nhánh — folder gốc, MỌI MediaFolder con cháu (theo
    /// ParentFolderId), và MỌI MediaAsset nằm bên trong các folder đó. Dùng khi Drive báo thư mục
    /// bị xoá/trash hoặc bị di chuyển RA NGOÀI cây Google Drive đang theo dõi.
    ///
    /// KHÔNG dùng chung với SoftDeleteAsync ở trên (đó là xoá thủ công từ UI: chặn nếu còn con,
    /// đưa ảnh trực tiếp về "Chưa phân loại") — ngữ nghĩa khác hẳn. Ở đây con cháu và ảnh bên
    /// trong PHẢI biến mất theo nhánh, không phải "mồ côi" trở về gốc.
    ///
    /// Chỉ ảnh hưởng ĐÚNG nhánh bắt đầu từ <paramref name="rootFolderId"/> — duyệt cây bằng
    /// ParentFolderId trong bộ nhớ nên không chạm tới thư mục anh em hay thư mục cha.
    /// </summary>
    public async Task CascadeSoftDeleteAsync(Guid rootFolderId, CancellationToken ct = default)
    {
        var idsToDelete = await GetDescendantFolderIdsAsync(rootFolderId, ct);
        var allActive = await queries.ListActiveAsync(ct);

        var now = DateTime.UtcNow;
        var user = GetCurrentUserName();

        foreach (var folder in allActive.Where(f => idsToDelete.Contains(f.Id)))
        {
            folder.IsDeleted = true;
            folder.DeletedAt = now;
            folder.DeletedBy = user;
        }

        await assets.StageSoftDeleteAsync(idsToDelete.ToList(), now, user, ct);

        await Store.SaveAsync(ct);
    }

    /// <summary>Trả về <paramref name="rootId"/> và mọi folder active con cháu của nó.</summary>
    public async Task<HashSet<Guid>> GetDescendantFolderIdsAsync(
        Guid rootId, CancellationToken ct = default)
    {
        var allActive = await queries.ListActiveAsync(ct);
        var descendantIds = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!descendantIds.Add(current)) continue;
            foreach (var child in allActive.Where(f => f.ParentFolderId == current))
                stack.Push(child.Id);
        }

        return descendantIds;
    }

    public static MediaFolderResponse ToResponse(MediaFolderModel f) => new()
    {
        Id = f.Id,
        Name = f.Name,
        Description = f.Description,
        ParentFolderId = f.ParentFolderId,
        SocialChannelId = f.SocialChannelId,
        SortOrder = f.SortOrder,
        ChildFolderCount = 0,
        DirectAssetCount = 0,
        AssetCount = 0,
        HasChildren = false,
        CreatedAt = f.CreatedAt,
        UpdatedAt = f.UpdatedAt
    };

    /// <summary>
    /// Tạo thư mục hàng loạt theo Page (SocialChannelId) và optional ParentFolderId (MEDIA-03).
    /// Hỗ trợ hierarchy thông qua clientRef/parentRef, preview/validate-only, cycle & duplicate check,
    /// giới hạn batch (200)/depth (10)/name (200), và transaction nguyên tử (rollback nếu có lỗi).
    /// </summary>
    public async Task<BulkCreateMediaFolderResponse> BulkCreateAsync(
        BulkCreateMediaFolderRequest request, CancellationToken ct = default)
    {
        if (request.SocialChannelId == Guid.Empty)
            throw new ArgumentException("SocialChannelId không được để trống.");

        await EnsureSocialChannelAccessAsync(request.SocialChannelId, ct);

        if (request.Folders == null || request.Folders.Count == 0)
            throw new ArgumentException("Danh sách thư mục không được để trống.");

        const int maxBatchSize = 200;
        if (request.Folders.Count > maxBatchSize)
            throw new ArgumentException($"Số lượng thư mục vượt quá giới hạn cho phép (tối đa {maxBatchSize}).");

        int baseDepth = 0;
        if (request.ParentFolderId.HasValue)
        {
            var baseParent = await GetByIdAsync(request.ParentFolderId.Value, ct);
            if (baseParent is null)
                throw new KeyNotFoundException("Thư mục cha gốc không tồn tại.");

            if (baseParent.SocialChannelId != request.SocialChannelId)
                throw new ArgumentException("Thư mục cha không thuộc Page yêu cầu.");

            baseDepth = 1;
            var cursor = baseParent.ParentFolderId;
            while (cursor.HasValue)
            {
                baseDepth++;
                var p = await GetByIdAsync(cursor.Value, ct);
                if (p is null) break;
                cursor = p.ParentFolderId;
            }
        }

        var clientRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in request.Folders)
        {
            if (string.IsNullOrWhiteSpace(item.ClientRef))
                throw new ArgumentException("clientRef không được để trống.");

            var trimmedRef = item.ClientRef.Trim();
            if (!clientRefs.Add(trimmedRef))
                throw new ArgumentException($"clientRef '{trimmedRef}' bị trùng lặp trong batch.");

            if (string.IsNullOrWhiteSpace(item.Name))
                throw new ArgumentException($"Tên thư mục của node '{trimmedRef}' không được để trống.");

            if (item.Name.Trim().Length > 200)
                throw new ArgumentException($"Tên thư mục '{item.Name.Trim()}' vượt quá độ dài tối đa 200 ký tự.");

            if (!string.IsNullOrWhiteSpace(item.ParentRef))
            {
                var trimmedParentRef = item.ParentRef.Trim();
                if (string.Equals(trimmedRef, trimmedParentRef, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Thư mục '{trimmedRef}' không thể tự làm cha của chính nó.");
            }
        }

        foreach (var item in request.Folders)
        {
            if (!string.IsNullOrWhiteSpace(item.ParentRef))
            {
                var trimmedParentRef = item.ParentRef.Trim();
                if (!clientRefs.Contains(trimmedParentRef))
                    throw new ArgumentException($"parentRef '{trimmedParentRef}' của node '{item.ClientRef.Trim()}' không tồn tại trong batch.");
            }
        }

        var itemMap = request.Folders.ToDictionary(x => x.ClientRef.Trim(), x => x, StringComparer.OrdinalIgnoreCase);
        var childrenMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var cRef in clientRefs)
        {
            childrenMap[cRef] = [];
            inDegree[cRef] = 0;
        }

        var topLevelNodes = new List<string>();
        foreach (var item in request.Folders)
        {
            var cRef = item.ClientRef.Trim();
            if (!string.IsNullOrWhiteSpace(item.ParentRef))
            {
                var pRef = item.ParentRef.Trim();
                childrenMap[pRef].Add(cRef);
                inDegree[cRef]++;
            }
            else
            {
                topLevelNodes.Add(cRef);
            }
        }

        var queue = new Queue<string>(topLevelNodes);
        var topoOrder = new List<string>();
        var depthMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var top in topLevelNodes)
        {
            depthMap[top] = baseDepth + 1;
        }

        const int maxDepth = 10;

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            topoOrder.Add(current);

            var currDepth = depthMap[current];
            if (currDepth > maxDepth)
                throw new ArgumentException($"Độ sâu thư mục tại node '{current}' vượt quá giới hạn cho phép (tối đa {maxDepth} cấp).");

            foreach (var childRef in childrenMap[current])
            {
                depthMap[childRef] = currDepth + 1;
                inDegree[childRef]--;
                if (inDegree[childRef] == 0)
                {
                    queue.Enqueue(childRef);
                }
            }
        }

        if (topoOrder.Count < clientRefs.Count)
        {
            throw new ArgumentException("Phát hiện vòng lặp (cycle) trong cấu trúc thư mục của batch.");
        }

        var groupedByParent = request.Folders
            .GroupBy(x => x.ParentRef?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groupedByParent)
        {
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in group)
            {
                var name = item.Name.Trim();
                if (!seenNames.Add(name))
                {
                    if (request.DuplicatePolicy == BulkDuplicatePolicy.Error)
                    {
                        throw new ArgumentException($"Tên thư mục '{name}' bị trùng lặp dưới cùng thư mục cha trong batch.");
                    }
                }
            }
        }

        // ValidateOnly và create thật dùng chung lập kế hoạch hierarchy + duplicate DB
        // (Error/Skip) để preview phản ánh đúng clientRef/parentRef và không báo hợp lệ sai.
        if (request.ValidateOnly)
        {
            var preview = await MaterializeBulkBatchAsync(
                request,
                itemMap,
                topoOrder,
                depthMap,
                persist: false,
                ct);
            return BuildBulkResponse(request, preview.Items, preview.SkippedCount, validateOnly: true);
        }

        using var tx = await Store.BeginTransactionAsync(ct);
        try
        {
            var created = await MaterializeBulkBatchAsync(
                request,
                itemMap,
                topoOrder,
                depthMap,
                persist: true,
                ct);
            await tx.CommitAsync(ct);
            return BuildBulkResponse(request, created.Items, created.SkippedCount, validateOnly: false);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private sealed record BulkBatchMaterialization(
        List<BulkCreatedMediaFolderItem> Items,
        int SkippedCount);

    private static BulkCreateMediaFolderResponse BuildBulkResponse(
        BulkCreateMediaFolderRequest request,
        List<BulkCreatedMediaFolderItem> items,
        int skippedCount,
        bool validateOnly)
        => new()
        {
            Success = true,
            ValidateOnly = validateOnly,
            TotalRequested = request.Folders.Count,
            TotalCreated = items.Count(x => !x.IsSkipped),
            TotalSkipped = skippedCount,
            Folders = items,
            Errors = []
        };

    /// <summary>
    /// Áp dụng cùng semantics hierarchy/duplicate cho preview và create.
    /// persist=false: không Add/SaveChanges; persist=true: ghi từng node trong transaction của caller.
    /// </summary>
    private async Task<BulkBatchMaterialization> MaterializeBulkBatchAsync(
        BulkCreateMediaFolderRequest request,
        IReadOnlyDictionary<string, BulkCreateMediaFolderItem> itemMap,
        IReadOnlyList<string> topoOrder,
        IReadOnlyDictionary<string, int> depthMap,
        bool persist,
        CancellationToken ct)
    {
        var responseItems = new List<BulkCreatedMediaFolderItem>();
        var idMap = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        // Overlay tên đã lập kế hoạch trong batch (cần cho ValidateOnly vì không ghi DB,
        // và giữ Skip in-batch nhất quán với create thật nhìn thấy entity vừa Add).
        var plannedNames = new Dictionary<(Guid? ParentId, string Name), (Guid Id, string DisplayName, Guid? ParentFolderId, Guid? SocialChannelId)>();
        var skippedCount = 0;

        foreach (var cRef in topoOrder)
        {
            var item = itemMap[cRef];
            var name = item.Name.Trim();
            var nameKey = name.ToLowerInvariant();

            Guid? actualParentId;
            if (!string.IsNullOrWhiteSpace(item.ParentRef))
            {
                var pRef = item.ParentRef.Trim();
                if (!idMap.TryGetValue(pRef, out var mappedParentId))
                    throw new ArgumentException($"parentRef '{pRef}' của node '{cRef}' chưa được resolve trong batch.");
                actualParentId = mappedParentId;
            }
            else
            {
                actualParentId = request.ParentFolderId;
            }

            var planKey = (actualParentId, nameKey);
            Guid? existingId = null;
            string? existingName = null;
            Guid? existingParentId = null;
            Guid? existingSocialChannelId = null;

            if (plannedNames.TryGetValue(planKey, out var planned))
            {
                existingId = planned.Id;
                existingName = planned.DisplayName;
                existingParentId = planned.ParentFolderId;
                existingSocialChannelId = planned.SocialChannelId;
            }
            else
            {
                var existingInDb = await queries.FindDuplicateAsync(request.SocialChannelId, actualParentId, nameKey, ct);
                if (existingInDb != null)
                {
                    existingId = existingInDb.Id;
                    existingName = existingInDb.Name;
                    existingParentId = existingInDb.ParentFolderId;
                    existingSocialChannelId = existingInDb.SocialChannelId;
                }
            }

            if (existingId.HasValue)
            {
                if (request.DuplicatePolicy == BulkDuplicatePolicy.Error)
                    throw new ArgumentException($"Thư mục '{name}' đã tồn tại dưới cùng thư mục cha.");

                if (request.DuplicatePolicy == BulkDuplicatePolicy.Skip)
                {
                    idMap[cRef] = existingId.Value;
                    skippedCount++;
                    responseItems.Add(new BulkCreatedMediaFolderItem
                    {
                        ClientRef = cRef,
                        Id = existingId.Value,
                        Name = existingName ?? name,
                        ParentFolderId = existingParentId,
                        SocialChannelId = existingSocialChannelId ?? request.SocialChannelId,
                        Depth = depthMap[cRef],
                        IsSkipped = true
                    });
                    continue;
                }
            }

            var entityId = Guid.NewGuid();
            if (persist)
            {
                var entity = new MediaFolderModel
                {
                    Id = entityId,
                    Name = name,
                    Description = item.Description?.Trim(),
                    ParentFolderId = actualParentId,
                    SocialChannelId = request.SocialChannelId,
                    SortOrder = item.SortOrder,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = GetCurrentUserName()
                };

                Store.Add(entity);
                await Store.SaveAsync(ct);
                entityId = entity.Id;
            }

            idMap[cRef] = entityId;
            plannedNames[planKey] = (entityId, name, actualParentId, request.SocialChannelId);
            responseItems.Add(new BulkCreatedMediaFolderItem
            {
                ClientRef = cRef,
                Id = entityId,
                Name = name,
                ParentFolderId = actualParentId,
                SocialChannelId = request.SocialChannelId,
                Depth = depthMap[cRef],
                IsSkipped = false
            });
        }

        return new BulkBatchMaterialization(responseItems, skippedCount);
    }

    private Task EnsureSocialChannelAccessAsync(Guid socialChannelId, CancellationToken ct)
        => EnsureChannelsWritableAsync([socialChannelId], ct);

    /// <summary>Id không tồn tại hoặc ngoài quyền trả cùng thông báo, không kèm tên hay ID.</summary>
    public async Task EnsureChannelsWritableAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0)
            throw new KeyNotFoundException("Page/Kênh không tồn tại.");

        var allowed = await channels.ListWritableIdsAsync(distinct, ct);
        if (allowed.Count != distinct.Count)
            throw new KeyNotFoundException("Page/Kênh không tồn tại.");
    }

    /// <summary>GDRIVE-04: MediaFolder chuyên dụng nếu DedicatedFolderId đã được gán trên sync state.</summary>
    private async Task<MediaFolderModel?> TryGetDedicatedFolderAsync(CancellationToken ct)
    {
        var dedicatedId = await dedicatedFolders.FindDedicatedFolderIdAsync(ct);
        if (!dedicatedId.HasValue) return null;

        return await queries.FindPageLessRootAsync(dedicatedId.Value, ct);
    }

    /// <summary>
    /// GDRIVE-05: true nếu <paramref name="folderId"/> LÀ chính dedicated root, hoặc là hậu duệ
    /// của nó (đi ngược ParentFolderId tới tận root) — dùng để tổng quát hoá đặc cách "page-less"
    /// cho toàn bộ cây con Google Drive, không chỉ đúng 1 cấp root như thiết kế GDRIVE-04 cũ.
    /// Fix bug de712fc2: MỖI bước đi ngược PHẢI xác nhận SocialChannelId==null — chỉ đi ngược ID
    /// tới root là KHÔNG ĐỦ, vì (trước khi CreateAsync/UpdateAsync được vá) một folder thuộc Page
    /// thật vẫn có thể có ParentFolderId nằm trong cây này; gặp SocialChannelId khác null ở bất kỳ
    /// đâu trên đường đi phải dừng lại và trả false ngay, không được coi là page-less chỉ vì tổ
    /// tiên xa hơn trùng dedicated root.
    /// </summary>
    /// <summary>Kiểm tra folder có thuộc cây thư mục Google Drive chuyên dụng hay không.</summary>
    public Task<bool> IsInGoogleDriveTreeAsync(Guid folderId, CancellationToken ct = default)
        => IsWithinDedicatedTreeAsync(folderId, ct);

    private async Task<bool> IsWithinDedicatedTreeAsync(Guid? folderId, CancellationToken ct)
    {
        if (!folderId.HasValue) return false;
        var dedicated = await TryGetDedicatedFolderAsync(ct);
        if (dedicated is null) return false;
        if (dedicated.Id == folderId.Value) return true;

        var cursor = folderId.Value;
        var visited = new HashSet<Guid>();
        while (visited.Add(cursor))
        {
            var current = await queries.FindParentAsync(cursor, ct);
            if (current is null || current.SocialChannelId.HasValue) return false;
            if (!current.ParentFolderId.HasValue) return false;
            if (current.ParentFolderId.Value == dedicated.Id) return true;
            cursor = current.ParentFolderId.Value;
        }
        return false;
    }

    /// <summary>Danh sách Page actor có quyền tạo MediaFolder — cho picker "Gắn với Page" (MEDIA-06).</summary>
    public Task<List<SocialChannelDirectoryEntry>> GetWritablePagesAsync(
        bool withoutRoot = false, CancellationToken ct = default)
        => withoutRoot ? queries.ListPagesWithoutRootsAsync(ct) : channels.ListWritableAsync(ct);

    /// <summary>
    /// Page có thể dùng cho luồng ChungChiGallery: actor có quyền ghi, có root active,
    /// child trực tiếp tên chính xác "chung_chi" và ít nhất một ảnh active trực tiếp trong child.
    /// Điều kiện này phải khớp ResolvePageSubfolderAsync/LoadFolderImageCandidateIdsAsync của pipeline.
    /// </summary>
    public Task<List<SocialChannelDirectoryEntry>> GetChungChiEligiblePagesAsync(CancellationToken ct = default)
        => assets.ListChungChiEligiblePagesAsync(ct);

    /// <summary>
    /// Revalidate toàn bộ Page ngay trước khi tạo batch để chặn request thủ công hoặc picker stale.
    /// </summary>
    public async Task EnsureChungChiPagesEligibleAsync(
        IReadOnlyCollection<Guid> socialChannelIds,
        CancellationToken ct = default)
    {
        var requestedIds = socialChannelIds.Where(x => x != Guid.Empty).Distinct().ToList();
        var eligibleCount = await assets.CountChungChiEligiblePagesAsync(requestedIds, ct);

        if (eligibleCount != requestedIds.Count)
        {
            throw new ArgumentException(
                "Một hoặc nhiều Page không có ảnh hợp lệ trong thư mục chung_chi hoặc bạn không có quyền sử dụng Page đó.");
        }
    }

    /// <summary>Tìm thư mục con đúng tên ngay dưới thư mục gốc của Page.</summary>
    public async Task<MediaFolderModel?> ResolvePageSubfolderAsync(
        Guid socialChannelId, string folderName, CancellationToken ct = default)
    {
        var root = await queries.FindRootForPageAsync(socialChannelId, ct);
        if (root is null) return null;

        return await queries.FindNamedChildAsync(socialChannelId, root.Id, folderName, ct);
    }

    private static (int Index, int Size) NormalizeSearchPage(int index, int size)
    {
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : (size > 100 ? 100 : size);
        return (safeIndex, safeSize);
    }

    private static PagedResult<MediaFolderSearchResultItem> EmptySearchPage(int index, int size) => new()
    {
        Items = [],
        Total = 0,
        Index = index,
        Size = size
    };

    /// <summary>
    /// Lõi match/sort/page/project dùng chung cho search Page-scoped và search global.
    /// Match ancestor phải đi qua map id của ĐÚNG Page (caller truyền byIdFor).
    /// </summary>
    private async Task<PagedResult<MediaFolderSearchResultItem>> ProjectSearchMatchesAsync(
        IReadOnlyCollection<MediaFolderModel> folders,
        string keyword,
        Func<MediaFolderModel, IReadOnlyDictionary<Guid, MediaFolderModel>> byIdFor,
        IReadOnlyDictionary<Guid, string>? pageNames,
        string? sortBy,
        string? sortDirection,
        int index,
        int size,
        Guid? countSocialChannelId,
        CancellationToken ct)
    {
        var matches = folders
            .Where(f => FolderNameMatchesKeyword(f.Name, keyword) && HasIntactPageAncestorChain(f, byIdFor(f)))
            .ToList();

        var isDesc = string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase);
        var sortKey = sortBy?.Trim().ToLowerInvariant();

        IEnumerable<MediaFolderModel> ordered = sortKey switch
        {
            "createdat" => isDesc
                ? matches.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
                : matches.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            "updatedat" => isDesc
                ? matches.OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt).ThenBy(x => x.Id)
                : matches.OrderBy(x => x.UpdatedAt ?? x.CreatedAt).ThenBy(x => x.Id),
            "sortorder" => isDesc
                ? matches.OrderByDescending(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
                : matches.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id),
            _ => isDesc
                ? matches.OrderByDescending(x => x.Name).ThenBy(x => x.Id)
                : matches.OrderBy(x => x.Name).ThenBy(x => x.Id),
        };

        var (safeIndex, safeSize) = NormalizeSearchPage(index, size);
        var sorted = ordered.ToList();
        var total = sorted.Count;
        var pageItems = sorted
            .Skip((safeIndex - 1) * safeSize)
            .Take(safeSize)
            .ToList();

        if (pageItems.Count == 0)
        {
            return new PagedResult<MediaFolderSearchResultItem>
            {
                Items = [],
                Total = total,
                Index = safeIndex,
                Size = safeSize
            };
        }

        var folderIds = pageItems.Select(x => x.Id).ToList();
        var (directAssetCounts, childFolderCounts) =
            await LoadDirectCountsAsync(folderIds, countSocialChannelId, ct);

        var responseItems = pageItems.Select(f =>
        {
            var childCount = childFolderCounts.GetValueOrDefault(f.Id, 0);
            var assetCount = directAssetCounts.GetValueOrDefault(f.Id, 0);
            string? pageName = null;
            if (pageNames != null && f.SocialChannelId.HasValue)
                pageName = pageNames.GetValueOrDefault(f.SocialChannelId.Value);

            return new MediaFolderSearchResultItem
            {
                Id = f.Id,
                Name = f.Name,
                Description = f.Description,
                ParentFolderId = f.ParentFolderId,
                SocialChannelId = f.SocialChannelId,
                SortOrder = f.SortOrder,
                ChildFolderCount = childCount,
                DirectAssetCount = assetCount,
                AssetCount = assetCount,
                HasChildren = childCount > 0,
                FullPath = BuildFullPath(f.Id, byIdFor(f)),
                PageName = pageName,
                CreatedAt = f.CreatedAt,
                UpdatedAt = f.UpdatedAt
            };
        }).ToList();

        return new PagedResult<MediaFolderSearchResultItem>
        {
            Items = responseItems,
            Total = total,
            Index = safeIndex,
            Size = safeSize
        };
    }

    private async Task<(Dictionary<Guid, int> DirectAssets, Dictionary<Guid, int> ChildFolders)> LoadDirectCountsAsync(
        List<Guid> folderIds, Guid? socialChannelId, CancellationToken ct)
    {
        var directAssetCounts = await assets.CountActiveByFolderAsync(folderIds, ct);
        var childFolderCounts = await queries.CountChildrenAsync(folderIds, socialChannelId, ct);

        return (directAssetCounts, childFolderCounts);
    }

    private static bool FolderNameMatchesKeyword(string name, string keyword)
    {
        if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            return true;

        var normalizedName = VietnameseTextHelper.StripDiacritics(name);
        var normalizedKeyword = VietnameseTextHelper.StripDiacritics(keyword);
        return normalizedName.Contains(normalizedKeyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True khi mọi ancestor tới root đều thuộc map folder active của cùng Page.
    /// Parent thiếu, soft-deleted hoặc thuộc Page khác → false (đồng bộ breadcrumb not-found).
    /// </summary>
    private static bool HasIntactPageAncestorChain(
        MediaFolderModel folder,
        IReadOnlyDictionary<Guid, MediaFolderModel> foldersById)
    {
        var cursor = folder;
        var visited = new HashSet<Guid>();

        while (true)
        {
            if (!visited.Add(cursor.Id))
                return false;

            if (!cursor.ParentFolderId.HasValue)
                return true;

            if (!foldersById.TryGetValue(cursor.ParentFolderId.Value, out var parent))
                return false;

            cursor = parent;
        }
    }

    private static string BuildFullPath(Guid folderId, IReadOnlyDictionary<Guid, MediaFolderModel> foldersById)
    {
        if (!foldersById.TryGetValue(folderId, out var folder))
            return string.Empty;

        if (!HasIntactPageAncestorChain(folder, foldersById))
            return string.Empty;

        var segments = new List<string>();
        var cursor = folder;
        var visited = new HashSet<Guid>();

        while (true)
        {
            if (!visited.Add(cursor.Id))
                return string.Empty;

            segments.Add(cursor.Name);

            if (!cursor.ParentFolderId.HasValue)
                break;

            if (!foldersById.TryGetValue(cursor.ParentFolderId.Value, out var parent))
                return string.Empty;

            cursor = parent;
        }

        segments.Reverse();
        return string.Join(" / ", segments);
    }

    private async Task EnsureNoCycleAsync(Guid folderId, Guid newParentId, CancellationToken ct)
    {
        var cursor = (Guid?)newParentId;
        while (cursor.HasValue)
        {
            if (cursor.Value == folderId)
                throw new InvalidOperationException(
                    "Không thể đặt thư mục vào chính nó hoặc thư mục con của nó.");

            var parent = await GetByIdAsync(cursor.Value, ct);
            if (parent is null) break;
            cursor = parent.ParentFolderId;
        }
    }
}
