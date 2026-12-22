using System.Globalization;
using Backend.Modules.Crm.Customers.Domain;

namespace Backend.Modules.Crm.Customers.Application;

/// <summary>Một dòng khách do nơi khác đã đọc sẵn từ tệp (tiện ích Zalo đọc Excel ngay trên máy).</summary>
public sealed record CrmImportRow(int Line, string? Name, string? Phone, string? Note);

public sealed record CrmRowImportResult(int Created, int Existing, int Invalid, IReadOnlyList<Guid> CustomerIds);

/// <summary>Nhập khách từ các dòng đã đọc sẵn; dùng chung cách kiểm số và tạo khách với phần nhập CSV.</summary>
public partial class CrmCustomerCareService
{
    private const int ImportNameMax = 200;
    private const int ImportPhoneMax = 50;
    private const int ImportNoteMax = 5000;

    public async Task<List<CrmCsvPreviewRow>> PreviewRowsAsync(IReadOnlyList<CrmImportRow> source, CancellationToken ct = default)
    {
        var phones = await LoadImportPhonesAsync(ct);
        return source.Select(item => CheckImportRow(item, phones)).ToList();
    }

    /// <summary>
    /// Tạo khách mới cho số chưa có; số đã có thì trả khách cũ, giữ nguyên tên và ghi chú.
    /// Khoá nhập giữ tới hết giao dịch để hai lần bấm lưu cùng lúc không tạo hai khách cho một số.
    /// </summary>
    public async Task<CrmRowImportResult> CommitRowsAsync(
        IReadOnlyList<CrmImportRow> source, string auditAction, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.LockRowImportAsync(ct);
        var rows = await PreviewRowsAsync(source, ct);
        var ids = new List<Guid>();
        foreach (var row in rows)
        {
            if (row.Status == "create") ids.Add(StageImportedCustomer(row));
            else if (row.Status == "duplicate_phone") ids.Add(row.ExistingCustomerId!.Value);
        }
        var result = new CrmRowImportResult(
            rows.Count(r => r.Status == "create"),
            rows.Count(r => r.Status == "duplicate_phone"),
            rows.Count(r => r.Status == "invalid"), ids);
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(null, auditAction,
            $"created={result.Created};existing={result.Existing};invalid={result.Invalid}", ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static CrmCsvPreviewRow CheckImportRow(CrmImportRow item, ImportPhones phones)
    {
        var row = new CrmCsvPreviewRow
        {
            LineNumber = item.Line,
            DisplayName = Clean(item.Name),
            PhoneRaw = Clean(item.Phone),
            Note = Clean(item.Note) is { Length: > 0 } note ? note : null
        };
        if (row.PhoneRaw.Length == 0) return Invalid(row, "Thiếu số điện thoại");
        if (row.PhoneRaw.Length > ImportPhoneMax || !OnlyPhoneCharacters(row.PhoneRaw)) return Invalid(row, "Số điện thoại không hợp lệ");
        if (row.DisplayName.Length > ImportNameMax) return Invalid(row, $"Tên dài quá {ImportNameMax} ký tự");
        if (row.Note?.Length > ImportNoteMax) return Invalid(row, $"Ghi chú dài quá {ImportNoteMax} ký tự");
        phones.Classify(row);
        if (row.DisplayName.Length == 0 && row.PhoneE164 is { } e164) row.DisplayName = "0" + e164[3..];
        return row;

        // PostgreSQL không nhận ký tự NUL trong chuỗi.
        static string Clean(string? value) => (value ?? "").Replace("\0", "").Trim();
    }

    /// <summary>
    /// Ô chỉ gồm chữ số và dấu ngăn cách. Bộ chuẩn hoá bỏ mọi ký tự khác rồi ghép số lại, nên "09012345 ext 67"
    /// sẽ thành một số di động không ai có.
    /// </summary>
    private static bool OnlyPhoneCharacters(string value)
    {
        var digitSeen = false;
        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c)) digitSeen = true;
            else if (c == '+' && digitSeen) return false;
            else if (c is not ('+' or '.' or '(' or ')') && !char.IsWhiteSpace(c)
                && char.GetUnicodeCategory(c) is not (UnicodeCategory.DashPunctuation or UnicodeCategory.Format)) return false;
        }
        return true;
    }

    private static CrmCsvPreviewRow Invalid(CrmCsvPreviewRow row, string message)
    {
        row.Status = "invalid";
        row.Message = message;
        return row;
    }

    private Guid StageImportedCustomer(CrmCsvPreviewRow row)
    {
        var entity = new CrmCustomerModel
        {
            Id = Guid.NewGuid(),
            DisplayName = row.DisplayName,
            PhoneE164 = row.PhoneE164,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        store.StageCustomer(entity);
        if (!string.IsNullOrWhiteSpace(row.Note))
        {
            notesStore.StageNote(new CrmCustomerNoteModel
            {
                Id = Guid.NewGuid(),
                CrmCustomerId = entity.Id,
                Body = row.Note!,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userContext.GetCurrentUserName()
            });
        }
        return entity.Id;
    }

    private async Task<ImportPhones> LoadImportPhonesAsync(CancellationToken ct)
        => new((await csv.ListExistingPhonesAsync(ct))
            .Where(x => !string.IsNullOrWhiteSpace(x.PhoneE164))
            .GroupBy(x => x.PhoneE164!)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal));

    /// <summary>Phân loại một dòng theo số: tạo mới, số đã có trong CRM, trùng trong tệp hoặc sai.</summary>
    private sealed class ImportPhones(Dictionary<string, Guid> existing)
    {
        private readonly HashSet<string> _seenInFile = new(StringComparer.Ordinal);

        public void Classify(CrmCsvPreviewRow row)
        {
            row.Status = "create";
            if (string.IsNullOrWhiteSpace(row.PhoneRaw)) return;
            var e164 = VietnamesePhoneNormalizer.TryNormalize(row.PhoneRaw);
            if (e164 is null)
            {
                Invalid(row, "Số điện thoại không hợp lệ");
                return;
            }

            row.PhoneE164 = e164;
            if (!_seenInFile.Add(e164))
            {
                Invalid(row, "Trùng số trong file");
                return;
            }

            if (existing.TryGetValue(e164, out var existingId))
            {
                row.Status = "duplicate_phone";
                row.ExistingCustomerId = existingId;
                row.Message = "Số đã có — gợi ý gộp, không ghi đè";
            }
        }
    }
}
