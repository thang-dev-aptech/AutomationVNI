namespace Backend.Modules.SocialChannel.Enums;

public enum SocialPlatform
{
    Facebook  = 1,
    LinkedIn  = 2,
    Instagram = 3,
    TikTok    = 4,
    Threads   = 5,
    Zalo      = 6
}

/// <summary>Subtype of a social channel under a connection (Page / IG / Group / Threads).</summary>
public enum SocialChannelType
{
    Page = 1,
    Instagram = 2,
    Group = 3,
    Threads = 4,
    TikTok = 5,
    ZaloPersonal = 6
}

/// <summary>OAuth provider for SocialConnection (Meta, LinkedIn, …).</summary>
public enum SocialProvider
{
    Meta = 1,
    LinkedIn = 2,
    Threads = 3,
    TikTok = 4
}
