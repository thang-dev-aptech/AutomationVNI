using System.Data.Common;
using System.Text.RegularExpressions;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Inbox.Infrastructure;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Backend.Tests.Modules.Crm.Inbox;

/// <summary>
/// CRM-011 (bug 215318ae; R-035/R-041/R-043; AC crm-inbox-list-test, inbox-list-paging-test,
/// ui02-source-switcher-test, ui02-read-state-test): đếm + ORDER BY + LIMIT/OFFSET chạy trong PostgreSQL
/// TRƯỚC khi hydrate, badge nguồn dùng COUNT, kết quả khớp oracle .NET trên PostgreSQL thật.
/// Revert-to-prove: Skip/Take sau ToList → test SQL đỏ; bỏ Kind ASC → tie-break đỏ;
/// đếm unread bằng ToList().Count → test COUNT đỏ.
/// </summary>
public sealed class CrmInboxSqlPaginationTests : IAsyncLifetime
{
    private static readonly DateTime Base = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);

    private readonly PostgresTestDatabase _database;
    private readonly SqlRecorder _recorder = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DbContextOptions<AppDbContext> _seedOptions;

    public CrmInboxSqlPaginationTests()
    {
        _database = PostgresTestDatabase.Create();
        _seedOptions = _database.Options;
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString)
            .AddInterceptors(_recorder)
            .Options;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _database.DisposeAsync();

    // ── oracle parity ────────────────────────────────────────────────────────

    [Fact]
    public async Task Oracle_LargeMixedFixture_AllPagesAndFilters_MatchDotNetSort()
    {
        var fx = await SeedLargeAsync(messageCount: 640, commentCount: 640);
        Assert.True(fx.Oracle.Count >= 1000);

        var requests = new (string Name, CrmInboxFilterRequest Req)[]
        {
            ("all", new()),
            ("messages", new() { Kind = CrmInboxItemKind.Message }),
            ("comments", new() { Kind = CrmInboxItemKind.Comment }),
            ("unread", new() { UnreadOnly = true }),
            ("source-messenger", new() { Source = "messenger" }),
            ("source-facebook", new() { Source = "facebook" }),
            ("source-instagram", new() { Source = "instagram" }),
            ("source-instagram-unread", new() { Source = "instagram", UnreadOnly = true }),
            ("status", new() { Status = (int)MessageInboxStatus.InProgress }),
            ("from-to", new() { From = Base.AddHours(2), To = Base.AddHours(7) }),
            ("from-only", new() { From = Base.AddHours(5) }),
            ("to-only-unread", new() { To = Base.AddHours(3), UnreadOnly = true }),
            ("channel", new() { SocialChannelId = fx.FbChannel }),
            ("phone-keyword", new() { Keyword = "0912345678" }),
            ("phone-keyword-formatted", new() { Keyword = "+84 912 345 678" }),
        };

        foreach (var (name, req) in requests)
        {
            var expected = fx.Expected(req);
            Assert.True(expected.Count > 0, $"{name}: oracle rỗng, fixture không kiểm được gì");

            foreach (var size in expected.Count <= 150 ? new[] { 7, 50, 100 } : new[] { 60, 100 })
            {
                var seen = new List<(CrmInboxItemKind Kind, Guid Id)>();
                var pages = (int)Math.Ceiling(expected.Count / (double)size);
                for (var index = 1; index <= pages + 1; index++)
                {
                    var page = await FilterAsync(Clone(req, index, size));
                    Assert.Equal(expected.Count, page.Total);
                    Assert.Equal(index, page.Index);
                    Assert.Equal(size, page.Size);
                    Assert.True(page.Items.Count <= size, $"{name}: trang {index} vượt size");
                    var want = expected.Skip((index - 1) * size).Take(size).ToList();
                    Assert.Equal(want, page.Items.Select(x => (x.Kind, x.Id)).ToList());
                    seen.AddRange(page.Items.Select(x => (x.Kind, x.Id)));
                }

                Assert.Equal(expected, seen);
                Assert.Equal(seen.Count, seen.Distinct().Count());
            }
        }
    }

    [Fact]
    public async Task Oracle_TiesAndSameIdAcrossKinds_UseSortAtThenIdDescThenKindAsc()
    {
        var fx = await SeedLargeAsync(messageCount: 120, commentCount: 120);
        var all = fx.Expected(new CrmInboxFilterRequest());

        // Fixture có cặp Id trùng giữa hai loại và cùng SortAt: Message (Kind=1) phải đứng trước Comment.
        var shared = fx.SharedIds.ToHashSet();
        Assert.NotEmpty(shared);
        var checkedPairs = 0;
        for (var i = 0; i + 1 < all.Count; i++)
        {
            if (all[i].Id != all[i + 1].Id) continue;
            Assert.Equal(CrmInboxItemKind.Message, all[i].Kind);
            Assert.Equal(CrmInboxItemKind.Comment, all[i + 1].Kind);
            checkedPairs++;
        }

        Assert.True(checkedPairs > 0, "fixture không tạo được cặp trùng cả Id lẫn SortAt");

        // Phân trang cắt đúng giữa cặp trùng vẫn không mất/trùng phần tử.
        var pairIndex = Enumerable.Range(0, all.Count - 1).First(i => all[i].Id == all[i + 1].Id);
        var size = 1;
        var first = await FilterAsync(new CrmInboxFilterRequest { Index = pairIndex + 1, Size = size });
        var second = await FilterAsync(new CrmInboxFilterRequest { Index = pairIndex + 2, Size = size });
        Assert.Equal(all[pairIndex], (first.Items.Single().Kind, first.Items.Single().Id));
        Assert.Equal(all[pairIndex + 1], (second.Items.Single().Kind, second.Items.Single().Id));
    }

    [Fact]
    public async Task Offset_BeyondTotal_ReturnsEmptyPage_AndKeepsIndexSizeShape()
    {
        var fx = await SeedLargeAsync(messageCount: 30, commentCount: 30);
        var total = fx.Expected(new CrmInboxFilterRequest()).Count;

        var beyond = await FilterAsync(new CrmInboxFilterRequest { Index = 99, Size = 10 });
        Assert.Empty(beyond.Items);
        Assert.Equal(total, beyond.Total);
        Assert.Equal(99, beyond.Index);
        Assert.Equal(10, beyond.Size);

        // Offset tràn int không được ném lỗi / quay vòng về trang đầu.
        var huge = await FilterAsync(new CrmInboxFilterRequest { Index = int.MaxValue, Size = 100 });
        Assert.Empty(huge.Items);
        Assert.Equal(total, huge.Total);

        // Index < 1 coi như trang 1, size được clamp 1..100.
        var clampedLow = await FilterAsync(new CrmInboxFilterRequest { Index = -5, Size = 0 });
        Assert.Equal(1, clampedLow.Index);
        Assert.Equal(1, clampedLow.Size);
        Assert.Single(clampedLow.Items);
        var clampedHigh = await FilterAsync(new CrmInboxFilterRequest { Index = 1, Size = 5000 });
        Assert.Equal(100, clampedHigh.Size);
        Assert.Equal(Math.Min(100, total), clampedHigh.Items.Count);

        // Trang rỗng không cần tải khóa nào.
        _recorder.Clear();
        await FilterAsync(new CrmInboxFilterRequest { Index = 99, Size = 10 });
        Assert.DoesNotContain(_recorder.Statements, s => Regex.IsMatch(s.Text, @"\bLIMIT\b", RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task UnknownSource_Throws_AndNoQueryRuns()
    {
        await SeedLargeAsync(messageCount: 5, commentCount: 5);
        _recorder.Clear();
        await Assert.ThrowsAsync<ArgumentException>(
            () => FilterAsync(new CrmInboxFilterRequest { Source = "abc" }));
        Assert.Empty(_recorder.Statements);
    }

    // ── SQL shape ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Sql_MixedKinds_CountAndOrderedLimitedKeys_RunInSqlite_BeforeHydrate()
    {
        var fx = await SeedLargeAsync(messageCount: 300, commentCount: 300);
        const int size = 20;
        _recorder.Clear();

        var page = await FilterAsync(new CrmInboxFilterRequest { Index = 2, Size = size, UnreadOnly = true });
        Assert.Equal(size, page.Items.Count);
        Assert.Equal(fx.Expected(new CrmInboxFilterRequest { UnreadOnly = true }).Count, page.Total);

        var count = Assert.Single(_recorder.Statements, s => IsCountStatement(s.Text));
        Assert.Matches(new Regex(@"UNION ALL", RegexOptions.IgnoreCase), count.Text);

        var keys = Assert.Single(_recorder.Statements, s => IsKeyPageStatement(s.Text));
        Assert.Matches(new Regex(@"UNION ALL", RegexOptions.IgnoreCase), keys.Text);
        Assert.Matches(new Regex(@"ORDER BY[^;]*\bDESC\b[^;]*\bDESC\b[^;]*Kind", RegexOptions.IgnoreCase), keys.Text);
        Assert.Equal(size, ParamOrLiteral(keys, @"LIMIT\s+(@?\w+)"));
        Assert.Equal(size, ParamOrLiteral(keys, @"OFFSET\s+(@?\w+)"));

        // Không statement nào kéo toàn bộ khóa: mọi SELECT bảng gốc đều là COUNT, có LIMIT, hoặc hydrate theo Id.
        AssertNoUnboundedKeySelect(_recorder.Statements);

        // COUNT chạy trước khóa trang, khóa trang chạy trước hydrate.
        var countAt = _recorder.Statements.IndexOf(count);
        var keysAt = _recorder.Statements.IndexOf(keys);
        Assert.True(countAt < keysAt);
        Assert.True(keysAt < _recorder.Statements.Count - 1, "hydrate phải chạy sau khi chọn khóa trang");
    }

    [Fact]
    public async Task Sql_SingleKind_DoesNotUnion_ButStillCountsAndLimitsInSql()
    {
        await SeedLargeAsync(messageCount: 200, commentCount: 200);
        foreach (var kind in new[] { CrmInboxItemKind.Message, CrmInboxItemKind.Comment })
        {
            _recorder.Clear();
            var page = await FilterAsync(new CrmInboxFilterRequest { Kind = kind, Size = 15 });
            Assert.Equal(15, page.Items.Count);
            Assert.All(page.Items, x => Assert.Equal(kind, x.Kind));

            Assert.Single(_recorder.Statements, s => IsCountStatement(s.Text));
            var keys = Assert.Single(_recorder.Statements, s => IsKeyPageStatement(s.Text));
            Assert.Equal(15, ParamOrLiteral(keys, @"LIMIT\s+(@?\w+)"));
            AssertNoUnboundedKeySelect(_recorder.Statements);
        }
    }

    [Fact]
    public async Task Sql_Page1_MaterializedKeysDoNotGrowWithMatchingRows()
    {
        const int size = 25;
        var small = await MeasurePageOneAsync(messageCount: 30, commentCount: 30, size);
        // DB mới cho fixture lớn để so sánh công bằng.
        var fresh = new CrmInboxSqlPaginationTests();
        try
        {
            var large = await fresh.MeasurePageOneAsync(messageCount: 700, commentCount: 700, size);

            Assert.True(small.Total < 100);
            Assert.True(large.Total >= 1000);
            Assert.Equal(size, small.LimitParam);
            Assert.Equal(size, large.LimitParam);
            Assert.Equal(size, small.Items);
            Assert.Equal(size, large.Items);
            // Số statement và số khóa tối đa tải về không phụ thuộc số bản ghi khớp.
            Assert.Equal(small.StatementCount, large.StatementCount);
            Assert.Equal(small.CountStatements, large.CountStatements);
        }
        finally
        {
            await fresh.DisposeAsync();
        }
    }

    // ── source badge ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Sources_UnreadBadge_UsesCountOnly_AndMatchesUnreadOnlyFilter()
    {
        var fx = await SeedLargeAsync(messageCount: 400, commentCount: 400);
        _recorder.Clear();

        var sources = await NewService(_options).GetSourcesAsync();
        var statements = _recorder.Statements.ToList();

        Assert.Equal(["messenger", "facebook", "instagram"], sources.Select(s => s.Key));
        foreach (var source in sources)
        {
            var expected = fx.Expected(new CrmInboxFilterRequest { Source = source.Key, UnreadOnly = true }).Count;
            Assert.True(expected > 0, source.Key);
            Assert.Equal(expected, source.Unread);
            var viaFilter = await FilterAsync(new CrmInboxFilterRequest { Source = source.Key, UnreadOnly = true, Size = 1 });
            Assert.Equal(expected, viaFilter.Total);
        }

        // messenger 1 + facebook 1 + instagram 2 (tin nhắn + bình luận) = 4 COUNT, ngoài ra chỉ đọc danh sách kênh.
        Assert.Equal(4, statements.Count(s => IsCountStatement(s.Text)));
        foreach (var s in statements.Where(s => !IsCountStatement(s.Text)))
        {
            Assert.Contains("SocialChannels", s.Text);
            Assert.DoesNotContain("PageConversations", s.Text);
            Assert.DoesNotContain("SocialComments", s.Text);
        }

        // Không statement nào chọn Id/mốc thời gian của toàn bộ unread (không materialize khóa).
        Assert.DoesNotContain(statements, s => IsKeyPageStatement(s.Text));
    }

    [Fact]
    public async Task Sources_CountStatementsDoNotGrowWithData()
    {
        await SeedLargeAsync(messageCount: 20, commentCount: 20);
        _recorder.Clear();
        await NewService(_options).GetSourcesAsync();
        var smallCount = _recorder.Statements.Count;

        await SeedLargeAsync(messageCount: 500, commentCount: 500);
        _recorder.Clear();
        await NewService(_options).GetSourcesAsync();
        Assert.Equal(smallCount, _recorder.Statements.Count);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<PageStat> MeasurePageOneAsync(int messageCount, int commentCount, int size)
    {
        var fx = await SeedLargeAsync(messageCount, commentCount);
        _recorder.Clear();
        var page = await FilterAsync(new CrmInboxFilterRequest { Index = 1, Size = size });
        var keys = Assert.Single(_recorder.Statements, s => IsKeyPageStatement(s.Text));
        AssertNoUnboundedKeySelect(_recorder.Statements);
        Assert.Equal(fx.Expected(new CrmInboxFilterRequest()).Count, page.Total);
        return new PageStat(
            page.Total,
            page.Items.Count,
            (int)ParamOrLiteral(keys, @"LIMIT\s+(@?\w+)")!,
            _recorder.Statements.Count,
            _recorder.Statements.Count(s => IsCountStatement(s.Text)));
    }

    private sealed record PageStat(int Total, int Items, int LimitParam, int StatementCount, int CountStatements);

    // Câu đếm tổng là câu có COUNT(*) ở cấp ngoài cùng; COUNT(*) lồng trong câu khác (vd. đếm chưa đọc theo
    // gốc của trang khi hydrate) không phải câu đếm tổng.
    private static bool IsCountStatement(string sql)
        => Regex.IsMatch(sql, @"^\s*SELECT\s+COUNT\(\*\)", RegexOptions.IgnoreCase);

    /// <summary>Câu chọn khóa trang: có ORDER BY và LIMIT trên PageConversations/SocialComments.</summary>
    private static bool IsKeyPageStatement(string sql)
        => !IsCountStatement(sql)
           && Regex.IsMatch(sql, @"\bORDER BY\b", RegexOptions.IgnoreCase)
           && Regex.IsMatch(sql, @"\bLIMIT\b", RegexOptions.IgnoreCase)
           && (sql.Contains("PageConversations", StringComparison.Ordinal)
               || sql.Contains("SocialComments", StringComparison.Ordinal));

    private static void AssertNoUnboundedKeySelect(IEnumerable<SqlStatement> statements)
    {
        foreach (var s in statements)
        {
            var touchesRoots = s.Text.Contains("\"PageConversations\"", StringComparison.Ordinal)
                               || s.Text.Contains("\"SocialComments\"", StringComparison.Ordinal);
            if (!touchesRoots) continue;
            if (IsCountStatement(s.Text)) continue;
            if (Regex.IsMatch(s.Text, @"\bLIMIT\b", RegexOptions.IgnoreCase)) continue;
            // Hydrate / đếm unread theo trang: bị chặn bởi danh sách Id của trang.
            var boundedByIds = Regex.IsMatch(s.Text, @"\bIN\s*\(", RegexOptions.IgnoreCase)
                || Regex.IsMatch(s.Text, """\."Id"\s*=\s*ANY\s*\(@\w+\)""", RegexOptions.IgnoreCase);
            Assert.True(boundedByIds, "SELECT không giới hạn trên bảng gốc:\n" + s.Text);
        }
    }

    private static long? ParamOrLiteral(SqlStatement s, string pattern)
    {
        var m = Regex.Match(s.Text, pattern, RegexOptions.IgnoreCase);
        Assert.True(m.Success, $"không thấy {pattern} trong SQL:\n{s.Text}");
        var token = m.Groups[1].Value;
        if (token.StartsWith('@'))
        {
            Assert.True(s.Parameters.TryGetValue(token, out var value), $"thiếu tham số {token}");
            return Convert.ToInt64(value);
        }

        return long.Parse(token);
    }

    private CrmInboxService NewService(DbContextOptions<AppDbContext> options)
        => NewService(new AppDbContext(options));

    private static CrmInboxService NewService(AppDbContext db)
    {
        var user = new FixedUser();
        return new CrmInboxService(
            new EfCrmInboxQueries(db, null!, user), null!, null!, user, new DefaultInboxSourceRegistry());
    }

    private async Task<Backend.Shared.PagedResult<CrmInboxListItemResponse>> FilterAsync(CrmInboxFilterRequest request)
    {
        await using var db = new AppDbContext(_options);
        var service = NewService(db);
        return await service.FilterAsync(request);
    }

    private static CrmInboxFilterRequest Clone(CrmInboxFilterRequest r, int index, int size) => new()
    {
        Index = index,
        Size = size,
        Keyword = r.Keyword,
        SocialChannelId = r.SocialChannelId,
        Kind = r.Kind,
        Source = r.Source,
        Status = r.Status,
        UnreadOnly = r.UnreadOnly,
        From = r.From,
        To = r.To
    };

    private sealed class FixedUser : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        public string? GetCurrentUserName() => "actor";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    // ── fixture ──────────────────────────────────────────────────────────────

    private sealed class Fixture
    {
        public required Guid FbChannel { get; init; }
        public required Guid IgChannel { get; init; }
        public required List<OracleRow> Oracle { get; init; }
        public required List<Guid> SharedIds { get; init; }

        /// <summary>Oracle độc lập: lọc + sort bằng LINQ-to-Objects trên dữ liệu đã seed.</summary>
        public List<(CrmInboxItemKind Kind, Guid Id)> Expected(CrmInboxFilterRequest r)
        {
            IEnumerable<OracleRow> rows = Oracle;
            if (r.Kind.HasValue) rows = rows.Where(x => x.Kind == r.Kind.Value);
            if (!string.IsNullOrWhiteSpace(r.Source))
            {
                var source = new DefaultInboxSourceRegistry().Find(r.Source)!;
                rows = rows.Where(x => x.Platform == source.Platform
                                       && (x.Kind == CrmInboxItemKind.Message ? source.IncludesMessages : source.IncludesComments));
            }

            if (r.SocialChannelId.HasValue) rows = rows.Where(x => x.ChannelId == r.SocialChannelId.Value);
            if (r.Status.HasValue) rows = rows.Where(x => x.Status == r.Status.Value);
            if (r.UnreadOnly == true) rows = rows.Where(x => x.Unread);
            if (r.From.HasValue) rows = rows.Where(x => x.FilterAt >= r.From.Value);
            if (r.To.HasValue) rows = rows.Where(x => x.FilterAt <= r.To.Value);
            if (!string.IsNullOrWhiteSpace(r.Keyword))
            {
                var k = r.Keyword.Trim();
                var phone = VietnamesePhoneNormalizer.TryNormalize(k);
                rows = rows.Where(x => x.Text.Contains(k, StringComparison.Ordinal)
                                       || (phone != null && x.ConfirmedPhone == phone));
            }

            return rows
                .OrderByDescending(x => x.SortAt)
                .ThenByDescending(x => x.Id)
                .ThenBy(x => (int)x.Kind)
                .Select(x => (x.Kind, x.Id))
                .ToList();
        }
    }

    private sealed record OracleRow(
        CrmInboxItemKind Kind,
        Guid Id,
        Guid ChannelId,
        SocialPlatform Platform,
        int Status,
        bool Unread,
        DateTime SortAt,
        DateTime FilterAt,
        string Text,
        string? ConfirmedPhone);

    private async Task<Fixture> SeedLargeAsync(int messageCount, int commentCount)
    {
        await using var db = new AppDbContext(_seedOptions);
        var oracle = new List<OracleRow>();
        var fb = Guid.NewGuid();
        var ig = Guid.NewGuid();
        foreach (var (id, name, platform) in new[]
                 {
                     (fb, "FB Page", SocialPlatform.Facebook),
                     (ig, "IG Account", SocialPlatform.Instagram)
                 })
        {
            db.SocialChannels.Add(new SocialChannelModel
            {
                Id = id,
                PageName = name,
                Platform = platform,
                ChannelType = SocialChannelType.Page,
                ExternalPageId = $"ext-{id:N}",
                AccessToken = "token",
                IsActive = true,
                CreatedAt = Base,
                CreatedBy = "seed"
            });
        }

        var postId = Guid.NewGuid();
        db.SocialPosts.Add(new SocialPostModel
        {
            Id = postId,
            SocialChannelId = fb,
            Platform = SocialPlatform.Facebook,
            ExternalPostId = $"post-{postId:N}",
            CreatedAt = Base,
            CreatedBy = "seed"
        });

        // Chỉ 12 mốc thời gian → rất nhiều SortAt trùng nhau.
        static DateTime Bucket(int i) => Base.AddHours(i % 12);

        var shared = new List<Guid>();
        var commentIds = new List<Guid>();
        for (var i = 0; i < commentCount; i++)
        {
            // Mỗi 7 bình luận lấy lại Id của một hội thoại tin nhắn để có cặp Id trùng giữa hai loại.
            commentIds.Add(Guid.NewGuid());
        }

        var messageIds = new List<Guid>();
        for (var i = 0; i < messageCount; i++)
            messageIds.Add(Guid.NewGuid());
        for (var i = 0; i < Math.Min(messageCount, commentCount); i += 7)
        {
            commentIds[i] = messageIds[i];
            shared.Add(messageIds[i]);
        }

        for (var i = 0; i < messageCount; i++)
        {
            var id = messageIds[i];
            var channel = i % 3 == 0 ? ig : fb;
            var platform = channel == ig ? SocialPlatform.Instagram : SocialPlatform.Facebook;
            var at = Bucket(i);
            var read = i % 4 == 0 ? at.AddMinutes(1) : (DateTime?)null;     // đã đọc sau tin cuối
            var psid = $"psid-{i}";
            var snippet = i % 5 == 0 ? $"Gọi 0912345678 giúp {i}" : $"Tin {i}";
            db.PageConversations.Add(new PageConversationModel
            {
                Id = id,
                SocialChannelId = channel,
                ExternalConversationId = $"t_{id:N}",
                ParticipantExternalId = psid,
                ParticipantName = $"Khách {i}",
                Snippet = snippet,
                LastMessageAt = at,
                LastCustomerMessageAt = i % 9 == 0 ? null : at,
                InboxStatus = i % 6 == 0 ? MessageInboxStatus.InProgress : MessageInboxStatus.New,
                LastReadAtUtc = read,
                CreatedAt = at.AddHours(-1),
                CreatedBy = "seed"
            });
            db.PageMessages.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(),
                PageConversationId = id,
                SocialChannelId = channel,
                ExternalMessageId = $"m-{Guid.NewGuid():N}",
                Text = "hi",
                IsFromPage = false,
                SentAt = at,
                CreatedAt = at,
                CreatedBy = "seed"
            });

            string? confirmed = null;
            if (i % 11 == 0)
            {
                confirmed = "+84912345678";
                var customerId = Guid.NewGuid();
                db.CrmCustomers.Add(new CrmCustomerModel
                {
                    Id = customerId,
                    DisplayName = $"Khách hàng {i}",
                    PhoneE164 = confirmed,
                    CreatedAt = Base,
                    CreatedBy = "seed"
                });
                db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
                {
                    Id = Guid.NewGuid(),
                    CrmCustomerId = customerId,
                    Platform = platform,
                    SocialChannelId = channel,
                    ExternalId = psid,
                    Source = CrmIdentitySource.Message,
                    CreatedAt = Base,
                    CreatedBy = "seed"
                });
            }

            var sortAt = at; // LastCustomerMessageAt ?? LastMessageAt ?? ... luôn = at
            oracle.Add(new OracleRow(
                CrmInboxItemKind.Message,
                id,
                channel,
                platform,
                (int)(i % 6 == 0 ? MessageInboxStatus.InProgress : MessageInboxStatus.New),
                Unread: read is null || at > read,
                SortAt: sortAt,
                FilterAt: sortAt,
                Text: $"Khách {i}\n{psid}\n{snippet}\nhi",
                ConfirmedPhone: confirmed));
        }

        for (var i = 0; i < commentCount; i++)
        {
            var id = commentIds[i];
            var channel = i % 3 == 0 ? ig : fb;
            var platform = channel == ig ? SocialPlatform.Instagram : SocialPlatform.Facebook;
            var at = Bucket(i);
            var read = i % 5 == 0 ? at.AddMinutes(1) : (DateTime?)null;
            var message = $"Bình luận {i}";
            db.SocialComments.Add(new SocialCommentModel
            {
                Id = id,
                SocialChannelId = channel,
                SocialPostId = postId,
                Platform = platform,
                ExternalCommentId = $"cmt-{id:N}",
                AuthorExternalId = $"author-{i}",
                AuthorName = $"Người {i}",
                Message = message,
                CommentedAt = at,
                InboxStatus = i % 6 == 0 ? CommentInboxStatus.InProgress : CommentInboxStatus.New,
                LastReadAtUtc = read,
                CreatedAt = at,
                CreatedBy = "seed"
            });

            var activity = at;
            // Một phần bình luận có reply mới của khách (mốc hoạt động đẩy lên) và reply của Page (không tính).
            if (i % 4 == 0)
            {
                var replyAt = at.AddHours(1 + i % 3);
                db.SocialComments.Add(new SocialCommentModel
                {
                    Id = Guid.NewGuid(),
                    SocialChannelId = channel,
                    SocialPostId = postId,
                    Platform = platform,
                    ExternalCommentId = $"reply-{Guid.NewGuid():N}",
                    ParentCommentId = id,
                    ParentExternalCommentId = $"cmt-{id:N}",
                    AuthorExternalId = $"author-{i}",
                    AuthorName = $"Người {i}",
                    Message = "reply khách",
                    CommentedAt = replyAt,
                    InboxStatus = CommentInboxStatus.New,
                    CreatedAt = replyAt,
                    CreatedBy = "seed"
                });
                activity = replyAt;
            }

            if (i % 10 == 0)
            {
                db.SocialComments.Add(new SocialCommentModel
                {
                    Id = Guid.NewGuid(),
                    SocialChannelId = channel,
                    SocialPostId = postId,
                    Platform = platform,
                    ExternalCommentId = $"pagereply-{Guid.NewGuid():N}",
                    ParentCommentId = id,
                    ParentExternalCommentId = $"cmt-{id:N}",
                    AuthorExternalId = "page",
                    AuthorName = "Page",
                    Message = "reply page",
                    CommentedAt = at.AddHours(9),
                    IsFromPage = true,
                    InboxStatus = CommentInboxStatus.New,
                    CreatedAt = at.AddHours(9),
                    CreatedBy = "seed"
                });
            }

            string? confirmed = null;
            if (i % 13 == 0)
            {
                confirmed = "+84912345678";
                var customerId = Guid.NewGuid();
                db.CrmCustomers.Add(new CrmCustomerModel
                {
                    Id = customerId,
                    DisplayName = $"Khách bình luận {i}",
                    PhoneE164 = confirmed,
                    CreatedAt = Base,
                    CreatedBy = "seed"
                });
                db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
                {
                    Id = Guid.NewGuid(),
                    CrmCustomerId = customerId,
                    Platform = platform,
                    SocialChannelId = channel,
                    ExternalId = $"author-{i}",
                    Source = CrmIdentitySource.Comment,
                    CreatedAt = Base,
                    CreatedBy = "seed"
                });
            }

            oracle.Add(new OracleRow(
                CrmInboxItemKind.Comment,
                id,
                channel,
                platform,
                (int)(i % 6 == 0 ? CommentInboxStatus.InProgress : CommentInboxStatus.New),
                Unread: read is null || activity > read,
                SortAt: activity,
                FilterAt: activity,
                Text: $"{message}\nNgười {i}\nauthor-{i}",
                ConfirmedPhone: confirmed));
        }

        await db.SaveChangesAsync();
        return new Fixture { FbChannel = fb, IgChannel = ig, Oracle = oracle, SharedIds = shared };
    }

    // ── SQL recorder ─────────────────────────────────────────────────────────

    private sealed record SqlStatement(string Text, IReadOnlyDictionary<string, object?> Parameters);

    private sealed class SqlRecorder : DbCommandInterceptor
    {
        private readonly List<SqlStatement> _statements = [];
        private readonly object _gate = new();

        public List<SqlStatement> Statements
        {
            get { lock (_gate) return [.. _statements]; }
        }

        public void Clear()
        {
            lock (_gate) _statements.Clear();
        }

        private void Record(DbCommand command)
        {
            var parameters = new Dictionary<string, object?>();
            foreach (DbParameter p in command.Parameters)
                parameters[p.ParameterName.StartsWith('@') ? p.ParameterName : "@" + p.ParameterName] = p.Value;
            lock (_gate) _statements.Add(new SqlStatement(command.CommandText, parameters));
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }
    }
}
