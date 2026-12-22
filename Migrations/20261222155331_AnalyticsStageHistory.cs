using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HireTrack.Migrations
{
    /// <inheritdoc />
    public partial class AnalyticsStageHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ToStage",
                table: "Activities",
                type: "text",
                nullable: true);

            // Only the original application and stage events can establish a milestone.
            // Unrecognized legacy text stays null, even when a note resembles a transition.
            migrationBuilder.Sql("""
                UPDATE "Activities" SET "ToStage" = 'applied' WHERE "Kind" = 'applied';

                UPDATE "Activities"
                SET "ToStage" = CASE
                    WHEN "Text" LIKE '% → Başvuru' THEN 'applied'
                    WHEN "Text" LIKE '% → Ön görüşme' THEN 'screening'
                    WHEN "Text" LIKE '% → Mülakat' THEN 'interview'
                    WHEN "Text" LIKE '% → Teklif' THEN 'offer'
                    WHEN "Text" LIKE '% → İşe alındı' THEN 'hired'
                    WHEN "Text" LIKE '% → Reddedildi' THEN 'rejected'
                END
                WHERE "Kind" = 'stage';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Applications_CreatedAt",
                table: "Applications",
                column: "CreatedAt");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ActivityStage",
                table: "Activities",
                sql: "\"ToStage\" IS NULL OR (\"Kind\" = 'applied' AND \"ToStage\" = 'applied') OR\n(\"Kind\" = 'stage' AND \"ToStage\" IN ('applied','screening','interview','offer','hired','rejected'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Applications_CreatedAt",
                table: "Applications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ActivityStage",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "ToStage",
                table: "Activities");
        }
    }
}
