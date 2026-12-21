using System.Data.Common;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Crm;

public sealed class CrmCustomerCsvExportTests
{
    [Fact]
    public async Task Export_NoQueryPerCustomer()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var counter = new QueryCounter();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString).AddInterceptors(counter));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddCrmCustomers();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var query = scope.ServiceProvider.GetRequiredService<ICrmCustomerCsvQueries>();
        var tag = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.CrmTags.Add(new CrmTagModel { Id = tag, Name = "A", CreatedAt = now });
        db.SocialChannels.Add(new SocialChannelModel { Id = channel, Platform = SocialPlatform.Zalo, PageName = "K", ExternalPageId = "csv-test", AccessToken = "test", CreatedAt = now });
        void AddCustomer(int i)
        {
            var id = Guid.NewGuid();
            var external = $"customer-{i}";
            db.CrmCustomers.Add(new CrmCustomerModel { Id = id, DisplayName = external, CreatedAt = now });
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = id, CrmTagId = tag, CreatedAt = now });
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = id, SocialChannelId = channel, Platform = SocialPlatform.Zalo, ExternalId = external, CreatedAt = now });
            db.PageConversations.Add(new PageConversationModel { Id = Guid.NewGuid(), SocialChannelId = channel, ParticipantExternalId = external, ExternalConversationId = external, LastMessageAt = now, CreatedAt = now });
        }
        AddCustomer(0);
        await db.SaveChangesAsync();
        counter.Count = 0;
        Assert.Single(await query.ListExportRowsAsync(default));
        var one = counter.Count;
        for (var i = 1; i < 200; i++) AddCustomer(i);
        await db.SaveChangesAsync();
        counter.Count = 0;
        Assert.Equal(200, (await query.ListExportRowsAsync(default)).Count);
        Assert.Equal(one, counter.Count);
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Count { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
