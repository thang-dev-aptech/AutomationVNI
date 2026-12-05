using Backend.Shared;

namespace Backend.Modules.Crm.QuickReplies.Application;

public sealed class CrmQuickReply : BaseEntity
{
    public const int TitleLimit = 100;
    public const int ShortcutLimit = 30;
    public const int ContentLimit = 2000;

    public string Title { get; set; } = string.Empty;
    public string Shortcut { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}
