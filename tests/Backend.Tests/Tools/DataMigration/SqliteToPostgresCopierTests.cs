using System.Security.Cryptography;
using System.Text.Json;
using Backend.Data;
using Backend.DataMigration;
using Backend.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Backend.Tests.Tools.DataMigration;

public sealed class SqliteToPostgresCopierTests
{
    [Fact]
    public async Task RefusesPopulatedTargetBeforeCopying()
    {
        using var source = new SourceFile();
        await source.CreateAsync("""
            CREATE TABLE "Sample" ("Id" INTEGER PRIMARY KEY);
            INSERT INTO "Sample" VALUES (1);
            """);
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await ExecuteAsync(postgres, """
            CREATE TABLE "Sample" ("Id" integer PRIMARY KEY);
            INSERT INTO "Sample" VALUES (2);
            """);

        Assert.Equal(2, await source.CopyAsync(target));
        Assert.False(File.Exists(source.Report));
        await using var row = new NpgsqlCommand("""SELECT "Id" FROM "Sample" """, postgres);
        Assert.Equal(2, await row.ExecuteScalarAsync());
    }

    [Fact]
    public async Task RefusesWrongLatestMigrationBeforeConnectingToTarget()
    {
        using var source = new SourceFile();
        await source.CreateAsync("""
            INSERT INTO "__EFMigrationsHistory" VALUES ('20990101000000_Newer');
            """);

        Assert.Equal(3, await source.CopyAsync("Host=unused.invalid"));
        Assert.False(File.Exists(source.Report));
    }

    [Fact]
    public async Task RefusesUnexpectedPostgresOnlyTableWhenSqliteSourceIsMissingIt()
    {
        using var source = new SourceFile();
        await source.CreateAsync("");
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await MarkBaselineAsync(target, postgres);
        await ExecuteAsync(postgres, "CREATE TABLE \"Posts\" (\"Id\" integer PRIMARY KEY)");

        var error = await Assert.ThrowsAsync<MigrationException>(() => source.CopyAsync(target));
        Assert.Contains("Posts", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(source.Report));
    }

    [Fact]
    public async Task AllowsOnlyTheExplicitPostgresOnlyTables()
    {
        using var source = new SourceFile();
        await source.CreateAsync("");
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await MarkBaselineAsync(target, postgres);
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaOAuthStates\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaTokens\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaWebhookEvents\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaGroupMembers\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaVerifiedInteractions\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"UserManagementAudits\" (\"Id\" uuid PRIMARY KEY)");
        await ExecuteAsync(postgres, "CREATE TABLE \"ZaloOaOutboundAttempts\" (\"Id\" uuid PRIMARY KEY)");

        Assert.Equal(0, await source.CopyAsync(target));
        Assert.True(File.Exists(source.Report));
    }

    [Fact]
    public async Task CopiesSharedColumnsWithForeignKeysDefaultsAndIdentitySequence()
    {
        using var source = new SourceFile();
        await source.CreateAsync("""
            CREATE TABLE "Parent" ("Id" INTEGER PRIMARY KEY, "Legacy" TEXT);
            CREATE TABLE "AChild" ("Id" TEXT PRIMARY KEY, "ParentId" INTEGER, "Occurred" TEXT, "Payload" BLOB);
            CREATE TABLE "LegacyTable" ("Value" TEXT);
            CREATE TABLE "ApiLogs" ("Id" INTEGER PRIMARY KEY, "RequestPayload" TEXT, "ResponsePayload" TEXT);
            INSERT INTO "Parent" VALUES (9, 'legacy'), (20, NULL);
            INSERT INTO "AChild" VALUES
                ('A0B1C2D3-1234-5678-9ABC-DEF012345678', 20, '2026-12-05 08:23:13.1234567+07:00', X'00FF'),
                ('1ab2c3d4-1234-5678-9abc-def012345678', 9, '2026-12-05 01:23:13', NULL);
            INSERT INTO "LegacyTable" VALUES ('legacy'), (NULL);
            INSERT INTO "ApiLogs" VALUES (1, 'before' || char(0) || 'after', 'unchanged');
            """);
        var before = source.Checksum();
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await MarkBaselineAsync(target, postgres);
        await ExecuteAsync(postgres, """
            CREATE TABLE "Parent" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "TargetDefault" text NOT NULL DEFAULT 'default');
            CREATE TABLE "AChild" ("Id" uuid PRIMARY KEY, "ParentId" integer REFERENCES "Parent" ("Id"),
                "Occurred" timestamptz NOT NULL, "Payload" bytea);
            CREATE TABLE "ApiLogs" ("Id" integer PRIMARY KEY, "RequestPayload" text, "ResponsePayload" text);
            """);

        using var diagnostics = new StringWriter();
        Assert.Equal(0, await source.CopyAsync(target.ConnectionString, diagnostics));
        Assert.Equal(before, source.Checksum());
        Assert.Contains("Warning:", diagnostics.ToString(), StringComparison.Ordinal);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(source.Report));
        var report = json.RootElement;
        Assert.True(report.GetProperty("matched").GetBoolean());
        Assert.Equal(3, report.GetProperty("tables").GetArrayLength());
        var droppedColumn = Assert.Single(report.GetProperty("droppedSourceColumns").EnumerateArray());
        Assert.Equal("Legacy", droppedColumn.GetProperty("column").GetString());
        Assert.Equal(1, droppedColumn.GetProperty("nonNullRows").GetInt64());
        var droppedTable = Assert.Single(report.GetProperty("droppedSourceTables").EnumerateArray());
        Assert.Equal(2, droppedTable.GetProperty("rows").GetInt64());
        Assert.Equal(1, Assert.Single(droppedTable.GetProperty("columns").EnumerateArray()).GetProperty("nonNullRows").GetInt64());
        Assert.Equal("TargetDefault", Assert.Single(report.GetProperty("targetOnlyColumns").EnumerateArray()).GetProperty("column").GetString());
        var normalized = Assert.Single(report.GetProperty("normalizedTextColumns").EnumerateArray());
        Assert.Equal("RequestPayload", normalized.GetProperty("column").GetString());
        Assert.Equal(1, normalized.GetProperty("rows").GetInt64());
        await using var payload = new NpgsqlCommand("""SELECT "RequestPayload" FROM "ApiLogs" """, postgres);
        Assert.Equal(@"before\u0000after", await payload.ExecuteScalarAsync());
        await using var defaults = new NpgsqlCommand("""SELECT count(*) FROM "Parent" WHERE "TargetDefault" = 'default' """, postgres);
        Assert.Equal(2L, await defaults.ExecuteScalarAsync());
        await using var next = new NpgsqlCommand("""INSERT INTO "Parent" DEFAULT VALUES RETURNING "Id" """, postgres);
        Assert.Equal(21, await next.ExecuteScalarAsync());
        Assert.Equal(2, await source.CopyAsync(target));
    }

    [Fact]
    public async Task ReportsMismatchAndRollsBackEveryTableWhenTargetRoundsData()
    {
        using var source = new SourceFile();
        await source.CreateAsync("""
            CREATE TABLE "Earlier" ("Id" INTEGER PRIMARY KEY);
            CREATE TABLE "Later" ("Id" INTEGER PRIMARY KEY, "Amount" TEXT);
            INSERT INTO "Earlier" VALUES (1);
            INSERT INTO "Later" VALUES (1, '1.234');
            """);
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await MarkBaselineAsync(target, postgres);
        await ExecuteAsync(postgres, """
            CREATE TABLE "Earlier" ("Id" integer PRIMARY KEY);
            CREATE TABLE "Later" ("Id" integer PRIMARY KEY, "Amount" numeric(18,2));
            """);

        Assert.Equal(4, await source.CopyAsync(target));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(source.Report));
        Assert.False(json.RootElement.GetProperty("matched").GetBoolean());
        var tables = json.RootElement.GetProperty("tables");
        Assert.True(tables[0].GetProperty("matched").GetBoolean());
        Assert.False(tables[1].GetProperty("matched").GetBoolean());
        await using var rows = new NpgsqlCommand("""SELECT (SELECT count(*) FROM "Earlier") + (SELECT count(*) FROM "Later")""",
            postgres);
        Assert.Equal(0L, await rows.ExecuteScalarAsync());
    }

    [Fact]
    public async Task RefusesAmbiguousNullEscapeInLegacyPayload()
    {
        using var source = new SourceFile();
        await source.CreateAsync("""
            CREATE TABLE "ApiLogs" ("Id" INTEGER PRIMARY KEY, "RequestPayload" TEXT);
            INSERT INTO "ApiLogs" VALUES (1, 'a' || char(0) || 'b'), (2, 'a\u0000b');
            """);
        await using var target = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var postgres = new NpgsqlConnection(target.ConnectionString);
        await postgres.OpenAsync();
        await MarkBaselineAsync(target, postgres);
        await ExecuteAsync(postgres, """CREATE TABLE "ApiLogs" ("Id" integer PRIMARY KEY, "RequestPayload" text)""");

        var error = await Assert.ThrowsAsync<MigrationException>(() => source.CopyAsync(target));
        Assert.Contains("ApiLogs", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(source.Report));
        await using var rows = new NpgsqlCommand("""SELECT count(*) FROM "ApiLogs" """, postgres);
        Assert.Equal(0L, await rows.ExecuteScalarAsync());
    }

    private static async Task MarkBaselineAsync(PostgresTestDatabase target, NpgsqlConnection postgres)
    {
        await using var db = new AppDbContext(target.Options);
        var migration = Assert.Single(db.Database.GetMigrations(),
            id => id.EndsWith("_PostgresBaseline", StringComparison.Ordinal));
        await ExecuteAsync(postgres, """CREATE TABLE "__EFMigrationsHistory" ("MigrationId" text PRIMARY KEY)""");
        await using var command = new NpgsqlCommand("""INSERT INTO "__EFMigrationsHistory" VALUES (@migration)""", postgres);
        command.Parameters.AddWithValue("migration", migration);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(NpgsqlConnection postgres, string sql)
    {
        await using var command = new NpgsqlCommand(sql, postgres);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class SourceFile : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("data-migration-").FullName;
        public string Report => Path.Combine(_directory, "report.json");
        private string Database => Path.Combine(_directory, "source.db");

        public byte[] Checksum() => SHA256.HashData(File.ReadAllBytes(Database));

        public async Task CreateAsync(string sql)
        {
            var options = new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false };
            await using var sqlite = new SqliteConnection(options.ToString());
            await sqlite.OpenAsync();
            await using var command = sqlite.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE "__EFMigrationsHistory" ("MigrationId" TEXT PRIMARY KEY);
                INSERT INTO "__EFMigrationsHistory" VALUES ('{SqliteToPostgresCopier.ExpectedSqliteMigration}');
                INSERT INTO "__EFMigrationsHistory" VALUES ('20261002043943_ExtraLegacyMigration');
                {sql}
                """;
            await command.ExecuteNonQueryAsync();
        }

        public Task<int> CopyAsync(PostgresTestDatabase target) => CopyAsync(target.ConnectionString);

        public Task<int> CopyAsync(string connectionString, TextWriter? diagnostics = null) =>
            SqliteToPostgresCopier.CopyAsync(Database, connectionString, Report, diagnostics ?? TextWriter.Null);

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
