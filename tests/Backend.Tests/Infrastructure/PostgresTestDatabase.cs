using Backend.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Backend.Tests.Infrastructure;

/// <summary>Mỗi fixture dùng một database riêng sao từ migration nền trên một container chung.</summary>
public sealed class PostgresTestDatabase : IAsyncLifetime, IDisposable, IAsyncDisposable
{
    private const string TemplateName = "vni_template";
    private static readonly Lazy<Task<PostgreSqlContainer>> Server =
        new(() => Task.Run(StartServerAsync));

    private readonly string _name = $"t_{Guid.NewGuid():N}";
    private string? _connectionString;

    public string ConnectionString => _connectionString
        ?? throw new InvalidOperationException("Database test chưa được khởi tạo.");

    public DbContextOptions<AppDbContext> Options =>
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options;

    // Các test xUnit cũ dựng host hoặc DbContext trong constructor đồng bộ.
    internal static PostgresTestDatabase Create() =>
        Task.Run(() => CreateAsync()).GetAwaiter().GetResult();

    internal static async Task<PostgresTestDatabase> CreateAsync(bool empty = false)
    {
        var db = new PostgresTestDatabase();
        await db.CreateDatabaseAsync(empty ? "TEMPLATE template0" : $"TEMPLATE {TemplateName}");
        return db;
    }

    internal static async Task<PostgresTestDatabase> CreateWithCLocaleAsync()
    {
        var db = new PostgresTestDatabase();
        await db.CreateDatabaseAsync("TEMPLATE template0 ENCODING 'UTF8' LOCALE_PROVIDER libc LOCALE 'C'");
        return db;
    }

    public Task InitializeAsync() => CreateDatabaseAsync($"TEMPLATE {TemplateName}");

    private async Task CreateDatabaseAsync(string databaseOptions)
    {
        var server = await Server.Value;
        await ExecuteAdminAsync(server, $"CREATE DATABASE {_name} {databaseOptions}");
        _connectionString = new NpgsqlConnectionStringBuilder(server.GetConnectionString())
        {
            Database = _name
        }.ConnectionString;
    }

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = new PostgreSqlBuilder("postgres:19")
            .WithDatabase("postgres")
            .WithUsername("vni_test")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .Build();
        try
        {
            await server.StartAsync();
            await ExecuteAdminAsync(server, $"CREATE DATABASE {TemplateName}");
            var template = new NpgsqlConnectionStringBuilder(server.GetConnectionString())
            {
                Database = TemplateName,
                Pooling = false
            };
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(template.ConnectionString).Options);
            await db.Database.MigrateAsync();
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    internal static Task<PostgreSqlContainer> GetServerAsync() => Server.Value;

    public void Dispose() => Task.Run(DisposeAsync).GetAwaiter().GetResult();

    public async Task DisposeAsync()
    {
        if (_connectionString is null)
            return;

        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
        await ExecuteAdminAsync(await Server.Value, $"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
        _connectionString = null;
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());
}
