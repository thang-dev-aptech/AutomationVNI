using System.Diagnostics;
using Backend.Data;
using Backend.Modules.Category;
using Backend.Modules.Post;
using Backend.Shared.Backup;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Backend.Tests.Data.Postgres;

public sealed class PostgresBackupTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Fact]
    public async Task BackupCanBeRestoredIntoAnEmptyDatabase()
    {
        var server = await PostgresTestDatabase.GetServerAsync();
        await using var source = new AppDbContext(database.Options);
        var id = Guid.NewGuid();
        source.Categories.Add(new CategoryModel
        {
            Id = id, Name = "Danh mục sao lưu", Slug = $"backup-{id:N}"
        });
        var postId = Guid.NewGuid();
        source.Posts.Add(new PostModel
        {
            Id = postId,
            Title = "Bài sao lưu",
            SocialChannelId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
        });
        await source.SaveChangesAsync();

        var directory = Directory.CreateTempSubdirectory("vni-pg-backup-");
        var remoteDump = $"/tmp/vni-{Guid.NewGuid():N}.dump";
        try
        {
            var backup = new ContainerBackupService(source, directory.FullName, server, remoteDump);
            var result = await backup.RunAsync();

            Assert.True(result.Ok, result.Error);
            Assert.EndsWith(".dump", result.Path);
            Assert.True(result.Bytes > 0);
            Assert.Equal(1, result.Articles);
            Assert.Single(backup.List());

            await using var restoredDatabase = await PostgresTestDatabase.CreateAsync(empty: true);
            var settings = new NpgsqlConnectionStringBuilder(restoredDatabase.ConnectionString);
            var restore = await server.ExecAsync([
                "pg_restore", "--exit-on-error", "--no-password", "--username", settings.Username!,
                "--dbname", settings.Database!, remoteDump
            ]);
            Assert.True(restore.ExitCode == 0, restore.Stderr);

            await using var restored = new AppDbContext(restoredDatabase.Options);
            Assert.Equal(await source.Categories.CountAsync(), await restored.Categories.CountAsync());
            Assert.Equal("Danh mục sao lưu", (await restored.Categories.SingleAsync(row => row.Id == id)).Name);
            Assert.Equal("Bài sao lưu", (await restored.Posts.SingleAsync(row => row.Id == postId)).Title);
        }
        finally
        {
            await server.ExecAsync(["rm", "-f", remoteDump]);
            directory.Delete(recursive: true);
        }
    }

    private sealed class ContainerBackupService(
        AppDbContext context, string directory, PostgreSqlContainer server, string remoteDump)
        : DatabaseBackupService(
            context,
            Options.Create(new DatabaseBackupOptions { OutputPath = directory, MinFreeDiskMb = 0 }),
            new TestEnvironment { ContentRootPath = directory },
            NullLogger<DatabaseBackupService>.Instance)
    {
        private readonly string? _connectionString = context.Database.GetConnectionString();

        // Chạy client cùng major với server, kể cả khi máy chạy test có pg_dump cũ.
        internal override async Task RunDumpAsync(ProcessStartInfo start, CancellationToken ct)
        {
            var args = start.ArgumentList.ToList();
            var settings = new NpgsqlConnectionStringBuilder(_connectionString);
            Assert.Equal(settings.Password, start.Environment["PGPASSWORD"]);
            Assert.DoesNotContain(settings.Password!, args);

            var fileArg = args.IndexOf("--file") + 1;
            var output = args[fileArg];
            args[fileArg] = remoteDump;
            args[args.IndexOf("--host") + 1] = "/var/run/postgresql";
            args[args.IndexOf("--port") + 1] = "5432";
            args.Insert(0, start.FileName);

            var dump = await server.ExecAsync(args, ct);
            Assert.True(dump.ExitCode == 0, dump.Stderr);
            await File.WriteAllBytesAsync(output, await server.ReadFileAsync(remoteDump, ct), ct);
        }
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Backend.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
