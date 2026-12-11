using System.Data.Common;
using Backend.Data;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Inbox.Infrastructure;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Backend.Tests.Modules.Crm.Inbox;

/// <summary>
/// Mục 8: đếm chưa đọc theo trang chạy trong SQL, giữ luật Zalo theo CreatedAt, nền tảng khác theo SentAt.
/// Mục 9: Total và trang cùng một snapshot (REPEATABLE READ) dù có kết nối khác đánh dấu đã đọc giữa hai câu.
/// </summary>
public sealed class CrmInboxReadSnapshotTests : IAsyncLifetime
{
    private static readonly DateTime Base = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private readonly MarkReadAfterCountInterceptor _interceptor;
    private readonly DbContextOptions<AppDbContext> _options;

    public CrmInboxReadSnapshotTests()
    {
        _interceptor = new MarkReadAfterCountInterceptor(_database.Options);
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString)
            .AddInterceptors(_interceptor)
            .Options;
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task TotalAndPage_ComeFromOneSnapshot_WhenAnotherConnectionMarksReadBetweenThem()
    {
        var channel = await SeedChannelAsync(SocialPlatform.Facebook);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
            ids.Add(await SeedConversationAsync(channel, $"p{i}", lastRead: null, sentAt: Base.AddMinutes(i), createdAt: Base.AddMinutes(i)));
        _interceptor.ConversationToMarkRead = ids[0];

        var page = await FilterAsync(new CrmInboxFilterRequest { UnreadOnly = true, Size = 10 });

        Assert.True(_interceptor.Fired, "kết nối thứ hai phải đã đánh dấu đã đọc giữa COUNT và truy vấn trang");
        Assert.Equal(3, page.Total);
        Assert.Equal(3, page.Items.Count);
    }

    [Fact]
    public async Task MessageUnread_FollowsPlatformRule_AndUsesSingleCountQueryForPage()
    {
        var facebook = await SeedChannelAsync(SocialPlatform.Facebook);
        var zalo = await SeedChannelAsync(SocialPlatform.Zalo);
        var read = Base.AddHours(1);
        // Facebook: SentAt cũ hơn mốc đọc nhưng CreatedAt mới hơn → KHÔNG tính chưa đọc (theo SentAt).
        var fb = await SeedConversationAsync(facebook, "fb", read, sentAt: Base, createdAt: Base.AddHours(2));
        // Zalo: cùng dữ liệu nhưng theo CreatedAt → tính chưa đọc.
        var zl = await SeedConversationAsync(zalo, "zl", read, sentAt: Base, createdAt: Base.AddHours(2));
        // Chưa từng đọc: mọi tin khách đều tính; thêm một tin đã xoá và một tin của trang không tính.
        var never = await SeedConversationAsync(facebook, "never", null, sentAt: Base, createdAt: Base);
        await using (var db = new AppDbContext(_database.Options))
        {
            db.PageMessages.Add(NewMessage(never, facebook, Base.AddMinutes(1), Base.AddMinutes(1), isFromPage: true));
            var deleted = NewMessage(never, facebook, Base.AddMinutes(2), Base.AddMinutes(2), isFromPage: false);
            deleted.IsDeleted = true;
            db.PageMessages.Add(deleted);
            db.PageMessages.Add(NewMessage(never, facebook, Base.AddMinutes(3), Base.AddMinutes(3), isFromPage: false));
            await db.SaveChangesAsync();
        }

        var page = await FilterAsync(new CrmInboxFilterRequest { Size = 10 });

        Assert.Equal(0, page.Items.Single(x => x.Id == fb).UnreadCount);
        Assert.Equal(1, page.Items.Single(x => x.Id == zl).UnreadCount);
        Assert.Equal(2, page.Items.Single(x => x.Id == never).UnreadCount);
        Assert.Equal(1, _interceptor.PageMessageUnreadQueries);
    }

    private async Task<Backend.Shared.PagedResult<CrmInboxListItemResponse>> FilterAsync(CrmInboxFilterRequest request)
    {
        await using var db = new AppDbContext(_options);
        var user = new FixedUser();
        var service = new CrmInboxService(
            new EfCrmInboxQueries(db, null!, user), null!, null!, user, new DefaultInboxSourceRegistry());
        return await service.FilterAsync(request);
    }

    private async Task<Guid> SeedChannelAsync(SocialPlatform platform)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_database.Options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id, PageName = platform.ToString(), Platform = platform, ChannelType = SocialChannelType.Page,
            ExternalPageId = $"ext-{id:N}", AccessToken = "token", IsActive = true, CreatedAt = Base, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedConversationAsync(Guid channel, string psid, DateTime? lastRead, DateTime sentAt, DateTime createdAt)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_database.Options);
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id, SocialChannelId = channel, ExternalConversationId = $"t_{id:N}", ParticipantExternalId = psid,
            ParticipantName = psid, Snippet = "hi", LastMessageAt = sentAt, LastCustomerMessageAt = sentAt,
            InboxStatus = MessageInboxStatus.New, LastReadAtUtc = lastRead, CreatedAt = Base, CreatedBy = "seed"
        });
        db.PageMessages.Add(NewMessage(id, channel, sentAt, createdAt, isFromPage: false));
        await db.SaveChangesAsync();
        return id;
    }

    private static PageMessageModel NewMessage(Guid conversation, Guid channel, DateTime sentAt, DateTime createdAt, bool isFromPage)
        => new()
        {
            Id = Guid.NewGuid(), PageConversationId = conversation, SocialChannelId = channel,
            ExternalMessageId = $"m-{Guid.NewGuid():N}", Text = "hi", IsFromPage = isFromPage,
            SentAt = sentAt, CreatedAt = createdAt, CreatedBy = "seed"
        };

    private sealed class FixedUser : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        public string? GetCurrentUserName() => "actor";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    private sealed class MarkReadAfterCountInterceptor(DbContextOptions<AppDbContext> sideOptions) : DbCommandInterceptor
    {
        public Guid? ConversationToMarkRead { get; set; }
        public bool Fired { get; private set; }
        private int _pageMessageUnreadQueries;
        public int PageMessageUnreadQueries => _pageMessageUnreadQueries;

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Track(command);
            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Track(command);
            if (ConversationToMarkRead is { } id && !Fired
                && command.CommandText.TrimStart().StartsWith("SELECT COUNT(*)", StringComparison.OrdinalIgnoreCase))
            {
                Fired = true;
                // Kết nối thứ hai, commit ngay: đánh dấu đã đọc đúng giữa COUNT và truy vấn trang.
                await using var side = new AppDbContext(sideOptions);
                await side.PageConversations.Where(x => x.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastReadAtUtc, Base.AddDays(1)), cancellationToken);
            }
            return result;
        }

        private void Track(DbCommand command)
        {
            // Truy vấn đếm chưa đọc của tin nhắn trên cả trang: đếm PageMessages có điều kiện theo từng hội thoại.
            if (command.CommandText.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("\"PageMessages\"", StringComparison.Ordinal)
                && command.CommandText.Contains("\"IsFromPage\"", StringComparison.Ordinal)
                && !command.CommandText.TrimStart().StartsWith("SELECT COUNT(*)", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref _pageMessageUnreadQueries);
        }
    }
}
