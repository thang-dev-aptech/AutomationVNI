using System.Threading.Channels;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Hosting;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaProfileRefreshQueue
{
    private readonly Channel<ZaloOaProfileRefreshRequest> _requests = Channel.CreateBounded<ZaloOaProfileRefreshRequest>(
        new BoundedChannelOptions(128) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });

    public bool TryQueue(ZaloOaProfileRefreshRequest request) => _requests.Writer.TryWrite(request);
    public IAsyncEnumerable<ZaloOaProfileRefreshRequest> ReadAllAsync(CancellationToken ct)
        => _requests.Reader.ReadAllAsync(ct);
}

public sealed class ZaloOaProfileRefreshWorker(ZaloOaProfileRefreshQueue queue,
    IServiceScopeFactory scopes, ILogger<ZaloOaProfileRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var request in queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ZaloOaWebhookProcessor>()
                        .RefreshProfileAsync(request, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    logger.LogWarning("Zalo profile refresh failed ({FailureType})", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
