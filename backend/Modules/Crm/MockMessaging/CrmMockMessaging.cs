using System.Text.Json;
using System.Threading.Channels;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Microsoft.Extensions.Options;

namespace Backend.Modules.Crm.MockMessaging;

/// <summary>
/// Cấu hình Messenger giả cho môi trường demo/test (section "CrmMockMessaging").
/// TẠM THỜI: chỉ để thử luồng gửi/nhận khi chưa có Fanpage thật. Mặc định tắt.
/// </summary>
public class CrmMockMessagingOptions
{
    public bool Enabled { get; set; }

    /// <summary>Khách "trả lời" sau bao nhiêu giây kể từ lúc nhân viên gửi.</summary>
    public int ReplyDelaySeconds { get; set; } = 4;

    /// <summary>Tắt thì gửi giả vẫn thành công nhưng khách không tự trả lời.</summary>
    public bool AutoReply { get; set; } = true;
}

public record CrmMockIncoming(Guid ConversationId, string? Text, TimeSpan Delay);

/// <summary>
/// Messenger giả: gửi không gọi Graph API, và tạo tin khách đến bằng webhook giả đi qua đúng
/// <see cref="PageMessageService.IngestMetaWebhookAsync"/> (unread, mở lại hội thoại, liên kết hồ sơ như thật).
///
/// An toàn: chỉ áp cho kênh KHÔNG gắn kết nối Meta thật (SocialConnectionId null — kênh nhập tay/dữ liệu mẫu).
/// Kênh kết nối qua OAuth vẫn gửi thật qua Graph kể cả khi bật cờ.
/// </summary>
public class CrmMockMessagingService(
    IOptions<CrmMockMessagingOptions> options,
    ILogger<CrmMockMessagingService> logger)
{
    private readonly Channel<CrmMockIncoming> queue = Channel.CreateUnbounded<CrmMockIncoming>();

    public bool Enabled => options.Value.Enabled;

    public ChannelReader<CrmMockIncoming> Reader => queue.Reader;

    public bool AppliesTo(SocialChannelModel channel)
        => options.Value.Enabled && channel.SocialConnectionId is null;

    /// <summary>Gửi giả: không gọi mạng, trả mã tin giả; xếp lịch khách trả lời nếu bật AutoReply.</summary>
    public SendPageMessageResult FakeSend(Guid conversationId, string recipientId, string text)
    {
        var messageId = $"mock_out_{Guid.NewGuid():N}";
        logger.LogInformation("CRM mock messaging: gửi giả hội thoại {ConversationId} ({Length} ký tự)",
            conversationId, text.Length);
        if (options.Value.AutoReply)
        {
            queue.Writer.TryWrite(new CrmMockIncoming(
                conversationId,
                ReplyFor(text),
                TimeSpan.FromSeconds(Math.Clamp(options.Value.ReplyDelaySeconds, 0, 120))));
        }
        return new SendPageMessageResult { Success = true, MessageId = messageId, RecipientId = recipientId };
    }

    /// <summary>Xếp một tin khách đến (nội dung null = chọn câu mẫu ngẫu nhiên).</summary>
    public void EnqueueIncoming(Guid conversationId, string? text, TimeSpan delay)
        => queue.Writer.TryWrite(new CrmMockIncoming(conversationId, text, delay));

    /// <summary>Payload giống webhook Messenger của Meta cho một tin khách gửi tới Page.</summary>
    public static JsonElement BuildWebhookPayload(string pageId, string participantId, string text, DateTime sentAtUtc)
    {
        var ms = new DateTimeOffset(DateTime.SpecifyKind(sentAtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var payload = new
        {
            @object = "page",
            entry = new[]
            {
                new
                {
                    id = pageId,
                    time = ms,
                    messaging = new[]
                    {
                        new
                        {
                            sender = new { id = participantId },
                            recipient = new { id = pageId },
                            timestamp = ms,
                            message = new { mid = $"mock_in_{Guid.NewGuid():N}", text },
                        },
                    },
                },
            },
        };
        return JsonSerializer.SerializeToElement(payload);
    }

    private static readonly string[] Generic =
    [
        "Dạ em cảm ơn ạ, cho em hỏi thêm lớp gần nhất khai giảng khi nào ạ?",
        "Vâng ạ, em muốn học online buổi tối được không ạ?",
        "Dạ em hiểu rồi ạ. Bên mình có hỗ trợ trả góp học phí không ạ?",
        "Ok ad, em gửi số điện thoại để bên mình gọi tư vấn nhé: 09xx xxx xxx",
        "Cho em xin lịch học chi tiết với ạ.",
        "Dạ em cảm ơn, để em bàn với gia đình rồi báo lại ạ.",
    ];

    /// <summary>Câu trả lời mẫu theo từ khoá trong tin nhân viên vừa gửi.</summary>
    public static string ReplyFor(string sent)
    {
        var s = (sent ?? string.Empty).ToLowerInvariant();
        if (s.Contains("học phí") || s.Contains("giá") || s.Contains("phí"))
            return "Dạ học phí như vậy có bao gồm tài liệu và lệ phí thi chưa ạ?";
        if (s.Contains("lịch") || s.Contains("khai giảng") || s.Contains("thời gian"))
            return "Dạ lịch đó em đi học được ạ. Em đăng ký giữ chỗ luôn được không ạ?";
        if (s.Contains("số điện thoại") || s.Contains("sđt") || s.Contains("liên hệ"))
            return "Dạ số của em là 0912 345 678, tên em là khách demo ạ.";
        if (s.Contains("đăng ký") || s.Contains("chuyển khoản") || s.Contains("thanh toán"))
            return "Em chuyển khoản xong rồi ạ, ad kiểm tra giúp em với nhé.";
        return Generic[Random.Shared.Next(Generic.Length)];
    }
}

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
