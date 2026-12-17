using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Hosting;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaWebhookWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ZaloOaWebhookWorker> logger, ZaloOaProfileRefreshQueue profileQueue) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastCleanup = DateTime.MinValue;
        var lastOutboundRecovery = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IZaloOaWebhookStore>();
                var now = clock.GetUtcNow().UtcDateTime;
                if (now - lastOutboundRecovery >= TimeSpan.FromSeconds(30))
                {
                    await scope.ServiceProvider.GetRequiredService<ZaloOaOutboundRecovery>().RunAsync(now, stoppingToken);
                    lastOutboundRecovery = now;
                }
                if (now - lastCleanup >= TimeSpan.FromHours(1))
                {
                    await store.CleanupAsync(now, stoppingToken);
                    lastCleanup = now;
                }

                var owner = Guid.NewGuid();
                var item = await store.ClaimNextAsync(now, owner, now.AddMinutes(2), stoppingToken);
                if (item is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken);
                    continue;
                }

                try
                {
                    var profileRequest = await scope.ServiceProvider.GetRequiredService<ZaloOaWebhookProcessor>()
                        .ProcessAsync(item, stoppingToken);
                    await store.CompleteAsync(item.Id, owner, ZaloOaWebhookStatus.Completed, stoppingToken);
                    if (profileRequest is not null) profileQueue.TryQueue(profileRequest);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    try { await store.AbandonAsync(item.Id, owner, CancellationToken.None); } catch { }
                    break;
                }
                catch (Exception ex)
                {
                    var retrySeconds = Math.Min(3600, 30 * Math.Pow(2, Math.Min(6, item.AttemptCount - 1)));
                    var permanent = ex is InvalidDataException or System.Text.Json.JsonException;
                    try { await store.FailAsync(item.Id, owner, item.AttemptCount,
                        permanent ? clock.GetUtcNow().UtcDateTime : clock.GetUtcNow().UtcDateTime.AddSeconds(retrySeconds),
                        permanent, ex.GetType().Name, stoppingToken); }
                    catch (Exception saveFailure)
                    {
                        logger.LogWarning("Zalo webhook event recovery failed ({FailureType})", saveFailure.GetType().Name);
                    }
                    logger.LogWarning("Zalo webhook event processing failed ({FailureType})", ex.GetType().Name);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning("Zalo webhook worker iteration failed ({FailureType})", ex.GetType().Name);
                try { await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }
}
