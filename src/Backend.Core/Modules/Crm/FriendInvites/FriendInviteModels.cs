using Backend.Shared;

namespace Backend.Modules.Crm.FriendInvites;

public static class FriendInviteStatus
{
    public const string Queued = "queued", Looking = "looking", Found = "found", Sending = "sending",
        Invited = "invited", Friend = "friend", NotFound = "not_found", Unavailable = "unavailable",
        Unknown = "unknown", Cancelled = "cancelled";
}

public static class FriendBatchStatus
{
    public const string Running = "running", Paused = "paused", Done = "done", Cancelled = "cancelled";
}

public class FriendInviteBatchModel : BaseEntity
{
    public Guid SocialChannelId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public Guid ClientRequestId { get; set; }
    public string Status { get; set; } = FriendBatchStatus.Running;
    public string? PauseReason { get; set; }
    public DateTime ConsentConfirmedAt { get; set; }
}

public class FriendInviteItemModel : BaseEntity
{
    public Guid BatchId { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid CrmCustomerId { get; set; }
    public string PhoneE164 { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int Position { get; set; }
    public string Status { get; set; } = FriendInviteStatus.Queued;
    public string? PeerId { get; set; }
    public bool PossibleDuplicate { get; set; }
    public DateTime? StatusAt { get; set; }
}

public class FriendInviteMarkModel
{
    public string PhoneE164 { get; set; } = string.Empty;
    public Guid CrmCustomerId { get; set; }
    public Guid SocialChannelId { get; set; }
    public string? PeerId { get; set; }
    public Guid ItemId { get; set; }
    public Guid Nonce { get; set; }
    public DateTime CreatedAt { get; set; }
}
