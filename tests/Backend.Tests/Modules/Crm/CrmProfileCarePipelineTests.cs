using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Reminders.Application;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Notification;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

/// <summary>CRM AC crm-profile-care-test (925780ff) phần backend.</summary>
public sealed class CrmProfileCarePipelineTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public CrmProfileCarePipelineTests()
    {
        _database = PostgresTestDatabase.Create();
        _options = _database.Options;

        var options = _options;
        _host = new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddSingleton(options);
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                    services.AddHttpContextAccessor();
                    services.AddScoped<IUserContext, HttpUserContext>();
                    services.AddLogging();
                    services.AddIdentityCore<ApplicationUser>(o =>
                        {
                            o.Password.RequireDigit = false;
                            o.Password.RequiredLength = 4;
                            o.Password.RequireNonAlphanumeric = false;
                            o.Password.RequireUppercase = false;
                            o.Password.RequireLowercase = false;
                        })
                        .AddRoles<ApplicationRole>()
                        .AddEntityFrameworkStores<AppDbContext>();
                    services.AddScoped<UsersService>();
                    services.AddCrmCustomers();
                    services.AddCrmReminders();
                    services.AddScoped<NotificationService>();
                    services.AddCrmOpportunities();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers()
                        .AddApplicationPart(typeof(CrmCustomerController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(e => e.MapControllers());
                });
            })
            .Start();
        _client = _host.GetTestClient();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Timeline_MergesMessagesCommentsNotesInOrder()
    {
        var channelId = await SeedChannelAsync();
        await using var scope = _host.Services.CreateAsyncScope();
        var customers = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();

        var customerId = await customers.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "TL-1", "Timeline User", CrmIdentitySource.Message);

        var t1 = DateTime.UtcNow.AddHours(-3);
        var t2 = DateTime.UtcNow.AddHours(-2);
        var t3 = DateTime.UtcNow.AddHours(-1);

        await using (var db = new AppDbContext(_options))
        {
            var convId = Guid.NewGuid();
            db.PageConversations.Add(new PageConversationModel
            {
                Id = convId,
                SocialChannelId = channelId,
                ExternalConversationId = "c-tl",
                ParticipantExternalId = "TL-1",
                CreatedAt = t1
            });
            db.PageMessages.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(),
                PageConversationId = convId,
                SocialChannelId = channelId,
                ExternalMessageId = "m1",
                Text = "hello",
                SentAt = t1,
                CreatedAt = t1
            });
            var postId = Guid.NewGuid();
            db.SocialPosts.Add(new SocialPostModel
            {
                Id = postId,
                SocialChannelId = channelId,
                Platform = SocialPlatform.Facebook,
                ExternalPostId = "p-tl",
                CreatedAt = t2
            });
            db.SocialComments.Add(new SocialCommentModel
            {
                Id = Guid.NewGuid(),
                SocialChannelId = channelId,
                SocialPostId = postId,
                Platform = SocialPlatform.Facebook,
                ExternalCommentId = "cm-tl",
                AuthorExternalId = "TL-1",
                Message = "comment body",
                CommentedAt = t2,
                CreatedAt = t2
            });
            await db.SaveChangesAsync();
        }

        await care.AddNoteAsync(customerId, new CreateCrmCustomerNoteRequest { Body = "note late" });
        await using (var db = new AppDbContext(_options))
        {
            var note = await db.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == customerId);
            note.CreatedAt = t3;
            await db.SaveChangesAsync();
        }

        var timeline = await care.GetTimelineAsync(customerId);
        Assert.True(timeline.Count >= 3);
        Assert.Equal("note", timeline[0].Kind);
        Assert.Contains(timeline, x => x.Kind == "customer-message" || x.Kind == "page-message");
        Assert.Contains(timeline, x => x.Kind == "comment");
        for (var i = 1; i < timeline.Count; i++)
            Assert.True(timeline[i - 1].At >= timeline[i].At);
    }

    [Fact]
    public async Task Reminder_NotifyDue_OnceOnly_WhenWorkerRunsTwice()
    {
        var customerId = await CreateCustomerAsync("Notify Me");
        await using var scope = _host.Services.CreateAsyncScope();
        var reminders = scope.ServiceProvider.GetRequiredService<CrmReminderService>();

        await reminders.CreateAsync(new CreateCrmReminderRequest
        {
            CrmCustomerId = customerId,
            Title = "Gọi lại",
            DueAtUtc = DateTime.UtcNow.AddMinutes(-5)
        });

        var n1 = await reminders.NotifyDueAsync();
        var n2 = await reminders.NotifyDueAsync();
        Assert.Equal(1, n1);
        Assert.Equal(0, n2);

        await using var db = new AppDbContext(_options);
        Assert.Equal(1, await db.Set<AppNotificationModel>()
            .CountAsync(x => x.Kind == NotificationKind.CrmReminderDue && !x.IsDeleted));
        Assert.NotNull((await db.CrmCustomerReminders.SingleAsync()).NotifiedAtUtc);
    }

    [Fact]
    public async Task Reminder_Buckets_RespectVietnamDayBoundary()
    {
        var customerId = await CreateCustomerAsync("Bucket User");
        var todayStart = CrmReminderService.VietnamTodayStartUtc();
        await using var scope = _host.Services.CreateAsyncScope();
        var reminders = scope.ServiceProvider.GetRequiredService<CrmReminderService>();
        var userId = Guid.NewGuid();

        await reminders.CreateAsync(new CreateCrmReminderRequest
        {
            CrmCustomerId = customerId,
            Title = "Overdue",
            DueAtUtc = todayStart.AddHours(-2),
            AssigneeUserId = userId
        });
        await reminders.CreateAsync(new CreateCrmReminderRequest
        {
            CrmCustomerId = customerId,
            Title = "Today",
            DueAtUtc = todayStart.AddHours(3),
            AssigneeUserId = userId
        });
        await reminders.CreateAsync(new CreateCrmReminderRequest
        {
            CrmCustomerId = customerId,
            Title = "Upcoming",
            DueAtUtc = todayStart.AddDays(1).AddHours(2),
            AssigneeUserId = userId
        });

        var buckets = await reminders.ListBucketsAsync(userId);
        Assert.Single(buckets.Overdue);
        Assert.Equal("Overdue", buckets.Overdue[0].Title);
        Assert.Single(buckets.Today);
        Assert.Equal("Today", buckets.Today[0].Title);
        Assert.Single(buckets.Upcoming);
        Assert.Equal("Upcoming", buckets.Upcoming[0].Title);
    }

    [Fact]
    public async Task Csv_PreviewDoesNotWrite_CommitCreates_DuplicatePhoneSkipped()
    {
        var existingId = await CreateCustomerAsync("Existing", "+84911111111");

        var csv = "Tên,Số điện thoại,Ghi chú\nMới,0912222222,hello\nTrùng,0911111111,skip\n";
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "t.csv");

        using var previewReq = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/import/preview")
        {
            Content = content
        };
        Authorize(previewReq, "Admin");
        using var previewRes = await _client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);

        await using (var db = new AppDbContext(_options))
        {
            Assert.Equal(1, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
        }

        using var content2 = new MultipartFormDataContent();
        content2.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "t.csv");
        using var commitReq = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/import/commit")
        {
            Content = content2
        };
        Authorize(commitReq, "Admin");
        using var commitRes = await _client.SendAsync(commitReq);
        Assert.Equal(HttpStatusCode.OK, commitRes.StatusCode);
        var json = await commitRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, json.GetProperty("data").GetProperty("created").GetInt32());
        Assert.Equal(1, json.GetProperty("data").GetProperty("skippedDuplicatePhone").GetInt32());

        await using (var db = new AppDbContext(_options))
        {
            Assert.Equal(2, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
            var kept = await db.CrmCustomers.SingleAsync(x => x.Id == existingId);
            Assert.Equal("+84911111111", kept.PhoneE164);
            Assert.Equal("Existing", kept.DisplayName);
        }
    }

    /// <summary>
    /// Bug c3476984: ô "Ghi chú" có xuống dòng trong ngoặc kép thuộc về đúng một khách; không cắt thành dòng CSV mới.
    /// </summary>
    [Fact]
    public async Task Csv_QuotedMultilineNote_StaysInOneRow()
    {
        var csv = "Tên,Số điện thoại,Ghi chú\r\n"
                  + "An,0912345678,\"Dòng 1\r\nDòng 2, có phẩy\nNói \"\"chào\"\"\"\r\n"
                  + "\r\n"
                  + "Bình,0987654321,một dòng\r\n";

        using var previewContent = new MultipartFormDataContent();
        previewContent.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "t.csv");
        using var previewReq = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/import/preview")
        {
            Content = previewContent
        };
        Authorize(previewReq, "Admin");
        using var previewRes = await _client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);
        var preview = (await previewRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(2, preview.GetProperty("totalRows").GetInt32());
        Assert.Equal(0, preview.GetProperty("invalidCount").GetInt32());
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(2, rows[0].GetProperty("lineNumber").GetInt32());
        Assert.Equal(6, rows[1].GetProperty("lineNumber").GetInt32());

        using var commitContent = new MultipartFormDataContent();
        commitContent.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "t.csv");
        using var commitReq = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/import/commit")
        {
            Content = commitContent
        };
        Authorize(commitReq, "Admin");
        using var commitRes = await _client.SendAsync(commitReq);
        Assert.Equal(HttpStatusCode.OK, commitRes.StatusCode);
        var commit = (await commitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(2, commit.GetProperty("created").GetInt32());
        Assert.Equal(0, commit.GetProperty("invalid").GetInt32());

        await using var db = new AppDbContext(_options);
        var an = await db.CrmCustomers.SingleAsync(x => x.DisplayName == "An");
        Assert.Equal("+84912345678", an.PhoneE164);
        var note = await db.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == an.Id);
        Assert.Equal("Dòng 1\nDòng 2, có phẩy\nNói \"chào\"", note.Body);
        var binh = await db.CrmCustomers.SingleAsync(x => x.DisplayName == "Bình");
        Assert.Equal("một dòng", (await db.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == binh.Id)).Body);
        Assert.Equal(2, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
    }

    /// <summary>Review CRM-FOLLOWUP2-REVIEW-e7e0c81-csv-multiline-note-test: xuống dòng đầu/cuối trong ô ghi chú được giữ.</summary>
    [Fact]
    public async Task Csv_QuotedNote_KeepsLeadingAndTrailingNewlines()
    {
        var csv = "Tên,Số điện thoại,Ghi chú\nCư,0913333333,\"\nnội dung\n\"\n";
        var (status, json) = await PostCsvAsync("import/commit", csv);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, json.GetProperty("data").GetProperty("created").GetInt32());

        await using var db = new AppDbContext(_options);
        var id = (await db.CrmCustomers.SingleAsync(x => x.DisplayName == "Cư")).Id;
        Assert.Equal("\nnội dung\n", (await db.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == id)).Body);
    }

    /// <summary>
    /// Ô ghi chú không có ký tự hiển thị nào (chỉ xuống dòng/khoảng trắng) là ghi chú rỗng: preview note=null, commit
    /// tạo khách nhưng không tạo bản ghi ghi chú trống (làm rõ invariant 601c04f8 sau review ac186bd).
    /// </summary>
    [Fact]
    public async Task Csv_NoteWithOnlyNewlines_TreatedAsEmpty_NoBlankNoteCreated()
    {
        var csv = "Tên,Số điện thoại,Ghi chú\nDung,0914444444,\"\n\n\"\n";
        var (previewStatus, preview) = await PostCsvAsync("import/preview", csv);
        Assert.Equal(HttpStatusCode.OK, previewStatus);
        var row = preview.GetProperty("data").GetProperty("rows")[0];
        Assert.Equal("create", row.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("note").ValueKind);

        var (commitStatus, _) = await PostCsvAsync("import/commit", csv);
        Assert.Equal(HttpStatusCode.OK, commitStatus);
        await using var db = new AppDbContext(_options);
        var id = (await db.CrmCustomers.SingleAsync(x => x.DisplayName == "Dung")).Id;
        Assert.Equal(0, await db.CrmCustomerNotes.CountAsync(x => x.CrmCustomerId == id));
    }

    /// <summary>Ngoặc kép chưa đóng tới cuối tệp: preview và commit đều từ chối, không tạo khách nào.</summary>
    [Theory]
    [InlineData("import/preview")]
    [InlineData("import/commit")]
    public async Task Csv_UnclosedQuote_RejectsFile_NothingCreated(string path)
    {
        var csv = "Tên,Số điện thoại,Ghi chú\nAn,0912345678,\"ghi chú quên đóng\nBình,0987654321,ok\n";
        var (status, json) = await PostCsvAsync(path, csv);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("dòng 2", json.GetRawText());

        await using var db = new AppDbContext(_options);
        Assert.Equal(0, await db.CrmCustomers.CountAsync());
        Assert.Equal(0, await db.CrmCustomerNotes.CountAsync());
    }

    private async Task<(HttpStatusCode Status, JsonElement Json)> PostCsvAsync(string path, string csv)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "t.csv");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/CrmCustomer/{path}") { Content = content };
        Authorize(req, "Admin");
        using var res = await _client.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonElement>());
    }

    [Fact]
    public async Task SoftDelete_HidesFromList_HardDelete_RemovesChildrenAndLogs()
    {
        var id = await CreateCustomerAsync("ToDelete");
        await using var scope = _host.Services.CreateAsyncScope();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
        var reminders = scope.ServiceProvider.GetRequiredService<CrmReminderService>();
        await care.AddNoteAsync(id, new CreateCrmCustomerNoteRequest { Body = "n" });
        await reminders.CreateAsync(new CreateCrmReminderRequest
        {
            CrmCustomerId = id,
            Title = "r",
            DueAtUtc = DateTime.UtcNow.AddDays(1)
        });

        using var softReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{id}");
        Authorize(softReq, "ContentManager");
        using var softRes = await _client.SendAsync(softReq);
        Assert.Equal(HttpStatusCode.OK, softRes.StatusCode);

        using var filterReq = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
        {
            Content = JsonContent.Create(new { index = 1, size = 20 })
        };
        Authorize(filterReq, "Reviewer");
        using var filterRes = await _client.SendAsync(filterReq);
        var filterJson = await filterRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, filterJson.GetProperty("data").GetProperty("total").GetInt32());

        // Revive to hard-delete
        await using (var db = new AppDbContext(_options))
        {
            var c = await db.CrmCustomers.SingleAsync(x => x.Id == id);
            c.IsDeleted = false;
            c.DeletedAt = null;
            await db.SaveChangesAsync();
        }

        using var hardReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{id}/hard");
        Authorize(hardReq, "Admin");
        using var hardRes = await _client.SendAsync(hardReq);
        Assert.Equal(HttpStatusCode.OK, hardRes.StatusCode);

        await using (var db = new AppDbContext(_options))
        {
            Assert.False(await db.CrmCustomers.AnyAsync(x => x.Id == id));
            Assert.Equal(0, await db.CrmCustomerNotes.CountAsync(x => x.CrmCustomerId == id));
            Assert.Equal(0, await db.CrmCustomerReminders.CountAsync(x => x.CrmCustomerId == id));
            Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "HardDelete"));
        }
    }

    /// <summary>
    /// CRM-005 — cơ hội chỉ phục vụ khi khách hiện hành còn tồn tại và chưa xoá. Khách xoá mềm hoặc dòng cũ trỏ
    /// tới khách không còn: ẩn khỏi list/stats/pipeline/chi tiết/by-conversation, mọi lệnh ghi trả 404 và không
    /// sửa dữ liệu.
    /// AC crm-profile-care-test, opp-data-authz-test; bug 1bcd8f02; violation 97e9ea78.
    /// </summary>
    [Fact]
    public async Task DeletedOrMissingCustomer_OpportunitiesHiddenFromReadsAndWrites_DataUntouched()
    {
        var deletedCustomer = await CreateCustomerAsync("Khách sẽ xoá");
        var control = await CreateCustomerAsync("Khách đối chứng");
        var convDeleted = Guid.NewGuid();
        var convOrphan = Guid.NewGuid();
        var watcherUser = Guid.NewGuid();
        Guid oppDeleted, oppOrphan, oppControl;
        await using (var db = new AppDbContext(_options))
        {
            oppDeleted = SeedOpportunity(db, deletedCustomer, "Cơ hội khách xoá", convDeleted);
            oppOrphan = SeedOpportunity(db, Guid.NewGuid(), "Cơ hội mồ côi cũ", convOrphan);
            oppControl = SeedOpportunity(db, control, "Cơ hội đối chứng", null);
            db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
            {
                Id = Guid.NewGuid(), OpportunityId = oppDeleted, UserId = watcherUser, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using (var del = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{deletedCustomer}"))
        {
            Authorize(del, "Admin");
            using var res = await _client.SendAsync(del);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var hidden = new[] { oppDeleted, oppOrphan };

        var list = await PostJsonAsync("/api/CrmOpportunity/filter", "Reviewer", new { index = 1, size = 50, isArchived = (bool?)null });
        var ids = list.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([oppControl], ids);
        Assert.Equal(1, list.GetProperty("data").GetProperty("total").GetInt32());

        var stats = await PostJsonAsync("/api/CrmOpportunity/stats", "Reviewer", new { });
        Assert.Equal(1, stats.GetProperty("data").GetProperty("total").GetInt32());

        var pipeline = await PostJsonAsync("/api/CrmOpportunity/pipeline", "Reviewer", new { perStage = 50 });
        var pipelineIds = pipeline.GetProperty("data").GetProperty("columns").EnumerateArray()
            .SelectMany(c => c.GetProperty("items").EnumerateArray()).Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([oppControl], pipelineIds);

        var stage = await PostJsonAsync($"/api/CrmOpportunity/pipeline/{CrmOpportunityStageIds.Moi}", "Reviewer", new { index = 1, size = 50 });
        Assert.Equal(1, stage.GetProperty("data").GetProperty("total").GetInt32());

        var keyword = await PostJsonAsync("/api/CrmOpportunity/filter", "Reviewer", new { index = 1, size = 50, keyword = "Cơ hội" });
        Assert.Equal(1, keyword.GetProperty("data").GetProperty("total").GetInt32());

        foreach (var (conv, _) in new[] { (convDeleted, oppDeleted), (convOrphan, oppOrphan) })
        {
            using var byConv = new HttpRequestMessage(HttpMethod.Get, $"/api/CrmOpportunity/by-conversation/message/{conv}");
            Authorize(byConv, "Reviewer");
            using var res = await _client.SendAsync(byConv);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        }

        foreach (var id in hidden)
        {
            var writes = new List<(HttpMethod Method, string Url, object? Body)>
            {
                (HttpMethod.Get, $"/api/CrmOpportunity/{id}", null),
                (HttpMethod.Put, $"/api/CrmOpportunity/{id}", new { title = "sửa", expectedValue = 1 }),
                (HttpMethod.Post, $"/api/CrmOpportunity/{id}/move-stage", new { stageId = CrmOpportunityStageIds.DuDieuKien }),
                (HttpMethod.Post, $"/api/CrmOpportunity/{id}/assign", new { assigneeUserId = Guid.NewGuid() }),
                (HttpMethod.Post, $"/api/CrmOpportunity/{id}/watchers/{Guid.NewGuid()}", null),
                (HttpMethod.Delete, $"/api/CrmOpportunity/{id}/watchers/{watcherUser}", null),
                (HttpMethod.Post, $"/api/CrmOpportunity/{id}/archive", null),
                (HttpMethod.Post, $"/api/CrmOpportunity/{id}/unarchive", null),
                (HttpMethod.Delete, $"/api/CrmOpportunity/{id}", null)
            };
            foreach (var (method, url, body) in writes)
            {
                using var req = new HttpRequestMessage(method, url);
                if (body is not null) req.Content = JsonContent.Create(body);
                Authorize(req, "Admin");
                using var res = await _client.SendAsync(req);
                Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{method} {url} → {(int)res.StatusCode}");
            }
        }

        await using (var db = new AppDbContext(_options))
        {
            // Dòng mồ côi cũ (khách không còn) không bị lệnh ghi nào sửa.
            var orphan = await db.CrmOpportunities.AsNoTracking().SingleAsync(x => x.Id == oppOrphan);
            Assert.False(orphan.IsDeleted);
            Assert.False(orphan.IsArchived);
            Assert.Equal(CrmOpportunityStageIds.Moi, orphan.StageId);
            Assert.Null(orphan.UpdatedAt);
            Assert.Null(orphan.AssigneeUserId);
            // Cơ hội của khách vừa xoá mềm bị xoá mềm theo (quyết định PCS), lệnh ghi sau đó không đổi gì thêm.
            var deleted = await db.CrmOpportunities.AsNoTracking().SingleAsync(x => x.Id == oppDeleted);
            Assert.True(deleted.IsDeleted);
            Assert.False(deleted.IsArchived);
            Assert.Equal(CrmOpportunityStageIds.Moi, deleted.StageId);
            Assert.Null(deleted.AssigneeUserId);
            Assert.Equal(0, await db.CrmOpportunityWatchers.CountAsync(x => x.OpportunityId == oppDeleted && !x.IsDeleted));
            Assert.Equal(1, await db.CrmOpportunityWatchers.CountAsync(x => x.OpportunityId == oppDeleted));
        }

        using (var ok = new HttpRequestMessage(HttpMethod.Get, $"/api/CrmOpportunity/{oppControl}"))
        {
            Authorize(ok, "Reviewer");
            using var res = await _client.SendAsync(ok);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    /// <summary>
    /// Blocker 9abd7db1 — xoá mềm khách xoá mềm theo mọi cơ hội (Open/Won/Lost) và watcher của khách trong cùng
    /// transaction; khách khác giữ nguyên; hội thoại được giải phóng để tạo cơ hội Open mới; audit chỉ ID + số lượng.
    /// </summary>
    [Fact]
    public async Task SoftDeleteCustomer_CascadesOpportunitiesAndWatchers_OnlyForThatCustomer()
    {
        var customer = await CreateCustomerAsync("Khách xoá mềm Lan");
        var control = await CreateCustomerAsync("Khách đối chứng");
        var conv = Guid.NewGuid();
        var user = Guid.NewGuid();
        Guid oppOpen, oppWon, oppControl;
        await using (var db = new AppDbContext(_options))
        {
            oppOpen = SeedOpportunity(db, customer, "Open", conv);
            oppWon = SeedOpportunity(db, customer, "Won", null);
            oppControl = SeedOpportunity(db, control, "Đối chứng", null);
            await db.SaveChangesAsync();
            var won = await db.CrmOpportunities.SingleAsync(x => x.Id == oppWon);
            won.Status = CrmOpportunityStatus.Won;
            won.StageId = CrmOpportunityStageIds.DaMua;
            foreach (var opp in new[] { oppOpen, oppWon, oppControl })
                db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
                {
                    Id = Guid.NewGuid(), OpportunityId = opp, UserId = user, CreatedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        }

        using (var del = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{customer}"))
        {
            Authorize(del, "ContentManager");
            using var res = await _client.SendAsync(del);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        await using (var db = new AppDbContext(_options))
        {
            Assert.All(await db.CrmOpportunities.AsNoTracking()
                    .Where(x => x.Id == oppOpen || x.Id == oppWon).ToListAsync(),
                o => { Assert.True(o.IsDeleted); Assert.NotNull(o.DeletedAt); });
            Assert.Equal(0, await db.CrmOpportunityWatchers.CountAsync(x =>
                (x.OpportunityId == oppOpen || x.OpportunityId == oppWon) && !x.IsDeleted));
            Assert.False((await db.CrmOpportunities.AsNoTracking().SingleAsync(x => x.Id == oppControl)).IsDeleted);
            Assert.Equal(1, await db.CrmOpportunityWatchers.CountAsync(x => x.OpportunityId == oppControl && !x.IsDeleted));

            var log = await db.CrmCustomerActionLogs.AsNoTracking()
                .SingleAsync(x => x.CrmCustomerId == customer && x.ActionType == "SoftDelete");
            Assert.Contains(oppOpen.ToString(), log.PayloadJson);
            Assert.Contains("\"opportunityCount\":2", log.PayloadJson);
            Assert.Contains("\"watcherCount\":2", log.PayloadJson);
            Assert.DoesNotContain("Lan", log.PayloadJson);

            // Hội thoại đã được giải phóng: thêm một cơ hội Open mới cho cùng hội thoại không vướng unique index.
            SeedOpportunity(db, control, "Cơ hội mới cùng hội thoại", conv);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Review CRM-FOLLOWUP-REVIEW-42179a9-customer-delete-cascade-test: sau khi xoá mềm khách đã có cơ hội từ hội
    /// thoại, tạo lại cơ hội từ chính hội thoại đó qua API phải thành công và gắn vào một khách mới (identity của
    /// khách đã xoá bị xoá mềm theo), không trả 404 vì identity cũ còn trỏ tới khách đã xoá.
    /// </summary>
    [Fact]
    public async Task SoftDeleteCustomer_ThenFromConversation_CreatesOpportunityForNewCustomer()
    {
        Guid conv;
        await using (var db = new AppDbContext(_options))
        {
            var channelId = Guid.NewGuid();
            db.SocialChannels.Add(new SocialChannelModel
            {
                Id = channelId, Platform = SocialPlatform.Facebook, ChannelType = SocialChannelType.Page,
                PageName = "Page xoá", ExternalPageId = $"ext-{channelId:N}", AccessToken = "tok", IsActive = true,
                CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
            });
            conv = Guid.NewGuid();
            db.PageConversations.Add(new PageConversationModel
            {
                Id = conv, SocialChannelId = channelId, ExternalConversationId = $"t_{conv:N}",
                ParticipantExternalId = $"psid-{conv:N}", ParticipantName = "Khách Hoa", InboxStatus = MessageInboxStatus.New,
                LastCustomerMessageAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
            });
            await db.SaveChangesAsync();
        }

        var first = await PostJsonAsync("/api/CrmOpportunity/from-conversation", "Admin", new { kind = "message", id = conv, title = "Lần 1" });
        var firstCustomer = first.GetProperty("data").GetProperty("crmCustomerId").GetGuid();
        var firstOpp = first.GetProperty("data").GetProperty("id").GetGuid();

        using (var del = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{firstCustomer}"))
        {
            Authorize(del, "Admin");
            using var res = await _client.SendAsync(del);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var second = await PostJsonAsync("/api/CrmOpportunity/from-conversation", "Admin", new { kind = "message", id = conv, title = "Lần 2" });
        var secondCustomer = second.GetProperty("data").GetProperty("crmCustomerId").GetGuid();
        Assert.NotEqual(firstCustomer, secondCustomer);
        Assert.NotEqual(firstOpp, second.GetProperty("data").GetProperty("id").GetGuid());

        await using (var db = new AppDbContext(_options))
        {
            Assert.True((await db.CrmOpportunities.AsNoTracking().SingleAsync(x => x.Id == firstOpp)).IsDeleted);
            Assert.False(await db.CrmCustomerIdentities.AnyAsync(x => x.CrmCustomerId == firstCustomer && !x.IsDeleted));
            Assert.True(await db.CrmCustomerIdentities.AnyAsync(x => x.CrmCustomerId == secondCustomer && !x.IsDeleted));
            Assert.False((await db.CrmCustomers.AsNoTracking().SingleAsync(x => x.Id == secondCustomer)).IsDeleted);
        }
    }

    /// <summary>
    /// Blocker 9abd7db1 — xoá hẳn khách xoá vật lý mọi cơ hội của khách (kể cả đã xoá mềm) và watcher của chúng;
    /// cơ hội/watcher của khách khác giữ nguyên; log HardDelete chỉ ID + số lượng.
    /// </summary>
    [Fact]
    public async Task HardDeleteCustomer_RemovesOpportunitiesAndWatchers_OnlyForThatCustomer()
    {
        var customer = await CreateCustomerAsync("Khách xoá hẳn Minh");
        var control = await CreateCustomerAsync("Khách đối chứng 2");
        var user = Guid.NewGuid();
        Guid oppLive, oppSoftDeleted, oppControl;
        await using (var db = new AppDbContext(_options))
        {
            oppLive = SeedOpportunity(db, customer, "Live", Guid.NewGuid());
            oppSoftDeleted = SeedOpportunity(db, customer, "Đã xoá mềm", null);
            oppControl = SeedOpportunity(db, control, "Đối chứng", null);
            await db.SaveChangesAsync();
            (await db.CrmOpportunities.SingleAsync(x => x.Id == oppSoftDeleted)).IsDeleted = true;
            foreach (var opp in new[] { oppLive, oppSoftDeleted, oppControl })
                db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
                {
                    Id = Guid.NewGuid(), OpportunityId = opp, UserId = user, CreatedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        }

        using (var del = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{customer}/hard"))
        {
            Authorize(del, "Admin");
            using var res = await _client.SendAsync(del);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        await using (var db = new AppDbContext(_options))
        {
            Assert.False(await db.CrmCustomers.AnyAsync(x => x.Id == customer));
            Assert.False(await db.CrmOpportunities.AnyAsync(x => x.CrmCustomerId == customer));
            Assert.False(await db.CrmOpportunityWatchers.AnyAsync(x =>
                x.OpportunityId == oppLive || x.OpportunityId == oppSoftDeleted));
            Assert.True(await db.CrmOpportunities.AnyAsync(x => x.Id == oppControl && !x.IsDeleted));
            Assert.Equal(1, await db.CrmOpportunityWatchers.CountAsync(x => x.OpportunityId == oppControl));

            var log = await db.CrmCustomerActionLogs.AsNoTracking()
                .SingleAsync(x => x.CrmCustomerId == null && x.ActionType == "HardDelete");
            Assert.Contains(customer.ToString(), log.PayloadJson);
            Assert.Contains("\"opportunityCount\":2", log.PayloadJson);
            Assert.Contains("\"watcherCount\":2", log.PayloadJson);
            Assert.DoesNotContain("Minh", log.PayloadJson);
        }
    }

    private static Guid SeedOpportunity(AppDbContext db, Guid customerId, string title, Guid? conversationId)
    {
        var id = Guid.NewGuid();
        db.CrmOpportunities.Add(new CrmOpportunityModel
        {
            Id = id,
            CrmCustomerId = customerId,
            Title = title,
            StageId = CrmOpportunityStageIds.Moi,
            Status = CrmOpportunityStatus.Open,
            Source = conversationId is null ? CrmOpportunitySource.Manual : CrmOpportunitySource.Message,
            PageConversationId = conversationId,
            LastActivityAtUtc = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        return id;
    }

    private async Task<JsonElement> PostJsonAsync(string url, string role, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        Authorize(req, role);
        using var res = await _client.SendAsync(req);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{url} → {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task ExportCsv_WritesAuditLog()
    {
        await CreateCustomerAsync("Export Me");
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/CrmCustomer/export");
        Authorize(req, "Reviewer");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        await using var db = new AppDbContext(_options);
        Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "CsvExport"));
    }

    [Fact]
    public async Task Csv_ExportThenImport_RestoresFormulaNamesAndPhone()
    {
        await CreateCustomerAsync("=Lan", "+84901234567");
        await CreateCustomerAsync("'=Mai");
        await CreateCustomerAsync("'Hoa");
        await using var scope = _host.Services.CreateAsyncScope();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
        var (bytes, _) = await care.ExportCsvAsync();
        var csv = Encoding.UTF8.GetString(bytes);
        Assert.Contains("Id,Tên,Số điện thoại,Ngày tạo,Thẻ,Kênh Zalo,Tên Zalo,Lần nhắn cuối", csv);
        Assert.Contains("'=Lan", csv);
        Assert.Contains("''=Mai", csv);
        Assert.Contains("'+84901234567", csv);
        using var stream = new MemoryStream(bytes);
        var preview = await care.PreviewCsvAsync(stream, bytes.Length);
        Assert.Contains(preview.Rows, row => row.DisplayName == "=Lan" && row.PhoneRaw == "+84901234567" && row.Status != "create");
        Assert.Contains(preview.Rows, row => row.DisplayName == "'=Mai");
        Assert.Contains(preview.Rows, row => row.DisplayName == "'Hoa");
    }

    [Fact]
    public async Task Csv_ExportThenImport_RestoresSpecialCharactersAndSemicolonFields()
    {
        var names = new[] { "'\rLan", "\tLan", "=Lan", "'=Mai", "'Hoa", "Lan;Anh" };
        var ids = new List<Guid>();
        foreach (var name in names)
            ids.Add(await CreateCustomerAsync("Temporary " + Guid.NewGuid(), name == "Lan;Anh" ? "+84901234567" : null));
        await using (var db = new AppDbContext(_options))
        {
            for (var i = 0; i < names.Length; i++)
                (await db.CrmCustomers.SingleAsync(x => x.Id == ids[i])).DisplayName = names[i];
            foreach (var name in new[] { "A", "B" })
            {
                var tag = new CrmTagModel { Id = Guid.NewGuid(), Name = name, CreatedAt = DateTime.UtcNow };
                db.CrmTags.Add(tag);
                db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = ids[^1], CrmTagId = tag.Id, CreatedAt = DateTime.UtcNow });
            }
            await db.SaveChangesAsync();
        }
        await using var scope = _host.Services.CreateAsyncScope();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
        var (bytes, _) = await care.ExportCsvAsync();
        Assert.Contains("\"A; B\"", Encoding.UTF8.GetString(bytes));
        using var stream = new MemoryStream(bytes);
        var preview = await care.PreviewCsvAsync(stream, bytes.Length);
        foreach (var name in names)
            Assert.Contains(preview.Rows, row => row.DisplayName == name);
        Assert.Contains(preview.Rows, row => row.DisplayName == "Lan;Anh" && row.PhoneRaw == "+84901234567");
    }

    [Fact]
    public async Task Csv_ExportIncludesSortedTagsAndZaloAndIgnoresDeletedIdentity()
    {
        var customer = await CreateCustomerAsync("Lan");
        var at = new DateTime(2026, 12, 19, 1, 5, 0, DateTimeKind.Utc);
        await using (var db = new AppDbContext(_options))
        {
            foreach (var name in new[] { "B", "A" })
            {
                var tag = new CrmTagModel { Id = Guid.NewGuid(), Name = name, CreatedAt = at };
                db.CrmTags.Add(tag);
                db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = customer, CrmTagId = tag.Id, CreatedAt = at });
            }
            for (var i = 0; i < 3; i++)
            {
                var channel = Guid.NewGuid();
                var external = $"csv-{i}-{customer}";
                db.SocialChannels.Add(new SocialChannelModel { Id = channel, Platform = SocialPlatform.Zalo, PageName = $"K{i+1}", ExternalPageId = external, AccessToken = "test", CreatedAt = at });
                db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customer, SocialChannelId = channel, Platform = SocialPlatform.Zalo, ExternalId = external, DisplayName = new[] { "X", "Y", "Z" }[i], CreatedAt = at.AddMinutes(i), IsDeleted = i == 2 });
                db.PageConversations.Add(new PageConversationModel { Id = Guid.NewGuid(), SocialChannelId = channel, ParticipantExternalId = external, ExternalConversationId = external, LastMessageAt = at.AddMinutes(i == 2 ? 300 : 0), CreatedAt = at });
            }
            await db.SaveChangesAsync();
        }
        await using var scope = _host.Services.CreateAsyncScope();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
        var (bytes, _) = await care.ExportCsvAsync();
        var csv = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"A; B\",\"K1; K2\",\"X; Y\",19/12/2026 08:05", csv);
    }

    private async Task<Guid> CreateCustomerAsync(string name, string? phone = null)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
        var created = await care.CreateManualAsync(new CreateCrmCustomerRequest
        {
            DisplayName = name,
            PhoneE164 = phone
        });
        return created.Id;
    }

    private async Task<Guid> SeedChannelAsync()
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id,
            Platform = SocialPlatform.Facebook,
            PageName = "Page",
            ExternalPageId = $"p-{id:N}"[..16],
            AccessToken = "t",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static void Authorize(HttpRequestMessage request, string role)
        => request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"{role}:actor");

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(SchemeName, StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var payload = header[(SchemeName.Length + 1)..];
            var parts = payload.Split(':', 2);
            var role = parts[0];
            var name = parts.Length > 1 ? parts[1] : "actor";
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, name),
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Role, role)
            }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
