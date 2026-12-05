namespace Backend.Shared.Notification;

public interface ITelegramClient
{
    Task<int?> SendMessageAsync(
        long chatId, string text, IReadOnlyList<TelegramButton>? buttons = null,
        CancellationToken ct = default);

    Task<int?> SendKeyboardAsync(
        long chatId, string text, IReadOnlyList<IReadOnlyList<TelegramButton>>? rows,
        CancellationToken ct = default);

    Task<int?> SendPhotoAsync(
        long chatId, string photoUrl, string caption,
        IReadOnlyList<IReadOnlyList<TelegramButton>>? rows, CancellationToken ct = default);

    Task EditMessageAsync(
        long chatId, int messageId, string text,
        IReadOnlyList<IReadOnlyList<TelegramButton>>? rows = null, CancellationToken ct = default);
}
