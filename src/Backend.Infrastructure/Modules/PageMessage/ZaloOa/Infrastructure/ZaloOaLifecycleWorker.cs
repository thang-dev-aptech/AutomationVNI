using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaLifecycleWorker(IServiceScopeFactory scopes, IOptions<ZaloOaOptions> options,
    TimeProvider clock, ILogger<ZaloOaLifecycleWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (options.Value.Enabled)
                {
                    using var scope = scopes.CreateScope();
                    var oauth = scope.ServiceProvider.GetRequiredService<IZaloOaOAuthService>();
                    if (oauth.IsAvailable)
                    {
                        await oauth.RefreshDueTokensAsync(stoppingToken);
                        await oauth.CleanupStatesAsync(stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Zalo lifecycle sweep failed safely ({FailureType})", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
