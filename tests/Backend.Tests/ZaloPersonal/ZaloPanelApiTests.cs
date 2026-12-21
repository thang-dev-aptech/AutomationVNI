using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPanelApiTests
{
    [Fact]
    public async Task ChatReturnsNotFoundForUnknownThreadAndGroupForGroups()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var device = await rig.DeviceAsync(admin, "uid-chat");
        var token = await rig.TokenAsync(admin, device);
        using var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
        client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
        using var unknown = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=missing");
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        using var unknownJson = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal("notFound", unknownJson.RootElement.GetProperty("data").GetProperty("kind").GetString());
        using var group = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=group1&isGroup=true");
        Assert.Equal(HttpStatusCode.OK, group.StatusCode);
        using var groupJson = JsonDocument.Parse(await group.Content.ReadAsStringAsync());
        Assert.Equal("group", groupJson.RootElement.GetProperty("data").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ChatRejectsBadThreadId()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var device = await rig.DeviceAsync(admin, "uid-invalid");
        var token = await rig.TokenAsync(admin, device);
        using var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
        client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
        foreach (var id in new[] { "", new string('a', 201), "a%2Fb" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/zalo-personal/panel/chat?threadId=" + id)).StatusCode);
    }
    [Fact]
    public async Task ReviewerCanReadAndUserWithoutRoleIsForbidden()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var userId = await rig.CreateUserAsync("Reviewer");
        using var reviewer = rig.Client(userId, "Reviewer");
        var device = await rig.DeviceAsync(admin, "uid-role-change");
        var token = await rig.TokenAsync(reviewer, device);
        using var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
        client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/zalo-personal/panel/chat?threadId=missing")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/zalo-personal/panel/quick-replies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/zalo-personal/panel/tags")).StatusCode);
        await using (var db = rig.Db())
        {
            db.UserRoles.RemoveRange(db.UserRoles.Where(x => x.UserId == userId));
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/panel/chat?threadId=missing")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/panel/quick-replies")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/panel/tags")).StatusCode);
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/zalo-personal/panel/customers/{id}/notes", new { body = "note" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/zalo-personal/panel/customers/{id}/tags/{Guid.NewGuid()}", null)).StatusCode);
    }
    [Fact]
    public async Task CustomerOfOtherChannelIsNotFoundForEveryWrite()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var device = await rig.DeviceAsync(admin, "uid-owner");
        await rig.DeviceAsync(admin, "uid-other");
        var token = await rig.TokenAsync(admin, device);
        var customerId = Guid.NewGuid();
        await using (var db = rig.Db())
        {
            var channel = await db.SocialChannels.SingleAsync(x => x.ExternalPageId == "uid-other");
            db.CrmCustomers.Add(new CrmCustomerModel { Id = customerId, DisplayName = "Other" });
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, SocialChannelId = channel.Id, Platform = SocialPlatform.Zalo, ExternalId = "other" });
            await db.SaveChangesAsync();
        }
        using var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
        client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
        var tag = Guid.NewGuid();
        var url = $"/api/zalo-personal/panel/customers/{customerId}/tags/{tag}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/zalo-personal/panel/customers/{customerId}/notes", new { body = "blocked" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(url)).StatusCode);
        await using var verify = rig.Db();
        Assert.False(await verify.CrmCustomerNotes.AnyAsync(x => x.CrmCustomerId == customerId));
        Assert.False(await verify.CrmCustomerTagLinks.AnyAsync(x => x.CrmCustomerId == customerId));
        Assert.False(await verify.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == customerId));
    }
    private static async Task<(HttpClient Client, Guid CustomerId, Guid TagId)> PrepareAsync(ZaloPersonalPanelTokenTests.Rig rig, HttpClient admin, HttpClient user, string uid)
    {
        var device = await rig.DeviceAsync(admin, uid);
        var token = await rig.TokenAsync(user, device);
        var id = Guid.NewGuid();
        var tag = Guid.NewGuid();
        await using (var db = rig.Db())
        {
            var channel = await db.SocialChannels.SingleAsync(x => x.ExternalPageId == uid);
            db.CrmCustomers.Add(new CrmCustomerModel { Id = id, DisplayName = "Customer" });
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = id, SocialChannelId = channel.Id, Platform = SocialPlatform.Zalo, ExternalId = "thread1" });
            db.CrmTags.Add(new CrmTagModel { Id = tag, Name = "Priority", Color = "#123456" });
            await db.SaveChangesAsync();
        }
        var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
        client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
        return (client, id, tag);
    }

    [Fact]
    public async Task NoteAuthorIsPanelUserAndAuditWritten()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var userId = await rig.CreateUserAsync("Reviewer");
        using var user = rig.Client(userId, "Reviewer");
        var (client, id, _) = await PrepareAsync(rig, admin, user, "uid-author");
        using (client)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/zalo-personal/panel/customers/{id}/notes", new { body = "hello" })).StatusCode);
        await using var db = rig.Db();
        var username = (await db.Users.SingleAsync(x => x.Id == userId)).UserName;
        var note = await db.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == id);
        Assert.Equal(username, note.CreatedBy);
        Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == id && x.ActionType == "AddNote" && x.ActorUserId == userId));
    }

    [Fact]
    public async Task AttachDetachTagIsIdempotentAndAudited()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var (client, id, tag) = await PrepareAsync(rig, admin, admin, "uid-tag");
        using (client)
        {
            var url = $"/api/zalo-personal/panel/customers/{id}/tags/{tag}";
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(url, null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(url, null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync(url)).StatusCode);
        }
        await using var db = rig.Db();
        var link = await db.CrmCustomerTagLinks.SingleAsync(x => x.CrmCustomerId == id && x.CrmTagId == tag);
        Assert.True(link.IsDeleted);
        Assert.NotNull(link.DeletedBy);
        Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == id && x.ActionType == "AttachTag"));
        Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == id && x.ActionType == "DetachTag"));
    }

    [Fact]
    public async Task ChatTimelineExcludesOtherChannelsBeforeTakingTen()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var (client, customerId, _) = await PrepareAsync(rig, admin, admin, "uid-channel-a");
        await rig.DeviceAsync(admin, "uid-channel-b");
        await using (var db = rig.Db())
        {
            var a = await db.SocialChannels.SingleAsync(x => x.ExternalPageId == "uid-channel-a");
            var b = await db.SocialChannels.SingleAsync(x => x.ExternalPageId == "uid-channel-b");
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, SocialChannelId = b.Id, Platform = SocialPlatform.Zalo, ExternalId = "thread-b" });
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, Body = "shared-note", CreatedAt = DateTime.UtcNow });
            var ca = Guid.NewGuid(); var cb = Guid.NewGuid(); var now = DateTime.UtcNow;
            db.PageConversations.AddRange(
                new PageConversationModel { Id = ca, SocialChannelId = a.Id, ParticipantExternalId = "thread1", ExternalConversationId = "conv-a", CreatedAt = now },
                new PageConversationModel { Id = cb, SocialChannelId = b.Id, ParticipantExternalId = "thread-b", ExternalConversationId = "conv-b", CreatedAt = now });
            db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = ca, SocialChannelId = a.Id, Platform = SocialPlatform.Zalo, ExternalMessageId = "a", Text = "channel-a-message", CreatedAt = now });
            for (var i = 0; i < 10; i++)
                db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = cb, SocialChannelId = b.Id, Platform = SocialPlatform.Zalo, ExternalMessageId = "b-" + i, Text = "channel-b-message-" + i, CreatedAt = now.AddMinutes(i + 1) });
            await db.SaveChangesAsync();
        }
        using (client)
        using (var response = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=thread1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var timeline = json.RootElement.GetProperty("data").GetProperty("timeline").GetRawText();
            Assert.Contains("channel-a-message", timeline);
            Assert.DoesNotContain("channel-b-message", timeline);
            Assert.Contains("shared-note", timeline);
        }
        using var crmResponse = await admin.GetAsync($"/api/CrmCustomer/{customerId}/timeline");
        Assert.Equal(HttpStatusCode.OK, crmResponse.StatusCode);
        var crmTimeline = await crmResponse.Content.ReadAsStringAsync();
        Assert.Contains("channel-a-message", crmTimeline);
        Assert.Contains("channel-b-message", crmTimeline);
    }

    [Fact]
    public async Task ChatHidesCustomerChangePayloadWhileCrmTimelineRetainsIt()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var (client, customerId, _) = await PrepareAsync(rig, admin, admin, "uid-change-payload");
        var sourceCustomerId = Guid.NewGuid();
        var logId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { sourceCustomerId, identityCount = 1 });
        await using (var db = rig.Db())
        {
            db.CrmCustomerActionLogs.Add(new CrmCustomerActionLogModel
            {
                Id = logId, CrmCustomerId = customerId, ActionType = "Split",
                PayloadJson = payload, ActorUserName = "actor", CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using (client)
        using (var response = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=thread1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(sourceCustomerId.ToString(), body);
            using var json = JsonDocument.Parse(body);
            var change = Assert.Single(json.RootElement.GetProperty("data").GetProperty("timeline").EnumerateArray(),
                item => item.GetProperty("kind").GetString() == "customer-change");
            Assert.Equal(JsonValueKind.Null, change.GetProperty("body").ValueKind);
            Assert.Equal(logId, change.GetProperty("refId").GetGuid());
            Assert.Equal("actor", change.GetProperty("actor").GetString());
        }

        using var crmResponse = await admin.GetAsync($"/api/CrmCustomer/{customerId}/timeline");
        Assert.Equal(HttpStatusCode.OK, crmResponse.StatusCode);
        var crmBody = await crmResponse.Content.ReadAsStringAsync();
        Assert.Contains(sourceCustomerId.ToString(), crmBody);
    }

    [Fact]
    public async Task ChatHidesOpportunityFieldsOnNotesAndReminders()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var (client, customerId, _) = await PrepareAsync(rig, admin, admin, "uid-opportunity");
        var otherCustomerId = Guid.NewGuid();
        var opportunityId = Guid.NewGuid();
        const string opportunityTitle = "private-opportunity-title";
        await using (var db = rig.Db())
        {
            db.CrmCustomers.Add(new CrmCustomerModel { Id = otherCustomerId, DisplayName = "Other" });
            db.CrmOpportunities.Add(new CrmOpportunityModel { Id = opportunityId, CrmCustomerId = otherCustomerId, Title = opportunityTitle, StageId = CrmOpportunityStageIds.Moi });
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, CrmOpportunityId = opportunityId, Body = "visible-note", CreatedAt = DateTime.UtcNow });
            db.CrmCustomerReminders.Add(new CrmCustomerReminderModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, CrmOpportunityId = opportunityId, Title = "visible-reminder", DueAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        using (client)
        using (var response = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=thread1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(opportunityId.ToString(), body);
            Assert.DoesNotContain(opportunityTitle, body);
            Assert.DoesNotContain("crmOpportunityId", body);
            Assert.DoesNotContain("opportunityTitle", body);
            using var json = JsonDocument.Parse(body);
            var data = json.RootElement.GetProperty("data");
            Assert.Equal("visible-note", data.GetProperty("notes")[0].GetProperty("body").GetString());
            Assert.Equal("visible-reminder", data.GetProperty("reminders")[0].GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task ChatReturnsCustomerWithTagsNotesTimelineAndOpenReminders()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        using var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
        var (client, id, tag) = await PrepareAsync(rig, admin, admin, "uid-detail");
        var now = DateTime.UtcNow;
        await using (var db = rig.Db())
        {
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = id, CrmTagId = tag });
            for (var i = 0; i < 7; i++) db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = id, Body = $"note{i}", CreatedAt = now.AddMinutes(i) });
            for (var i = 0; i < 12; i++) db.CrmCustomerActionLogs.Add(new CrmCustomerActionLogModel { Id = Guid.NewGuid(), CrmCustomerId = id, ActionType = "Update", CreatedAt = now.AddMinutes(10 + i) });
            db.CrmCustomerReminders.Add(new CrmCustomerReminderModel { Id = Guid.NewGuid(), CrmCustomerId = id, Title = "open", DueAtUtc = now });
            db.CrmCustomerReminders.Add(new CrmCustomerReminderModel { Id = Guid.NewGuid(), CrmCustomerId = id, Title = "done", DueAtUtc = now, IsCompleted = true });
            await db.SaveChangesAsync();
        }
        using (client)
        using (var response = await client.GetAsync("/api/zalo-personal/panel/chat?threadId=thread1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var data = json.RootElement.GetProperty("data");
            Assert.Equal("customer", data.GetProperty("kind").GetString());
            Assert.True(data.GetProperty("canWrite").GetBoolean());
            var tags = data.GetProperty("customer").GetProperty("tags");
            Assert.Equal("Priority", tags[0].GetProperty("name").GetString());
            Assert.Equal("#123456", tags[0].GetProperty("color").GetString());
            var notes = data.GetProperty("notes");
            Assert.Equal(5, notes.GetArrayLength());
            Assert.Equal("note6", notes[0].GetProperty("body").GetString());
            Assert.Equal("note2", notes[4].GetProperty("body").GetString());
            var timeline = data.GetProperty("timeline");
            Assert.Equal(10, timeline.GetArrayLength());
            Assert.True(timeline[0].GetProperty("at").GetDateTime() > timeline[9].GetProperty("at").GetDateTime());
            var reminders = data.GetProperty("reminders");
            Assert.Equal(1, reminders.GetArrayLength());
            Assert.Equal("open", reminders[0].GetProperty("title").GetString());
        }
    }
}
