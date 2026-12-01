using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Infrastructure;
using Backend.Shared.Repositories;
using Backend.Tests.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.Modules.Crm.Opportunities;

public sealed class EfCrmOpportunityQueriesTests : IAsyncDisposable
{
    private static readonly Guid Me = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Other = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly EfCrmOpportunityQueries _queries;

    public EfCrmOpportunityQueriesTests()
    {
        _connection = SqliteTestDatabase.OpenInMemory();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();
        _queries = new EfCrmOpportunityQueries(_db, new StubUser(Me));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Stats_ExcludesArchived_AndCountsOpenAndWon()
    {
        var customerId = await SeedCustomerAsync();
        var stageId = await SeedStageAsync();
        await SeedOpportunityAsync(customerId, stageId, CrmOpportunityStatus.Open, archived: false, assignee: Me);
        await SeedOpportunityAsync(customerId, stageId, CrmOpportunityStatus.Won, archived: false, assignee: Me);
        await SeedOpportunityAsync(customerId, stageId, CrmOpportunityStatus.Lost, archived: true, assignee: Me);

        var stats = await _queries.StatsAsync(new CrmOpportunityFilterRequest
        {
            Status = null,
            IsArchived = false,
        });

        Assert.Equal(2, stats.Total);
        Assert.Equal(1, stats.Open);
        Assert.Equal(1, stats.Won);
    }

    [Fact]
    public async Task Filter_Mine_ReturnsOnlyCurrentUser()
    {
        var customerId = await SeedCustomerAsync();
        var stageId = await SeedStageAsync();
        var mine = await SeedOpportunityAsync(customerId, stageId, CrmOpportunityStatus.Open, archived: false, assignee: Me);
        await SeedOpportunityAsync(customerId, stageId, CrmOpportunityStatus.Open, archived: false, assignee: Other);

        var page = await _queries.FilterAsync(new CrmOpportunityFilterRequest
        {
            AssigneeFilter = "mine",
            IsArchived = false,
        });

        var item = Assert.Single(page.Items);
        Assert.Equal(mine, item.Id);
        Assert.Equal(Me, item.AssigneeUserId);
    }

    [Fact]
    public async Task GetByConversation_ReturnsOpenOpportunity_OrNull()
    {
        var customerId = await SeedCustomerAsync();
        var stageId = await SeedStageAsync();
        var conversationId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var oppId = await SeedOpportunityAsync(
            customerId, stageId, CrmOpportunityStatus.Open, archived: false, assignee: Me, conversationId);

        var found = await _queries.GetByConversationAsync("message", conversationId);
        Assert.NotNull(found);
        Assert.Equal(oppId, found.Id);

        Assert.Null(await _queries.GetByConversationAsync("message", Guid.NewGuid()));
        Assert.Null(await _queries.GetByConversationAsync("nope", conversationId));
    }

    private async Task<Guid> SeedCustomerAsync()
    {
        var id = Guid.NewGuid();
        _db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = id,
            DisplayName = "Khách",
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed",
        });
        await _db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedStageAsync()
    {
        var id = Guid.NewGuid();
        _db.CrmOpportunityStages.Add(new CrmOpportunityStageModel
        {
            Id = id,
            Name = "Mới",
            Kind = CrmOpportunityStageKind.Open,
            SortOrder = 1,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed",
        });
        await _db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedOpportunityAsync(
        Guid customerId,
        Guid stageId,
        CrmOpportunityStatus status,
        bool archived,
        Guid assignee,
        Guid? conversationId = null)
    {
        var id = Guid.NewGuid();
        _db.CrmOpportunities.Add(new CrmOpportunityModel
        {
            Id = id,
            CrmCustomerId = customerId,
            Title = "Cơ hội",
            StageId = stageId,
            Status = status,
            IsArchived = archived,
            AssigneeUserId = assignee,
            PageConversationId = conversationId,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed",
        });
        await _db.SaveChangesAsync();
        return id;
    }

    private sealed class StubUser(Guid id) : IUserContext
    {
        public Guid? GetCurrentUserId() => id;
        public string? GetCurrentUserName() => "me";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }
}
