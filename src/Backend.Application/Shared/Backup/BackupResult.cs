namespace Backend.Shared.Backup;

public sealed record BackupResult(
    bool Ok, string? Path, long Bytes, int Articles, string? Error, int Kept);
