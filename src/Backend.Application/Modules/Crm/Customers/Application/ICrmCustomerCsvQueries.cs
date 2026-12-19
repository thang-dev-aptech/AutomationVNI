namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerCsvQueries
{
    Task<List<CustomerCsvPhone>> ListExistingPhonesAsync(CancellationToken ct);
    Task<List<CustomerCsvExportRow>> ListExportRowsAsync(CancellationToken ct);
}

public sealed record CustomerCsvPhone(Guid Id, string? PhoneE164);

public sealed record CustomerCsvExportRow(Guid Id, string DisplayName, string? PhoneE164, DateTime CreatedAt, IReadOnlyList<string> Tags, IReadOnlyList<string> ZaloChannels, IReadOnlyList<string> ZaloNames, DateTime? LastMessageAt);
