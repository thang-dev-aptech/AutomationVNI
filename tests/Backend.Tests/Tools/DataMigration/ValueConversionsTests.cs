using Backend.DataMigration;
using NpgsqlTypes;
using Xunit;

namespace Backend.Tests.Tools.DataMigration;

public sealed class ValueConversionsTests
{
    [Theory]
    [InlineData("a0b1c2d3-1234-5678-9abc-def012345678")]
    [InlineData("A0B1C2D3-1234-5678-9ABC-DEF012345678")]
    public void ConvertsGuidRegardlessOfCase(string value)
    {
        Assert.Equal(new Guid("a0b1c2d3-1234-5678-9abc-def012345678"),
            ValueConversions.Convert(value, NpgsqlDbType.Uuid));
    }

    [Theory]
    [InlineData(0L, false)]
    [InlineData(1L, true)]
    public void ConvertsSqliteIntegersToBooleans(long value, bool expected)
    {
        Assert.Equal(expected, ValueConversions.Convert(value, NpgsqlDbType.Boolean));
    }

    [Theory]
    [InlineData("2026-12-05 01:23:13", 0)]
    [InlineData("2026-12-05 01:23:13.1", 1000000)]
    [InlineData("2026-12-05 01:23:13.1234567", 1234567)]
    [InlineData("2026-12-05 08:23:13+07:00", 0)]
    [InlineData("2026-12-05 08:23:13.1234567+07:00", 1234567)]
    [InlineData("2026-12-04 23:23:13.1234567-02:00", 1234567)]
    [InlineData("2026-12-05T01:23:13.1234567Z", 1234567)]
    public void ConvertsSqliteTimestampsToUtc(string value, int fractionalTicks)
    {
        var converted = Assert.IsType<DateTime>(ValueConversions.Convert(value, NpgsqlDbType.TimestampTz));
        Assert.Equal(DateTimeKind.Utc, converted.Kind);
        Assert.Equal(new DateTime(2026, 12, 5, 1, 23, 13, DateTimeKind.Utc).AddTicks(fractionalTicks), converted);
    }

    [Fact]
    public void PreservesBlobAndNull()
    {
        byte[] bytes = [0, 255, 42];
        Assert.Same(bytes, ValueConversions.Convert(bytes, NpgsqlDbType.Bytea));
        Assert.Null(ValueConversions.Convert(null, NpgsqlDbType.Uuid));
        Assert.Null(ValueConversions.Convert(DBNull.Value, NpgsqlDbType.TimestampTz));
    }
}
