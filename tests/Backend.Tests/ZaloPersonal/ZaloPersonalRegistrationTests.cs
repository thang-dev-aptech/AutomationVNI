using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalRegistrationTests
{
    [Fact]
    public async Task Disabled_ReturnsNotFoundAndRegistersNoWorker()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ZaloPersonal:Enabled"] = "false" });
        builder.Services.AddZaloPersonal(builder.Configuration);
        await using var app = builder.Build();
        app.UseMiddleware<ZaloPersonalRouteGuardMiddleware>();
        app.MapGet("/api/zalo-personal/{**path}", () => "must not run");
        await app.StartAsync();

        using var client = app.GetTestClient();
        var response = await client.GetAsync("/api/zalo-personal/accounts");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(app.Services.GetServices<IHostedService>(), worker =>
            worker.GetType().Namespace?.Contains("ZaloPersonal", StringComparison.Ordinal) == true);
    }
}
