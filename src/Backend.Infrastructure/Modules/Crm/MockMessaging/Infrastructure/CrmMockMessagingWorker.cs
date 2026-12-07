using Backend.Modules.Crm.MockMessaging.Application;

namespace Backend.Modules.Crm.MockMessaging.Infrastructure;

/// <summary>Lấy tin khách giả từ hàng đợi, chờ đủ độ trễ rồi đưa qua luồng nhận webhook thật.</summary>
public class CrmMockMessagingWorker(
    CrmMockMessagingService mock,
    IServiceScopeFactory scopeFactory,
    ILogger<CrmMockMessagingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!mock.Enabled) return;
        logger.LogWarning("CRM mock messaging ĐANG BẬT: kênh không gắn kết nối Meta sẽ gửi/nhận tin giả.");

        await foreach (var job in mock.Reader.ReadAllAsync(ct))
        {
            // Mỗi tin chờ độc lập để tin trễ dài không chặn tin sau.
            _ = Task.Run(async () =>
            {
                try
                {
                    if (job.Delay > TimeSpan.Zero) await Task.Delay(job.Delay, ct);
                    await DeliverAsync(job, ct);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    logger.LogError(ex, "CRM mock messaging: không tạo được tin khách cho {ConversationId}", job.ConversationId);
                }
            }, ct);
        }
    }

    private async Task DeliverAsync(CrmMockIncoming job, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CrmMockIncomingService>();
        await service.IngestMockCustomerMessageAsync(job.ConversationId, job.Text, ct);
    }
}
