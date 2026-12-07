using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Backend.DataMigration;

internal sealed record VerificationReport(
    IReadOnlyList<TableVerification> Tables,
    IReadOnlyList<DroppedSourceColumn> DroppedSourceColumns,
    IReadOnlyList<DroppedSourceTable> DroppedSourceTables,
    IReadOnlyList<TargetOnlyColumn> TargetOnlyColumns,
    IReadOnlyList<NormalizedTextColumn> NormalizedTextColumns)
{
    public bool Matched => Tables.All(table => table.Matched);

    public async Task WriteAsync(string path)
    {
        // An existing file could be the input database itself, including through a link.
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(file, this, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        });
    }
}

internal sealed record TableVerification(string Table, TableDigest Source, TableDigest Target)
{
    public bool Matched => Source == Target;
}

internal sealed record TableDigest(long Rows, string Checksum);
internal sealed record DroppedSourceColumn(string Table, string Column, long NonNullRows);
internal sealed record DroppedSourceTable(string Table, long Rows, IReadOnlyList<DroppedSourceColumn> Columns);
internal sealed record TargetOnlyColumn(string Table, string Column);
internal sealed record NormalizedTextColumn(string Table, string Column, long Rows);

internal sealed class TableChecksum : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private long _rows;

    // The caller streams rows in primary-key order and uses the same column order on both sides.
    public void AppendRow(object?[] values)
    {
        foreach (var value in values)
        {
            var bytes = value switch
            {
                null or DBNull => null,
                byte[] blob => blob,
                string text => Encoding.UTF8.GetBytes(text),
                decimal number => Format(number, "G29"),
                DateTime date => Format(date, "O"),
                double number => Format(number, "R"),
                float number => Format(number, "R"),
                IFormattable formattable => Format(formattable, null),
                _ => Encoding.UTF8.GetBytes(value.ToString()!)
            };
            AppendValue(bytes);
        }

        _rows++;
    }

    private static byte[] Format(IFormattable value, string? format) =>
        Encoding.UTF8.GetBytes(value.ToString(format, CultureInfo.InvariantCulture));

    private void AppendValue(byte[]? bytes)
    {
        // Frame every value so NULL, empty bytes, and adjacent values have distinct encodings.
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes?.Length ?? -1);
        _hash.AppendData(length);
        if (bytes is not null)
            _hash.AppendData(bytes);
    }

    public TableDigest Complete() => new(_rows, Convert.ToHexStringLower(_hash.GetHashAndReset()));

    public void Dispose() => _hash.Dispose();
}
