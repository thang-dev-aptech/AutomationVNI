namespace Backend.Shared.Storage;

internal static class FormFileStorageExtensions
{
    public static async Task<FileSaveResult> SaveFormFileAsync(
        this IFileStorageService storage, IFormFile? file, string folder, CancellationToken ct)
    {
        await using var source = file is { Length: not 0 } ? file.OpenReadStream() : null;
        return await storage.SaveAsync(
            source, file?.FileName ?? string.Empty, file?.ContentType, file?.Length ?? 0, folder, ct);
    }
}
