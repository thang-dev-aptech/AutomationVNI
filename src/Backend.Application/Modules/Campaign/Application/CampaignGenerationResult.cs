namespace Backend.Modules.Campaign.Application;

public sealed record CampaignGenerationResult(int Created, int SkippedSlots, int CampaignsProcessed);
