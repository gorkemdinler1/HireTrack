using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HireTrack.Migrations
{
    /// <inheritdoc />
    public partial class InterviewMail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "Accounts",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ApplicationId = table.Column<int>(type: "integer", nullable: false),
                    InterviewId = table.Column<int>(type: "integer", nullable: true),
                    InterviewerId = table.Column<int>(type: "integer", nullable: true),
                    Series = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Recipient = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadyAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                    table.CheckConstraint("CK_MailKind", "(\"Kind\" = 'received' AND \"InterviewId\" IS NULL AND \"InterviewerId\" IS NULL) OR\n(\"Kind\" IN ('invitation','reminder24','reminder1','cancellation') AND \"InterviewId\" IS NOT NULL)");
                    table.CheckConstraint("CK_MailState", "\"Status\" IN ('pending','sent','skipped','failed') AND \"Attempts\" >= 0\nAND (\"Status\" = 'sent') = (\"SentAt\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_Notifications_Accounts_InterviewerId",
                        column: x => x.InterviewerId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Notifications_Applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "Applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Notifications_Interviews_InterviewId",
                        column: x => x.InterviewId,
                        principalTable: "Interviews",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_ApplicationId",
                table: "Notifications",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_InterviewerId",
                table: "Notifications",
                column: "InterviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_InterviewId",
                table: "Notifications",
                column: "InterviewId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_ReadyAt",
                table: "Notifications",
                column: "ReadyAt",
                filter: " \"Status\" = 'pending' ");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_Series_Kind",
                table: "Notifications",
                columns: new[] { "Series", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Accounts");
        }
    }
}
