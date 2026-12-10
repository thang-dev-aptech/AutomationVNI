using System.Text;
using Backend.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace Backend.DataMigration;

internal sealed class MigrationException(string message, Exception? inner = null) : Exception(message, inner);

internal static class SqliteToPostgresCopier
{
    public const string ExpectedSqliteMigration = "20261205012313_AddCrmQuickReply";
    private const string HistoryTable = "__EFMigrationsHistory";
    private const string EscapedNull = @"\u0000";

    public static async Task<int> CopyAsync(string sourcePath, string connectionString, string reportPath, TextWriter diagnostics)
    {
        var sourceOptions = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(sourcePath),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        await using var source = new SqliteConnection(sourceOptions.ConnectionString);
        await source.OpenAsync();
        // Sort SQLite keys the same way PostgreSQL sorts UUIDs and strings under its C collation.
        source.CreateFunction<string, byte[]>("migration_uuid_key",
            value => Encoding.UTF8.GetBytes(Guid.Parse(value).ToString("D")), isDeterministic: true);
        source.CreateFunction<string, byte[]>("migration_text_key", Encoding.UTF8.GetBytes, isDeterministic: true);
        await using var snapshot = source.BeginTransaction(deferred: true);
        var sourceTables = await ReadSourceSchemaAsync(snapshot);
        if (!sourceTables.TryGetValue(HistoryTable, out var historyColumns)
            || !historyColumns.Contains("MigrationId", StringComparer.Ordinal)
            || !Equals(await LatestSourceMigrationAsync(snapshot), ExpectedSqliteMigration))
        {
            await diagnostics.WriteLineAsync("Source is missing the expected latest SQLite migration.");
            return 3;
        }

        var targetOptions = new NpgsqlConnectionStringBuilder(connectionString)
        {
            SearchPath = "public",
            Pooling = false,
            IncludeErrorDetail = false,
            LogParameters = false,
            CommandTimeout = 0
        };
        await using var postgres = new NpgsqlConnection(targetOptions.ConnectionString);
        await postgres.OpenAsync();
        await using var transaction = await postgres.BeginTransactionAsync();
        // Serialize cutover tools even when the destination has no relations to lock yet.
        await ExecuteAsync(transaction, "SELECT pg_advisory_xact_lock(904045739926104631)");
        var existingTables = await ReadTargetTableNamesAsync(transaction);
        if (await TargetHasDataAsync(transaction, existingTables))
        {
            await diagnostics.WriteLineAsync("Target is not empty.");
            return 2;
        }

        var appliedBaseline = await ApplyBaselineAsync(transaction,
            existingTables.Contains(new TableName("public", HistoryTable)));
        var targetTables = await ReadTargetSchemaAsync(transaction);
        var report = await DescribeSchemaDifferencesAsync(snapshot, sourceTables, targetTables);
        // Only the explicitly-listed Zalo and user-management audit tables are PostgreSQL-only after the SQLite baseline.
        // Any other target-only table means the source is stale or incomplete and must fail closed.
        var knownPostgresOnly = new HashSet<string>(StringComparer.Ordinal)
        {
            "ZaloOaOAuthStates", "ZaloOaTokens", "ZaloOaWebhookEvents",
            "ZaloOaGroupMembers", "ZaloOaVerifiedInteractions", "ZaloOaOutboundAttempts",
            "UserManagementAudits"
        };
        var unexpectedTargetOnly = targetTables.Keys.Where(name => name != HistoryTable
                && !sourceTables.ContainsKey(name) && !knownPostgresOnly.Contains(name))
            .Order(StringComparer.Ordinal).ToArray();
        if (unexpectedTargetOnly.Length > 0)
            throw new MigrationException($"SQLite source is missing PostgreSQL target table(s): {string.Join(", ", unexpectedTargetOnly)}.");

        var tables = await OrderByDependenciesAsync(transaction, targetTables.Keys
            .Where(name => name != HistoryTable && sourceTables.ContainsKey(name)).ToArray());
        if (appliedBaseline && tables.Count > 0)
        {
            // The initial migration inserts reference rows. The entire SQLite dataset replaces them.
            var tableList = string.Join(", ", tables.Select(PublicTable));
            await ExecuteAsync(transaction, $"TRUNCATE TABLE {tableList}");
        }

        var mappings = tables.Select(table => MapTable(table, sourceTables, targetTables[table])).ToArray();
        var normalizedText = await FindLogPayloadsToNormalizeAsync(snapshot, mappings);
        var escapedColumns = normalizedText.Select(column => (column.Table, column.Column)).ToHashSet();
        var sourceDigests = new Dictionary<string, TableDigest>(StringComparer.Ordinal);
        foreach (var mapping in mappings)
            sourceDigests[mapping.Table] = await CopyTableAsync(snapshot, transaction, mapping, escapedColumns);

        var verifiedTables = new List<TableVerification>();
        foreach (var mapping in mappings)
            verifiedTables.Add(new TableVerification(mapping.Table, sourceDigests[mapping.Table],
                await VerifyTableAsync(transaction, mapping)));

        var verification = new VerificationReport(verifiedTables, report.DroppedSourceColumns,
            report.DroppedSourceTables, report.TargetOnlyColumns, normalizedText);
        if (verification.DroppedSourceColumns.Count > 0 || verification.DroppedSourceTables.Count > 0)
            await diagnostics.WriteLineAsync(
                $"Warning: {verification.DroppedSourceColumns.Count} source-only column(s) on shared tables and " +
                $"{verification.DroppedSourceTables.Count} source-only table(s). See the JSON report.");
        if (normalizedText.Count > 0)
            await diagnostics.WriteLineAsync("Warning: escaped NUL characters in API log payloads. See the JSON report.");

        await verification.WriteAsync(reportPath);
        if (!verification.Matched)
        {
            await diagnostics.WriteLineAsync("Verification failed. See the JSON report.");
            return 4;
        }

        foreach (var table in tables)
            await ResetSequencesAsync(transaction, table, targetTables[table]);
        await transaction.CommitAsync();
        return 0;
    }

    private static async Task<object?> LatestSourceMigrationAsync(SqliteTransaction snapshot)
    {
        await using var command = SourceCommand(snapshot, $"""
            SELECT "MigrationId" FROM main.{Identifier(HistoryTable)}
            ORDER BY "MigrationId" COLLATE BINARY DESC LIMIT 1
            """);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<Dictionary<string, string[]>> ReadSourceSchemaAsync(SqliteTransaction snapshot)
    {
        await using var command = SourceCommand(snapshot, """
            SELECT s.name, c.name
            FROM main.sqlite_schema AS s JOIN pragma_table_xinfo(s.name, 'main') AS c
            WHERE s.type = 'table'
            ORDER BY s.name COLLATE BINARY, c.cid
            """);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            if (!tables.TryGetValue(table, out var columns))
                tables.Add(table, columns = []);
            columns.Add(reader.GetString(1));
        }

        return tables.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    private static async Task<List<TableName>> ReadTargetTableNamesAsync(NpgsqlTransaction transaction)
    {
        await using var command = TargetCommand(transaction, """
            SELECT n.nspname, c.relname
            FROM pg_catalog.pg_class AS c
            JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p', 'f')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND n.nspname !~ '^pg_(toast|temp)'
            ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
            """);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new List<TableName>();
        while (await reader.ReadAsync())
            tables.Add(new TableName(reader.GetString(0), reader.GetString(1)));
        return tables;
    }

    private static async Task<bool> TargetHasDataAsync(NpgsqlTransaction transaction, List<TableName> tables)
    {
        var candidates = tables.Where(table => table != new TableName("public", HistoryTable)).ToArray();
        if (candidates.Length > 0)
        {
            var tableList = string.Join(", ", candidates.Select(table => table.Quoted));
            await ExecuteAsync(transaction, $"LOCK TABLE {tableList} IN SHARE ROW EXCLUSIVE MODE");
        }

        foreach (var table in candidates)
        {
            await using var command = TargetCommand(transaction, $"SELECT EXISTS (SELECT 1 FROM {table.Quoted})");
            if (await command.ExecuteScalarAsync() is true)
                return true;
        }

        return false;
    }

    private static async Task<bool> ApplyBaselineAsync(NpgsqlTransaction transaction, bool hasHistoryTable)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(transaction.Connection!).Options);
        var baseline = db.Database.GetMigrations()
            .Single(id => id.EndsWith("_PostgresBaseline", StringComparison.Ordinal));
        if (hasHistoryTable)
        {
            await using var command = TargetCommand(transaction,
                $"SELECT \"MigrationId\" FROM {PublicTable(HistoryTable)}");
            await using var reader = await command.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                if (reader.GetString(0) != baseline || await reader.ReadAsync())
                    throw new MigrationException("Target migration history differs from the PostgreSQL baseline.");
                return false;
            }
        }

        // Import and baseline (including its seeds and history) must roll back together.
        var script = db.GetService<IMigrator>().GenerateScript(toMigration: baseline,
            options: MigrationsSqlGenerationOptions.NoTransactions);
        await ExecuteAsync(transaction, script);
        return true;
    }

    private static async Task<Dictionary<string, List<TargetColumn>>> ReadTargetSchemaAsync(NpgsqlTransaction transaction)
    {
        await using var command = TargetCommand(transaction, """
            SELECT c.relname, a.attname, t.typname, array_position(pk.conkey, a.attnum),
                   pg_catalog.pg_get_serial_sequence(pg_catalog.format('%I.%I', n.nspname, c.relname), a.attname)
            FROM pg_catalog.pg_class AS c
            JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_attribute AS a ON a.attrelid = c.oid
            JOIN pg_catalog.pg_type AS t ON t.oid = a.atttypid
            LEFT JOIN pg_catalog.pg_constraint AS pk ON pk.conrelid = c.oid AND pk.contype = 'p'
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p')
              AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY c.relname COLLATE "C", a.attnum
            """);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new Dictionary<string, List<TargetColumn>>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            if (!tables.TryGetValue(table, out var columns))
                tables.Add(table, columns = []);
            columns.Add(new TargetColumn(reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return tables;
    }

    private static async Task<List<string>> OrderByDependenciesAsync(NpgsqlTransaction transaction, string[] tables)
    {
        await using var command = TargetCommand(transaction, """
            SELECT child.relname, parent.relname
            FROM pg_catalog.pg_constraint AS fk
            JOIN pg_catalog.pg_class AS child ON child.oid = fk.conrelid
            JOIN pg_catalog.pg_class AS parent ON parent.oid = fk.confrelid
            JOIN pg_catalog.pg_namespace AS n ON n.oid = child.relnamespace AND n.oid = parent.relnamespace
            WHERE fk.contype = 'f' AND n.nspname = 'public' AND child.oid <> parent.oid
            """);
        await using var reader = await command.ExecuteReaderAsync();
        var dependencies = tables.ToDictionary(table => table, _ => new List<string>(), StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            if (dependencies.TryGetValue(reader.GetString(0), out var parents)
                && dependencies.ContainsKey(reader.GetString(1)))
                parents.Add(reader.GetString(1));
        }

        var remaining = tables.ToList();
        var ordered = new List<string>(tables.Length);
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var next = remaining.FindIndex(table => dependencies[table].All(done.Contains));
            if (next < 0)
                throw new MigrationException("Target contains circular foreign-key dependencies.");
            var table = remaining[next];
            remaining.RemoveAt(next);
            ordered.Add(table);
            done.Add(table);
        }

        return ordered;
    }

    private static async Task<ReportBuilder> DescribeSchemaDifferencesAsync(SqliteTransaction snapshot,
        Dictionary<string, string[]> sourceTables, Dictionary<string, List<TargetColumn>> targetTables)
    {
        var report = new ReportBuilder();
        foreach (var (table, sourceColumns) in sourceTables)
        {
            if (!targetTables.TryGetValue(table, out var targetColumns))
            {
                var dropped = await CountDroppedColumnsAsync(snapshot, table, sourceColumns);
                report.DroppedSourceTables.Add(new DroppedSourceTable(table, dropped.Rows, dropped.Columns));
                continue;
            }

            var sourceOnly = sourceColumns.Except(targetColumns.Select(column => column.Name), StringComparer.Ordinal).ToArray();
            if (sourceOnly.Length > 0)
            {
                var dropped = await CountDroppedColumnsAsync(snapshot, table, sourceOnly);
                report.DroppedSourceColumns.AddRange(dropped.Columns);
            }

            report.TargetOnlyColumns.AddRange(targetColumns.Select(column => column.Name)
                .Except(sourceColumns, StringComparer.Ordinal).Select(column => new TargetOnlyColumn(table, column)));
        }

        return report;
    }

    private static async Task<(long Rows, DroppedSourceColumn[] Columns)> CountDroppedColumnsAsync(
        SqliteTransaction snapshot, string table, string[] columns)
    {
        var counts = string.Join(", ", columns.Select(column => $"count({Identifier(column)})"));
        await using var command = SourceCommand(snapshot, $"SELECT count(*), {counts} FROM main.{Identifier(table)}");
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        var result = new DroppedSourceColumn[columns.Length];
        for (var i = 0; i < columns.Length; i++)
            result[i] = new DroppedSourceColumn(table, columns[i], reader.GetInt64(i + 1));
        return (reader.GetInt64(0), result);
    }

    private static async Task<List<NormalizedTextColumn>> FindLogPayloadsToNormalizeAsync(
        SqliteTransaction snapshot, TableMapping[] mappings)
    {
        var result = new List<NormalizedTextColumn>();
        var logs = mappings.SingleOrDefault(mapping => mapping.Table == "ApiLogs");
        if (logs is null)
            return result;

        // Legacy payloads can contain binary HTTP bodies decoded as text. PostgreSQL text rejects NUL.
        foreach (var column in logs.Columns.Where(column => column.Name is "RequestPayload" or "ResponsePayload"))
        {
            var name = Identifier(column.Name);
            await using var command = SourceCommand(snapshot, $"""
                SELECT count(*) FILTER (WHERE instr({name}, char(0)) > 0),
                       count(*) FILTER (WHERE instr({name}, $escape) > 0)
                FROM main."ApiLogs"
                """);
            command.Parameters.AddWithValue("$escape", EscapedNull);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            var rows = reader.GetInt64(0);
            if (rows == 0)
                continue;
            if (reader.GetInt64(1) != 0)
                throw new MigrationException($"Cannot escape NUL losslessly in \"ApiLogs\".{name}.");
            result.Add(new NormalizedTextColumn(logs.Table, column.Name, rows));
        }

        return result;
    }

    private static TableMapping MapTable(string table, Dictionary<string, string[]> sourceTables,
        List<TargetColumn> targetColumns)
    {
        if (!sourceTables.TryGetValue(table, out var sourceColumns))
            throw new MigrationException($"Missing source table {Identifier(table)}.");

        var columns = targetColumns.Where(column => sourceColumns.Contains(column.Name, StringComparer.Ordinal)).ToArray();
        var keys = targetColumns.Where(column => column.PrimaryKeyOrder is not null).OrderBy(column => column.PrimaryKeyOrder)
            .ToArray();
        if (keys.Length == 0 || keys.Any(column => !columns.Contains(column)))
            throw new MigrationException($"Missing shared primary key for table {Identifier(table)}.");

        return new TableMapping(table, columns, string.Join(", ", columns.Select(column => Identifier(column.Name))),
            string.Join(", ", keys.Select(SqliteSortKey)), string.Join(", ", keys.Select(PostgresSortKey)));
    }

    private static async Task<TableDigest> VerifyTableAsync(NpgsqlTransaction transaction, TableMapping mapping)
    {
        using var checksum = new TableChecksum();
        var values = new object[mapping.Columns.Length];
        await using var command = TargetCommand(transaction,
            $"SELECT {mapping.Names} FROM {PublicTable(mapping.Table)} ORDER BY {mapping.TargetOrder}");
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            reader.GetValues(values);
            checksum.AppendRow(values);
        }

        return checksum.Complete();
    }

    private static async Task<TableDigest> CopyTableAsync(SqliteTransaction snapshot,
        NpgsqlTransaction transaction, TableMapping mapping, HashSet<(string Table, string Column)> escapedColumns)
    {
        try
        {
            return await ImportRowsAsync(snapshot, transaction, mapping, escapedColumns);
        }
        catch (Exception error) when (error is not MigrationException)
        {
            throw new MigrationException($"Copy failed for table {Identifier(mapping.Table)}.", error);
        }
    }

    private static async Task<TableDigest> ImportRowsAsync(SqliteTransaction snapshot,
        NpgsqlTransaction transaction, TableMapping mapping, HashSet<(string Table, string Column)> escapedColumns)
    {
        var (table, columns, names, sourceOrder, _) = mapping;
        var types = columns.Select(column => column.Type).ToArray();
        var escapes = columns.Select(column => escapedColumns.Contains((table, column.Name))).ToArray();
        using var checksum = new TableChecksum();
        var values = new object?[columns.Length];
        await using var command = SourceCommand(snapshot,
            $"SELECT {names} FROM main.{Identifier(table)} ORDER BY {sourceOrder}");
        await using var reader = await command.ExecuteReaderAsync();
        await using var importer = await transaction.Connection!.BeginBinaryImportAsync(
            $"COPY {PublicTable(table)} ({names}) FROM STDIN (FORMAT binary)");
        while (await reader.ReadAsync())
        {
            await importer.StartRowAsync();
            for (var i = 0; i < values.Length; i++)
            {
                try
                {
                    values[i] = ValueConversions.ForCopy(reader.GetValue(i), types[i]);
                }
                catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
                {
                    throw new MigrationException(
                        $"Cannot convert {Identifier(table)}.{Identifier(columns[i].Name)}.", error);
                }

                if (values[i] is string text && text.Contains('\0'))
                {
                    if (!escapes[i])
                        throw new MigrationException(
                            $"PostgreSQL text cannot store NUL in {Identifier(table)}.{Identifier(columns[i].Name)}.");
                    values[i] = text.Replace("\0", EscapedNull, StringComparison.Ordinal);
                }

                if (values[i] is { } value)
                    await importer.WriteAsync(value, types[i]);
                else
                    await importer.WriteNullAsync();
            }

            checksum.AppendRow(values);
        }

        await importer.CompleteAsync();
        return checksum.Complete();
    }

    private static async Task ResetSequencesAsync(NpgsqlTransaction transaction, string table, List<TargetColumn> columns)
    {
        foreach (var column in columns.Where(column => column.Sequence is not null))
        {
            await using var command = TargetCommand(transaction, $"""
                WITH imported AS (SELECT max({Identifier(column.Name)}) AS max_id FROM {PublicTable(table)})
                SELECT pg_catalog.setval(s.seqrelid, greatest(imported.max_id, s.seqstart),
                    coalesce(imported.max_id >= s.seqstart, false))
                FROM pg_catalog.pg_sequence AS s CROSS JOIN imported
                WHERE s.seqrelid = CAST(@sequence AS regclass)
                """);
            command.Parameters.AddWithValue("sequence", column.Sequence!);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static string SqliteSortKey(TargetColumn column)
    {
        var name = Identifier(column.Name);
        return column.Type switch
        {
            NpgsqlDbType.Uuid => $"migration_uuid_key({name})",
            NpgsqlDbType.Text or NpgsqlDbType.Varchar => $"migration_text_key({name})",
            NpgsqlDbType.Smallint or NpgsqlDbType.Integer or NpgsqlDbType.Bigint or NpgsqlDbType.Bytea => name,
            _ => throw new MigrationException($"Unsupported primary key type for column {name}.")
        };
    }

    private static string PostgresSortKey(TargetColumn column) =>
        column.Type is NpgsqlDbType.Text or NpgsqlDbType.Varchar
            ? $"{Identifier(column.Name)} COLLATE \"C\""
            : Identifier(column.Name);

    private static string Identifier(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    private static string PublicTable(string name) => new TableName("public", name).Quoted;

    private static SqliteCommand SourceCommand(SqliteTransaction snapshot, string sql) =>
        new(sql, snapshot.Connection, snapshot);

    private static NpgsqlCommand TargetCommand(NpgsqlTransaction transaction, string sql) =>
        new(sql, transaction.Connection, transaction);

    private static async Task ExecuteAsync(NpgsqlTransaction transaction, string sql)
    {
        await using var command = TargetCommand(transaction, sql);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record TableName(string Schema, string Name)
    {
        public string Quoted => $"{Identifier(Schema)}.{Identifier(Name)}";
    }

    private sealed record TableMapping(string Table, TargetColumn[] Columns, string Names,
        string SourceOrder, string TargetOrder);

    private sealed record TargetColumn(string Name, string PostgresType, int? PrimaryKeyOrder, string? Sequence)
    {
        public NpgsqlDbType Type => PostgresType switch
        {
            "uuid" => NpgsqlDbType.Uuid,
            "bool" => NpgsqlDbType.Boolean,
            "timestamptz" => NpgsqlDbType.TimestampTz,
            "bytea" => NpgsqlDbType.Bytea,
            "text" => NpgsqlDbType.Text,
            "varchar" => NpgsqlDbType.Varchar,
            "int2" => NpgsqlDbType.Smallint,
            "int4" => NpgsqlDbType.Integer,
            "int8" => NpgsqlDbType.Bigint,
            "float4" => NpgsqlDbType.Real,
            "float8" => NpgsqlDbType.Double,
            "numeric" => NpgsqlDbType.Numeric,
            _ => throw new MigrationException($"Unsupported PostgreSQL type for column {Identifier(Name)}.")
        };
    }

    private sealed class ReportBuilder
    {
        public List<DroppedSourceColumn> DroppedSourceColumns { get; } = [];
        public List<DroppedSourceTable> DroppedSourceTables { get; } = [];
        public List<TargetOnlyColumn> TargetOnlyColumns { get; } = [];
    }
}
