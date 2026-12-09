using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaRegistrationTests
{
    [Fact]
    public async Task DefaultOff_LeavesWebhookRouteAbsentAndRegistersNoZaloPolicyWorkerOrHttpClient()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(Backend.Modules.PageMessage.PageMessageController).Assembly);
        builder.Services.AddZaloOa(builder.Configuration);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = app.GetTestClient();
        var response = await client.GetAsync("/api/zalo/webhook");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(app.Services.GetRequiredService<IOptions<ZaloOaOptions>>().Value.Enabled);
        Assert.Null(app.Services.GetService<IPageMessageReplyPolicy>());
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType?.Name.Contains("ZaloOa", StringComparison.Ordinal) == true);
        Assert.Null(app.Services.GetService<IHttpClientFactory>());
    }

    [Fact]
    public void Enabled_RegistersPolicyOnly_NoNetworkClientOrWorkerIsStartedInT2()
    {
        var services = new ServiceCollection();
        var configuration = Configuration(enabled: true);

        services.AddZaloOa(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IOptions<ZaloOaOptions>>().Value.Enabled);
        Assert.IsType<PageMessageReplyPolicy>(provider.GetRequiredService<IPageMessageReplyPolicy>());
        Assert.Empty(provider.GetServices<IHostedService>());
        Assert.Null(provider.GetService<IHttpClientFactory>());
    }

    private static IConfiguration Configuration(bool enabled)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ZaloOa:Enabled"] = enabled.ToString(),
            })
            .Build();
}
