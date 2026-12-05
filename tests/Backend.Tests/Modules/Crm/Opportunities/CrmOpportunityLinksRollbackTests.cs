using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Crm.Opportunities;

public sealed class CrmOpportunityLinksRollbackTests : IDisposable
{
    private readonly PostgresTestDatabase _database;
    private readonly ServiceProvider _services;
    private bool _failNoteSave;

    public CrmOpportunityLinksRollbackTests()
    {
        _database = PostgresTestDatabase.Create();
        var services = new ServiceCollection();
        services.AddSingleton<IUserContext>(new StubUser());
        services.AddDbContext<AppDbContext>(o => o
            .UseNpgsql(_database.ConnectionString)
            .AddInterceptors(new FailNoteInterceptor(this)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddCrmCustomers();
        services.AddScoped<CrmCustomerCareService>();
        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task AddNote_CallerSaveFails_WritesNoNote_LeavesActivity()
    {
        var activity = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var (customerId, opportunityId) = await SeedAsync(activity);
        _failNoteSave = true;
        await using (var scope = _services.CreateAsyncScope())
        {
            var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => care.AddNoteAsync(
                customerId,
                new CreateCrmCustomerNoteRequest { Body = "ghi chú", CrmOpportunityId = opportunityId },
                CancellationToken.None));
        }
        _failNoteSave = false;

        await using var db = new AppDbContext(_database.Options);
        Assert.False(await db.CrmCustomerNotes.AnyAsync(x => x.CrmCustomerId == customerId));
        var opp = await db.CrmOpportunities.SingleAsync(x => x.Id == opportunityId);
        Assert.Equal(activity, opp.LastActivityAtUtc);
    }

    private async Task<(Guid CustomerId, Guid OpportunityId)> SeedAsync(DateTime activity)
    {
        await using var db = new AppDbContext(_database.Options);
        var customerId = Guid.NewGuid();
        var opportunityId = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = customerId,
            DisplayName = "Khách",
            CreatedAt = activity,
            CreatedBy = "seed"
        });
        db.CrmOpportunities.Add(new CrmOpportunityModel
        {
            Id = opportunityId,
            CrmCustomerId = customerId,
            Title = "Cơ hội",
            StageId = CrmOpportunityStageIds.Moi,
            Status = CrmOpportunityStatus.Open,
            LastActivityAtUtc = activity,
            CreatedAt = activity,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return (customerId, opportunityId);
    }

    public void Dispose()
    {
        _services.Dispose();
        _database.Dispose();
    }

    private sealed class StubUser : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Parse("10000000-0000-0000-0000-000000000011");
        public string? GetCurrentUserName() => "tester";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    private sealed class FailNoteInterceptor(CrmOpportunityLinksRollbackTests owner) : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (owner._failNoteSave
                && eventData.Context!.ChangeTracker.Entries<CrmCustomerNoteModel>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("lưu ghi chú lỗi (giả lập)");
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
            => ValueTask.FromResult(SavingChanges(eventData, result));
    }
}
