using Backend.Modules.Crm.Opportunities;

namespace Backend.Modules.Crm.Opportunities.Domain;

public static class OpportunityStageRules
{
    public static void RequireLostReason(CrmOpportunityStageModel stage, string? lostReason)
    {
        if (stage.Kind == CrmOpportunityStageKind.Lost && string.IsNullOrWhiteSpace(lostReason))
            throw new InvalidOperationException("LostReason bắt buộc khi chuyển sang giai đoạn Thất bại");
    }

    public static void ApplyStageOutcome(
        CrmOpportunityModel entity, CrmOpportunityStageModel stage, string? lostReason, DateTime now)
    {
        entity.StageId = stage.Id;
        entity.Status = StatusFromKind(stage.Kind);
        if (stage.Kind == CrmOpportunityStageKind.Won)
        {
            entity.ClosedAtUtc = now;
            entity.LostReason = null;
        }
        else if (stage.Kind == CrmOpportunityStageKind.Lost)
        {
            entity.ClosedAtUtc = now;
            entity.LostReason = lostReason!.Trim();
        }
        else
        {
            entity.ClosedAtUtc = null;
            entity.LostReason = null;
        }
    }

    public static CrmOpportunityStatus StatusFromKind(CrmOpportunityStageKind kind) => kind switch
    {
        CrmOpportunityStageKind.Won => CrmOpportunityStatus.Won,
        CrmOpportunityStageKind.Lost => CrmOpportunityStatus.Lost,
        _ => CrmOpportunityStatus.Open
    };

    public static bool TryParseKind(string? kind, out string parsed)
    {
        if (string.Equals(kind, "message", StringComparison.OrdinalIgnoreCase))
        {
            parsed = "message";
            return true;
        }

        if (string.Equals(kind, "comment", StringComparison.OrdinalIgnoreCase))
        {
            parsed = "comment";
            return true;
        }

        parsed = "";
        return false;
    }
}
