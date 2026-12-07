using Backend.Modules.Crm.QuickReplies.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Modules.Crm.QuickReplies.Infrastructure;

internal sealed class CrmQuickReplyConfiguration : IEntityTypeConfiguration<CrmQuickReply>
{
    public void Configure(EntityTypeBuilder<CrmQuickReply> entity)
    {
        entity.ToTable("CrmQuickReply");
        entity.Property(reply => reply.Title).IsRequired().HasMaxLength(CrmQuickReply.TitleLimit);
        entity.Property(reply => reply.Shortcut).IsRequired().HasMaxLength(CrmQuickReply.ShortcutLimit)
            .UseCollation("ci_icu");
        entity.Property(reply => reply.Content).IsRequired().HasMaxLength(CrmQuickReply.ContentLimit);
        entity.Property(reply => reply.IsDeleted).IsConcurrencyToken();
        entity.Property(reply => reply.SortOrder).IsConcurrencyToken();
        entity.HasIndex(reply => reply.Shortcut).IsUnique().HasFilter("\"IsDeleted\" = false");
    }
}
