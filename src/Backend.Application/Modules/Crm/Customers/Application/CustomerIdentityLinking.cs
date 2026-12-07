using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.Crm.Customers.Application;

public interface ICustomerIdentityStore
{
    Task<CrmCustomerIdentityModel?> FindIdentityAsync(SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct);
    Task<CrmCustomerModel?> FindCustomerAsync(Guid id, CancellationToken ct);
    Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct);
    Task<bool> SuggestionExistsAsync(Guid customerId, string phone, CancellationToken ct);
    void AddCustomer(CrmCustomerModel customer);
    void AddIdentity(CrmCustomerIdentityModel identity);
    void AddSuggestion(CrmCustomerPhoneSuggestionModel suggestion);
    Task SaveChangesAsync(CancellationToken ct);
}

public class CustomerIdentityLinking(ICustomerIdentityStore store)
{
    public async Task<Guid> EnsureLinkedAsync(SocialPlatform platform, Guid socialChannelId, string externalId, string? displayName, CrmIdentitySource source, string? avatarUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            throw new ArgumentException("ExternalId bắt buộc", nameof(externalId));

        var ext = externalId.Trim();
        var existing = await store.FindIdentityAsync(platform, socialChannelId, ext, ct);
        if (existing is not null)
        {
            var touched = false;
            if (!string.IsNullOrWhiteSpace(displayName)
                && !string.Equals(existing.DisplayName, displayName, StringComparison.Ordinal))
            {
                existing.DisplayName = displayName.Trim();
                touched = true;
            }

            if (!string.IsNullOrWhiteSpace(avatarUrl) && existing.AvatarUrl != avatarUrl)
            {
                existing.AvatarUrl = avatarUrl;
                touched = true;
            }

            existing.Source = source;
            if (touched)
            {
                existing.UpdatedAt = DateTime.UtcNow;
                var customer = await store.FindCustomerAsync(existing.CrmCustomerId, ct);
                if (customer is not null
                    && !string.IsNullOrWhiteSpace(displayName)
                    && customer.DisplayName == existing.ExternalId)
                {
                    customer.DisplayName = displayName.Trim();
                    customer.UpdatedAt = DateTime.UtcNow;
                }
            }

            await store.SaveChangesAsync(ct);
            return existing.CrmCustomerId;
        }

        var name = string.IsNullOrWhiteSpace(displayName) ? ext : displayName.Trim();
        var customerEntity = new CrmCustomerModel
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "system:identity-link"
        };
        store.AddCustomer(customerEntity);
        store.AddIdentity(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerEntity.Id,
            Platform = platform,
            SocialChannelId = socialChannelId,
            ExternalId = ext,
            Source = source,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            AvatarUrl = avatarUrl,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "system:identity-link"
        });
        await store.SaveChangesAsync(ct);
        return customerEntity.Id;
    }

    public async Task SuggestPhonesFromTextAsync(Guid customerId, string? text, Guid? sourceMessageId, Guid? sourceCommentId, CancellationToken ct)
    {
        if (!await store.CustomerExistsAsync(customerId, ct))
            return;

        foreach (var (e164, raw) in VietnamesePhoneNormalizer.ExtractFromText(text))
        {
            var exists = await store.SuggestionExistsAsync(customerId, e164, ct);
            if (exists) continue;

            store.AddSuggestion(new CrmCustomerPhoneSuggestionModel
            {
                Id = Guid.NewGuid(),
                CrmCustomerId = customerId,
                PhoneE164 = e164,
                RawMatched = raw,
                SourceMessageId = sourceMessageId,
                SourceCommentId = sourceCommentId,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "system:phone-extract"
            });
        }

        await store.SaveChangesAsync(ct);
    }
}
