using System.Net;
using Backend.Modules.PageMessage.ZaloOa.Api;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaWebhookKestrelTests
{
    [Fact]
    public async Task QueuePersistenceFailureReturns503()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.Configure<ZaloOaOptions>(options => options.Enabled = true);
        builder.Services.AddSingleton<IZaloOaWebhookReceiver, FailingWebhookReceiver>();
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaWebhookController).Assembly);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(addresses.Addresses)) };
            using var response = await client.PostAsync("/api/zalo-oa/webhook", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KestrelReturns413WhenWebhookBodyExceedsLimit(bool chunked)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.Configure<ZaloOaOptions>(options => options.Enabled = true);
        builder.Services.AddSingleton<IZaloOaWebhookReceiver, AvailableWebhookReceiver>();
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaWebhookController).Assembly);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            var address = Assert.Single(addresses.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            var bytes = new byte[256 * 1024 + 1];
            using HttpContent content = chunked
                ? new StreamContent(new MemoryStream(bytes))
                : new ByteArrayContent(bytes);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook") { Content = content };
            if (chunked) request.Headers.TransferEncodingChunked = true;

            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class AvailableWebhookReceiver : IZaloOaWebhookReceiver
    {
        public bool IsAvailable => true;
        public Task<ZaloOaWebhookReceiveResult> ReceiveAsync(ReadOnlyMemory<byte> originalBody, string? signature,
            CancellationToken ct) => Task.FromResult(ZaloOaWebhookReceiveResult.Accepted);
    }

    private sealed class FailingWebhookReceiver : IZaloOaWebhookReceiver
    {
        public bool IsAvailable => true;
        public Task<ZaloOaWebhookReceiveResult> ReceiveAsync(ReadOnlyMemory<byte> originalBody, string? signature,
            CancellationToken ct) => throw new InvalidOperationException("queue persistence failed");
    }
}
