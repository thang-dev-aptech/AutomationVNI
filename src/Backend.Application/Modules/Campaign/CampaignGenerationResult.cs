namespace Backend.Modules.Campaign;

public sealed record CampaignGenerationResult(int Created, int SkippedSlots, int CampaignsProcessed);
