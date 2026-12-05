using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Crm.Opportunities;

public sealed class EfCrmOpportunityStoreTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;
    private string? _failAuditAction;

    public EfCrmOpportunityStoreTests()
    {
        _connection = new SqliteConnection($"Data Source=file:opp-store-{Guid.NewGuid():N}?mode=memory&cache=shared");
        _connection.Open();
        var services = new ServiceCollection();
        services.AddSingleton<IUserContext>(new StubUser());
        services.AddDbContext<AppDbContext>(o => o
            .UseSqlite(_connection)
            .AddInterceptors(new FailAuditInterceptor(this)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddCrmCustomers();
        services.AddCrmOpportunities();
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task Create_DuplicateConversation_DifferentCustomer_Is400()
    {
        var customerA = await SeedCustomerAsync("A");
        var customerB = await SeedCustomerAsync("B");
        var conversation = await SeedConversationAsync("psid-dup");
        var first = await CreateAsync(customerA, conversation, null);
        Assert.Equal(200, Status(first));

        var second = await CreateAsync(customerB, conversation, null);
        var body = Assert.IsType<ApiResponse<object?>>(Assert.IsType<BadRequestObjectResult>(second).Value);
        Assert.Equal(400, ((BadRequestObjectResult)second).StatusCode);
        Assert.Equal("OPP_INVALID", body.ErrorCode);
        Assert.Equal("Hội thoại đã có cơ hội đang mở", body.Message);
    }

    [Fact]
    public async Task Create_DuplicateCommentThread_Is400_OtherConversation_Is200()
    {
        var customer = await SeedCustomerAsync("C");
        var comment = await SeedCommentAsync("author-1", null, null);
        var first = await CreateCommentAsync(customer, comment);
        Assert.Equal(200, Status(first));

        var other = await SeedCustomerAsync("D");
        var duplicate = await CreateCommentAsync(other, comment);
        var body = Assert.IsType<ApiResponse<object?>>(Assert.IsType<BadRequestObjectResult>(duplicate).Value);
        Assert.Equal("OPP_INVALID", body.ErrorCode);
        Assert.Equal("Luồng bình luận đã có cơ hội đang mở", body.Message);

        var otherConversation = await SeedConversationAsync("psid-other");
        Assert.Equal(200, Status(await CreateAsync(customer, otherConversation, null)));
    }

    [Fact]
    public async Task FromConversation_ReplyComment_AttachesToRoot_AssigneeIsRootOwner()
    {
        var owner = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var replyOwner = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var root = await SeedCommentAsync("author-root", null, owner);
        var reply = await SeedCommentAsync("author-reply", root, replyOwner);

        var result = Assert.IsType<OkObjectResult>(await FromConversationAsync("comment", reply));
        var detail = Assert.IsType<CrmOpportunityDetailResponse>(
            Assert.IsType<ApiResponse<CrmOpportunityDetailResponse>>(result.Value).Data);
        Assert.Equal(root, detail.SocialCommentId);
        Assert.Equal(owner, detail.AssigneeUserId);
    }

    [Fact]
    public async Task FromConversation_AuditFails_KeepsIdentity_DropsOpportunity()
    {
        var conversation = await SeedConversationAsync("psid-new");
        _failAuditAction = "OppCreate";
        var failed = Assert.IsType<BadRequestObjectResult>(await FromConversationAsync("message", conversation));
        _failAuditAction = null;
        var failBody = Assert.IsType<ApiResponse<object?>>(failed.Value);
        Assert.Contains("audit", failBody.Message);

        await using var db = NewContext();
        Assert.True(await db.CrmCustomers.AnyAsync(x => !x.IsDeleted));
        Assert.True(await db.CrmCustomerIdentities.AnyAsync(x => x.ExternalId == "psid-new" && !x.IsDeleted));
        Assert.False(await db.CrmOpportunities.AnyAsync());
        Assert.False(await db.CrmOpportunityWatchers.AnyAsync());
        Assert.False(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "OppCreate"));
    }

    [Fact]
    public async Task Create_AuditFails_WritesNothing()
    {
        var customer = await SeedCustomerAsync("Audit");
        var watcher = Guid.NewGuid();
        _failAuditAction = "OppCreate";
        var failed = await CreateAsync(customer, null, watcher);
        _failAuditAction = null;
        Assert.IsType<BadRequestObjectResult>(failed);

        await using var db = NewContext();
        Assert.False(await db.CrmOpportunities.AnyAsync(x => x.CrmCustomerId == customer));
        Assert.False(await db.CrmOpportunityWatchers.AnyAsync(x => x.UserId == watcher));
        Assert.False(await db.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == customer && x.ActionType == "OppCreate"));
    }

    private async Task<IActionResult> CreateAsync(Guid customerId, Guid? conversationId, Guid? watcher)
    {
        await using var scope = _services.CreateAsyncScope();
        var controller = new CrmOpportunityController(scope.ServiceProvider.GetRequiredService<CrmOpportunityService>());
        return await controller.Create(new CreateCrmOpportunityRequest
        {
            CrmCustomerId = customerId,
            Title = "Cơ hội",
            PageConversationId = conversationId,
            WatcherUserIds = watcher is null ? null : [watcher.Value]
        }, CancellationToken.None);
    }

    private async Task<IActionResult> CreateCommentAsync(Guid customerId, Guid commentId)
    {
        await using var scope = _services.CreateAsyncScope();
        var controller = new CrmOpportunityController(scope.ServiceProvider.GetRequiredService<CrmOpportunityService>());
        return await controller.Create(new CreateCrmOpportunityRequest
        {
            CrmCustomerId = customerId,
            Title = "Cơ hội bình luận",
            SocialCommentId = commentId
        }, CancellationToken.None);
    }

    private async Task<IActionResult> FromConversationAsync(string kind, Guid id)
    {
        await using var scope = _services.CreateAsyncScope();
        var controller = new CrmOpportunityController(scope.ServiceProvider.GetRequiredService<CrmOpportunityService>());
        return await controller.FromConversation(
            new CrmOpportunityFromConversationRequest { Kind = kind, Id = id }, CancellationToken.None);
    }

    private static int Status(IActionResult result) => result switch
    {
        OkObjectResult ok => ok.StatusCode ?? 200,
        BadRequestObjectResult bad => bad.StatusCode ?? 400,
        _ => 0
    };

    private AppDbContext NewContext()
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    private async Task<Guid> SeedCustomerAsync(string name)
    {
        await using var db = NewContext();
        var id = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = id,
            DisplayName = name,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedConversationAsync(string externalId)
    {
        await using var db = NewContext();
        var channelId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId,
            Platform = SocialPlatform.Facebook,
            ChannelType = SocialChannelType.Page,
            PageName = externalId,
            ExternalPageId = $"ext-{channelId:N}",
            AccessToken = "token",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        var id = Guid.NewGuid();
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id,
            SocialChannelId = channelId,
            ExternalConversationId = $"t_{id:N}",
            ParticipantExternalId = externalId,
            ParticipantName = externalId,
            Snippet = externalId,
            LastMessageAt = DateTime.UtcNow,
            InboxStatus = MessageInboxStatus.New,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedCommentAsync(string author, Guid? parentId, Guid? assignee)
    {
        await using var db = NewContext();
        var channelId = parentId is null
            ? Guid.NewGuid()
            : await db.SocialComments.Where(x => x.Id == parentId).Select(x => x.SocialChannelId).SingleAsync();
        if (parentId is null)
        {
            db.SocialChannels.Add(new SocialChannelModel
            {
                Id = channelId,
                Platform = SocialPlatform.Facebook,
                ChannelType = SocialChannelType.Page,
                PageName = author,
                ExternalPageId = $"ext-{channelId:N}",
                AccessToken = "token",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "seed"
            });
        }

        var postId = parentId is null
            ? Guid.NewGuid()
            : await db.SocialComments.Where(x => x.Id == parentId).Select(x => x.SocialPostId).SingleAsync();
        if (parentId is null)
        {
            db.SocialPosts.Add(new SocialPostModel
            {
                Id = postId,
                SocialChannelId = channelId,
                Platform = SocialPlatform.Facebook,
                ExternalPostId = $"post-{postId:N}",
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "seed"
            });
        }

        var id = Guid.NewGuid();
        db.SocialComments.Add(new SocialCommentModel
        {
            Id = id,
            SocialChannelId = channelId,
            SocialPostId = postId,
            Platform = SocialPlatform.Facebook,
            ExternalCommentId = $"cmt-{id:N}",
            AuthorExternalId = author,
            AuthorName = author,
            Message = author,
            CommentedAt = DateTime.UtcNow,
            ParentCommentId = parentId,
            AssignedUserId = assignee,
            InboxStatus = CommentInboxStatus.New,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private sealed class StubUser : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Parse("10000000-0000-0000-0000-000000000009");
        public string? GetCurrentUserName() => "tester";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    private sealed class FailAuditInterceptor(EfCrmOpportunityStoreTests owner) : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (owner._failAuditAction is { } failing
                && eventData.Context!.ChangeTracker.Entries<CrmCustomerActionLogModel>()
                    .Any(e => e.State == EntityState.Added && e.Entity.ActionType == failing))
                throw new InvalidOperationException($"audit {failing} lỗi (giả lập)");
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
            => ValueTask.FromResult(SavingChanges(eventData, result));
    }
}
