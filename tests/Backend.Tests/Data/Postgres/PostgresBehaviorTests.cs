using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backend.Data;
using Backend.Modules.Crm.Infrastructure;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Modules.MediaCaption;
using Backend.Modules.PageMetrics;
using Backend.Modules.Post;
using Backend.Modules.Post.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Shared;
using Backend.Shared.Querying;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Backend.Tests.Data.Postgres;

public sealed class PostgresBehaviorTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Fact]
    public async Task PageOrderingMatchesVietnameseCompareInfo()
    {
        await using var db = new AppDbContext(database.Options);
        string[] names = ["Đà Nẵng", "an", "Ân", "Bình", "ăn"];
        var channels = names.Select(name => new SocialChannelModel
        {
            Id = Guid.NewGuid(), ExternalPageId = Guid.NewGuid().ToString(), PageName = name
        }).ToArray();
        db.SocialChannels.AddRange(channels);
        await db.SaveChangesAsync();

        var ids = channels.Select(channel => channel.Id).ToArray();
        var actual = await db.SocialChannels.Where(channel => ids.Contains(channel.Id))
            .OrderByVniFirst().Select(channel => channel.PageName).ToListAsync();
        var compareInfo = CultureInfo.GetCultureInfo("vi-VN").CompareInfo;
        var expected = names.Order(Comparer<string>.Create((left, right) =>
            compareInfo.Compare(left, right, CompareOptions.None)));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task PostCalendarSearchMatchesVietnameseTextIgnoringCase()
    {
        await using var db = new AppDbContext(database.Options);
        var scheduled = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        db.Posts.AddRange(
            new PostModel { Id = Guid.NewGuid(), Title = "ĐÀ NẴNG", ScheduledPublishAt = scheduled },
            new PostModel { Id = Guid.NewGuid(), Title = "DA NANG", ScheduledPublishAt = scheduled });
        await db.SaveChangesAsync();

        var user = new AnonymousUser();
        var folders = MediaFolderTestWiring.Create(db, user);
        var repo = new EfPostStore(db, new Backend.Modules.ChannelGroup.ChannelGroupRepository(db, user));
        var posts = await repo.GetCalendarAsync(new PostCalendarRequest
        {
            FromUtc = scheduled.AddHours(-1), ToUtc = scheduled.AddHours(1), Keyword = "đà"
        });
        Assert.Equal("ĐÀ NẴNG", Assert.Single(posts).Title);
    }

    [Fact]
    public async Task QuickReplyStoreRejectsDuplicateShortcutIgnoringCase()
    {
        await using var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(database.Options))
            .AddCrmQuickReplyStore()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ICrmQuickReplyStore>();
        store.Add(new CrmQuickReply { Id = Guid.NewGuid(), Shortcut = "Chao" });
        await store.SaveAsync(default);
        store.Add(new CrmQuickReply { Id = Guid.NewGuid(), Shortcut = "chao" });
        await Assert.ThrowsAsync<QuickReplyConflictException>(() => store.SaveAsync(default));

        await using var secondScope = services.CreateAsyncScope();
        var secondStore = secondScope.ServiceProvider.GetRequiredService<ICrmQuickReplyStore>();
        var distinct = new CrmQuickReply { Id = Guid.NewGuid(), Shortcut = "chao2" };
        secondStore.Add(distinct);
        await secondStore.SaveAsync(default);
        Assert.NotNull(await secondStore.FindActiveAsync(distinct.Id, default));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public async Task DateTimeRoundTripsInUtc(DateTimeKind kind)
    {
        var input = new DateTime(2026, 12, 5, 12, 0, 0, kind);
        var expected = kind == DateTimeKind.Local ? input.ToUniversalTime() : DateTime.SpecifyKind(input, DateTimeKind.Utc);
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.Posts.Add(new PostModel { Id = id, CreatedAt = input, ScheduledPublishAt = input });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saved = await db.Posts.SingleAsync(post => post.Id == id);
        Assert.Equal(expected, saved.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, saved.CreatedAt.Kind);
        Assert.Equal(expected, saved.ScheduledPublishAt);
        Assert.Equal(DateTimeKind.Utc, saved.ScheduledPublishAt!.Value.Kind);
    }

    [Fact]
    public async Task VietnamMetricsDayKeepsItsDateAndOffsetFreeJson()
    {
        var instant = new DateTime(2026, 12, 4, 18, 0, 0, DateTimeKind.Utc);
        var localDay = TimeZoneInfo.ConvertTimeFromUtc(instant,
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).Date;
        var channelId = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = channelId, ExternalPageId = channelId.ToString() });
        db.ChannelMetricDaily.Add(new ChannelMetricDailyModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channelId, Date = localDay, Followers = 9
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var metric = await db.ChannelMetricDaily.SingleAsync(m => m.SocialChannelId == channelId && m.Date == localDay);
        Assert.Equal(new DateTime(2026, 12, 5), metric.Date);

        var controller = new PageMetricsController(db, null!, null!, NullLogger<PageMetricsController>.Instance);
        var response = Assert.IsType<OkObjectResult>(await controller.Overview());
        var data = Assert.IsType<ApiResponse<object>>(response.Value);
        var series = JsonSerializer.SerializeToElement(data.Data).GetProperty("followerSeries");
        Assert.Equal("2026-12-05T00:00:00", Assert.Single(series.EnumerateArray()).GetProperty("date").GetString());
    }

    [Fact]
    public async Task IdentityLockoutEndIsStoredWithZeroOffset()
    {
        var lockoutEnd = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(7));
        var user = new ApplicationUser { Id = Guid.NewGuid(), LockoutEnd = lockoutEnd };
        await using var db = new AppDbContext(database.Options);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saved = await db.Users.SingleAsync(value => value.Id == user.Id);
        Assert.Equal(lockoutEnd.ToUniversalTime(), saved.LockoutEnd);
        Assert.Equal(TimeSpan.Zero, saved.LockoutEnd!.Value.Offset);
    }

    [Theory]
    [InlineData("23505", true)]
    [InlineData("23502", false)]
    [InlineData("23514", false)]
    public async Task OnlyUniqueConstraintFailuresAreClassifiedAsDuplicates(string sqlState, bool expected)
    {
        await using var conn = new NpgsqlConnection(database.ConnectionString);
        await conn.OpenAsync();
        await using var command = conn.CreateCommand();
        command.CommandText = """
            CREATE TEMP TABLE constraint_probe (value integer NOT NULL UNIQUE CHECK (value > 0));
            INSERT INTO constraint_probe VALUES (1);
            """;
        await command.ExecuteNonQueryAsync();
        command.CommandText = sqlState switch
        {
            "23505" => "INSERT INTO constraint_probe VALUES (1)",
            "23502" => "INSERT INTO constraint_probe VALUES (NULL)",
            _ => "INSERT INTO constraint_probe VALUES (0)"
        };

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(sqlState, failure.SqlState);
        Assert.Equal(expected, DbErrors.IsUniqueViolation(new DbUpdateException("Constraint probe", failure)));
    }

    [Fact]
    public async Task OnlyOneActiveCaptionJobPerFolder()
    {
        await using var db = new AppDbContext(database.Options);
        var folder = Guid.NewGuid();
        var first = new MediaCaptionJobModel { Id = Guid.NewGuid(), FolderId = folder };
        var second = new MediaCaptionJobModel { Id = Guid.NewGuid(), FolderId = folder };
        db.Add(first);
        await db.SaveChangesAsync();
        db.Add(second);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(DbErrors.IsUniqueViolation(failure));

        db.Entry(second).State = EntityState.Detached;
        first.IsDeleted = true;
        await db.SaveChangesAsync();
        db.Add(second);
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.Set<MediaCaptionJobModel>().CountAsync(job => job.FolderId == folder));
    }

    [Fact]
    public void AllIndexFiltersReferenceExistingColumns()
    {
        using var db = new AppDbContext(database.Options);
        foreach (var entity in db.GetService<IDesignTimeModel>().Model.GetEntityTypes())
        {
            var table = StoreObjectIdentifier.Create(entity, StoreObjectType.Table);
            if (table is null)
                continue;

            var columns = entity.GetProperties().Select(property => property.GetColumnName(table.Value)).ToHashSet();
            foreach (var index in entity.GetIndexes())
            {
                if (index.GetFilter() is not { } filter)
                    continue;

                var identifiers = Regex.Matches(filter, "\"([^\"]+)\"");
                Assert.NotEmpty(identifiers);
                foreach (Match identifier in identifiers)
                    Assert.Contains(identifier.Groups[1].Value, columns);
            }
        }
    }

    private sealed class AnonymousUser : IUserContext
    {
        public Guid? GetCurrentUserId() => null;
        public string? GetCurrentUserName() => null;
        public IReadOnlyList<string> GetCurrentUserRoles() => [];
    }
}
