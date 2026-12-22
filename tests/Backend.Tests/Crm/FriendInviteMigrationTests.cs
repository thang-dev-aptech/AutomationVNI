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
}
