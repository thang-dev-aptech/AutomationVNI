using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Chọn khách mà "xoá toàn bộ" một kênh Zalo cá nhân được xoá. Màn xác nhận, pha 1 và worker dùng chung câu truy vấn này.
/// SQL thẳng để module PageMessage không phụ thuộc kiểu của module Crm.
/// </summary>
internal static class ZaloPersonalPurgeTargets
{
    /// <summary>Một hồ sơ trong nhóm gộp <see cref="Root"/>. Cả nhóm cùng được xoá hoặc cùng được giữ.</summary>
    internal sealed class Row
    {
        public Guid Root { get; init; }
        public Guid Id { get; init; }
        public bool Deletable { get; init; }
        /// <summary>Hồ sơ này tự có liên kết hoặc dấu vết ở kênh đang xoá (không phải chỉ được kéo vào vì gộp).</summary>
        public bool Linked { get; init; }
    }

    internal sealed class Opportunity
    {
        public Guid Id { get; init; }
        public Guid CrmCustomerId { get; init; }
    }

    /// <summary>
    /// Xét trên cả nhóm hồ sơ nối nhau bằng bản ghi gộp chưa tách. Nhóm được xoá khi thuộc kênh này, mọi hồ sơ do hệ thống tự
    /// tạo từ tin nhắn, và không có gì cho thấy (hoặc không loại trừ được) khách còn thuộc nơi khác. Không chắc thì giữ.
    /// <paramref name="only"/> khác null: chỉ xét các nhóm chứa những khách đó.
    /// </summary>
    internal static Task<List<Row>> LoadAsync(AppDbContext db, Guid channelId, Guid[]? only, CancellationToken ct)
    {
        var all = only is null;
        var ids = only ?? [];
        return db.Database.SqlQuery<Row>($"""
            WITH RECURSIVE edge AS MATERIALIZED (
                SELECT "KeptCustomerId" AS a, "MergedCustomerId" AS b FROM "CrmCustomerMergeRecords" WHERE NOT "IsUndone"
                UNION
                SELECT "MergedCustomerId", "KeptCustomerId" FROM "CrmCustomerMergeRecords" WHERE NOT "IsUndone"
            ),
            -- Lần xoá lịch sử của bản cũ không để lại dấu vết: ở kênh này thì khách mất liên kết trở thành mồ côi...
            untracked AS (
                SELECT max("RequestedAt") AS at FROM "ZaloPersonalPurgeJobs" WHERE "SocialChannelId" = {channelId} AND NOT "TracksCustomers"
            ),
            -- ...còn ở kênh khác thì mọi khách có từ trước lúc nó xong đều có thể từng thuộc kênh đó.
            untracked_elsewhere AS (
                SELECT COALESCE(bool_or("CompletedAt" IS NULL), false) AS pending, max("CompletedAt") AS at
                FROM "ZaloPersonalPurgeJobs" WHERE "SocialChannelId" <> {channelId} AND NOT "TracksCustomers"
            ),
            linked AS MATERIALIZED (
                SELECT "CrmCustomerId" AS id FROM "CrmCustomerIdentities" WHERE "SocialChannelId" = {channelId}
                UNION
                SELECT "RefId" FROM "ZaloPersonalPurgeTraces" WHERE "SocialChannelId" = {channelId} AND "Kind" = 'khach'
            ),
            seed AS (
                SELECT id FROM linked WHERE {all} OR id = ANY({ids})
                UNION
                SELECT c."Id" FROM "CrmCustomers" c CROSS JOIN untracked u
                WHERE c."CreatedBy" = 'system:identity-link' AND c."CreatedAt" <= u.at AND ({all} OR c."Id" = ANY({ids}))
                  AND NOT EXISTS (SELECT 1 FROM "CrmCustomerIdentities" i WHERE i."CrmCustomerId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "ZaloPersonalPurgeTraces" t WHERE t."Kind" = 'khach' AND t."RefId" = c."Id")
            ),
            reach(seed, id) AS (
                SELECT id, id FROM seed
                UNION
                SELECT r.seed, e.b FROM reach r JOIN edge e ON e.a = r.id
            ),
            root AS (SELECT seed, min(id::text)::uuid AS root FROM reach GROUP BY seed),
            member AS (SELECT DISTINCT o.root, r.id FROM reach r JOIN root o ON o.seed = r.seed),
            fact AS (
                SELECT m.root, m.id, c."CreatedAt" AS created,
                    c."CreatedBy" = 'system:identity-link' AS automatic,
                    EXISTS (SELECT 1 FROM linked l WHERE l.id = m.id) AS linked,
                    EXISTS (SELECT 1 FROM "CrmCustomerIdentities" i WHERE i."CrmCustomerId" = m.id AND i."SocialChannelId" <> {channelId})
                      OR EXISTS (SELECT 1 FROM "ZaloPersonalPurgeTraces" t WHERE t."Kind" = 'khach' AND t."RefId" = m.id AND t."SocialChannelId" <> {channelId})
                      OR EXISTS (SELECT 1 FROM "FriendInviteItems" f WHERE f."CrmCustomerId" = m.id AND f."SocialChannelId" <> {channelId})
                      OR EXISTS (SELECT 1 FROM "FriendInviteMarks" k WHERE k."CrmCustomerId" = m.id AND k."SocialChannelId" <> {channelId})
                      OR EXISTS (SELECT 1 FROM "CrmOpportunities" o LEFT JOIN "PageConversations" p ON p."Id" = o."PageConversationId"
                                 WHERE o."CrmCustomerId" = m.id AND (o."SocialCommentId" IS NOT NULL OR o."SocialChannelId" <> {channelId} OR p."SocialChannelId" <> {channelId})) AS elsewhere
                FROM member m JOIN "CrmCustomers" c ON c."Id" = m.id
            ),
            verdict AS (
                SELECT f.root,
                    bool_or(f.linked) OR (NOT bool_or(f.elsewhere) AND max(f.created) <= (SELECT at FROM untracked)) AS belongs,
                    bool_and(COALESCE(f.automatic, false)) AND NOT bool_or(f.elsewhere)
                      AND NOT (SELECT pending FROM untracked_elsewhere)
                      AND COALESCE(min(f.created) > (SELECT at FROM untracked_elsewhere), true) AS deletable
                FROM fact f GROUP BY f.root
            )
            SELECT f.root AS "Root", f.id AS "Id", v.deletable AS "Deletable", f.linked AS "Linked"
            FROM fact f JOIN verdict v ON v.root = f.root
            WHERE COALESCE(v.belongs, false)
            """).ToListAsync(ct);
    }

    internal static Task<List<Opportunity>> OpportunitiesAsync(AppDbContext db, Guid[] customerIds, CancellationToken ct)
        => db.Database.SqlQuery<Opportunity>($"""
            SELECT "Id", "CrmCustomerId" FROM "CrmOpportunities" WHERE "CrmCustomerId" = ANY({customerIds})
            """).ToListAsync(ct);

    /// <summary>
    /// Như trên, và giữ khoá các cơ hội tới hết giao dịch. Khoá hàng khách chỉ chặn cơ hội chuyển tới khách đó; cơ hội đang
    /// chuyển đi nơi khác thì phải chờ ở đây, rồi không còn trong kết quả.
    /// </summary>
    internal static async Task<List<Opportunity>> LockOpportunitiesAsync(AppDbContext db, Guid[] customerIds, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM \"CrmOpportunities\" WHERE \"CrmCustomerId\" = ANY({customerIds}) ORDER BY \"Id\" FOR UPDATE", ct);
        return await OpportunitiesAsync(db, customerIds, ct);
    }

    /// <summary>
    /// Ghi "khách này từng thuộc kênh" cho khách có liên kết hoặc có cơ hội gắn kênh, trước khi hai thứ đó bị gỡ. Ghi cho cả nhóm
    /// hồ sơ gộp: liên kết đang đứng tên hồ sơ giữ lại có thể vốn của hồ sơ nguồn và sẽ về hồ sơ nguồn khi tách.
    /// </summary>
    internal static Task<int> RecordTracesAsync(AppDbContext db, Guid channelId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ZaloPersonalPurgeTraces" ("SocialChannelId", "Kind", "RefId", "ToDelete")
            WITH RECURSIVE edge AS MATERIALIZED (
                SELECT "KeptCustomerId" AS a, "MergedCustomerId" AS b FROM "CrmCustomerMergeRecords" WHERE NOT "IsUndone"
                UNION
                SELECT "MergedCustomerId", "KeptCustomerId" FROM "CrmCustomerMergeRecords" WHERE NOT "IsUndone"
            ),
            reach(id) AS (
                SELECT id FROM (
                    SELECT "CrmCustomerId" AS id FROM "CrmCustomerIdentities" WHERE "SocialChannelId" = {channelId}
                    UNION
                    SELECT "CrmCustomerId" FROM "CrmOpportunities" WHERE "SocialChannelId" = {channelId}
                       OR "PageConversationId" IN (SELECT "Id" FROM "PageConversations" WHERE "SocialChannelId" = {channelId})
                ) start
                UNION
                SELECT e.b FROM reach r JOIN edge e ON e.a = r.id
            )
            SELECT {channelId}, 'khach', id, false FROM reach
            ON CONFLICT DO NOTHING
            """, ct);

    /// <summary>Chốt đúng tập khách và cơ hội Admin đã xác nhận; worker không xoá gì ngoài tập này.</summary>
    internal static async Task ConfirmAsync(AppDbContext db, Guid channelId, Guid[] customers, Guid[] opportunities, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "ZaloPersonalPurgeTraces" WHERE "SocialChannelId" = {channelId} AND "Kind" = 'co-hoi'
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "ZaloPersonalPurgeTraces" SET "ToDelete" = false WHERE "SocialChannelId" = {channelId} AND "ToDelete"
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ZaloPersonalPurgeTraces" ("SocialChannelId", "Kind", "RefId", "ToDelete")
            SELECT {channelId}, 'khach', id, true FROM unnest({customers}) AS id
            UNION ALL
            SELECT {channelId}, 'co-hoi', id, true FROM unnest({opportunities}) AS id
            ON CONFLICT ("SocialChannelId", "Kind", "RefId") DO UPDATE SET "ToDelete" = true
            """, ct);
    }
}
