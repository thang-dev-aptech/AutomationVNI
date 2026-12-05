namespace Backend.Shared.Notification;

/// <summary>Một nút bấm dưới tin nhắn. <paramref name="Data"/> quay lại trong callback_query.</summary>
public sealed record TelegramButton(string Text, string Data);

/// <summary>Một update đã bóc sẵn — gộp message thường và callback từ nút bấm về một dạng.</summary>
public sealed record TelegramUpdate(
    long UpdateId, long ChatId, string Text, int? MessageId, string? CallbackQueryId);
