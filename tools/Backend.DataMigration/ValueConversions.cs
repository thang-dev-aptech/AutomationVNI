using System.Globalization;
using NpgsqlTypes;

namespace Backend.DataMigration;

internal static class ValueConversions
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static object? Convert(object? sqliteValue, NpgsqlDbType target)
    {
        if (sqliteValue is null or DBNull)
            return null;

        return target switch
        {
            NpgsqlDbType.Uuid => Guid.Parse((string)sqliteValue),
            NpgsqlDbType.Boolean => sqliteValue switch
            {
                0L => false,
                1L => true,
                _ => throw new FormatException("Expected SQLite boolean 0 or 1.")
            },
            NpgsqlDbType.TimestampTz => DateTimeOffset.Parse((string)sqliteValue, Invariant,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces).UtcDateTime,
            NpgsqlDbType.Bytea => (byte[])sqliteValue,
            NpgsqlDbType.Text or NpgsqlDbType.Varchar => (string)sqliteValue,
            NpgsqlDbType.Smallint => checked((short)(long)sqliteValue),
            NpgsqlDbType.Integer => checked((int)(long)sqliteValue),
            NpgsqlDbType.Bigint => (long)sqliteValue,
            NpgsqlDbType.Real => System.Convert.ToSingle(sqliteValue, Invariant),
            NpgsqlDbType.Double => System.Convert.ToDouble(sqliteValue, Invariant),
            NpgsqlDbType.Numeric => System.Convert.ToDecimal(sqliteValue, Invariant),
            _ => throw new NotSupportedException("Unsupported PostgreSQL column type.")
        };
    }

    public static object? ForCopy(object? sqliteValue, NpgsqlDbType target)
    {
        var value = Convert(sqliteValue, target);
        // PostgreSQL timestamps have microsecond precision. Normalize once before hashing and writing.
        return value is DateTime date ? date.AddTicks(-(date.Ticks % TimeSpan.TicksPerMicrosecond)) : value;
    }
}
