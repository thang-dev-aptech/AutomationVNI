using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Api;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Application;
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
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ZaloOa:Enabled"] = "false" });
        builder.Services.AddZaloOa(builder.Configuration);
        await using var app = builder.Build();
        app.Configuration["ZaloOa:Enabled"] = "false";
        app.UseMiddleware<ZaloOaRouteGuardMiddleware>();
        app.MapGet("/api/zalo-oa/{**path}", () => "should not execute");
        await app.StartAsync();

        using var client = app.GetTestClient();
        var response = await client.GetAsync("/api/zalo-oa/status");
        var callback = await client.GetAsync("/api/zalo-oa/callback?code=hidden&state=hidden&oa_id=1");

        Assert.True(response.StatusCode == System.Net.HttpStatusCode.NotFound,
            await response.Content.ReadAsStringAsync());
        Assert.Equal(System.Net.HttpStatusCode.NotFound, callback.StatusCode);
        Assert.False(app.Services.GetRequiredService<IOptions<ZaloOaOptions>>().Value.Enabled);
        Assert.Null(app.Services.GetService<IPageMessageReplyPolicy>());
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType?.Name.Contains("ZaloOa", StringComparison.Ordinal) == true);
        Assert.Null(app.Services.GetService<IHttpClientFactory>());
    }

    [Fact]
    public void Enabled_RegistersPolicyAndOAuthNetworkClientAndLifecycleWorker()
    {
        var services = new ServiceCollection();
        var configuration = Configuration(enabled: true);

        services.AddZaloOa(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IOptions<ZaloOaOptions>>().Value.Enabled);
        Assert.IsType<PageMessageReplyPolicy>(provider.GetRequiredService<IPageMessageReplyPolicy>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => service is ZaloOaLifecycleWorker);
        Assert.NotNull(provider.GetService<IHttpClientFactory>());
    }

    private static IConfiguration Configuration(bool enabled)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ZaloOa:Enabled"] = enabled.ToString(),
                ["ZaloOa:AppId"] = "test-app",
                ["ZaloOa:AppSecret"] = "test-secret",
                ["ZaloOa:CallbackUrl"] = "https://api.test/api/zalo-oa/callback",
                ["ZaloOa:AuthorizationUrl"] = "https://oauth.test/permission",
                ["ZaloOa:FrontendResultUrl"] = "https://app.test/settings/channels",
                ["ZaloOa:KeyRingPath"] = "/tmp/zalo-oa-test-key-ring",
            })
            .Build();
}
