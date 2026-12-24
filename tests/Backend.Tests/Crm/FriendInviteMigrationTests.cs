using Backend.Data;
using Backend.Modules.Crm.Tags;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.Crm;

public sealed class FriendInviteMigrationTests
{
    [Fact]
    public async Task DuplicateNoContactTags_KeepEveryTaggedCustomer_OnTheSystemTag()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var db = new AppDbContext(database.Options);
        await db.Database.MigrateAsync("20261219070959_AddZaloPersonalPanelTokens");

        Guid oldest = Guid.NewGuid(), second = Guid.NewGuid(), third = Guid.NewGuid(), other = Guid.NewGuid(), deleted = Guid.NewGuid();
        Guid onOldest = Guid.NewGuid(), onSecond = Guid.NewGuid(), onAll = Guid.NewGuid(), onOther = Guid.NewGuid(), removed = Guid.NewGuid(), onDeleted = Guid.NewGuid();
        var conversation = Guid.NewGuid();
        var start = DateTime.UtcNow.AddDays(-9);
        async Task Tag(Guid id, string name, int day, bool isDeleted = false) => await db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "CrmTags" ("Id", "Name", "Color", "CreatedAt", "IsDeleted") VALUES ({id}, {name}, '#112233', {start.AddDays(day)}, {isDeleted})""");
        async Task Link(Guid tag, Guid customer, bool isDeleted = false) => await db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "CrmCustomerTagLinks" ("Id", "CrmCustomerId", "CrmTagId", "CreatedAt", "IsDeleted") VALUES ({Guid.NewGuid()}, {customer}, {tag}, {start}, {isDeleted})""");
        await Tag(oldest, "Không liên hệ Zalo", 1); await Tag(second, "Không liên hệ Zalo", 2); await Tag(third, "không liên hệ zalo", 3);
        await Tag(other, "Đã học thử", 0); await Tag(deleted, "Không liên hệ Zalo", 0, isDeleted: true);
        await Link(oldest, onOldest); await Link(second, onSecond); await Link(other, onOther); await Link(second, removed, isDeleted: true); await Link(deleted, onDeleted, isDeleted: true);
        foreach (var tag in new[] { oldest, second, third }) await Link(tag, onAll);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "CrmTagLinks" ("Id", "CrmTagId", "TargetType", "TargetId", "CreatedAt", "IsDeleted") VALUES ({Guid.NewGuid()}, {third}, 1, {conversation}, {start}, false)""");

        await db.Database.MigrateAsync();

        var system = await db.CrmTags.SingleAsync(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact);
        Assert.Equal(oldest, system.Id);
        var customers = await db.CrmCustomerTagLinks.Where(x => !x.IsDeleted && x.CrmTagId == system.Id).Select(x => x.CrmCustomerId).ToListAsync();
        Assert.Equal(new[] { onOldest, onSecond, onAll }.Order(), customers.Order());
        Assert.Equal(conversation, (await db.CrmTagLinks.SingleAsync(x => !x.IsDeleted && x.CrmTagId == system.Id)).TargetId);
        Assert.Equal(new[] { oldest, other }.Order(), (await db.CrmTags.Where(x => !x.IsDeleted).Select(x => x.Id).ToListAsync()).Order());
        Assert.Equal(onOther, (await db.CrmCustomerTagLinks.SingleAsync(x => !x.IsDeleted && x.CrmTagId == other)).CrmCustomerId);
        Assert.False(await db.CrmCustomerTagLinks.AnyAsync(x => !x.IsDeleted && (x.CrmTagId == second || x.CrmTagId == third)));
    }

    [Fact]
    public async Task NoOldTag_CreatesTheSystemTagOnce()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var db = new AppDbContext(database.Options);
        await db.Database.MigrateAsync();
        var tag = await db.CrmTags.SingleAsync(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact);
        Assert.Equal("Không liên hệ Zalo", tag.Name);
        Assert.False(await db.CrmCustomerTagLinks.AnyAsync());
    }

    [Fact]
    public async Task MemberItems_KeepOldRows_RejectHalfFilledRows_AndRollBack()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var db = new AppDbContext(database.Options);
        const string before = "20261223034139_AddZaloPurgeScope";
        await db.Database.MigrateAsync(before);
        Guid old = Guid.NewGuid(), member = Guid.NewGuid(), batch = Guid.NewGuid(), channel = Guid.NewGuid(), customer = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FriendInviteItems" ("Id", "BatchId", "SocialChannelId", "CrmCustomerId", "PhoneE164", "Message", "Position", "Status", "PossibleDuplicate", "CreatedAt", "IsDeleted")
            VALUES ({old}, {batch}, {channel}, {customer}, '+84901234567', 'Chào', 0, 'invited', false, {now}, false)
            """);

        await db.Database.MigrateAsync();

        var kept = await db.FriendInviteItems.AsNoTracking().SingleAsync();
        Assert.Equal((old, customer, "+84901234567", null, null), (kept.Id, kept.CrmCustomerId, kept.PhoneE164, kept.MemberName, kept.GroupThreadId));
        Task<int> AddAsync(Guid id, Guid? person, string? phone, string? peer, string? group) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FriendInviteItems" ("Id", "BatchId", "SocialChannelId", "CrmCustomerId", "PhoneE164", "PeerId", "GroupThreadId", "Message", "Position", "Status", "PossibleDuplicate", "CreatedAt", "IsDeleted")
            VALUES ({id}, {batch}, {channel}, {person}, {phone}, {peer}, {group}, 'Chào', 1, 'found', false, {now}, false)
            """);
        await AddAsync(member, null, null, "7001", "5001");
        foreach (var (person, phone, peer, group) in new (Guid?, string?, string?, string?)[]
            { (null, null, null, null), (null, null, "7001", null), (null, null, null, "5001"), (customer, null, null, null), (null, "+84901234567", null, null), (customer, "+84901234567", "7001", "5001") })
            Assert.Equal("23514", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => AddAsync(Guid.NewGuid(), person, phone, peer, group))).SqlState);

        await db.Database.MigrateAsync(before);
        Assert.Equal([old], await db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM "FriendInviteItems" """).ToListAsync());
    }
}
