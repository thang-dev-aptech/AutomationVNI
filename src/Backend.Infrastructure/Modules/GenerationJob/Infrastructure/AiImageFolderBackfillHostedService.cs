using Backend.Modules.GenerationJob.Application;

namespace Backend.Modules.GenerationJob.Infrastructure;

public sealed class AiImageFolderBackfillHostedService(
    IServiceScopeFactory scopes,
    ILogger<AiImageFolderBackfillHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var backfill = scope.ServiceProvider.GetRequiredService<AiImageFolderBackfillService>();
            await backfill.RunAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Backfill folder Ảnh AI thất bại, app vẫn khởi động");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
