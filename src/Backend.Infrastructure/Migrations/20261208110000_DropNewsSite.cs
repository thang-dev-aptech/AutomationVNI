using System;
using Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261208110000_DropNewsSite")]
public sealed class DropNewsSite : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "NewsSubscribers");
        migrationBuilder.DropTable(name: "NewsArticles");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NewsArticles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                Sapo = table.Column<string>(type: "text", nullable: true),
                BodyHtml = table.Column<string>(type: "text", nullable: false),
                KeyPointsJson = table.Column<string>(type: "text", nullable: true),
                TimelineJson = table.Column<string>(type: "text", nullable: true),
                CategorySlug = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                ReadMinutes = table.Column<int>(type: "integer", nullable: false),
                SourceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                SourceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastBuiltAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ViewCount = table.Column<int>(type: "integer", nullable: false),
                CrawledArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                ComposeAttemptCount = table.Column<int>(type: "integer", nullable: false),
                ImageUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                ImageCredit = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ErrorMessage = table.Column<string>(type: "text", nullable: true),
                EventKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                DuplicateOfNewsId = table.Column<Guid>(type: "uuid", nullable: true),
                NewsletterSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ExtraJson = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<string>(type: "text", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<string>(type: "text", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DeletedBy = table.Column<string>(type: "text", nullable: true),
            },
            constraints: table => table.PrimaryKey("PK_NewsArticles", x => x.Id));

        migrationBuilder.CreateTable(
            name: "NewsSubscribers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                UnsubscribeToken = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                UnsubscribedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ExtraJson = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<string>(type: "text", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<string>(type: "text", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DeletedBy = table.Column<string>(type: "text", nullable: true),
            },
            constraints: table => table.PrimaryKey("PK_NewsSubscribers", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_NewsArticles_CategorySlug", table: "NewsArticles", column: "CategorySlug");
        migrationBuilder.CreateIndex(name: "IX_NewsArticles_CrawledArticleId", table: "NewsArticles", column: "CrawledArticleId");
        migrationBuilder.CreateIndex(name: "IX_NewsArticles_EventKey", table: "NewsArticles", column: "EventKey");
        migrationBuilder.CreateIndex(name: "IX_NewsArticles_PublishedAt", table: "NewsArticles", column: "PublishedAt");
        migrationBuilder.CreateIndex(name: "IX_NewsArticles_Slug", table: "NewsArticles", column: "Slug", unique: true);
        migrationBuilder.CreateIndex(name: "IX_NewsArticles_Status", table: "NewsArticles", column: "Status");
        migrationBuilder.CreateIndex(name: "IX_NewsSubscribers_Email", table: "NewsSubscribers", column: "Email", unique: true);
        migrationBuilder.CreateIndex(name: "IX_NewsSubscribers_IsActive", table: "NewsSubscribers", column: "IsActive");
        migrationBuilder.CreateIndex(name: "IX_NewsSubscribers_UnsubscribeToken", table: "NewsSubscribers", column: "UnsubscribeToken", unique: true);
    }
}
