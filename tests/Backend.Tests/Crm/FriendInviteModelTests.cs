using Backend.Data;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.Tags;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.Crm;

public sealed class FriendInviteModelTests
{
    [Fact]
    public void FriendInvite_Model_EnforcesIndexesAndKeepsMarksIndependent()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options);
        var batch = db.Model.FindEntityType(typeof(FriendInviteBatchModel))!;
        var item = db.Model.FindEntityType(typeof(FriendInviteItemModel))!;
        var mark = db.Model.FindEntityType(typeof(FriendInviteMarkModel))!;
        var tag = db.Model.FindEntityType(typeof(CrmTagModel))!;
        Assert.Contains(batch.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name).SequenceEqual(["ClientRequestId"]));
        Assert.Contains(batch.GetIndexes(), x => x.IsUnique && x.GetFilter() == "\"Status\" IN ('running', 'paused')");
        Assert.Contains(item.GetIndexes(), x => x.Properties.Select(p => p.Name).SequenceEqual(["BatchId", "Position"]));
        Assert.Contains(item.GetIndexes(), x => x.Properties.Select(p => p.Name).SequenceEqual(["CrmCustomerId"]));
        Assert.Equal("PhoneE164", Assert.Single(mark.FindPrimaryKey()!.Properties).Name);
        Assert.Empty(mark.GetForeignKeys());
        Assert.Contains(mark.GetIndexes(), x => x.IsUnique && x.GetFilter() == "\"PeerId\" IS NOT NULL");
        Assert.Contains(tag.GetIndexes(), x => x.IsUnique && x.GetFilter() == "\"SystemKey\" IS NOT NULL");
        Assert.Equal(16, item.FindProperty("Status")!.GetMaxLength());
        Assert.Equal(16, batch.FindProperty("Status")!.GetMaxLength());
    }

    [Fact]
    public void FriendInviteOptions_DefaultsOff()
    {
        var options = new FriendInviteOptions();
        Assert.Equal("Off", options.Mode);
        Assert.Empty(options.TestPhones);
    }
}
