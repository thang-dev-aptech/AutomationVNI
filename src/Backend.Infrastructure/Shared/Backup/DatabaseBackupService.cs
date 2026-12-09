using System.Data;
using System.Diagnostics;
using Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Backend.Shared.Backup;

/// <summary>Tạo bản sao PostgreSQL ở định dạng custom archive của pg_dump.</summary>
public class DatabaseBackupService(
    AppDbContext context,
    IOptions<DatabaseBackupOptions> options,
    IWebHostEnvironment env,
    ILogger<DatabaseBackupService> logger)
{
    private DatabaseBackupOptions Opt => options.Value;

    private string OutputRoot => Path.IsPathRooted(Opt.OutputPath)
        ? Opt.OutputPath
        : Path.Combine(env.ContentRootPath, Opt.OutputPath);

    /// <summary>
    /// Sao lưu ngay. KHÔNG BAO GIỜ ném — sao lưu hỏng không được phép làm sập worker hay
    /// request đang gọi nó. Trả về lý do trong <see cref="BackupResult.Error"/>.
    /// </summary>
    public async Task<BackupResult> RunAsync(CancellationToken ct = default)
    {
        if (!Opt.Enabled)
            return new BackupResult(false, null, 0, 0, "DatabaseBackup:Enabled đang tắt", 0);

        string? tmp = null;
        try
        {
            Directory.CreateDirectory(OutputRoot);

            var free = FreeDiskMb(OutputRoot);
            if (free is not null && free < Opt.MinFreeDiskMb)
                return new BackupResult(false, null, 0, 0,
                    $"Ổ chỉ còn {free}MB, dưới ngưỡng {Opt.MinFreeDiskMb}MB — bỏ lượt sao lưu này", 0);

            var stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
            var target = Path.Combine(OutputRoot, $"vni_automation-{stamp}.dump");
            tmp = $"{target}.{Guid.NewGuid():N}.tmp";

            var articles = await DumpSnapshotAsync(tmp, ct);
            File.Move(tmp, target, overwrite: true);

            var bytes = new FileInfo(target).Length;
            var kept = Prune();

            logger.LogInformation(
                "Sao lưu CSDL xong: {Path} · {Mb:F1}MB · {N} tin · giữ {Kept} bản",
                target, bytes / 1024.0 / 1024.0, articles, kept);

            return new BackupResult(true, target, bytes, articles, null, kept);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sao lưu CSDL hỏng");
            return new BackupResult(false, null, 0, 0, ex.Message, 0);
        }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); }
                catch (IOException ex) { logger.LogWarning(ex, "Không xoá được file sao lưu tạm"); }
                catch (UnauthorizedAccessException ex) { logger.LogWarning(ex, "Không xoá được file sao lưu tạm"); }
            }
        }
    }

    private async Task<int> DumpSnapshotAsync(string output, CancellationToken ct)
    {
        var settings = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString());
        await using var conn = new NpgsqlConnection(settings.ConnectionString);
        await conn.OpenAsync(ct);
        await using var transaction = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using var command = conn.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = "SET TRANSACTION READ ONLY";
        await command.ExecuteNonQueryAsync(ct);
        command.CommandText = "SELECT pg_export_snapshot()";
        var snapshot = (string)(await command.ExecuteScalarAsync(ct))!;
        // Keep the historical articles result field meaningful: CrawledArticles was dropped
        // with ContentCrawl (decision 3e3690ad), so Posts now proves the dump contains data.
        command.CommandText = "SELECT COUNT(*) FROM \"Posts\"";
        var articles = Convert.ToInt32(await command.ExecuteScalarAsync(ct));

        var start = new ProcessStartInfo("pg_dump")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        string[] args = [
            "-Fc", "--no-password", "--host", settings.Host!, "--port", settings.Port.ToString(),
            "--username", settings.Username!, "--dbname", settings.Database ?? settings.Username!,
            "--snapshot", snapshot, "--file", output
        ];
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        if (settings.Password is not null)
            start.Environment["PGPASSWORD"] = settings.Password;
        start.Environment["PGSSLMODE"] = settings.SslMode switch
        {
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => settings.SslMode.ToString().ToLowerInvariant()
        };
        if (settings.RootCertificate is not null)
            start.Environment["PGSSLROOTCERT"] = settings.RootCertificate;

        await RunDumpAsync(start, ct);
        return articles;
    }

    internal virtual async Task RunDumpAsync(ProcessStartInfo start, CancellationToken ct)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Không chạy được pg_dump.");
        var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync();
            throw;
        }
        finally
        {
            await drainErrors;
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"pg_dump thất bại (exit {process.ExitCode}).");
    }

    /// <summary>Xoá bản cũ, giữ <c>KeepCount</c> bản mới nhất. Trả về số bản còn lại.</summary>
    private int Prune()
    {
        var files = new DirectoryInfo(OutputRoot)
            .GetFiles("vni_automation-*.dump")
            .OrderByDescending(f => f.Name)
            .ToList();

        foreach (var old in files.Skip(Math.Max(1, Opt.KeepCount)))
        {
            try { old.Delete(); logger.LogInformation("Xoá bản sao cũ {Name}", old.Name); }
            catch (Exception ex) { logger.LogWarning(ex, "Không xoá được {Name}", old.Name); }
        }

        return Math.Min(files.Count, Math.Max(1, Opt.KeepCount));
    }

    public IReadOnlyList<(string Name, long Bytes, DateTime At)> List()
    {
        if (!Directory.Exists(OutputRoot)) return [];
        return new DirectoryInfo(OutputRoot)
            .GetFiles("vni_automation-*.dump")
            .OrderByDescending(f => f.Name)
            .Select(f => (f.Name, f.Length, f.LastWriteTime))
            .ToList();
    }

    private static long? FreeDiskMb(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace / 1024 / 1024; }
        catch { return null; }
    }
}
