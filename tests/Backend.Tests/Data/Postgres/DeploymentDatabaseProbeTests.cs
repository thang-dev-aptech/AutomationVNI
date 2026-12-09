using System.Security.Cryptography;
using System.Text;
using Backend.Data;
using Backend.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace Backend.Tests.Data.Postgres;

public sealed class DeploymentDatabaseProbeTests
{
    [Fact]
    public async Task InitialProbeChecksDedicatedEmptyDatabaseWithoutCreatingTables()
    {
        await using var db = await PostgresTestDatabase.CreateAsync(empty: true);
        var databaseName = new NpgsqlConnectionStringBuilder(db.ConnectionString).Database!;
        var output = new StringWriter();

        Assert.Equal(0, await RunProbeAsync(db.ConnectionString, "EXPECTED_EMPTY_DATABASE", databaseName, output));
        Assert.Equal(1, await RunProbeAsync(ReadOnly(db.ConnectionString), "EXPECTED_EMPTY_DATABASE", databaseName, output));

        var wrongSchema = new NpgsqlConnectionStringBuilder(db.ConnectionString)
        {
            SearchPath = "pg_catalog,public"
        }.ConnectionString;
        Assert.Equal(1, await RunProbeAsync(wrongSchema, "EXPECTED_EMPTY_DATABASE", databaseName, output));

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM pg_catalog.pg_class WHERE relnamespace = 'public'::regnamespace", connection);
        Assert.Equal(0L, await count.ExecuteScalarAsync());

        await using var seed = new NpgsqlCommand("CREATE TABLE public.preview_existing_data (id int)", connection);
        await seed.ExecuteNonQueryAsync();

        Assert.Equal(1, await RunProbeAsync(db.ConnectionString, "EXPECTED_EMPTY_DATABASE", databaseName, output));
        Assert.Equal(1, await RunProbeAsync(db.ConnectionString, "EXPECTED_EMPTY_DATABASE", "other_preview", output));
        Assert.DoesNotContain(db.ConnectionString, output.ToString());
    }

    [Fact]
    public async Task UpgradeProbeRequiresMatchingConnectionAndSuccessfulQuery()
    {
        await using var db = await PostgresTestDatabase.CreateAsync(empty: true);
        var output = new StringWriter();

        Assert.Equal(0, await RunProbeAsync(db.ConnectionString, "EXPECTED_CONNECTION_DIGEST", Digest(db.ConnectionString), output));
        Assert.Equal(1, await RunProbeAsync(db.ConnectionString, "EXPECTED_CONNECTION_DIGEST", Digest("other"), output));

        var readOnly = ReadOnly(db.ConnectionString);
        Assert.Equal(1, await RunProbeAsync(readOnly, "EXPECTED_CONNECTION_DIGEST", Digest(readOnly), output));
        Assert.Contains("requires a writable session", output.ToString());

        var unreachable = new NpgsqlConnectionStringBuilder(db.ConnectionString)
        {
            Host = "127.0.0.1",
            Port = 1
        }.ConnectionString;
        Assert.Equal(1, await RunProbeAsync(unreachable, "EXPECTED_CONNECTION_DIGEST", Digest(unreachable), output));
        Assert.DoesNotContain(unreachable, output.ToString());
    }

    private static string ReadOnly(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Options = "-c default_transaction_read_only=on"
        }.ConnectionString;

    private static string Digest(string connectionString) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString)));

    private static Task<int> RunProbeAsync(string connectionString, string mode, string value, StringWriter output) =>
        DeploymentDatabaseProbe.RunAsync(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = "dev-only-placeholder-for-database-probe",
                ["ConnectionStrings:Default"] = connectionString,
                [mode] = value
            }).Build(), output);
}
