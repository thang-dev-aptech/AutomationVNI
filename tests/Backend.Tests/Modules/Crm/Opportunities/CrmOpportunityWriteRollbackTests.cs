using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Shared.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Crm.Opportunities;

public sealed class CrmOpportunityWriteRollbackTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;
    private string? _failAuditAction;

    public CrmOpportunityWriteRollbackTests()
    {
        _connection = new SqliteConnection($"Data Source=file:opp-write-{Guid.NewGuid():N}?mode=memory&cache=shared");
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
    public async Task Update_AuditFails_KeepsFields_WritesNoOppUpdate()
    {
        var created = await CreateAsync("Giữ nguyên", 10m);
        _failAuditAction = "OppUpdate";
        await using (var scope = _services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmOpportunityService>();
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => service.UpdateAsync(created.Id, new UpdateCrmOpportunityRequest
            {
                Title = "Đã sửa",
                ExpectedValue = 99m
            }, CancellationToken.None));
        }
        _failAuditAction = null;

        await using var db = NewContext();
        var row = await db.CrmOpportunities.SingleAsync(x => x.Id == created.Id);
        Assert.Equal(created.StageId, row.StageId);
        Assert.Equal("Giữ nguyên", row.Title);
        Assert.Equal(10m, row.ExpectedValue);
        Assert.False(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "OppUpdate"));
    }

    [Fact]
    public async Task MoveStage_AuditFails_KeepsStageStatusAndClosedAt_WritesNoAudit()
    {
        var created = await CreateAsync("Chưa chuyển", 0m);
        _failAuditAction = "OppMoveStage";
        await using (var scope = _services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmOpportunityService>();
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => service.MoveStageAsync(created.Id, new MoveCrmOpportunityStageRequest
            {
                StageId = CrmOpportunityStageIds.DuDieuKien
            }, CancellationToken.None));
        }
        _failAuditAction = null;

        await using var db = NewContext();
        var row = await db.CrmOpportunities.SingleAsync(x => x.Id == created.Id);
        Assert.Equal(created.StageId, row.StageId);
        Assert.Equal(created.Status, row.Status);
        Assert.Equal(created.ClosedAtUtc, row.ClosedAtUtc);
        Assert.False(await db.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == created.CrmCustomerId && x.ActionType == "OppMoveStage"));
    }

    private async Task<CrmOpportunityDetailResponse> CreateAsync(string title, decimal expected)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customerId = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = customerId,
            DisplayName = title,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<CrmOpportunityService>();
        return await service.CreateAsync(new CreateCrmOpportunityRequest
        {
            CrmCustomerId = customerId,
            Title = title,
            ExpectedValue = expected
        }, CancellationToken.None);
    }

    private AppDbContext NewContext()
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private sealed class StubUser : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Parse("10000000-0000-0000-0000-000000000010");
        public string? GetCurrentUserName() => "tester";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    private sealed class FailAuditInterceptor(CrmOpportunityWriteRollbackTests owner) : SaveChangesInterceptor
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
